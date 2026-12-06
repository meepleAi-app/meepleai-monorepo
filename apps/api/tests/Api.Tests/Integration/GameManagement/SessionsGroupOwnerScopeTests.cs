using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Api.BoundedContexts.GameManagement.Application.DTOs;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.Integration.GameManagement;

/// <summary>
/// #4050. Host condiviso per la classe, database fresco per test: ogni test semina i propri
/// utenti e le proprie sessioni.
/// </summary>
public sealed class SessionsGroupOwnerScopeHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "sessions_owner_scope");

/// <summary>
/// Issue #5230 — le rotte del gruppo «Sessions» su <c>GameSession</c> rispondono SOLO per le
/// sessioni del chiamante. È la regola di #4082 (<c>GET /api/v1/sessions/active</c>, presidiata da
/// <see cref="ActiveSessionsOwnerScopeTests"/>) estesa alle rotte vicine che non erano state
/// toccate:
/// <list type="bullet">
///   <item><c>GET /api/v1/sessions/history</c> — sessioni concluse o abbandonate;</item>
///   <item><c>GET /api/v1/sessions/statistics</c> — aggregati, compresi i «top players»;</item>
///   <item><c>GET /api/v1/games/{gameId}/sessions/active</c> — sessioni attive su un gioco;</item>
///   <item><c>GET /api/v1/games/{id}/sessions</c> — tutte le sessioni su un gioco;</item>
///   <item><c>GET /api/v1/sessions/{id}</c> — una sessione per id: 404 se non è del chiamante;</item>
///   <item><c>POST /api/v1/sessions/{id}/players</c> — l'unica scrittura del gruppo senza la
///     guardia #2655 che <c>pause</c>, <c>resume</c> ed <c>end</c> avevano già: 403.</item>
/// </list>
/// Le ultime tre sono uscite dal controllo degli altri endpoint del gruppo.
///
/// <para><b>Il difetto.</b> Nessuna di queste query o comandi portava l'identità del chiamante,
/// quindi qualunque account autenticato — anche uno appena registrato — riceveva le partite di
/// tutti, con <c>playerName</c>, <c>notes</c> e il vincitore, e poteva aggiungere un giocatore
/// alla sessione di un altro.</para>
///
/// <para>🔴 <b>Perché via HTTP.</b> L'id del proprietario deve venire dalla sessione autenticata,
/// non da un parametro della richiesta: solo una richiesta vera, con il cookie di un utente,
/// esercita anche l'endpoint che lo legge. I test di #4082 passavano dal mediator e potevano
/// provare solo il filtro.</para>
///
/// <para>⚠️ <b>Perché due utenti e una sessione senza proprietario.</b> Con un solo utente
/// «tutte le sessioni» e «le sue» coincidono, ed è così che
/// <c>SessionHistoryVisibilityAfterStartTests</c> esercitava la query colpevole senza vederla. Ogni
/// test asserisce il caso positivo (il chiamante vede le sue: un repository che ritorna sempre
/// vuoto non passa), quello avversario (le sessioni dell'altro esistono nello stesso database e
/// non compaiono) e quello senza proprietario (<c>CreatedByUserId</c> NULL è «di nessuno», non
/// «di tutti»).</para>
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5230")]
public sealed class SessionsGroupOwnerScopeTests
    : IClassFixture<SessionsGroupOwnerScopeHostFixture>, IAsyncLifetime
{
    private const string AliceNotes = "note private di Alice";
    private const string BobNotes = "note private di Bob";
    private const string OwnerlessNotes = "note di una sessione senza proprietario";

    private const string AliceWinner = "Vincitrice al tavolo di Alice";
    private const string BobWinner = "Vincitore al tavolo di Bob";
    private const string OwnerlessWinner = "Vincitore senza proprietario";

    private readonly SessionsGroupOwnerScopeHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    private Guid _aliceId;
    private string _aliceToken = null!;
    private Guid _bobId;
    private string _bobToken = null!;
    private Guid _gameId;

    public SessionsGroupOwnerScopeTests(SessionsGroupOwnerScopeHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    public async ValueTask InitializeAsync()
    {
        // #4050: DEVE precedere ogni uso di _factory, altrimenti il seed finisce nel database di
        // avvio e le richieste leggono quello per test.
        await _hostFixture.BeginTestAsync();
        _factory = _hostFixture.Factory;
        _client = _hostFixture.Client;

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        (_aliceId, _aliceToken) = await TestSessionHelper.CreateUserSessionAsync(db);
        (_bobId, _bobToken) = await TestSessionHelper.CreateUserSessionAsync(db);
        _gameId = await TestSessionHelper.SeedSharedGameAsync(db, "Owner Scope #5230");
    }

    // Host, client e database appartengono alla fixture.
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // ──────────────────────────────────────────────────────────────────────────
    // GET /api/v1/sessions/history
    // ──────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "#5230: /sessions/history restituisce solo le sessioni concluse del chiamante")]
    public async Task History_ReturnsOnlyTheCallersFinishedSessions()
    {
        var aliceCompleted = await SeedSessionAsync(_aliceId, "Completed", AliceNotes, AliceWinner);
        var aliceAbandoned = await SeedSessionAsync(_aliceId, "Abandoned", AliceNotes);
        var bobCompleted = await SeedSessionAsync(_bobId, "Completed", BobNotes, BobWinner);
        var ownerless = await SeedSessionAsync(ownerUserId: null, "Completed", OwnerlessNotes, OwnerlessWinner);

        var (aliceIds, aliceBody) = await GetSessionListAsync("/api/v1/sessions/history", _aliceToken);

        aliceIds.Should().BeEquivalentTo([aliceCompleted, aliceAbandoned],
            because: "il chiamante vede le sue sessioni concluse e abbandonate, e solo quelle: " +
                     $"quella di Bob ({bobCompleted}) e quella senza proprietario ({ownerless}) " +
                     "esistono nello stesso database");
        aliceBody.Should().NotContain(BobNotes, because: "le note di un altro utente non escono");
        aliceBody.Should().NotContain(OwnerlessNotes);

        var (bobIds, _) = await GetSessionListAsync("/api/v1/sessions/history", _bobToken);
        bobIds.Should().BeEquivalentTo([bobCompleted],
            because: "il filtro vale per ogni chiamante, non solo per il primo");
    }

    [Fact(DisplayName = "#5230: /sessions/history filtra il proprietario PRIMA della paginazione")]
    public async Task History_FiltersByOwnerBeforePaginating()
    {
        // La sessione di Alice è la più vecchia; le tre di Bob sono più recenti e vengono prima
        // nell'ordinamento per CompletedAt. Se il filtro arrivasse dopo Skip/Take (in memoria),
        // la prima pagina di Alice conterrebbe la sessione di Bob più recente, poi scartata, e
        // Alice riceverebbe una pagina vuota.
        var aliceOld = await SeedSessionAsync(
            _aliceId, "Completed", AliceNotes, AliceWinner, completedAt: DateTime.UtcNow.AddDays(-2));
        for (var i = 0; i < 3; i++)
        {
            await SeedSessionAsync(_bobId, "Completed", BobNotes, BobWinner, completedAt: DateTime.UtcNow.AddMinutes(-i));
        }

        var (ids, _) = await GetSessionListAsync("/api/v1/sessions/history?limit=1", _aliceToken);

        ids.Should().Equal([aliceOld],
            because: "la paginazione si applica alle sessioni del chiamante, non a quelle di tutti");
    }

    // ──────────────────────────────────────────────────────────────────────────
    // GET /api/v1/sessions/statistics
    // ──────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "#5230: /sessions/statistics aggrega solo le sessioni del chiamante")]
    public async Task Statistics_AggregateOnlyTheCallersSessions()
    {
        await SeedSessionAsync(_aliceId, "Completed", AliceNotes, AliceWinner);
        await SeedSessionAsync(_aliceId, "Completed", AliceNotes, AliceWinner);
        await SeedSessionAsync(_aliceId, "Abandoned", AliceNotes);
        for (var i = 0; i < 3; i++)
        {
            await SeedSessionAsync(_bobId, "Completed", BobNotes, BobWinner);
        }

        await SeedSessionAsync(ownerUserId: null, "Completed", OwnerlessNotes, OwnerlessWinner);

        var alice = await GetStatsAsync(_aliceToken);

        alice.TotalSessions.Should().Be(3, because: "le tre sessioni concluse o abbandonate di Alice, non le sette del database");
        alice.CompletedSessions.Should().Be(2);
        alice.AbandonedSessions.Should().Be(1);
        alice.TopPlayers.Select(p => p.PlayerName).Should().Equal([AliceWinner],
            because: "i «top players» sono i vincitori delle partite del chiamante: il vincitore " +
                     "delle partite di Bob e quello di una sessione senza proprietario non compaiono");
        alice.TopPlayers.Single().WinCount.Should().Be(2);
        alice.TopPlayers.Single().WinRate.Should().Be(100m,
            because: "la percentuale si calcola sulle partite concluse del chiamante");

        var bob = await GetStatsAsync(_bobToken);
        bob.TotalSessions.Should().Be(3);
        bob.TopPlayers.Select(p => p.PlayerName).Should().Equal(BobWinner);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // GET /api/v1/games/{gameId}/sessions/active
    // ──────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "#5230: /games/{id}/sessions/active restituisce solo le sessioni attive del chiamante")]
    public async Task ActiveByGame_ReturnsOnlyTheCallersActiveSessionsOnThatGame()
    {
        var aliceActive = await SeedSessionAsync(_aliceId, "InProgress", AliceNotes);
        var bobActive = await SeedSessionAsync(_bobId, "Paused", BobNotes);
        var ownerless = await SeedSessionAsync(ownerUserId: null, "Setup", OwnerlessNotes);
        await SeedSessionAsync(_aliceId, "Completed", AliceNotes, AliceWinner);

        var (aliceIds, aliceBody) = await GetSessionListAsync($"/api/v1/games/{_gameId}/sessions/active", _aliceToken);

        aliceIds.Should().BeEquivalentTo([aliceActive],
            because: $"la sessione attiva di Bob ({bobActive}) e quella senza proprietario " +
                     $"({ownerless}) sono sullo stesso gioco ma non sono del chiamante");
        aliceBody.Should().NotContain(BobNotes);

        var (bobIds, _) = await GetSessionListAsync($"/api/v1/games/{_gameId}/sessions/active", _bobToken);
        bobIds.Should().BeEquivalentTo([bobActive]);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // GET /api/v1/games/{id}/sessions — stesso difetto, trovato nel controllo del gruppo
    // ──────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "#5230: /games/{id}/sessions restituisce solo le sessioni del chiamante su quel gioco")]
    public async Task ByGame_ReturnsOnlyTheCallersSessionsOnThatGame()
    {
        var aliceActive = await SeedSessionAsync(_aliceId, "InProgress", AliceNotes);
        var aliceDone = await SeedSessionAsync(_aliceId, "Completed", AliceNotes, AliceWinner);
        var bobDone = await SeedSessionAsync(_bobId, "Completed", BobNotes, BobWinner);
        var ownerless = await SeedSessionAsync(ownerUserId: null, "Completed", OwnerlessNotes, OwnerlessWinner);

        var (aliceIds, aliceBody) = await GetSessionListAsync($"/api/v1/games/{_gameId}/sessions", _aliceToken);

        aliceIds.Should().BeEquivalentTo([aliceActive, aliceDone],
            because: $"la sessione di Bob ({bobDone}) e quella senza proprietario ({ownerless}) " +
                     "sono sullo stesso gioco ma non sono del chiamante");
        aliceBody.Should().NotContain(BobNotes);

        var (bobIds, _) = await GetSessionListAsync($"/api/v1/games/{_gameId}/sessions", _bobToken);
        bobIds.Should().BeEquivalentTo([bobDone]);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // GET /api/v1/sessions/{id} — la lettura singola, stessa classe di difetto
    // ──────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "#5230: /sessions/{id} restituisce la sessione al suo creatore e 404 a chiunque altro")]
    public async Task ById_ReturnsTheCallersSessionAndNotFoundForAnyoneElses()
    {
        var aliceDone = await SeedSessionAsync(_aliceId, "Completed", AliceNotes, AliceWinner);
        var bobDone = await SeedSessionAsync(_bobId, "Completed", BobNotes, BobWinner);
        var ownerless = await SeedSessionAsync(ownerUserId: null, "Completed", OwnerlessNotes, OwnerlessWinner);

        var (ownStatus, ownBody) = await SendAsync(HttpMethod.Get, $"/api/v1/sessions/{aliceDone}", _aliceToken);
        ownStatus.Should().Be(HttpStatusCode.OK, ownBody);
        JsonSerializer.Deserialize<GameSessionDto>(ownBody, JsonSerializerOptions.Web)!.Id.Should().Be(aliceDone,
            because: "il creatore legge la sua sessione: una rotta che risponde sempre 404 non passa");
        ownBody.Should().Contain(AliceNotes);

        var (bobsStatus, bobsBody) = await SendAsync(HttpMethod.Get, $"/api/v1/sessions/{bobDone}", _aliceToken);
        bobsStatus.Should().Be(HttpStatusCode.NotFound,
            because: "la sessione di Bob esiste, ma per Alice non c'è: un 403 confermerebbe l'id");
        bobsBody.Should().NotContain(BobNotes).And.NotContain(BobWinner);

        var (ownerlessStatus, ownerlessBody) = await SendAsync(HttpMethod.Get, $"/api/v1/sessions/{ownerless}", _aliceToken);
        ownerlessStatus.Should().Be(HttpStatusCode.NotFound, because: "CreatedByUserId NULL è «di nessuno»");
        ownerlessBody.Should().NotContain(OwnerlessNotes);

        var (missingStatus, _) = await SendAsync(HttpMethod.Get, $"/api/v1/sessions/{Guid.NewGuid()}", _aliceToken);
        missingStatus.Should().Be(bobsStatus,
            because: "la sessione di un altro e una che non esiste devono rispondere allo stesso modo");

        var (reverseStatus, _) = await SendAsync(HttpMethod.Get, $"/api/v1/sessions/{aliceDone}", _bobToken);
        reverseStatus.Should().Be(HttpStatusCode.NotFound, because: "il filtro vale per ogni chiamante");
    }

    // ──────────────────────────────────────────────────────────────────────────
    // POST /api/v1/sessions/{id}/players — l'unica scrittura del gruppo senza guardia
    // ──────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "#5230: /sessions/{id}/players rifiuta con 403 chi non ha creato la sessione e non scrive nulla")]
    public async Task AddPlayer_IsForbiddenOnSomeoneElsesSessionAndWritesNothing()
    {
        const string intruder = "Giocatore estraneo";
        var bobActive = await SeedSessionAsync(_bobId, "InProgress", BobNotes);
        var ownerless = await SeedSessionAsync(ownerUserId: null, "Setup", OwnerlessNotes);
        var aliceSetup = await SeedSessionAsync(_aliceId, "Setup", AliceNotes);

        var (bobsStatus, bobsBody) = await SendAsync(
            HttpMethod.Post, $"/api/v1/sessions/{bobActive}/players", _aliceToken,
            new { playerName = intruder, playerOrder = 2 });
        bobsStatus.Should().Be(HttpStatusCode.Forbidden, bobsBody);
        bobsBody.Should().NotContain(BobNotes, because: "la risposta non porta la sessione di Bob");

        var (ownerlessStatus, ownerlessBody) = await SendAsync(
            HttpMethod.Post, $"/api/v1/sessions/{ownerless}/players", _aliceToken,
            new { playerName = intruder, playerOrder = 2 });
        ownerlessStatus.Should().Be(HttpStatusCode.Forbidden, ownerlessBody);

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            var stored = await db.GameSessions.AsNoTracking()
                .Where(s => s.Id == bobActive || s.Id == ownerless)
                .Select(s => s.PlayersJson)
                .ToListAsync();
            stored.Should().HaveCount(2).And.OnlyContain(json => !json.Contains(intruder),
                "il giocatore non finisce nella sessione di un altro");
        }

        var (ownStatus, ownBody) = await SendAsync(
            HttpMethod.Post, $"/api/v1/sessions/{aliceSetup}/players", _aliceToken,
            new { playerName = intruder, playerOrder = 2 });
        ownStatus.Should().Be(HttpStatusCode.OK,
            because: "il creatore aggiunge giocatori alla sua sessione: una guardia che rifiuta tutti non passa. " + ownBody);
        JsonSerializer.Deserialize<GameSessionDto>(ownBody, JsonSerializerOptions.Web)!
            .Players.Should().Contain(p => p.PlayerName == intruder);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Il sintomo dell'issue: un account appena registrato vedeva le partite degli altri.
    // ──────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "#5230: un utente senza sessioni non riceve nulla dalle quattro letture")]
    public async Task FreshUser_GetsNothingFromAnyOfTheFourReads()
    {
        await SeedSessionAsync(_aliceId, "Completed", AliceNotes, AliceWinner);
        await SeedSessionAsync(_aliceId, "InProgress", AliceNotes);

        string freshToken;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            (_, freshToken) = await TestSessionHelper.CreateUserSessionAsync(db);
        }

        (await GetSessionListAsync("/api/v1/sessions/history", freshToken)).Ids.Should().BeEmpty();
        (await GetSessionListAsync($"/api/v1/games/{_gameId}/sessions/active", freshToken)).Ids.Should().BeEmpty();
        (await GetSessionListAsync($"/api/v1/games/{_gameId}/sessions", freshToken)).Ids.Should().BeEmpty();

        var stats = await GetStatsAsync(freshToken);
        stats.TotalSessions.Should().Be(0);
        stats.TopPlayers.Should().BeEmpty();
    }

    // ── helper ────────────────────────────────────────────────────────────────

    private async Task<(HttpStatusCode Status, string Body)> SendAsync(
        HttpMethod method, string url, string token, object? content = null)
    {
        using var request = content is null
            ? TestSessionHelper.CreateAuthenticatedRequest(method, url, token)
            : TestSessionHelper.CreateAuthenticatedRequest(method, url, token, content);
        using var response = await _client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<(IReadOnlyList<Guid> Ids, string Body)> GetSessionListAsync(string url, string token)
    {
        using var response = await _client.SendAsync(TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, url, token));
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);

        var sessions = JsonSerializer.Deserialize<List<GameSessionDto>>(body, JsonSerializerOptions.Web);
        sessions.Should().NotBeNull();
        return (sessions!.Select(s => s.Id).ToList(), body);
    }

    private async Task<SessionStatsDto> GetStatsAsync(string token)
    {
        // `topPlayersLimit` è un `int` non annullabile nella firma dell'endpoint, quindi
        // obbligatorio: senza, il binding risponde 400 prima del gestore.
        using var response = await _client.SendAsync(TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get, "/api/v1/sessions/statistics?topPlayersLimit=5", token));
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);

        var stats = await response.Content.ReadFromJsonAsync<SessionStatsDto>();
        stats.Should().NotBeNull();
        return stats!;
    }

    private async Task<Guid> SeedSessionAsync(
        Guid? ownerUserId,
        string status,
        string notes,
        string? winnerName = null,
        DateTime? completedAt = null)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var finished = status is "Completed" or "Abandoned";
        var end = completedAt ?? DateTime.UtcNow;
        var sessionId = Guid.NewGuid();

        // `GameSession` pretende almeno un giocatore: il repository ricostruisce l'aggregato a
        // ogni lettura, e un elenco vuoto lo fa rifiutare (la nota in ActiveSessionsOwnerScopeTests).
        var playersJson = JsonSerializer.Serialize(new List<SessionPlayerDto>
        {
            new(PlayerName: "Giocatore", PlayerOrder: 1, Color: null)
        });

        db.GameSessions.Add(new GameSessionEntity
        {
            Id = sessionId,
            GameId = _gameId,
            CreatedByUserId = ownerUserId,
            Status = status,
            StartedAt = end.AddHours(-1),
            CompletedAt = finished ? end : null,
            WinnerName = status == "Completed" ? winnerName : null,
            Notes = notes,
            PlayersJson = playersJson
        });
        await db.SaveChangesAsync();
        return sessionId;
    }
}
