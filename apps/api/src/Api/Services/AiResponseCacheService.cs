using System.Text;
using System.Text.Json;
using Api.Configuration;
using Api.Constants;
using Api.Helpers;
using Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Api.Services;

/// <summary>
/// PERF-05: HybridCache-based implementation of AI response caching.
/// Replaces direct Redis usage with HybridCache for cache stampede protection and L1+L2 tiering.
/// </summary>
/// <remarks>
/// #5270: reads and writes go to <see cref="HybridCache"/> directly. The read used to be a
/// <c>GetOrCreateAsync</c> whose factory returned null, and HybridCache stores that null (on L1, and on
/// L2 where Redis is on): the write after it was another <c>GetOrCreateAsync</c>, found the null and never
/// ran, so no answer was ever served. Now the read cannot write and the write replaces any value. The
/// whole service is behind <see cref="AiResponseCacheOptions.Enabled"/>, off by default.
/// <para>
/// Reads pass the key's tags too, not only writes. A value found on L2 is copied into this replica's
/// L1, and without tags that copy could not be removed by tag: an invalidation would leave it served
/// until it expired. With an asynchronous L2 (Redis), HybridCache 10.0.0 also rejects an entry carrying
/// tags it was not told about ("ParseFault"), and the read turns into a miss.
/// </para>
/// <para>
/// Invalidation goes through <see cref="IHybridCacheService.RemoveByTagAsync"/>, whose native removal
/// (#4561) reaches these entries on this replica's L1 and on L2. Another replica's L1 copy needs
/// <c>RemoveByTagAcrossReplicasAsync</c>, one of the conditions for turning the cache on (#5270).
/// <see cref="InvalidateEndpointAsync"/> reaches none of them: the wrapper's
/// <c>RemoveByTagsAsync</c> only removes the keys it tracks itself, and nothing in production calls it.
/// </para>
/// </remarks>
internal class AiResponseCacheService : IAiResponseCacheService
{
    /// <summary>
    /// A read that writes nothing: no factory call, nothing stored on a miss. A value found on L2 is
    /// still copied into L1.
    /// </summary>
    private static readonly HybridCacheEntryOptions ReadOnly = new()
    {
        Flags = HybridCacheEntryFlags.DisableUnderlyingData,
    };

    private readonly IHybridCacheService _hybridCacheService;
    private readonly HybridCache _hybridCache;
    private readonly bool _enabled;
    private readonly ILogger<AiResponseCacheService> _logger;

    public AiResponseCacheService(
        IHybridCacheService hybridCacheService,
        HybridCache hybridCache,
        IOptions<AiResponseCacheOptions> options,
        ILogger<AiResponseCacheService> logger)
    {
        ArgumentNullException.ThrowIfNull(hybridCacheService);
        _hybridCacheService = hybridCacheService;
        ArgumentNullException.ThrowIfNull(hybridCache);
        _hybridCache = hybridCache;
        ArgumentNullException.ThrowIfNull(options);
        _enabled = options.Value.Enabled;
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// #5270: a miss returns null and stores nothing. With the cache disabled every read misses.
    /// </remarks>
    public async Task<T?> GetAsync<T>(string cacheKey, CancellationToken ct = default) where T : class
    {
        if (!_enabled)
        {
            return null;
        }

        try
        {
            // HybridCache has no plain Get: GetOrCreateAsync with DisableUnderlyingData never calls the
            // factory and never writes, so a miss leaves the key free for SetAsync. The tags are the
            // write's: they go with the copy HybridCache makes into L1 from L2 (see the class remarks).
            var result = await _hybridCache.GetOrCreateAsync<T?>(
                cacheKey,
                static _ => ValueTask.FromResult<T?>(null),
                ReadOnly,
                ExtractTagsFromCacheKey(cacheKey),
                ct
            ).ConfigureAwait(false);

            if (result == null)
            {
                _logger.LogDebug("Cache miss for key: {CacheKey}", LogSanitizer.Sanitize(cacheKey));
            }
            else
            {
                _logger.LogInformation("Cache hit for key: {CacheKey}", LogSanitizer.Sanitize(cacheKey));
            }

            return result;
        }
        catch (RedisConnectionException ex)
        {
            _logger.LogWarning(ex, "Redis connection failed for key {CacheKey}. Proceeding without cache.", LogSanitizer.Sanitize(cacheKey));
            return null; // Fail-open: cache miss
        }
        catch (RedisTimeoutException ex)
        {
            _logger.LogWarning(ex, "Redis timeout for key {CacheKey}. Proceeding without cache.", LogSanitizer.Sanitize(cacheKey));
            return null;
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "JSON deserialization error for key {CacheKey}. Proceeding without cache.", LogSanitizer.Sanitize(cacheKey));
            return null;
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "Invalid cache operation for key {CacheKey}. Proceeding without cache.", LogSanitizer.Sanitize(cacheKey));
            return null;
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// #5270: the write replaces whatever the key holds. Tags are extracted from the cache key for
    /// tag-based invalidation. With the cache disabled nothing is written.
    /// </remarks>
    public async Task SetAsync<T>(string cacheKey, T response, int ttlSeconds = TimeConstants.DefaultAiResponseCacheTtlSeconds, CancellationToken ct = default) where T : class
    {
        if (!_enabled)
        {
            return;
        }

        try
        {
            // Extract tags from cache key for tag-based invalidation
            // Cache key format: "meepleai:{endpoint}:{gameId}:{hash}"
            var tags = ExtractTagsFromCacheKey(cacheKey);
            var ttl = TimeSpan.FromSeconds(ttlSeconds);

            await _hybridCache.SetAsync(
                cacheKey,
                response,
                new HybridCacheEntryOptions { Expiration = ttl, LocalCacheExpiration = ttl },
                tags,
                ct
            ).ConfigureAwait(false);

            _logger.LogInformation("Cached response for key: {CacheKey} with tags: {Tags} (TTL: {TTL}s)",
                LogSanitizer.Sanitize(cacheKey), tags != null ? string.Join(", ", tags) : "none", ttlSeconds);
        }
        catch (RedisConnectionException ex)
        {
            _logger.LogWarning(ex, "Redis connection failed setting key {CacheKey}. Proceeding without cache.", LogSanitizer.Sanitize(cacheKey));
            // Fail-open: cache write failure is non-critical
        }
        catch (RedisTimeoutException ex)
        {
            _logger.LogWarning(ex, "Redis timeout setting key {CacheKey}. Proceeding without cache.", LogSanitizer.Sanitize(cacheKey));
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "JSON serialization error for key {CacheKey}. Proceeding without cache.", LogSanitizer.Sanitize(cacheKey));
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "Invalid cache operation for key {CacheKey}. Proceeding without cache.", LogSanitizer.Sanitize(cacheKey));
        }
    }

    /// <summary>
    /// Extract tags from cache key for tag-based invalidation.
    /// Cache key format: "meepleai:{endpoint}:{gameId}:{hash}"
    /// Returns tags: ["game:{gameId}", "endpoint:{endpoint}"]
    /// </summary>
    private static string[]? ExtractTagsFromCacheKey(string cacheKey)
    {
        try
        {
            // Expected format: "meepleai:{endpoint}:{gameId}:{hash}"
            var parts = cacheKey.Split(':');

            if (parts.Length < 3)
            {
                return null; // Invalid cache key format
            }

            var endpoint = parts[1]; // "qa", "explain", "setup"
            var gameId = parts[2];

            return new[]
            {
                $"game:{gameId}",
                $"endpoint:{endpoint}"
            };
        }
        catch
        {
            // If tag extraction fails, cache without tags (degraded but functional)
            return null;
        }
    }

    /// <inheritdoc />
    public string GenerateQaCacheKey(string gameId, string query)
    {
        var queryHash = CryptographyHelper.ComputeSha256Hash(query.Trim().ToLowerInvariant());
        return $"meepleai:qa:{gameId}:{queryHash}";
    }

    /// <inheritdoc />
    public string GenerateExplainCacheKey(string gameId, string topic)
    {
        var topicHash = CryptographyHelper.ComputeSha256Hash(topic.Trim().ToLowerInvariant());
        return $"meepleai:explain:{gameId}:{topicHash}";
    }

    /// <inheritdoc />
    public string GenerateSetupCacheKey(string gameId)
    {
        return $"meepleai:setup:{gameId}";
    }

    /// <inheritdoc />
    public async Task InvalidateGameAsync(string gameId, CancellationToken ct = default)
    {
        var tag = $"game:{gameId}";
        var removed = await _hybridCacheService.RemoveByTagAsync(tag, ct).ConfigureAwait(false);
        _logger.LogInformation("Invalidated the cache entries of game {GameId} ({Count} tracked by the wrapper; #5270 entries are removed by tag without being counted)", gameId, removed);
    }

    /// <inheritdoc />
    public async Task InvalidateEndpointAsync(string gameId, AiCacheEndpoint endpoint, CancellationToken ct = default)
    {
        var endpointName = endpoint.ToString().ToLowerInvariant();
        var tags = new[] { $"game:{gameId}", $"endpoint:{endpointName}" };
        var removed = await _hybridCacheService.RemoveByTagsAsync(tags, ct).ConfigureAwait(false);
        _logger.LogInformation(
            "Invalidated the cache entries of game {GameId}, endpoint {Endpoint} ({Count} tracked by the wrapper)",
            gameId, endpoint, removed);
    }

    /// <inheritdoc />
    public async Task InvalidateByCacheTagAsync(string tag, CancellationToken ct = default)
    {
        var removed = await _hybridCacheService.RemoveByTagAsync(tag, ct).ConfigureAwait(false);
        _logger.LogInformation("Invalidated the cache entries tagged {Tag} ({Count} tracked by the wrapper)", tag, removed);
    }

    /// <inheritdoc />
    public async Task<CacheStats> GetCacheStatsAsync(string? gameId = null, CancellationToken ct = default)
    {
        // PERF-05: Simplified implementation using HybridCache stats
        // Advanced DB-based stats tracking can be added later if needed
        var hybridStats = await _hybridCacheService.GetStatsAsync(ct).ConfigureAwait(false);

        var total = hybridStats.TotalHits + hybridStats.TotalMisses;
        var hitRate = total > 0 ? (double)hybridStats.TotalHits / total : 0;

        return new CacheStats
        {
            TotalHits = hybridStats.TotalHits,
            TotalMisses = hybridStats.TotalMisses,
            HitRate = hitRate,
            TotalKeys = (int)hybridStats.L1EntryCount,
            CacheSizeBytes = hybridStats.L1MemoryBytes,
            TopQuestions = new List<TopQuestion>() // FUTURE: Track most frequently cached questions for analytics
        };
    }

    /// <inheritdoc />
    public Task RecordCacheAccessAsync(string gameId, string questionHash, bool isHit, CancellationToken ct = default)
    {
        // PERF-05: HybridCache tracks hits/misses internally, no need for manual recording
        // This method is kept for interface compatibility but does nothing
        _logger.LogDebug("Cache access recording is handled by HybridCache internally");
        return Task.CompletedTask;
    }

}
