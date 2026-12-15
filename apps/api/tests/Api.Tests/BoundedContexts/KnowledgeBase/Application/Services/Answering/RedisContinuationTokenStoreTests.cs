using Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using StackExchange.Redis;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Services.Answering;

/// <summary>
/// #4389: il gettone di «Continua» su un Redis vero, quello del contenitore condiviso. Il doppio di
/// Redis degli host di integrazione risponde «niente» a ogni lettura: con quello il monouso non si
/// vedrebbe, perché anche il primo riscatto fallirebbe.
/// </summary>
[Collection("Integration-GroupD")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "Redis")]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "4389")]
public sealed class RedisContinuationTokenStoreTests : IAsyncLifetime
{
    private readonly SharedTestcontainersFixture _fixture;
    private IConnectionMultiplexer _redis = null!;

    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid Game = Guid.NewGuid();

    public RedisContinuationTokenStoreTests(SharedTestcontainersFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _redis = await ConnectionMultiplexer.ConnectAsync(_fixture.RedisConnectionString);
    }

    public async ValueTask DisposeAsync()
    {
        await _redis.DisposeAsync();
    }

    private RedisContinuationTokenStore Store(TimeSpan? lifetime = null, TimeProvider? clock = null) =>
        new(_redis, NullLogger<RedisContinuationTokenStore>.Instance, clock, lifetime);

    private static ContinuationGrant GrantOf(Guid? userId = null, Guid? gameId = null) => new(
        userId ?? Owner,
        gameId ?? Game,
        ThreadId: Guid.NewGuid(),
        OriginalQuery: "How many cards does each player draw at setup?",
        PartialAnswer: "Each player draws");

    [Fact]
    public async Task AnIssuedToken_IsOpaque_AndRedeemedByItsOwnerOnItsGame_GivesBackTheGrant()
    {
        var store = Store();
        var grant = GrantOf();

        var token = await store.IssueAsync(grant, Ct);

        token.Should().MatchRegex("^[0-9a-f]{64}$", "the client holds an id, not the content it stands for");
        token.Should().NotContain("Each player draws");
        var redeemed = await store.RedeemAsync(token!, Owner, Game, Ct);
        redeemed.Should().NotBeNull();
        redeemed!.Token.Should().Be(token);
        redeemed.Grant.Should().Be(grant);
    }

    /// <summary>
    /// #5367: dietro il gettone c'è anche il messaggio della risposta tagliata, se si è salvata nel thread: è lì che la
    /// continuazione scrive la risposta intera.
    /// </summary>
    [Fact]
    public async Task ARedeemedGrant_KeepsTheMessageIdOfTheSavedAnswer()
    {
        var store = Store();
        var answerMessageId = Guid.NewGuid();
        var grant = GrantOf() with { AnswerMessageId = answerMessageId };

        var token = (await store.IssueAsync(grant, Ct))!;
        var redeemed = await store.RedeemAsync(token, Owner, Game, Ct);

        redeemed.Should().NotBeNull();
        redeemed!.Grant.AnswerMessageId.Should().Be(answerMessageId, "the continuation extends that message");
        redeemed.Grant.Should().Be(grant);
    }

    [Fact]
    public async Task TwoIssues_GiveTwoDifferentTokens()
    {
        var store = Store();

        var first = await store.IssueAsync(GrantOf(), Ct);
        var second = await store.IssueAsync(GrantOf(), Ct);

        first.Should().NotBe(second);
    }

    [Fact]
    public async Task AToken_IsRedeemedOnce()
    {
        var store = Store();
        var token = (await store.IssueAsync(GrantOf(), Ct))!;
        (await store.RedeemAsync(token, Owner, Game, Ct)).Should().NotBeNull();

        var again = await store.RedeemAsync(token, Owner, Game, Ct);

        again.Should().BeNull("a continuation is one answer, not a channel");
    }

    [Fact]
    public async Task TwoRedemptionsAtOnce_OnlyOnePasses()
    {
        var store = Store();
        var token = (await store.IssueAsync(GrantOf(), Ct))!;

        var both = await Task.WhenAll(
            store.RedeemAsync(token, Owner, Game, Ct),
            store.RedeemAsync(token, Owner, Game, Ct));

        both.Count(r => r is not null).Should().Be(1, "reading and deleting is one command");
    }

    [Fact]
    public async Task AnotherUser_CannotRedeemIt_AndTheTokenIsSpent()
    {
        var store = Store();
        var token = (await store.IssueAsync(GrantOf(), Ct))!;

        var stranger = await store.RedeemAsync(token, Guid.NewGuid(), Game, Ct);

        stranger.Should().BeNull();
        (await store.RedeemAsync(token, Owner, Game, Ct)).Should().BeNull(
            "a token shown by someone else has leaked: it is burnt, not handed back");
    }

    [Fact]
    public async Task ItsOwner_CannotRedeemItOnAnotherGame()
    {
        var store = Store();
        var token = (await store.IssueAsync(GrantOf(), Ct))!;

        var redeemed = await store.RedeemAsync(token, Owner, Guid.NewGuid(), Ct);

        redeemed.Should().BeNull();
    }

    [Fact]
    public async Task AnExpiredToken_IsNotRedeemed()
    {
        var store = Store(lifetime: TimeSpan.FromMilliseconds(50));
        var token = (await store.IssueAsync(GrantOf(), Ct))!;

        await Task.Delay(TimeSpan.FromMilliseconds(400), Ct);

        (await store.RedeemAsync(token, Owner, Game, Ct)).Should().BeNull();
    }

    [Fact]
    public async Task AnIssuedToken_ExpiresOnItsOwn_AfterADay()
    {
        var store = Store();
        var token = (await store.IssueAsync(GrantOf(), Ct))!;

        var ttl = await _redis.GetDatabase().KeyTimeToLiveAsync(RedisContinuationTokenStore.KeyOf(token));

        ttl.Should().NotBeNull("a token nobody redeems must not stay in Redis forever");
        ttl!.Value.Should().BeGreaterThan(TimeSpan.FromHours(23)).And.BeLessThanOrEqualTo(TimeSpan.FromHours(24));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-token")]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000")]
    public async Task ATokenThatWasNeverIssued_IsNotRedeemed(string token)
    {
        (await Store().RedeemAsync(token, Owner, Game, Ct)).Should().BeNull();
    }

    [Fact]
    public async Task TheOldBase64Token_IsNotRedeemed()
    {
        var forged = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(
            System.Text.Json.JsonSerializer.Serialize(new { gameId = Game, partialAnswer = "anything I like" })));

        (await Store().RedeemAsync(forged, Owner, Game, Ct)).Should().BeNull();
    }

    /// <summary>
    /// L'orologio dello store avanza di 12 ore fra il riscatto e la restituzione: al gettone ne restano
    /// 12, e una restituzione che ripartisse da una durata piena gliene darebbe 24. Senza l'avanzamento
    /// fra le due passano millisecondi, e le due cose non si distinguono (#4389).
    /// </summary>
    [Fact]
    public async Task AReturnedToken_IsRedeemableOnceMore_WithTheExpiryItHad()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var store = Store(clock: clock);
        var token = (await store.IssueAsync(GrantOf(), Ct))!;
        var redeemed = (await store.RedeemAsync(token, Owner, Game, Ct))!;
        clock.Advance(TimeSpan.FromHours(12));

        await store.ReturnAsync(redeemed, Ct);

        var ttl = await _redis.GetDatabase().KeyTimeToLiveAsync(RedisContinuationTokenStore.KeyOf(token));
        ttl.Should().NotBeNull("a handed-back token still expires on its own");
        ttl!.Value.Should().BeLessThanOrEqualTo(TimeSpan.FromHours(12),
            "handing a token back does not make it live longer: it keeps the 12 hours it had left");
        ttl.Value.Should().BeGreaterThan(TimeSpan.FromHours(12) - TimeSpan.FromMinutes(1),
            "nor shorter: what it had left is what it gets back");
        var again = await store.RedeemAsync(token, Owner, Game, Ct);
        again.Should().NotBeNull();
        again!.Grant.Should().Be(redeemed.Grant);
        again.ExpiresAt.Should().Be(redeemed.ExpiresAt, "the expiry travels with the token");
        (await store.RedeemAsync(token, Owner, Game, Ct)).Should().BeNull("handed back once, used once");
    }
}

/// <summary>
/// #4389: il gettone quando Redis non risponde. All'emissione la risposta esce senza «Continua»; al
/// riscatto il gettone non è verificabile e non passa; alla restituzione resta consumato. In nessun
/// caso l'errore di Redis arriva a chi chiama.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "4389")]
public sealed class RedisContinuationTokenStoreUnavailableTests
{
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid Game = Guid.NewGuid();

    private readonly Mock<ILogger<RedisContinuationTokenStore>> _logger = new();
    private readonly RedisContinuationTokenStore _store;

    public RedisContinuationTokenStoreUnavailableTests()
    {
        var database = new Mock<IDatabase>();
        var down = new RedisConnectionException(ConnectionFailureType.UnableToConnect, "Redis is down");
        database
            .Setup(d => d.StringSetAsync(It.IsAny<RedisKey>(), It.IsAny<RedisValue>(), It.IsAny<TimeSpan?>(), It.IsAny<When>()))
            .ThrowsAsync(down);
        database
            .Setup(d => d.StringSetAsync(It.IsAny<RedisKey>(), It.IsAny<RedisValue>(), It.IsAny<TimeSpan?>(), It.IsAny<When>(), It.IsAny<CommandFlags>()))
            .ThrowsAsync(down);
        database
            .Setup(d => d.StringSetAsync(It.IsAny<RedisKey>(), It.IsAny<RedisValue>(), It.IsAny<TimeSpan?>(), It.IsAny<bool>(), It.IsAny<When>(), It.IsAny<CommandFlags>()))
            .ThrowsAsync(down);
        database
            .Setup(d => d.StringSetAsync(It.IsAny<RedisKey>(), It.IsAny<RedisValue>(), It.IsAny<Expiration>(), It.IsAny<ValueCondition>(), It.IsAny<CommandFlags>()))
            .ThrowsAsync(down);
        database
            .Setup(d => d.StringGetDeleteAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>()))
            .ThrowsAsync(down);
        var redis = new Mock<IConnectionMultiplexer>();
        redis.Setup(r => r.GetDatabase(It.IsAny<int>(), It.IsAny<object>())).Returns(database.Object);
        _store = new RedisContinuationTokenStore(redis.Object, _logger.Object);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ContinuationGrant Grant() => new(Owner, Game, null, "How many cards?", "Each player draws");

    private void AWarningWasLogged() =>
        _logger.Verify(
            l => l.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.AtLeastOnce);

    [Fact]
    public async Task Issuing_GivesNoToken_AndSaysSoInTheLog()
    {
        var token = await _store.IssueAsync(Grant(), Ct);

        token.Should().BeNull("a «Continua» that would fail on use is not offered");
        AWarningWasLogged();
    }

    /// <summary>
    /// Il listener è di processo, quindi vede anche le emissioni fallite di altri test che girano
    /// insieme: si asserisce che questa c'è, non quante sono.
    /// </summary>
    [Fact]
    public async Task Issuing_CountsTheMissingContinuationInTheMetric()
    {
        long counted = 0;
        using var listener = new System.Diagnostics.Metrics.MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (string.Equals(instrument.Name, "meepleai.answer.continuation.not_issued", StringComparison.Ordinal))
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, measurement, _, _) => Interlocked.Add(ref counted, measurement));
        listener.Start();

        await _store.IssueAsync(Grant(), Ct);

        Interlocked.Read(ref counted).Should().BeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task Redeeming_Fails_BecauseTheTokenCannotBeChecked()
    {
        var redeemed = await _store.RedeemAsync(new string('a', 64), Owner, Game, Ct);

        redeemed.Should().BeNull();
        AWarningWasLogged();
    }

    [Fact]
    public async Task HandingBack_DoesNotThrow_AndSaysSoInTheLog()
    {
        var continuation = new RedeemedContinuation(new string('a', 64), Grant(), DateTimeOffset.UtcNow.AddHours(1));

        var act = () => _store.ReturnAsync(continuation, Ct);

        await act.Should().NotThrowAsync();
        AWarningWasLogged();
    }
}
