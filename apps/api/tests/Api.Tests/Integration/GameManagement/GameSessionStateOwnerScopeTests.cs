using System.Net;
using System.Text.Json;
using Api.BoundedContexts.GameManagement.Application;
using Api.BoundedContexts.GameManagement.Application.DTOs;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.GameManagement;
using Api.Infrastructure.Entities.SharedGameCatalog;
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
/// #4050. Host condiviso per la classe, database fresco per test.
/// </summary>
public sealed class GameSessionStateOwnerScopeHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "state_owner_scope");

/// <summary>
/// Issue #5236 — lo stato di gioco di una <c>GameSession</c> (<c>GameSessionState</c>, i suoi
/// snapshot e il ledger) si legge e si modifica SOLO dal creatore della sessione. È la regola di
/// #5230 e #2655 sulle rotte che quella PR aveva lasciato fuori:
/// <list type="bullet">
///   <item>letture — <c>GET /sessions/{id}/state</c>, <c>GET …/state/snapshots</c>,
///     <c>GET …/ledger/history</c>, <c>POST …/ledger/parse</c> (non scrive nulla): 404 a chi non è
///     il creatore, con la stessa risposta di un id inesistente;</item>
///   <item>scritture — <c>POST …/state/initialize</c>, <c>PATCH …/state</c>,
///     <c>POST …/state/snapshots</c>, <c>POST …/state/restore/{snapshotId}</c>,
///     <c>POST …/apply-suggestion</c>, <c>POST …/ledger/confirm</c>: 403, come <c>pause</c>,
///     <c>resume</c>, <c>end</c> e <c>players</c>, e nessuna riga cambia.</item>
/// </list>
///
/// <para>Come in <see cref="SessionsGroupOwnerScopeTests"/>: via HTTP, con il cookie di due utenti,
/// perché l'id del chiamante deve venire dalla sessione autenticata; e con una sessione senza
/// proprietario, perché <c>CreatedByUserId</c> NULL è «di nessuno». Ogni test asserisce anche il
/// caso positivo: una guardia che rifiuta tutti non passa.</para>
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5236")]
public sealed class GameSessionStateOwnerScopeTests
    : IClassFixture<GameSessionStateOwnerScopeHostFixture>, IAsyncLifetime
{
    private const string AliceSecret = "mano segreta di Alice";
    private const string BobSecret = "mano segreta di Bob";
    private const string OwnerlessSecret = "mano di una sessione senza proprietario";
    private const string BobSnapshotNote = "snapshot di Bob";

    private readonly GameSessionStateOwnerScopeHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    private Guid _aliceId;
    private string _aliceToken = null!;
    private Guid _bobId;
    private string _bobToken = null!;
    private Guid _gameId;
    private Guid _templateId;

    public GameSessionStateOwnerScopeTests(GameSessionStateOwnerScopeHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    public async ValueTask InitializeAsync()
    {
        // #4050: DEVE precedere ogni uso di _factory.
        await _hostFixture.BeginTestAsync();
        _factory = _hostFixture.Factory;
        _client = _hostFixture.Client;

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        (_aliceId, _aliceToken) = await TestSessionHelper.CreateUserSessionAsync(db);
        (_bobId, _bobToken) = await TestSessionHelper.CreateUserSessionAsync(db);
        _gameId = await TestSessionHelper.SeedSharedGameAsync(db, "State Owner Scope #5236");

        _templateId = Guid.NewGuid();
        db.GameStateTemplates.Add(new GameStateTemplateEntity
        {
            Id = _templateId,
            SharedGameId = _gameId,
            Name = "Template #5236",
            Version = "1.0",
            IsActive = true,
            GeneratedAt = DateTime.UtcNow,
            CreatedBy = _aliceId
        });
        await db.SaveChangesAsync();
    }

    // Host, client e database appartengono alla fixture.
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // ──────────────────────────────────────────────────────────────────────────
    // Letture: 404 a chi non è il creatore, come un id inesistente
    // ──────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "#5236: lo stato, gli snapshot e il ledger si leggono solo dalla propria sessione")]
    public async Task Reads_OnlyTheCallersOwnSessionState()
    {
        var alice = await SeedSessionWithStateAsync(_aliceId, AliceSecret);
        var bob = await SeedSessionWithStateAsync(_bobId, BobSecret, BobSnapshotNote);
        var ownerless = await SeedSessionWithStateAsync(ownerUserId: null, OwnerlessSecret);
        var unknown = Guid.NewGuid();

        foreach (var route in new[] { "state", "state/snapshots", "ledger/history" })
        {
            var (ownStatus, ownBody) = await SendAsync(HttpMethod.Get, $"/api/v1/sessions/{alice.SessionId}/{route}", _aliceToken);
            ownStatus.Should().Be(HttpStatusCode.OK,
                because: $"il creatore legge {route} della sua sessione: una guardia che rifiuta tutti non passa. {ownBody}");

            var (unknownStatus, unknownBody) = await SendAsync(HttpMethod.Get, $"/api/v1/sessions/{unknown}/{route}", _aliceToken);
            unknownStatus.Should().Be(HttpStatusCode.NotFound, unknownBody);

            foreach (var (other, secret) in new[] { (bob.SessionId, BobSecret), (ownerless.SessionId, OwnerlessSecret) })
            {
                var (status, body) = await SendAsync(HttpMethod.Get, $"/api/v1/sessions/{other}/{route}", _aliceToken);
                status.Should().Be(HttpStatusCode.NotFound,
                    because: $"{route} di una sessione altrui (o senza proprietario) non si legge. {body}");
                body.Should().NotContain(secret).And.NotContain(BobSnapshotNote);
                Normalize(body, other).Should().Be(Normalize(unknownBody, unknown),
                    because: "la risposta non deve confermare che l'id esiste: è la stessa di un id inesistente");
            }
        }

        // Il filtro vale per ogni chiamante, non solo per il primo.
        var (bobOwn, bobBody) = await SendAsync(HttpMethod.Get, $"/api/v1/sessions/{bob.SessionId}/state", _bobToken);
        bobOwn.Should().Be(HttpStatusCode.OK, bobBody);
        bobBody.Should().Contain(BobSecret);
        var (bobOnAlice, _) = await SendAsync(HttpMethod.Get, $"/api/v1/sessions/{alice.SessionId}/state", _bobToken);
        bobOnAlice.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(DisplayName = "#5236: ledger/parse non legge lo stato di una sessione altrui")]
    public async Task LedgerParse_OnlyOnTheCallersOwnSession()
    {
        var alice = await SeedSessionWithStateAsync(_aliceId, AliceSecret);
        var bob = await SeedSessionWithStateAsync(_bobId, BobSecret);
        var ownerless = await SeedSessionWithStateAsync(ownerUserId: null, OwnerlessSecret);

        var message = new { message = "Marco ha 5 punti" };

        var (ownStatus, ownBody) = await SendAsync(HttpMethod.Post, $"/api/v1/sessions/{alice.SessionId}/ledger/parse", _aliceToken, message);
        ownStatus.Should().Be(HttpStatusCode.OK, ownBody);

        foreach (var other in new[] { bob.SessionId, ownerless.SessionId })
        {
            var (status, body) = await SendAsync(HttpMethod.Post, $"/api/v1/sessions/{other}/ledger/parse", _aliceToken, message);
            status.Should().Be(HttpStatusCode.NotFound,
                because: "il parse confronta il messaggio con lo stato corrente e ne restituisce i conflitti: è una lettura. " + body);
            body.Should().NotContain(BobSecret).And.NotContain(OwnerlessSecret);
        }
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Scritture: 403 a chi non è il creatore, nessuna riga cambia
    // ──────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "#5236: lo stato di una sessione altrui non si modifica, quello della propria sì")]
    public async Task Writes_RefusedOnOthersSessions_AllowedOnOwn()
    {
        var alice = await SeedSessionWithStateAsync(_aliceId, AliceSecret, "snapshot di Alice");
        var bob = await SeedSessionWithStateAsync(_bobId, BobSecret, BobSnapshotNote);
        var ownerless = await SeedSessionWithStateAsync(ownerUserId: null, OwnerlessSecret, "snapshot senza proprietario");

        const string intrusion = "scritto da un intruso";

        foreach (var other in new[] { bob, ownerless })
        {
            foreach (var (method, url, content) in Writes(other, intrusion))
            {
                var (status, body) = await SendAsync(method, url, _aliceToken, content);
                status.Should().Be(HttpStatusCode.Forbidden,
                    because: $"{method} {url} su una sessione altrui (o senza proprietario) è rifiutata. {body}");
                body.Should().NotContain(BobSecret).And.NotContain(OwnerlessSecret);
            }

            var stored = await ReadStoredStateAsync(other.SessionId);
            stored.CurrentStateJson.Should().NotContain(intrusion, because: "lo stato non cambia");
            stored.Version.Should().Be(1, because: "nessuna scrittura è arrivata all'aggregato");
            stored.SnapshotDescriptions.Should().HaveCount(1, because: "nessuno snapshot aggiunto, nessun backup di restore");
        }

        // #5254: ogni scrittura del creatore arriva in database. Le scritture vanno ognuna su uno stato
        // fresco, perché due di loro (snapshot e confirm) creano uno snapshot e il dominio ne vuole uno
        // per turno.
        foreach (var write in Writes(alice, intrusion).Select((w, i) => (w, i)))
        {
            var target = write.i == 0 ? alice : await SeedSessionWithStateAsync(_aliceId, AliceSecret, $"snapshot {write.i}");
            var (method, url, content) = Writes(target, intrusion).ElementAt(write.i);
            var (status, body) = await SendAsync(method, url, _aliceToken, content);
            ((int)status).Should().BeInRange(200, 299,
                because: $"il creatore scrive sulla sua sessione: {method} {url}. Una guardia che rifiuta tutti non passa. {body}");

            var own = await ReadStoredStateAsync(target.SessionId);
            (own.Version > 1 || own.SnapshotDescriptions.Count > 1).Should().BeTrue(
                because: $"{method} {url} del creatore arriva all'aggregato: versione {own.Version}, snapshot {own.SnapshotDescriptions.Count}");
        }
    }

    [Fact(DisplayName = "#5236: lo stato si inizializza solo sulla propria sessione")]
    public async Task Initialize_RefusedOnOthersSessions_AllowedOnOwn()
    {
        var aliceSession = await SeedSessionAsync(_aliceId);
        var bobSession = await SeedSessionAsync(_bobId);
        var ownerlessSession = await SeedSessionAsync(ownerUserId: null);
        var request = new { templateId = _templateId };

        foreach (var other in new[] { bobSession, ownerlessSession })
        {
            var (status, body) = await SendAsync(HttpMethod.Post, $"/api/v1/sessions/{other}/state/initialize", _aliceToken, request);
            status.Should().Be(HttpStatusCode.Forbidden, body);
        }

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            (await db.GameSessionStates.AsNoTracking()
                .AnyAsync(s => s.GameSessionId == bobSession || s.GameSessionId == ownerlessSession))
                .Should().BeFalse(because: "nessuno stato nasce sulla sessione di un altro");
        }

        var (ownStatus, ownBody) = await SendAsync(HttpMethod.Post, $"/api/v1/sessions/{aliceSession}/state/initialize", _aliceToken, request);
        ownStatus.Should().Be(HttpStatusCode.OK, ownBody);
        JsonSerializer.Deserialize<GameSessionStateDto>(ownBody, JsonSerializerOptions.Web)!
            .GameSessionId.Should().Be(aliceSession);

        var (unknownStatus, _) = await SendAsync(HttpMethod.Post, $"/api/v1/sessions/{Guid.NewGuid()}/state/initialize", _aliceToken, request);
        unknownStatus.Should().Be(HttpStatusCode.NotFound, because: "una sessione che non esiste resta 404");
    }


    // ── helper ────────────────────────────────────────────────────────────────

    private static IEnumerable<(HttpMethod Method, string Url, object? Content)> Writes(SeededState target, string marker)
    {
        var baseUrl = $"/api/v1/sessions/{target.SessionId}";
        var patchJson = JsonSerializer.Serialize(new { note = marker });
        yield return (HttpMethod.Patch, $"{baseUrl}/state", new { newState = patchJson });
        yield return (HttpMethod.Post, $"{baseUrl}/state/snapshots", new { turnNumber = 9, description = marker });
        yield return (HttpMethod.Post, $"{baseUrl}/state/restore/{target.SnapshotId}", null);
        yield return (HttpMethod.Post, $"{baseUrl}/apply-suggestion",
            new { suggestionId = Guid.NewGuid(), stateChanges = new Dictionary<string, object>(StringComparer.Ordinal) { ["note"] = marker } });
        // Senza descrizione: con una, il confirm salva anche uno snapshot del turno corrente, e lo stato
        // seminato al turno 1 ne ha già uno (409, #5254). Qui conta la guardia, non lo snapshot.
        yield return (HttpMethod.Post, $"{baseUrl}/ledger/confirm",
            new { stateChanges = new Dictionary<string, object>(StringComparer.Ordinal) { ["note"] = marker } });
    }

    /// <summary>
    /// Toglie dal corpo l'id della richiesta e le parti che cambiano a ogni risposta, così due 404 si
    /// confrontano per forma: «sessione altrui» e «sessione inesistente» non devono distinguersi.
    /// </summary>
    private static string Normalize(string body, Guid requestedId)
    {
        var withoutId = body.Replace(requestedId.ToString(), "<id>", StringComparison.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(withoutId)) return string.Empty;

        using var doc = JsonDocument.Parse(withoutId);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return withoutId;

        var stable = doc.RootElement.EnumerateObject()
            .Where(p => p.Name is not ("traceId" or "correlationId" or "timestamp" or "instance"))
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .Select(p => $"{p.Name}={p.Value.GetRawText()}");
        return string.Join(";", stable);
    }

    private async Task<(HttpStatusCode Status, string Body)> SendAsync(
        HttpMethod method, string url, string token, object? content = null)
    {
        using var request = content is null
            ? TestSessionHelper.CreateAuthenticatedRequest(method, url, token)
            : TestSessionHelper.CreateAuthenticatedRequest(method, url, token, content);
        using var response = await _client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private sealed record SeededState(Guid SessionId, Guid StateId, Guid SnapshotId);

    private sealed record StoredState(string CurrentStateJson, int Version, IReadOnlyList<string> SnapshotDescriptions);

    private async Task<StoredState> ReadStoredStateAsync(Guid sessionId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var state = await db.GameSessionStates.AsNoTracking()
            .Include(s => s.Snapshots)
            .SingleAsync(s => s.GameSessionId == sessionId);
        return new StoredState(state.CurrentStateJson, state.Version, state.Snapshots.Select(s => s.Description).ToList());
    }

    private async Task<SeededState> SeedSessionWithStateAsync(Guid? ownerUserId, string secret, string snapshotNote = "snapshot iniziale")
    {
        var sessionId = await SeedSessionAsync(ownerUserId);

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var stateJson = JsonSerializer.Serialize(new { turn = 1, secret });
        var stateId = Guid.NewGuid();
        var snapshotId = Guid.NewGuid();
        db.GameSessionStates.Add(new GameSessionStateEntity
        {
            Id = stateId,
            GameSessionId = sessionId,
            TemplateId = _templateId,
            CurrentStateJson = stateJson,
            Version = 1,
            LastUpdatedAt = DateTime.UtcNow,
            LastUpdatedBy = "seed",
            Snapshots =
            {
                new GameStateSnapshotEntity
                {
                    Id = snapshotId,
                    SessionStateId = stateId,
                    StateJson = stateJson,
                    TurnNumber = 1,
                    Description = snapshotNote,
                    CreatedAt = DateTime.UtcNow,
                    CreatedBy = "seed"
                }
            }
        });
        await db.SaveChangesAsync();
        return new SeededState(sessionId, stateId, snapshotId);
    }

    private async Task<Guid> SeedSessionAsync(Guid? ownerUserId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var sessionId = Guid.NewGuid();
        var playersJson = JsonSerializer.Serialize(new List<SessionPlayerDto>
        {
            new(PlayerName: "Giocatore", PlayerOrder: 1, Color: null)
        });

        db.GameSessions.Add(new GameSessionEntity
        {
            Id = sessionId,
            GameId = _gameId,
            CreatedByUserId = ownerUserId,
            Status = "InProgress",
            StartedAt = DateTime.UtcNow.AddMinutes(-30),
            PlayersJson = playersJson
        });
        await db.SaveChangesAsync();
        return sessionId;
    }
}
