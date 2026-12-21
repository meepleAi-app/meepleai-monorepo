using Api.Services;

namespace Api.Tests.TestHelpers;

/// <summary>
/// A pass-through <see cref="IHybridCacheService"/> that runs every factory and records the key it was asked for.
/// #5333: a reader whose output changed moves its key to a new version, so an entry written before is not served;
/// a test asserts the key is not the old one, which a double accepting any key never sees.
/// </summary>
internal sealed class KeyRecordingHybridCache : IHybridCacheService
{
    private readonly List<string> _keys = [];

    public IReadOnlyList<string> Keys => _keys;

    public async Task<T> GetOrCreateAsync<T>(
        string cacheKey,
        Func<CancellationToken, Task<T>> factory,
        string[]? tags = null,
        TimeSpan? expiration = null,
        CancellationToken ct = default) where T : class
    {
        ArgumentNullException.ThrowIfNull(factory);
        _keys.Add(cacheKey);
        return await factory(ct).ConfigureAwait(false);
    }

    public Task RemoveAsync(string cacheKey, CancellationToken ct = default) => Task.CompletedTask;

    public Task<int> RemoveByTagAsync(string tag, CancellationToken ct = default) => Task.FromResult(0);

    public Task<int> RemoveByTagsAsync(string[] tags, CancellationToken ct = default) => Task.FromResult(0);

    public Task<int> RemoveByTagAcrossReplicasAsync(string tag, CancellationToken ct = default) => Task.FromResult(0);

    public Task<HybridCacheStats> GetStatsAsync(CancellationToken ct = default) => Task.FromResult(new HybridCacheStats());
}
