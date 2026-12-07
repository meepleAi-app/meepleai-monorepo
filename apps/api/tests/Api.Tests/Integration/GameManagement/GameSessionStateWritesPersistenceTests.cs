using System.Net;
using System.Text.Json;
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

/// <summary>#4050: host per classe, database per test.</summary>
public sealed class GameSessionStateWritesHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "state_writes");

/// <summary>
/// Issue #5254 — le scritture del creatore sullo stato di gioco arrivano davvero in database.
/// Trovato verificando #5236: snapshot, restore e apply-suggestion rispondevano 409 e
/// <c>ledger/confirm</c> 500, anche per il creatore e senza nessuna concorrenza.
/// <list type="bullet">
///   <item><c>GameSessionStateRepository.UpdateAsync</c> riattaccava il grafo staccato con
///     <c>Update()</c>: ogni snapshot ha già un id, quindi uno NUOVO diventava un <c>UPDATE</c> su una
///     riga inesistente, 0 righe, <c>DbUpdateConcurrencyException</c>, 409;</item>
///   <item><c>ConfirmStateChangeCommandHandler</c> modificava un aggregato letto <c>AsNoTracking</c>
///     e chiamava <c>SaveChangesAsync</c> senza <c>UpdateAsync</c>: niente da salvare;</item>
///   <item>uno snapshot per un turno che ne ha già uno lanciava <c>InvalidOperationException</c>,
///     che il middleware manda nel ripiego: 500 invece di 409.</item>
/// </list>
/// Su Postgres vero: l'InMemory di EF fa upsert e il primo difetto non lo vede.
/// Issue #5258: con le scritture finalmente in database, due regole di numerazione degli snapshot
/// davano 409 senza concorrenza (restore ripetuto, apply-suggestion dopo un buco nei turni).
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5254")]
public sealed class GameSessionStateWritesPersistenceTests
    : IClassFixture<GameSessionStateWritesHostFixture>, IAsyncLifetime
{
    private readonly GameSessionStateWritesHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    private Guid _userId;
    private string _token = null!;
    private Guid _gameId;
    private Guid _templateId;

    public GameSessionStateWritesPersistenceTests(GameSessionStateWritesHostFixture hostFixture)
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

        (_userId, _token) = await TestSessionHelper.CreateUserSessionAsync(db);
        _gameId = await TestSessionHelper.SeedSharedGameAsync(db, "State Writes #5254");

        _templateId = Guid.NewGuid();
        db.GameStateTemplates.Add(new GameStateTemplateEntity
        {
            Id = _templateId,
            SharedGameId = _gameId,
            Name = "Template #5254",
            Version = "1.0",
            IsActive = true,
            GeneratedAt = DateTime.UtcNow,
            CreatedBy = _userId
        });
        await db.SaveChangesAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact(DisplayName = "#5254: uno snapshot nuovo si salva, e un secondo subito dopo pure")]
    public async Task CreateSnapshot_IsSaved_AndASecondOneRightAfterToo()
    {
        var seeded = await SeedStateAsync(currentTurn: 1);

        var (first, firstBody) = await SendAsync(HttpMethod.Post, $"/api/v1/sessions/{seeded.SessionId}/state/snapshots",
            new { turnNumber = 5, description = "fine del turno 5" });
        first.Should().Be(HttpStatusCode.Created, firstBody);

        // La seconda scrittura rilegge lo stato col suo xmin nuovo: prova che il token fa il giro
        // anche quando la radice si riattacca senza Update().
        var (second, secondBody) = await SendAsync(HttpMethod.Post, $"/api/v1/sessions/{seeded.SessionId}/state/snapshots",
            new { turnNumber = 6, description = "fine del turno 6" });
        second.Should().Be(HttpStatusCode.Created, secondBody);

        var stored = await ReadAsync(seeded.SessionId);
        stored.Snapshots.Select(s => (s.TurnNumber, s.Description)).Should().BeEquivalentTo(
            [(1, "iniziale"), (5, "fine del turno 5"), (6, "fine del turno 6")]);
        stored.Snapshots.Single(s => s.TurnNumber == 5).CreatedBy.Should().Be(_userId.ToString());
    }

    [Fact(DisplayName = "#5254: il restore riporta lo stato dello snapshot e salva il backup")]
    public async Task Restore_PutsBackTheSnapshotState_AndSavesTheBackup()
    {
        var seeded = await SeedStateAsync(currentTurn: 3);

        var (status, body) = await SendAsync(HttpMethod.Post,
            $"/api/v1/sessions/{seeded.SessionId}/state/restore/{seeded.SnapshotId}", content: null);
        status.Should().Be(HttpStatusCode.OK, body);

        var stored = await ReadAsync(seeded.SessionId);
        TurnOf(stored.CurrentStateJson).Should().Be(1, because: "lo stato torna quello dello snapshot del turno 1");
        stored.Version.Should().Be(2);
        stored.Snapshots.Select(s => s.TurnNumber).Should().BeEquivalentTo([1, 1001],
            because: "prima di ripristinare il dominio salva un backup del turno 3 (turno 1 + 1000)");
        TurnOf(stored.Snapshots.Single(s => s.TurnNumber == 1001).StateJson).Should().Be(3,
            because: "il backup contiene lo stato che il restore sostituisce");
    }

    [Fact(DisplayName = "#5254: apply-suggestion applica il cambio e salva lo snapshot")]
    public async Task ApplySuggestion_AppliesTheChange_AndSavesTheSnapshot()
    {
        // #5258: lo stato è al turno 2, che non ha ancora uno snapshot. Al turno 1, che ne ha già
        // uno, il gestore non ne aggiunge un secondo (vedi il test più sotto).
        var seeded = await SeedStateAsync(currentTurn: 2);

        var (status, body) = await SendAsync(HttpMethod.Post, $"/api/v1/sessions/{seeded.SessionId}/apply-suggestion",
            new { suggestionId = Guid.NewGuid(), stateChanges = new Dictionary<string, object>(StringComparer.Ordinal) { ["mossa"] = "costruisci strada" } });
        status.Should().Be(HttpStatusCode.OK, body);

        var stored = await ReadAsync(seeded.SessionId);
        stored.CurrentStateJson.Should().Contain("costruisci strada");
        TurnOf(stored.CurrentStateJson).Should().Be(2, because: "il cambio si fonde con lo stato, non lo sostituisce");
        stored.Version.Should().Be(2);
        stored.Snapshots.Select(s => s.TurnNumber).Should().BeEquivalentTo([1, 2],
            because: "dopo il cambio il gestore salva uno snapshot per l'undo, al turno dello stato");
    }

    [Fact(DisplayName = "#5258: lo stesso snapshot ripristinato due volte risponde 200 entrambe le volte")]
    public async Task Restore_TheSameSnapshotTwice_Is200BothTimes_WithTheBackupsOnTheNextFreeTurns()
    {
        // Il backup andava sempre al turno dello snapshot + 1000: il secondo restore cercava di
        // ricreare il turno 1001 e rispondeva 409.
        var seeded = await SeedStateAsync(currentTurn: 3);
        var url = $"/api/v1/sessions/{seeded.SessionId}/state/restore/{seeded.SnapshotId}";

        var (first, firstBody) = await SendAsync(HttpMethod.Post, url, content: null);
        first.Should().Be(HttpStatusCode.OK, firstBody);
        var (second, secondBody) = await SendAsync(HttpMethod.Post, url, content: null);
        second.Should().Be(HttpStatusCode.OK, secondBody);

        var stored = await ReadAsync(seeded.SessionId);
        stored.Version.Should().Be(3);
        TurnOf(stored.CurrentStateJson).Should().Be(1);
        stored.Snapshots.Select(s => s.TurnNumber).Should().BeEquivalentTo([1, 1001, 1002]);
        TurnOf(stored.Snapshots.Single(s => s.TurnNumber == 1001).StateJson).Should().Be(3,
            because: "il primo backup contiene lo stato del turno 3");
        TurnOf(stored.Snapshots.Single(s => s.TurnNumber == 1002).StateJson).Should().Be(1,
            because: "il secondo contiene lo stato già ripristinato dal primo restore");
    }

    [Fact(DisplayName = "#5258: apply-suggestion su un turno che ha già uno snapshot applica il cambio e non ne aggiunge")]
    public async Task ApplySuggestion_WhenTheTurnOfTheStateHasASnapshot_Is200_AppliesTheChange_AndAddsNone()
    {
        // Con gli snapshot ai turni {1, 3} il gestore numerava Snapshots.Count + 1 = 3: un doppione, 409.
        var seeded = await SeedStateAsync(currentTurn: 3, moreSnapshotTurns: [3]);

        var (status, body) = await SendAsync(HttpMethod.Post, $"/api/v1/sessions/{seeded.SessionId}/apply-suggestion",
            new { suggestionId = Guid.NewGuid(), stateChanges = new Dictionary<string, object>(StringComparer.Ordinal) { ["mossa"] = "costruisci strada" } });
        status.Should().Be(HttpStatusCode.OK, body);

        var stored = await ReadAsync(seeded.SessionId);
        stored.CurrentStateJson.Should().Contain("costruisci strada", because: "il cambio si applica anche senza uno snapshot nuovo");
        stored.Version.Should().Be(2);
        stored.Snapshots.Select(s => (s.TurnNumber, s.Description)).Should().BeEquivalentTo(
            [(1, "iniziale"), (3, "turno 3")],
            because: "il turno 3 ha già il suo snapshot e lo tiene");
    }

    [Fact(DisplayName = "#5258: apply-suggestion salva lo snapshot del turno dello stato")]
    public async Task ApplySuggestion_SavesTheSnapshotOfTheTurnOfTheState()
    {
        var seeded = await SeedStateAsync(currentTurn: 4, moreSnapshotTurns: [3]);

        var (status, body) = await SendAsync(HttpMethod.Post, $"/api/v1/sessions/{seeded.SessionId}/apply-suggestion",
            new { suggestionId = Guid.NewGuid(), stateChanges = new Dictionary<string, object>(StringComparer.Ordinal) { ["mossa"] = "costruisci strada" } });
        status.Should().Be(HttpStatusCode.OK, body);

        var stored = await ReadAsync(seeded.SessionId);
        stored.Snapshots.Select(s => s.TurnNumber).Should().BeEquivalentTo([1, 3, 4],
            because: "lo snapshot va al turno dello stato (4), non al conteggio degli snapshot + 1 (3)");
        stored.Snapshots.Single(s => s.TurnNumber == 4).StateJson.Should().Contain("costruisci strada");
    }

    [Fact(DisplayName = "#5254: ledger/confirm salva il cambio e lo snapshot del turno")]
    public async Task LedgerConfirm_SavesTheChange_AndTheTurnSnapshot()
    {
        var seeded = await SeedStateAsync(currentTurn: 2);

        var (status, body) = await SendAsync(HttpMethod.Post, $"/api/v1/sessions/{seeded.SessionId}/ledger/confirm",
            new { stateChanges = new Dictionary<string, object>(StringComparer.Ordinal) { ["punti"] = 5 }, description = "Marco fa 5 punti" });
        status.Should().Be(HttpStatusCode.NoContent, body);

        var stored = await ReadAsync(seeded.SessionId);
        IntOf(stored.CurrentStateJson, "punti").Should().Be(5, because: "il 204 deve corrispondere a una scrittura vera");
        stored.Version.Should().Be(2);
        stored.Snapshots.Select(s => (s.TurnNumber, s.Description)).Should().BeEquivalentTo(
            [(1, "iniziale"), (2, "Marco fa 5 punti")]);
    }

    [Fact(DisplayName = "#5254: ledger/confirm conserva i valori annidati e legge il turno cambiato dalla richiesta")]
    public async Task LedgerConfirm_KeepsNestedValues_AndReadsTheTurnTheRequestSets()
    {
        // Revisione della PR: con il confirm che finalmente salva, due difetti diventavano visibili.
        // Oggetti e array dello stato tornavano stringhe (GetRawText), e un "turn" cambiato dalla
        // richiesta arrivava come JsonElement, che GetCurrentTurn non riconosceva: turno 1.
        var seeded = await SeedStateAsync(currentTurn: 2,
            extra: new { giocatori = new[] { new { nome = "Marco", punti = 3 } }, plancia = new { righe = 5 } });

        var (status, body) = await SendAsync(HttpMethod.Post, $"/api/v1/sessions/{seeded.SessionId}/ledger/confirm",
            new { stateChanges = new Dictionary<string, object>(StringComparer.Ordinal) { ["turn"] = 3 }, description = "inizio turno 3" });
        status.Should().Be(HttpStatusCode.NoContent, body);

        var stored = await ReadAsync(seeded.SessionId);
        using (var doc = JsonDocument.Parse(stored.CurrentStateJson))
        {
            var root = doc.RootElement;
            root.GetProperty("turn").GetInt32().Should().Be(3);
            root.GetProperty("giocatori").ValueKind.Should().Be(JsonValueKind.Array,
                because: "un array dello stato resta un array, non la sua stringa");
            root.GetProperty("giocatori")[0].GetProperty("nome").GetString().Should().Be("Marco");
            root.GetProperty("plancia").ValueKind.Should().Be(JsonValueKind.Object);
            root.GetProperty("plancia").GetProperty("righe").GetInt32().Should().Be(5);
        }

        stored.Snapshots.Select(s => (s.TurnNumber, s.Description)).Should().BeEquivalentTo(
            [(1, "iniziale"), (3, "inizio turno 3")],
            because: "il turno dello snapshot è quello che la richiesta ha appena impostato");
    }

    [Fact(DisplayName = "#5254: uno snapshot per un turno che ne ha già uno è un conflitto (409), non un 500, e nulla cambia")]
    public async Task SnapshotForATurnThatAlreadyHasOne_Is409_AndChangesNothing()
    {
        var seeded = await SeedStateAsync(currentTurn: 1);

        var (confirm, confirmBody) = await SendAsync(HttpMethod.Post, $"/api/v1/sessions/{seeded.SessionId}/ledger/confirm",
            new { stateChanges = new Dictionary<string, object>(StringComparer.Ordinal) { ["punti"] = 5 }, description = "di nuovo il turno 1" });
        confirm.Should().Be(HttpStatusCode.Conflict, confirmBody);

        var (snapshot, snapshotBody) = await SendAsync(HttpMethod.Post, $"/api/v1/sessions/{seeded.SessionId}/state/snapshots",
            new { turnNumber = 1, description = "doppione" });
        snapshot.Should().Be(HttpStatusCode.Conflict, snapshotBody);

        var stored = await ReadAsync(seeded.SessionId);
        stored.Version.Should().Be(1);
        stored.CurrentStateJson.Should().NotContain("punti", because: "il cambio rifiutato non arriva in database");
        stored.Snapshots.Should().ContainSingle();
    }

    // ── helper ────────────────────────────────────────────────────────────────

    private static int TurnOf(string stateJson) => IntOf(stateJson, "turn");

    // Il JSON si confronta per valore, non come testo: la colonna può normalizzarne la forma.
    private static int IntOf(string stateJson, string property)
    {
        using var doc = JsonDocument.Parse(stateJson);
        return doc.RootElement.GetProperty(property).GetInt32();
    }

    private async Task<(HttpStatusCode Status, string Body)> SendAsync(HttpMethod method, string url, object? content)
    {
        using var request = content is null
            ? TestSessionHelper.CreateAuthenticatedRequest(method, url, _token)
            : TestSessionHelper.CreateAuthenticatedRequest(method, url, _token, content);
        using var response = await _client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private sealed record Seeded(Guid SessionId, Guid SnapshotId);

    private sealed record StoredSnapshot(int TurnNumber, string Description, string StateJson, string CreatedBy);

    private sealed record Stored(string CurrentStateJson, int Version, IReadOnlyList<StoredSnapshot> Snapshots);

    private static string MergeTurn(int turn, object extra)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(extra))!.AsObject();
        node["turn"] = turn;
        return node.ToJsonString();
    }

    private async Task<Stored> ReadAsync(Guid sessionId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var state = await db.GameSessionStates.AsNoTracking()
            .Include(s => s.Snapshots)
            .SingleAsync(s => s.GameSessionId == sessionId);
        return new Stored(
            state.CurrentStateJson,
            state.Version,
            state.Snapshots.Select(s => new StoredSnapshot(s.TurnNumber, s.Description, s.StateJson, s.CreatedBy)).ToList());
    }

    /// <summary>
    /// Una sessione del chiamante con uno stato alla versione 1 e uno snapshot del turno 1 (stato
    /// <c>{"turn":1}</c>). Lo stato corrente è al turno <paramref name="currentTurn"/>. Ogni turno di
    /// <paramref name="moreSnapshotTurns"/> ha uno snapshot in più, descritto «turno N».
    /// </summary>
    private async Task<Seeded> SeedStateAsync(int currentTurn, object? extra = null, IReadOnlyList<int>? moreSnapshotTurns = null)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var sessionId = Guid.NewGuid();
        db.GameSessions.Add(new GameSessionEntity
        {
            Id = sessionId,
            GameId = _gameId,
            CreatedByUserId = _userId,
            Status = "InProgress",
            StartedAt = DateTime.UtcNow.AddMinutes(-30),
            PlayersJson = JsonSerializer.Serialize(new List<SessionPlayerDto> { new(PlayerName: "Giocatore", PlayerOrder: 1, Color: null) })
        });

        var stateId = Guid.NewGuid();
        var snapshotId = Guid.NewGuid();
        var state = new GameSessionStateEntity
        {
            Id = stateId,
            GameSessionId = sessionId,
            TemplateId = _templateId,
            CurrentStateJson = extra is null
                ? JsonSerializer.Serialize(new { turn = currentTurn })
                : MergeTurn(currentTurn, extra),
            Version = 1,
            LastUpdatedAt = DateTime.UtcNow,
            LastUpdatedBy = "seed",
            Snapshots =
            {
                new GameStateSnapshotEntity
                {
                    Id = snapshotId,
                    SessionStateId = stateId,
                    StateJson = JsonSerializer.Serialize(new { turn = 1 }),
                    TurnNumber = 1,
                    Description = "iniziale",
                    CreatedAt = DateTime.UtcNow,
                    CreatedBy = "seed"
                }
            }
        };
        foreach (var turn in moreSnapshotTurns ?? [])
        {
            state.Snapshots.Add(new GameStateSnapshotEntity
            {
                Id = Guid.NewGuid(),
                SessionStateId = stateId,
                StateJson = JsonSerializer.Serialize(new { turn }),
                TurnNumber = turn,
                Description = $"turno {turn}",
                CreatedAt = DateTime.UtcNow,
                CreatedBy = "seed"
            });
        }
        db.GameSessionStates.Add(state);
        await db.SaveChangesAsync();
        return new Seeded(sessionId, snapshotId);
    }
}
