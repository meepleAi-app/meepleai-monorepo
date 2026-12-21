using System.Net;
using System.Text.Json;
using Api.BoundedContexts.SystemConfiguration.Domain.Entities;
using Api.BoundedContexts.SystemConfiguration.Domain.ValueObjects;
using Api.Infrastructure;
using Api.Services;
using Api.SharedKernel.Services;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using Xunit;
using static Api.Tests.Integration.KnowledgeBase.SessionAssistant.ScriptedChatGateway;

#pragma warning disable MA0048 // File name must match type name - the fixture and the tests of the turn limits
namespace Api.Tests.Integration.KnowledgeBase.SessionAssistant;

/// <summary>
/// L'host di <see cref="SessionAssistantTurnLimitsIntegrationTests"/>: il gateway a copione dell'assistente, il rate
/// limiting acceso, e il servizio dei piani su un <b>Redis vero</b>, quello del contenitore condiviso. Con il Redis
/// finto degli host di integrazione ogni lettura risponde «niente», e la quota non scatterebbe mai.
/// </summary>
public sealed class SessionAssistantLimitsHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "assistant_limits")
{
    // L'indirizzo si legge alla costruzione: la fixture di collezione ha già avviato il contenitore. La
    // connessione nasce alla prima richiesta, una sola anche se due scope la chiedono insieme.
    private readonly Lazy<IConnectionMultiplexer> _redis = ConnectOnFirstUse(shared.RedisConnectionString);

    private IConnectionMultiplexer Redis => _redis.Value;

    private static Lazy<IConnectionMultiplexer> ConnectOnFirstUse(string address) =>
        new(() => ConnectionMultiplexer.Connect(address), LazyThreadSafetyMode.ExecutionAndPublication);

    internal ScriptedChatGateway Llm { get; } = new();

    internal RecordingSessionHub Hub { get; } = new();

    protected override bool EnableRateLimiting => true;

    /// <summary>
    /// Il tetto di CI, fissato anche in locale: il turno trattenuto non deve occupare una connessione del pool mentre
    /// aspetta il modello, e la richiesta che riceve il 429 ne vuole una per autenticarsi.
    /// </summary>
    protected override int? HostMaxPoolSize => 2;

    protected override WebApplicationFactory<Program> ConfigureHost(WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ILlmService>();
            services.AddSingleton(Llm.Service);
            services.AddSingleton(Hub.Context);

            services.RemoveAll<ITierEnforcementService>();
            services.AddScoped<ITierEnforcementService>(sp => new TierEnforcementService(
                Redis,
                sp.GetRequiredService<MeepleAiDbContext>(),
                sp.GetRequiredService<IMemoryCache>(),
                sp.GetRequiredService<ILogger<TierEnforcementService>>()));
        }));

    protected override async ValueTask StopDependenciesAsync()
    {
        if (_redis.IsValueCreated)
        {
            await _redis.Value.DisposeAsync();
        }
    }
}

/// <summary>
/// #5420: il costo dell'assistente in partita ha due limiti, e nessuno dei due lascia partire una chiamata al
/// modello. Un turno alla volta per host (la politica di concorrenza della rotta, 429), e la quota delle query di
/// sessione del piano (403 <c>tier_limit_exceeded</c>), che il pannello dice prima della domanda. Dalla richiesta
/// HTTP a Postgres e a Redis.
/// </summary>
[Collection("Integration-GroupD")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("Dependency", "Redis")]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5420")]
public sealed class SessionAssistantTurnLimitsIntegrationTests(SessionAssistantLimitsHostFixture host)
    : IClassFixture<SessionAssistantLimitsHostFixture>, IAsyncLifetime
{
    /// <summary>Il piano di prova: due turni al giorno.</summary>
    private const int TurnsADay = 2;

    /// <summary>Quanto si aspetta che il turno trattenuto arrivi al gateway prima di dichiarare il test fallito.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    private HttpClient _client = null!;
    private Guid _owner;
    private string _token = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await host.BeginTestAsync();
        host.Llm.Reset();
        host.Hub.Reset();
        _client = host.Factory.CreateClient();
        (_owner, _token) = await SessionAssistantTestData.SeedHostAsync(host.Factory, Ct);

        // L'utente di prova è sul piano «free»: qui quel piano vale due turni al giorno. Il servizio tiene i piani in
        // memoria per nome e l'host è condiviso fra i test della classe, ma il limite è lo stesso per tutti.
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var limits = TierLimits.Create(
            maxPrivateGames: 3, maxPdfUploadsPerMonth: 3, maxPdfSizeBytes: 50L * 1024 * 1024,
            maxAgentQueriesPerDay: 20, maxSessionQueries: TurnsADay,
            maxSessionPlayers: 6, maxPhotosPerSession: 5,
            sessionSaveEnabled: false, maxCatalogProposalsPerWeek: 1, maxLibraryGames: 5);
        var free = await db.TierDefinitions.AsTracking().FirstOrDefaultAsync(t => t.Name == "free", Ct);
        if (free is null)
        {
            db.TierDefinitions.Add(TierDefinition.Create("free", "Free", limits, "free"));
        }
        else
        {
            free.UpdateLimits(limits);
        }

        await db.SaveChangesAsync(Ct);
        await SessionAssistantTestData.EnableAssistantAsync(host.Factory, Ct);
    }

    public ValueTask DisposeAsync()
    {
        host.Llm.Reset();
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    private Task<LiveTable> StartedTableAsync() =>
        SessionAssistantTestData.CreateTableAsync(host.Factory, _owner, start: true, Ct, "Marco", "Giulia");

    private Task<(HttpStatusCode Status, List<JsonElement> Events, string Body)> AskAsync(Guid sessionId) =>
        SessionAssistantTestData.AskAsync(_client, _token, sessionId, "A chi tocca?", Ct);

    private async Task<JsonElement> AvailabilityAsync(Guid sessionId)
    {
        var response = await _client.SendAsync(TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get, $"/api/v1/live-sessions/{sessionId}/assistant?language=it", _token), Ct);
        var raw = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, raw);
        using var document = JsonDocument.Parse(raw);
        return document.RootElement.GetProperty("availability").Clone();
    }

    /// <summary>
    /// Decisione 1 di #5420. Due turni dello stesso host in parallelo scrivono lo stesso thread (#5426) e fanno
    /// partire due cicli di chiamate: il secondo è rifiutato prima che il turno cominci. Il primo, finito, libera il
    /// posto. E il rifiuto non si conta: il turno dopo passa, e con lui la quota di due è finita.
    /// </summary>
    [Fact(Timeout = 120_000)]
    public async Task ASecondTurnWhileTheFirstIsOpen_Is429_WithoutAModelCall_AndIsNotCounted()
    {
        var table = await StartedTableAsync();
        host.Llm.Reset(Says("Tocca a Giulia."), Says("Tocca ancora a Giulia."));
        var held = host.Llm.HoldNextCall();

        var first = AskAsync(table.SessionId);
        await held.Entered.WaitAsync(Patience, Ct);

        var (secondStatus, _, secondBody) = await AskAsync(table.SessionId);

        secondStatus.Should().Be(HttpStatusCode.TooManyRequests, secondBody);
        host.Llm.Requests.Should().ContainSingle("il secondo turno non arriva al modello");

        held.Release();
        var (firstStatus, firstEvents, firstBody) = await first;
        firstStatus.Should().Be(HttpStatusCode.OK, firstBody);
        firstEvents[^1].GetProperty("type").GetString().Should().Be("done", firstBody);

        var (thirdStatus, thirdEvents, thirdBody) = await AskAsync(table.SessionId);
        thirdStatus.Should().Be(HttpStatusCode.OK, "finito il primo turno, il posto è libero: {0}", thirdBody);
        thirdEvents[^1].GetProperty("type").GetString().Should().Be("done", thirdBody);

        var availability = await AvailabilityAsync(table.SessionId);
        availability.GetProperty("code").GetString().Should().Be(
            "tier_limit_exceeded", "i turni contati sono il primo e il terzo: il 429 non ha consumato la quota");
    }

    /// <summary>
    /// Il posto è per host, non per indirizzo: dietro il proxy di Next.js tutti gli host arrivano dallo stesso IP, e
    /// una partizione per IP metterebbe in fila i turni di tutti. Qui le due richieste vengono dallo stesso client.
    /// </summary>
    [Fact(Timeout = 120_000)]
    public async Task AnOpenTurn_DoesNotHoldUpTheTurnOfAnotherHost()
    {
        var table = await StartedTableAsync();
        var (otherHost, otherToken) = await SessionAssistantTestData.SeedHostAsync(host.Factory, Ct);
        var otherTable = await SessionAssistantTestData.CreateTableAsync(
            host.Factory, otherHost, start: true, Ct, "Luca", "Sara");
        host.Llm.Reset(Says("Tocca a Sara."), Says("Tocca a Giulia."));
        var held = host.Llm.HoldNextCall();

        var first = AskAsync(table.SessionId);
        await held.Entered.WaitAsync(Patience, Ct);

        var (otherStatus, otherEvents, otherBody) = await SessionAssistantTestData.AskAsync(
            _client, otherToken, otherTable.SessionId, "A chi tocca?", Ct);

        otherStatus.Should().Be(HttpStatusCode.OK, otherBody);
        otherEvents[^1].GetProperty("type").GetString().Should().Be("done", otherBody);

        held.Release();
        var (firstStatus, _, firstBody) = await first;
        firstStatus.Should().Be(HttpStatusCode.OK, firstBody);
    }

    /// <summary>
    /// Decisioni 1 e 2 di #5420: oltre la quota la rotta risponde il 403 degli altri limiti del piano, prima di
    /// qualunque evento e di qualunque chiamata al modello. I turni si contano quando sono ammessi.
    /// </summary>
    [Fact(Timeout = 120_000)]
    public async Task PastTheQuota_TheTurnIs403TierLimitExceeded_WithoutAModelCall()
    {
        var table = await StartedTableAsync();
        host.Llm.Reset(Says("Tocca a Giulia."), Says("Tocca ancora a Giulia."));
        for (var turn = 1; turn <= TurnsADay; turn++)
        {
            var (status, _, body) = await AskAsync(table.SessionId);
            status.Should().Be(HttpStatusCode.OK, "il turno {0} è dentro la quota: {1}", turn, body);
        }

        var callsWithinTheQuota = host.Llm.Requests.Count;

        var (overStatus, _, overBody) = await AskAsync(table.SessionId);

        overStatus.Should().Be(HttpStatusCode.Forbidden, overBody);
        using var refusal = JsonDocument.Parse(overBody);
        refusal.RootElement.GetProperty("error").GetString().Should().Be("tier_limit_exceeded");
        refusal.RootElement.GetProperty("limitType").GetString().Should().Be("SessionAgentQuery");
        refusal.RootElement.GetProperty("current").GetInt32().Should().Be(TurnsADay);
        refusal.RootElement.GetProperty("max").GetInt32().Should().Be(TurnsADay);
        host.Llm.Requests.Should().HaveCount(callsWithinTheQuota, "il turno oltre la quota non arriva al modello");
    }

    /// <summary>
    /// Decisione 3 di #5420 e invariante di #4372: il pannello applica la regola del turno. Dentro la quota dice che
    /// l'assistente risponde; finita la quota lo dice con il codice del 403, quante ne sono state usate e quando il
    /// conteggio riparte.
    /// </summary>
    [Fact(Timeout = 120_000)]
    public async Task ThePanel_SaysTheQuotaIsOver_WithTheCodeOfTheTurn_UsedMaxAndReset()
    {
        var table = await StartedTableAsync();
        host.Llm.Reset(Says("Tocca a Giulia."), Says("Tocca ancora a Giulia."));

        var dayBefore = DateTime.UtcNow.Date;
        var before = await AvailabilityAsync(table.SessionId);
        before.GetProperty("enabled").GetBoolean().Should().BeTrue();
        before.GetProperty("code").ValueKind.Should().Be(JsonValueKind.Null);

        for (var turn = 1; turn <= TurnsADay; turn++)
        {
            var (status, _, body) = await AskAsync(table.SessionId);
            status.Should().Be(HttpStatusCode.OK, body);
        }

        var after = await AvailabilityAsync(table.SessionId);

        after.GetProperty("enabled").GetBoolean().Should().BeFalse();
        after.GetProperty("code").GetString().Should().Be("tier_limit_exceeded");
        var quota = after.GetProperty("quota");
        quota.GetProperty("used").GetInt32().Should().Be(TurnsADay);
        quota.GetProperty("max").GetInt32().Should().Be(TurnsADay);
        var resetsAt = quota.GetProperty("resetsAt").GetString();
        resetsAt.Should().EndWith("Z", "il frontend accetta solo un momento con il fuso");
        // Il test può scavalcare la mezzanotte UTC: vale la fine del giorno in cui è partito o di quello dopo.
        DateTimeOffset.Parse(resetsAt!, System.Globalization.CultureInfo.InvariantCulture).UtcDateTime.Should().BeOneOf(
            [dayBefore.AddDays(1), DateTime.UtcNow.Date.AddDays(1)], "la quota conta per giorno UTC");

        var (askStatus, _, askBody) = await AskAsync(table.SessionId);
        askStatus.Should().Be(HttpStatusCode.Forbidden, "il pannello e il turno dicono la stessa cosa: {0}", askBody);
    }
}
