using System.Net;
using System.Text.Json;
using Api.BoundedContexts.GameManagement.Application.Commands.LiveSessions;
using Api.BoundedContexts.KnowledgeBase.Application.SessionAssistant;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Models;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Api.Tests.Integration.KnowledgeBase.SessionAssistant.ScriptedChatGateway;

namespace Api.Tests.Integration.KnowledgeBase.SessionAssistant;

/// <summary>
/// #4372 (A4a) — <c>GET /live-sessions/{id}/assistant</c>: ciò che il pannello mostra al montaggio e dopo un
/// ricaricamento. Se l'assistente risponde (con lo stesso codice del turno, se no), la conversazione e le
/// proposte. Dalla richiesta HTTP al database, con il gateway LLM a copione.
/// </summary>
[Collection("Integration-GroupD")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "4372")]
public sealed class SessionAssistantPanelEndpointTests(SessionAssistantHostFixture host)
    : IClassFixture<SessionAssistantHostFixture>, IAsyncLifetime
{
    private HttpClient _client = null!;
    private Guid _owner;
    private string _token = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await host.BeginTestAsync();
        host.Llm.Reset();
        host.Hub.Reset();
        host.WriteGate.Reset();
        _client = host.Factory.CreateClient();
        (_owner, _token) = await SessionAssistantTestData.SeedHostAsync(host.Factory, Ct);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    private Task<LiveTable> StartedTableAsync() =>
        SessionAssistantTestData.CreateTableAsync(host.Factory, _owner, start: true, Ct, "Marco", "Giulia");

    private async Task<(HttpStatusCode Status, JsonElement Body, string Raw)> GetPanelAsync(Guid sessionId, string token)
    {
        var response = await _client.SendAsync(TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Get, $"/api/v1/live-sessions/{sessionId}/assistant?language=it", token), Ct);
        var raw = await response.Content.ReadAsStringAsync(Ct);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            return (response.StatusCode, default, raw);
        }

        using var document = JsonDocument.Parse(raw);
        return (response.StatusCode, document.RootElement.Clone(), raw);
    }

    [Fact]
    public async Task AfterATurn_ThePanelReturnsTheConversation_AndTheOpenProposalOfTheAnswer()
    {
        await SessionAssistantTestData.EnableAssistantAsync(host.Factory, Ct);
        var table = await StartedTableAsync();
        host.Llm.Reset(
            Calls("proponi_punteggio", """{"giocatore":"Marco","punti":5}"""),
            Says("Ho preparato la proposta: +5 a Marco."));
        var (askStatus, events, askBody) = await SessionAssistantTestData.AskAsync(
            _client, _token, table.SessionId, "Marco fa 5 punti", Ct);
        askStatus.Should().Be(HttpStatusCode.OK, askBody);
        var proposalId = events.Single(e => e.GetProperty("type").GetString() == "proposal")
            .GetProperty("proposal").GetProperty("id").GetGuid();

        // Il ricaricamento della pagina.
        var (status, panel, raw) = await GetPanelAsync(table.SessionId, _token);

        status.Should().Be(HttpStatusCode.OK, raw);
        panel.GetProperty("availability").GetProperty("enabled").GetBoolean().Should().BeTrue();
        panel.GetProperty("availability").GetProperty("code").ValueKind.Should().Be(JsonValueKind.Null);

        var messages = panel.GetProperty("messages").EnumerateArray().ToList();
        messages.Select(m => m.GetProperty("role").GetString()).Should().Equal("user", "assistant");
        messages[0].GetProperty("content").GetString().Should().Be("Marco fa 5 punti");
        messages[1].GetProperty("content").GetString().Should().Contain("+5 a Marco");

        var proposal = panel.GetProperty("proposals").EnumerateArray().Should().ContainSingle().Subject;
        proposal.GetProperty("id").GetGuid().Should().Be(proposalId);
        proposal.GetProperty("status").GetString().Should().Be("Pending");
        proposal.GetProperty("kind").GetString().Should().Be("Score");
        proposal.GetProperty("resultingValue").GetInt32().Should().Be(5);
        proposal.GetProperty("messageId").GetGuid().Should().Be(
            messages[1].GetProperty("id").GetGuid(), "la card sta sotto il messaggio dell'assistente che l'ha prodotta");
    }

    /// <summary>
    /// #4397: il turno fallito resta nella conversazione che vede l'host, e non torna al modello. Il segno
    /// passa dal database: il secondo turno rilegge il thread salvato dal primo.
    /// </summary>
    [Fact]
    public async Task AFailedTurn_StaysInThePanel_ButDoesNotGoBackToTheModel()
    {
        await SessionAssistantTestData.EnableAssistantAsync(host.Factory, Ct);
        var table = await StartedTableAsync();
        host.Llm.Reset();   // copione vuoto: il gateway fallisce
        var (failedStatus, failed, failedBody) = await SessionAssistantTestData.AskAsync(
            _client, _token, table.SessionId, "Marco fa 5 punti", Ct);
        failedStatus.Should().Be(HttpStatusCode.OK, failedBody);
        failed[^1].GetProperty("code").GetString().Should().Be("assistant_unavailable");

        host.Llm.Reset(Says("Tocca a Marco."));
        var (askStatus, _, askBody) = await SessionAssistantTestData.AskAsync(_client, _token, table.SessionId, "a chi tocca?", Ct);

        askStatus.Should().Be(HttpStatusCode.OK, askBody);
        var sent = host.Llm.Requests.Single().Messages;
        sent.Select(m => m.Role).Should().Equal("system", "system", "user");
        sent[2].Content.Should().Be("a chi tocca?");

        var (status, panel, raw) = await GetPanelAsync(table.SessionId, _token);
        status.Should().Be(HttpStatusCode.OK, raw);
        var messages = panel.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("content").GetString()).ToList();
        messages.Should().HaveCount(4);
        messages[0].Should().Be("Marco fa 5 punti");
        messages[1].Should().StartWith("L'assistente non è disponibile", "l'host vede ancora il turno fallito");
        messages[3].Should().Be("Tocca a Marco.");
    }

    [Fact]
    public async Task WithTheAssistantOff_ThePanelSaysSo_WithTheCodeTheTurnWouldReturn()
    {
        await SessionAssistantTestData.DisableAssistantAsync(host.Factory, Ct);
        var table = await StartedTableAsync();

        var (status, panel, raw) = await GetPanelAsync(table.SessionId, _token);

        status.Should().Be(HttpStatusCode.OK, raw);
        panel.GetProperty("availability").GetProperty("enabled").GetBoolean().Should().BeFalse();
        panel.GetProperty("availability").GetProperty("code").GetString().Should().Be("assistant_disabled");
        panel.GetProperty("messages").GetArrayLength().Should().Be(0, "senza turni non c'è un thread");
        panel.GetProperty("proposals").GetArrayLength().Should().Be(0);

        // Lo stesso codice che dà il turno: la regola è una sola.
        var (askStatus, _, askBody) = await SessionAssistantTestData.AskAsync(_client, _token, table.SessionId, "a chi tocca?", Ct);
        askStatus.Should().Be(HttpStatusCode.Conflict);
        askBody.Should().Contain("assistant_disabled");
    }

    [Fact]
    public async Task AfterTheGameIsOver_ThePanelSaysSessionStateInvalid_AndKeepsTheConversation()
    {
        await SessionAssistantTestData.EnableAssistantAsync(host.Factory, Ct);
        var table = await StartedTableAsync();
        host.Llm.Reset(Says("Tocca a Marco."));
        await SessionAssistantTestData.AskAsync(_client, _token, table.SessionId, "a chi tocca?", Ct);
        await SessionAssistantTestData.SendAsync(host.Factory, new CompleteLiveSessionCommand(table.SessionId), Ct);

        var (status, panel, raw) = await GetPanelAsync(table.SessionId, _token);

        status.Should().Be(HttpStatusCode.OK, raw);
        panel.GetProperty("availability").GetProperty("enabled").GetBoolean().Should().BeFalse();
        panel.GetProperty("availability").GetProperty("code").GetString().Should().Be("session_state_invalid");
        panel.GetProperty("messages").GetArrayLength().Should().Be(2, "la conversazione resta leggibile a partita finita");
    }

    [Fact]
    public async Task AParticipantWhoIsNotTheOwner_IsForbidden()
    {
        await SessionAssistantTestData.EnableAssistantAsync(host.Factory, Ct);
        var (guest, guestToken) = await SessionAssistantTestData.SeedHostAsync(host.Factory, Ct);
        var table = await SessionAssistantTestData.CreateTableAsync(host.Factory, _owner, start: false, Ct, "Marco");
        await SessionAssistantTestData.SendAsync(host.Factory, new AddPlayerToLiveSessionCommand(
            table.SessionId, "Giulia", Api.BoundedContexts.GameManagement.Domain.Enums.PlayerColor.Blue, UserId: guest), Ct);

        var (status, _, raw) = await GetPanelAsync(table.SessionId, guestToken);

        status.Should().Be(HttpStatusCode.Forbidden, raw);
    }

    [Fact]
    public async Task ASessionThatDoesNotExist_IsNotFound()
    {
        var (status, _, raw) = await GetPanelAsync(Guid.NewGuid(), _token);

        status.Should().Be(HttpStatusCode.NotFound, raw);
    }

    /// <summary>
    /// #4411: le fonti di una risposta tornano con la rilettura del pannello, nella forma salvata dal turno: una
    /// citazione Protected senza testo letterale.
    /// </summary>
    [Fact]
    public async Task ThePanel_ReturnsTheSourcesOfAnAnswer_AsTheTurnSavedThem()
    {
        await SessionAssistantTestData.EnableAssistantAsync(host.Factory, Ct);
        var table = await StartedTableAsync();
        host.Llm.Reset(Says("Quattro tessere per espositore (pagina 3)."));
        var (askStatus, _, askBody) = await SessionAssistantTestData.AskAsync(
            _client, _token, table.SessionId, "quante tessere?", Ct);
        askStatus.Should().Be(HttpStatusCode.OK, askBody);

        // Il turno di questa sessione non ha un gioco, quindi non cerca: le fonti si scrivono sul messaggio salvato,
        // nella forma che il turno usa (AssistantCitations).
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var threads = scope.ServiceProvider.GetRequiredService<IChatThreadRepository>();
            var thread = await threads.FindByLiveSessionIdAsync(table.SessionId, Ct);
            thread!.Messages[^1].SetAgentMetadata(citationsJson: AssistantCitations.Write(
                [new CitationDto("pdf-1", 3, 0.9f, null, "protected", "Quattro tessere.")]));
            await threads.UpdateAsync(thread, Ct);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(Ct);
        }

        var (status, panel, raw) = await GetPanelAsync(table.SessionId, _token);

        status.Should().Be(HttpStatusCode.OK, raw);
        var messages = panel.GetProperty("messages").EnumerateArray().ToList();
        messages[0].GetProperty("citations").ValueKind.Should().Be(JsonValueKind.Null, "la domanda non ha fonti");
        var citation = messages[1].GetProperty("citations").EnumerateArray().Should().ContainSingle().Subject;
        citation.GetProperty("pageNumber").GetInt32().Should().Be(3);
        citation.GetProperty("copyrightTier").GetString().Should().Be("protected");
        citation.GetProperty("snippetPreview").ValueKind.Should().Be(JsonValueKind.Null);
        citation.GetProperty("paraphrasedSnippet").GetString().Should().Be("Quattro tessere.");
    }

    // ---- #4729: l'host sa subito se l'assistente potrà consultare un regolamento ----

    [Fact]
    public async Task SessionWithoutAGame_ReturnsNoRulesAnswer()
    {
        await SessionAssistantTestData.EnableAssistantAsync(host.Factory, Ct);
        var table = await StartedTableAsync();

        var (status, panel, raw) = await GetPanelAsync(table.SessionId, _token);

        status.Should().Be(HttpStatusCode.OK, raw);
        panel.GetProperty("rulesLoaded").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task CatalogGameWithoutARulebook_SaysTheRulesAreNotLoaded()
    {
        // The probe runs only while the assistant answers: it has to be on for the panel to ask.
        await SessionAssistantTestData.EnableAssistantAsync(host.Factory, Ct);
        var table = await SessionAssistantTestData.CreateGameTableAsync(host.Factory, _owner, Ct, "Marco", "Giulia");

        var (status, panel, raw) = await GetPanelAsync(table.SessionId, _token);

        status.Should().Be(HttpStatusCode.OK, raw);
        panel.GetProperty("rulesLoaded").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task CatalogGameWithAReadyRulebook_SaysTheRulesAreLoaded()
    {
        await SessionAssistantTestData.EnableAssistantAsync(host.Factory, Ct);
        var table = await SessionAssistantTestData.CreateGameTableAsync(host.Factory, _owner, Ct, "Marco", "Giulia");
        await SeedReadyRulebookAsync(table.GameId!.Value);

        var (status, panel, raw) = await GetPanelAsync(table.SessionId, _token);

        status.Should().Be(HttpStatusCode.OK, raw);
        panel.GetProperty("rulesLoaded").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task AfterATurn_OnAGameWithoutARulebook_ThePanelStillSaysTheRulesAreNotLoaded()
    {
        // The panel has two ways out: no thread yet, and a thread with its messages. Both carry the flag.
        await SessionAssistantTestData.EnableAssistantAsync(host.Factory, Ct);
        var table = await SessionAssistantTestData.CreateGameTableAsync(host.Factory, _owner, Ct, "Marco", "Giulia");
        host.Llm.Reset(Says("Tocca a Marco."));
        var (askStatus, _, askBody) = await SessionAssistantTestData.AskAsync(
            _client, _token, table.SessionId, "a chi tocca?", Ct);
        askStatus.Should().Be(HttpStatusCode.OK, askBody);

        var (status, panel, raw) = await GetPanelAsync(table.SessionId, _token);

        status.Should().Be(HttpStatusCode.OK, raw);
        panel.GetProperty("messages").GetArrayLength().Should().BePositive("the turn left a conversation");
        panel.GetProperty("rulesLoaded").GetBoolean().Should().BeFalse();
    }

    // ─── #5350: il regolamento di un gioco privato ─────────────────────────────────────────────────
    // Prima il pannello non diceva niente (null) per un gioco privato: l'assistente non ne leggeva il regolamento.
    // Ora lo legge, e «caricato» vuol dire ciò che le risposte leggono per l'host: i suoi PDF del gioco (ADR-101),
    // attivi per le risposte, con un indice cercabile (KbIndex).

    [Fact]
    public async Task PrivateGameWithAnIndexedRulebook_SaysTheRulesAreLoaded()
    {
        await SessionAssistantTestData.EnableAssistantAsync(host.Factory, Ct);
        var table = await SessionAssistantTestData.CreatePrivateGameTableAsync(host.Factory, _owner, Ct, "Marco", "Giulia");
        await IndexPrivateRulebookAsync(table.PrivateGameId!.Value, _owner, "Ready", "Each player draws five cards.");

        var (status, panel, raw) = await GetPanelAsync(table.SessionId, _token);

        status.Should().Be(HttpStatusCode.OK, raw);
        panel.GetProperty("rulesLoaded").ValueKind.Should().Be(JsonValueKind.True, raw);
    }

    [Fact]
    public async Task PrivateGameWithoutARulebook_SaysTheRulesAreNotLoaded()
    {
        await SessionAssistantTestData.EnableAssistantAsync(host.Factory, Ct);
        var table = await SessionAssistantTestData.CreatePrivateGameTableAsync(host.Factory, _owner, Ct, "Marco", "Giulia");

        var (status, panel, raw) = await GetPanelAsync(table.SessionId, _token);

        status.Should().Be(HttpStatusCode.OK, raw);
        panel.GetProperty("rulesLoaded").ValueKind.Should().Be(JsonValueKind.False, raw);
    }

    [Fact]
    public async Task PrivateGameWhosePdfHasNoIndexYet_SaysTheRulesAreNotLoaded()
    {
        await SessionAssistantTestData.EnableAssistantAsync(host.Factory, Ct);
        var table = await SessionAssistantTestData.CreatePrivateGameTableAsync(host.Factory, _owner, Ct, "Marco", "Giulia");
        await IndexPrivateRulebookAsync(table.PrivateGameId!.Value, _owner, "Extracting");

        var (status, panel, raw) = await GetPanelAsync(table.SessionId, _token);

        status.Should().Be(HttpStatusCode.OK, raw);
        panel.GetProperty("rulesLoaded").ValueKind.Should().Be(JsonValueKind.False, raw);
    }

    [Fact]
    public async Task PrivateGameWhoseOnlyPdfIsSomeoneElses_SaysTheRulesAreNotLoaded()
    {
        // ADR-101: the answers read the host's PDFs and the public ones. Another user's private PDF, indexed, is not
        // a rulebook the assistant can consult.
        await SessionAssistantTestData.EnableAssistantAsync(host.Factory, Ct);
        var table = await SessionAssistantTestData.CreatePrivateGameTableAsync(host.Factory, _owner, Ct, "Marco", "Giulia");
        var (stranger, _) = await SessionAssistantTestData.SeedHostAsync(host.Factory, Ct);
        await IndexPrivateRulebookAsync(table.PrivateGameId!.Value, stranger, "Ready", "Each player draws five cards.");

        var (status, panel, raw) = await GetPanelAsync(table.SessionId, _token);

        status.Should().Be(HttpStatusCode.OK, raw);
        panel.GetProperty("rulesLoaded").ValueKind.Should().Be(JsonValueKind.False, raw);
    }

    private async Task IndexPrivateRulebookAsync(Guid privateGameId, Guid uploader, string state, params string[] chunks)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        await PrivateGameKbSeed.IndexPdfAsync(
            db, uploader, privateGameId, state, Ct, chunks.Select(c => (c, QueryVectorEmbeddings.Axis(1f, 0f))).ToArray());
    }

    [Fact]
    public async Task WithTheAssistantOff_ThePanelDoesNotProbeTheRules_AndSaysNothingAboutThem()
    {
        // A game with no rulebook would answer false if probed: with the assistant off the panel shows the reason
        // instead and ignores the flag, so the probe's queries are not spent.
        await SessionAssistantTestData.DisableAssistantAsync(host.Factory, Ct);
        var table = await SessionAssistantTestData.CreateGameTableAsync(host.Factory, _owner, Ct, "Marco", "Giulia");

        var (status, panel, raw) = await GetPanelAsync(table.SessionId, _token);

        status.Should().Be(HttpStatusCode.OK, raw);
        panel.GetProperty("availability").GetProperty("enabled").GetBoolean().Should().BeFalse();
        panel.GetProperty("rulesLoaded").ValueKind.Should().Be(JsonValueKind.Null);
    }

    /// <summary>«Pronto» come lo intende il controllo all'avvio: un PDF <c>Ready</c> con un indice <c>completed</c>.</summary>
    private async Task SeedReadyRulebookAsync(Guid gameId)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var pdf = new PdfDocumentEntity
        {
            Id = Guid.NewGuid(),
            FileName = "regolamento.pdf",
            FilePath = "/tmp/regolamento.pdf",
            FileSizeBytes = 1024,
            ContentType = "application/pdf",
            UploadedByUserId = _owner,
            SharedGameId = gameId,
            ProcessingState = "Ready",
        };
        db.PdfDocuments.Add(pdf);
        db.VectorDocuments.Add(new VectorDocumentEntity
        {
            Id = Guid.NewGuid(),
            SharedGameId = gameId,
            PdfDocumentId = pdf.Id,
            IndexingStatus = "completed",
            EmbeddingModel = "test-model",
            EmbeddingDimensions = 768,
            ChunkCount = 1,
            IndexedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(Ct);
    }
}
