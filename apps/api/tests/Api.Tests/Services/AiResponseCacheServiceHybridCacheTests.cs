using System.Collections.Concurrent;
using Api.Configuration;
using Api.Models;
using Api.Services;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Api.Tests.Services;

/// <summary>
/// <see cref="AiResponseCacheService"/> over a real <see cref="HybridCache"/> (#5270).
/// </summary>
/// <remarks>
/// The integration tests of the answer pipeline replace this service with an in-memory fake that stores
/// on every write. That fake hid the defect for a year: the real read stored a null that blocked every
/// later write, on L1 and on L2. These tests use the real HybridCache, and a shared dictionary as L2 to
/// stand for Redis between two replicas (HybridCache does not use <c>MemoryDistributedCache</c> as L2).
/// </remarks>
[Trait("Category", TestCategories.Unit)]
public sealed class AiResponseCacheServiceHybridCacheTests
{
    private static readonly QaResponse Answer = new(
        "Seven.",
        [new Snippet("Each player draws seven cards.", "PDF:abc", 3, 0, 0.9f), new Snippet("Shuffle first.", "PDF:abc", null, 0, 0.4f)],
        promptTokens: 120,
        completionTokens: 8,
        totalTokens: 128,
        confidence: 0.82,
        language: "en");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GetMiss_ThenSet_ThenGet_ReturnsTheResponse()
    {
        // The defect: the miss stored a null, and the write after it never ran.
        var sut = Service(NewHybridCache(), enabled: true);
        var key = sut.GenerateQaCacheKey(Guid.NewGuid().ToString(), "how many cards?");

        (await sut.GetAsync<QaResponse>(key, Ct)).Should().BeNull();
        await sut.SetAsync(key, Answer, ct: Ct);

        (await sut.GetAsync<QaResponse>(key, Ct)).Should().BeEquivalentTo(Answer);
    }

    [Fact]
    public async Task WithL2_AMissWritesNothing_AndAnAnswerWrittenByOneReplicaIsServedByAnother()
    {
        // Staging and production run with Redis as L2: there the null of a miss lived for a day and was
        // shared by every replica. This also round-trips a real QaResponse through the L2 serializer,
        // which nothing had ever done: only the null had reached Redis. The L2 answers asynchronously,
        // as Redis does: with a read that does not pass the tags, HybridCache rejects the entry
        // ("ParseFault") and replica B misses.
        var l2 = new SharedDistributedCache();
        var replicaA = Service(NewHybridCache(l2), enabled: true);
        var replicaB = Service(NewHybridCache(l2), enabled: true);
        var gameId = Guid.NewGuid().ToString();
        var key = replicaA.GenerateQaCacheKey(gameId, "how many cards?");

        // Both replicas miss before the answer exists. A read that stored its null would keep it in that
        // replica's L1, and replica B would go on missing after A writes the answer.
        (await replicaA.GetAsync<QaResponse>(key, Ct)).Should().BeNull();
        (await replicaB.GetAsync<QaResponse>(key, Ct)).Should().BeNull();
        await Task.Delay(200, Ct); // HybridCache writes to L2 in the background: give a write the time to land
        l2.Keys.Should().NotContain(k => k.Contains(key, StringComparison.Ordinal), "a miss must not write anything");

        await replicaA.SetAsync(key, Answer, ct: Ct);
        l2.Keys.Should().Contain(k => k.Contains(key, StringComparison.Ordinal));

        (await replicaB.GetAsync<QaResponse>(key, Ct)).Should().BeEquivalentTo(Answer, "B's earlier miss left nothing behind");

        // Replica B now holds a copy in its L1. The copy carries the tags, so B's invalidation of the
        // game removes it instead of serving it until it expires.
        await replicaB.InvalidateGameAsync(gameId, Ct);
        (await replicaB.GetAsync<QaResponse>(key, Ct)).Should().BeNull("the L1 copy is invalidated by tag");
    }

    [Fact]
    public async Task Set_ReplacesAValueTheKeyAlreadyHolds()
    {
        var sut = Service(NewHybridCache(), enabled: true);
        var key = sut.GenerateQaCacheKey(Guid.NewGuid().ToString(), "how many cards?");
        var newer = Answer with { answer = "Eight, with the expansion." };

        await sut.SetAsync(key, Answer, ct: Ct);
        await sut.SetAsync(key, newer, ct: Ct);

        (await sut.GetAsync<QaResponse>(key, Ct))!.answer.Should().Be("Eight, with the expansion.");
    }

    [Fact]
    public async Task Disabled_ReadsMiss_AndWritesAreDropped()
    {
        // Off by default (#5270): every caller behaves as it always has, whatever the cache holds.
        var hybridCache = NewHybridCache();
        var on = Service(hybridCache, enabled: true);
        var off = Service(hybridCache, enabled: false);
        var gameId = Guid.NewGuid().ToString();
        var storedWhileOn = on.GenerateQaCacheKey(gameId, "stored while on");
        var writtenWhileOff = on.GenerateQaCacheKey(gameId, "written while off");

        await on.SetAsync(storedWhileOn, Answer, ct: Ct);
        (await off.GetAsync<QaResponse>(storedWhileOn, Ct)).Should().BeNull("a disabled cache serves nothing");

        await off.SetAsync(writtenWhileOff, Answer, ct: Ct);
        (await on.GetAsync<QaResponse>(writtenWhileOff, Ct)).Should().BeNull("a disabled cache writes nothing");
    }

    [Fact]
    public void DefaultOptions_KeepTheCacheOff()
    {
        new AiResponseCacheOptions().Enabled.Should().BeFalse();
    }

    [Fact]
    public async Task InvalidateGameAsync_RemovesThatGamesEntries_OfEveryEndpoint_AndNoOther()
    {
        // The entries are written with HybridCache.SetAsync and their tags; the invalidation goes through
        // the wrapper, whose tag removal is the native one too (#4561).
        var sut = Service(NewHybridCache(), enabled: true);
        var gameId = Guid.NewGuid().ToString();
        var qa = sut.GenerateQaCacheKey(gameId, "how many cards?");
        var playerMove = $"meepleai:player-move:{gameId}:ABCDEF"; // SuggestPlayerMoveCommandHandler's shape
        var otherGame = sut.GenerateQaCacheKey(Guid.NewGuid().ToString(), "how many cards?");
        foreach (var key in new[] { qa, playerMove, otherGame })
        {
            await sut.SetAsync(key, Answer, ct: Ct);
        }

        await sut.InvalidateGameAsync(gameId, Ct);

        (await sut.GetAsync<QaResponse>(qa, Ct)).Should().BeNull();
        (await sut.GetAsync<QaResponse>(playerMove, Ct)).Should().BeNull();
        (await sut.GetAsync<QaResponse>(otherGame, Ct)).Should().NotBeNull();
    }

    private static AiResponseCacheService Service(HybridCache hybridCache, bool enabled) =>
        new(
            new HybridCacheService(
                hybridCache,
                Options.Create(new HybridCacheConfiguration()),
                NullLogger<HybridCacheService>.Instance),
            hybridCache,
            Options.Create(new AiResponseCacheOptions { Enabled = enabled }),
            NullLogger<AiResponseCacheService>.Instance);

    private static HybridCache NewHybridCache(IDistributedCache? l2 = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        if (l2 is not null)
        {
            services.AddSingleton(l2);
        }

        services.AddHybridCache();
        return services.BuildServiceProvider().GetRequiredService<HybridCache>();
    }

    /// <summary>An L2 two HybridCache instances share, as two replicas share Redis.</summary>
    private sealed class SharedDistributedCache : IDistributedCache
    {
        private readonly ConcurrentDictionary<string, byte[]> _entries = new(StringComparer.Ordinal);

        public IReadOnlyCollection<string> Keys => _entries.Keys.ToList();

        public byte[]? Get(string key) => _entries.TryGetValue(key, out var value) ? value : null;

        public async Task<byte[]?> GetAsync(string key, CancellationToken token = default)
        {
            await Task.Delay(1, token); // Redis answers asynchronously; a synchronous fake hid a defect
            return Get(key);
        }

        public void Refresh(string key)
        {
        }

        public Task RefreshAsync(string key, CancellationToken token = default) => Task.CompletedTask;

        public void Remove(string key) => _entries.TryRemove(key, out _);

        public Task RemoveAsync(string key, CancellationToken token = default)
        {
            Remove(key);
            return Task.CompletedTask;
        }

        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => _entries[key] = value;

        public async Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
        {
            await Task.Delay(1, token);
            Set(key, value, options);
        }
    }
}
