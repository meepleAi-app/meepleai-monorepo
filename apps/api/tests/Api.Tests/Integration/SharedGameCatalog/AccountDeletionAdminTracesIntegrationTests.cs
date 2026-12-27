using System.Net;
using System.Text.Json;
using Api.BoundedContexts.KbQuality.Application.Ports;
using Api.BoundedContexts.KbQuality.Domain.Evaluation;
using Api.BoundedContexts.KbQuality.Infrastructure;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Domain.Repositories;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Api.Tests.Integration.SharedGameCatalog;

/// <summary>
/// La fixture di <see cref="AccountDeletionAdminTracesIntegrationTests"/>: host per classe, database per test. Le rotte
/// delle bozze del seed del catalogo rispondono 503 finché la loro chiave di configurazione manca, e qui la chiave non c'è:
/// il doppio le accende.
/// </summary>
public sealed class AccountDeletionAdminTracesHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "acct_del_admin_traces")
{
    protected override WebApplicationFactory<Program> ConfigureHost(WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ICatalogSeedFeatureFlag>();
            services.AddSingleton<ICatalogSeedFeatureFlag, CatalogSeedAlwaysOn>();
        }));

    private sealed class CatalogSeedAlwaysOn : ICatalogSeedFeatureFlag
    {
        public Task<bool> IsEnabledAsync(CancellationToken ct = default) => Task.FromResult(true);
    }
}

/// <summary>
/// #5515, gruppo D: le tracce admin restano quando chi le ha lasciate cancella l'account, da tutte e due le strade
/// (<c>DELETE /users/me</c> e <c>DELETE /admin/users/{id}</c>). Sono sette: la bozza del seed del catalogo, la
/// valutazione di un documento, il template di stato, lo scenario del playground, l'analisi del regolamento, la richiesta
/// di cancellazione di un gioco condiviso e il documento di un gioco condiviso. L'autore diventa <c>NULL</c>; l'altro
/// admin le rilegge dalle rotte che le mostrano, decide ancora la richiesta di cancellazione, e salva di nuovo quelle che
/// si modificano.
/// </summary>
/// <remarks>
/// Il gioco e il PDF sono dell'admin che resta: qui se ne va solo l'autore delle tracce. Nessuna di queste azioni guarda
/// l'autore (sono rotte per admin o editor), quindi un autore assente non toglie e non dà permessi a nessuno; ciò che
/// si prova è che la riga si legga e si salvi: senza il <see cref="Guid"/> nullable nel dominio, EF falliva a leggere il
/// NULL, e la rotta rispondeva 500.
/// </remarks>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "SharedGameCatalog")]
[Trait("Issue", "5515")]
public sealed class AccountDeletionAdminTracesIntegrationTests
    : IClassFixture<AccountDeletionAdminTracesHostFixture>, IAsyncLifetime
{
    private readonly AccountDeletionAdminTracesHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;

    public AccountDeletionAdminTracesIntegrationTests(AccountDeletionAdminTracesHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        // 🔴 BeginTestAsync DEVE precedere l'uso di _factory (#4050).
        await _hostFixture.BeginTestAsync();
        _factory = _hostFixture.Factory;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public enum DeletionPath
    {
        Self,
        FromTheAdminPanel,
    }

    public enum Decision
    {
        Approve,
        Reject,
    }

    [Theory]
    [InlineData(DeletionPath.Self)]
    [InlineData(DeletionPath.FromTheAdminPanel)]
    public async Task DeletingTheAuthor_LeavesTheAdminTracesToTheOthers_WithoutAnAuthor(DeletionPath path)
    {
        var w = await SeedWorldAsync();

        await DeleteTheDepartingAccountAsync(w, path);

        (await WithDbAsync(db => db.CatalogSeedDrafts.IgnoreQueryFilters().Where(d => d.Id == w.SeedDraftId)
            .Select(d => d.CreatedByUserId).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the draft stays in the seed queue");
        (await WithDbAsync(db => db.DocumentEvaluationRuns.Where(r => r.Id == w.EvaluationId)
            .Select(r => r.TriggeredByAdminId).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the evaluation stays in the document's history");
        (await WithDbAsync(db => db.GameStateTemplates.Where(t => t.Id == w.TemplateId)
            .Select(t => t.CreatedBy).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the template stays with the game");
        (await WithDbAsync(db => db.Set<PlaygroundTestScenario>().Where(s => s.Id == w.ScenarioId)
            .Select(s => s.CreatedBy).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the scenario is shared admin configuration");
        (await WithDbAsync(db => db.RulebookAnalyses.Where(a => a.Id == w.AnalysisId)
            .Select(a => a.CreatedBy).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the analysis stays in the catalog");
        (await WithDbAsync(db => db.SharedGameDeleteRequests.Where(r => r.Id == w.DeleteRequestId)
            .Select(r => r.RequestedBy).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the request stays, for an admin to decide");
        (await WithDbAsync(db => db.SharedGameDocuments.Where(d => d.Id == w.DocumentId)
            .Select(d => d.CreatedBy).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the document stays linked to the game");
    }

    [Theory]
    [InlineData(DeletionPath.Self)]
    [InlineData(DeletionPath.FromTheAdminPanel)]
    public async Task WhatTheDeletedAuthorLeft_IsReadAgainByTheOtherAdmin_FromTheRoutesThatShowIt(DeletionPath path)
    {
        var w = await SeedWorldAsync();

        await DeleteTheDepartingAccountAsync(w, path);

        var draft = await ReadJsonAsync(w.OtherToken, $"/api/v1/admin/catalog/seeds/{w.SeedDraftId}");
        draft.GetProperty("createdByUserId").ValueKind.Should().Be(JsonValueKind.Null);

        var evaluation = await ReadJsonAsync(w.OtherToken,
            $"/api/v1/admin/kb/docs/{w.PdfId}/evaluations/{w.EvaluationId}");
        evaluation.GetProperty("triggeredByAdminId").ValueKind.Should().Be(JsonValueKind.Null);

        var template = await ReadJsonAsync(w.OtherToken, $"/api/v1/admin/shared-games/{w.GameId}/state-template");
        template.GetProperty("id").GetGuid().Should().Be(w.TemplateId);
        template.GetProperty("createdBy").ValueKind.Should().Be(JsonValueKind.Null);

        var scenario = await ReadJsonAsync(w.OtherToken, $"/api/v1/admin/playground/scenarios/{w.ScenarioId}");
        scenario.GetProperty("createdBy").ValueKind.Should().Be(JsonValueKind.Null);

        var analysis = await ReadJsonAsync(w.OtherToken,
            $"/api/v1/documents/{w.PdfId}/analysis?sharedGameId={w.GameId}");
        analysis.GetProperty("id").GetGuid().Should().Be(w.AnalysisId);
        analysis.GetProperty("createdBy").ValueKind.Should().Be(JsonValueKind.Null);

        // La pagina pubblica del gioco legge le analisi attive da questa rotta.
        var gameAnalyses = await ReadJsonAsync(w.OtherToken, $"/api/v1/shared-games/{w.GameId}/analysis");
        gameAnalyses.EnumerateArray().Single(a => a.GetProperty("id").GetGuid() == w.AnalysisId)
            .GetProperty("createdBy").ValueKind.Should().Be(JsonValueKind.Null);

        var pending = await ReadJsonAsync(w.OtherToken, "/api/v1/admin/shared-games/pending-deletes?pageNumber=1&pageSize=50");
        pending.GetProperty("items").EnumerateArray()
            .Single(r => r.GetProperty("id").GetGuid() == w.DeleteRequestId)
            .GetProperty("requestedBy").ValueKind.Should().Be(JsonValueKind.Null);

        var documents = await ReadJsonAsync(w.OtherToken, $"/api/v1/admin/shared-games/{w.GameId}/documents");
        documents.EnumerateArray().Single(d => d.GetProperty("id").GetGuid() == w.DocumentId)
            .GetProperty("createdBy").ValueKind.Should().Be(JsonValueKind.Null);

        var overview = await ReadJsonAsync(w.OtherToken, $"/api/v1/admin/shared-games/{w.GameId}/documents/overview");
        overview.GetProperty("documents").EnumerateArray().Single(d => d.GetProperty("id").GetGuid() == w.DocumentId)
            .GetProperty("createdBy").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Theory]
    [InlineData(Decision.Approve)]
    [InlineData(Decision.Reject)]
    public async Task ADeleteRequestWithoutItsEditor_IsStillDecidedByAnAdmin(Decision decision)
    {
        var w = await SeedWorldAsync();
        await DeleteTheDepartingAccountAsync(w, DeletionPath.Self);

        var response = decision == Decision.Approve
            ? await SendAsync(w.OtherToken, HttpMethod.Post, $"/api/v1/admin/shared-games/approve-delete/{w.DeleteRequestId}")
            : await SendAsync(w.OtherToken, HttpMethod.Post, $"/api/v1/admin/shared-games/reject-delete/{w.DeleteRequestId}",
                new { reason = "Il gioco resta nel catalogo" });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
        var saved = await WithDbAsync(db => db.SharedGameDeleteRequests.Where(r => r.Id == w.DeleteRequestId)
            .Select(r => new { r.Status, r.RequestedBy, r.ReviewedBy }).SingleAsync(Ct));
        saved.Status.Should().Be((int)(decision == Decision.Approve ? DeleteRequestStatus.Approved : DeleteRequestStatus.Rejected));
        saved.RequestedBy.Should().BeNull("the editor who asked is still gone");
        saved.ReviewedBy.Should().Be(w.OtherId);
    }

    [Fact]
    public async Task WhatTheDeletedAuthorLeft_IsSavedAgain_WithoutAnAuthor()
    {
        var w = await SeedWorldAsync();
        await DeleteTheDepartingAccountAsync(w, DeletionPath.Self);

        // Il template: l'admin che resta lo modifica dalla rotta.
        var templateUpdate = await SendAsync(w.OtherToken, HttpMethod.Put,
            $"/api/v1/admin/shared-games/{w.GameId}/state-template/{w.TemplateId}",
            new { name = "Plancia del giocatore", schemaJson = """{"type":"object"}""", version = "1.1" });
        templateUpdate.StatusCode.Should().Be(HttpStatusCode.NoContent, await templateUpdate.Content.ReadAsStringAsync(Ct));
        (await WithDbAsync(db => db.GameStateTemplates.Where(t => t.Id == w.TemplateId)
            .Select(t => new { t.Name, t.CreatedBy }).SingleAsync(Ct)))
            .Should().BeEquivalentTo(new { Name = "Plancia del giocatore", CreatedBy = (Guid?)null });

        // Lo scenario: l'admin che resta lo modifica dalla rotta.
        var scenarioUpdate = await SendAsync(w.OtherToken, HttpMethod.Put, $"/api/v1/admin/playground/scenarios/{w.ScenarioId}",
            new
            {
                name = w.ScenarioName + " bis",
                description = "Un saluto, riscritto",
                category = (int)ScenarioCategory.Greeting,
                messages = new[] { new { role = "user", content = "Buonasera" } },
            });
        scenarioUpdate.StatusCode.Should().Be(HttpStatusCode.NoContent, await scenarioUpdate.Content.ReadAsStringAsync(Ct));
        (await WithDbAsync(db => db.Set<PlaygroundTestScenario>().Where(s => s.Id == w.ScenarioId)
            .Select(s => new { s.Description, s.CreatedBy }).SingleAsync(Ct)))
            .Should().BeEquivalentTo(new { Description = "Un saluto, riscritto", CreatedBy = (Guid?)null });

        // La bozza del seed: l'admin che resta la scarta dalla rotta.
        var reject = await SendAsync(w.OtherToken, HttpMethod.Post, $"/api/v1/admin/catalog/seeds/{w.SeedDraftId}/reject",
            new { reason = "Doppione" });
        reject.StatusCode.Should().Be(HttpStatusCode.NoContent, await reject.Content.ReadAsStringAsync(Ct));
        (await WithDbAsync(db => db.CatalogSeedDrafts.IgnoreQueryFilters().Where(d => d.Id == w.SeedDraftId)
            .Select(d => new { d.Status, d.CreatedByUserId }).SingleAsync(Ct)))
            .Should().BeEquivalentTo(new { Status = "Rejected", CreatedByUserId = (Guid?)null });

        // Il documento e l'analisi si rileggono dal repository, senza autore, e si salvano di nuovo. L'analisi passa
        // da Update sul grafo staccato, che riscrive ogni colonna: un autore letto come Guid.Empty fallirebbe sulla
        // chiave con 23503. Il documento riscrive solo i campi che il dominio cambia (#5544), e l'autore resta NULL.
        await WithScopeAsync(async (db, services) =>
        {
            var documents = services.GetRequiredService<ISharedGameDocumentRepository>();
            var document = await documents.GetByIdAsync(w.DocumentId, Ct);
            document!.CreatedBy.Should().BeNull("the admin who linked the document deleted the account");
            document.Approve(w.OtherId);
            await documents.UpdateAsync(document, Ct);

            var analyses = services.GetRequiredService<IRulebookAnalysisRepository>();
            var analysis = await analyses.GetByIdAsync(w.AnalysisId, Ct);
            analysis!.CreatedBy.Should().BeNull("the admin who started the analysis deleted the account");
            analysis.Deactivate();
            analyses.Update(analysis);

            await db.SaveChangesAsync(Ct);
        });
        (await WithDbAsync(db => db.SharedGameDocuments.Where(d => d.Id == w.DocumentId)
            .Select(d => new { d.ApprovedBy, d.CreatedBy }).SingleAsync(Ct)))
            .Should().BeEquivalentTo(new { ApprovedBy = (Guid?)w.OtherId, CreatedBy = (Guid?)null });
        (await WithDbAsync(db => db.RulebookAnalyses.Where(a => a.Id == w.AnalysisId)
            .Select(a => new { a.IsActive, a.CreatedBy }).SingleAsync(Ct)))
            .Should().BeEquivalentTo(new { IsActive = false, CreatedBy = (Guid?)null });
    }

    /// <summary>
    /// I due confronti con l'autore di queste tracce: la finestra del limite di frequenza delle valutazioni
    /// (<c>TriggeredByAdminId == adminId</c>) e il conteggio dei documenti per i badge (<c>CreatedBy == userId</c>).
    /// Un autore NULL non è nessuno: non trattiene gli altri admin e non dà badge a nessuno. Prima della cancellazione
    /// lo stesso confronto vede l'autore, altrimenti i due «niente» qui sotto passerebbero per una query che non trova
    /// mai nulla.
    /// </summary>
    [Fact]
    public async Task TheDeletedAuthorsTraces_CountForNobody_InTheRateLimitAndTheBadges()
    {
        var w = await SeedWorldAsync();
        // La valutazione del mondo è Failed, e la finestra esclude le fallite: ne serve una in corso.
        await WithScopeAsync(async (_, services) =>
        {
            var evaluations = services.GetRequiredService<IEvaluationRepository>();
            await evaluations.AddAsync(DocumentEvaluationRun.Create(w.PdfId, "v1", w.DepartingId, reuseSeed: 7), Ct);
            await evaluations.SaveChangesAsync(Ct);
        });

        (await LastStartedAtAsync(w.PdfId, w.DepartingId)).Should().NotBeNull("the window sees the author's own run");
        (await DocumentCountAsync(w.DepartingId)).Should().Be(1, "the author linked one document");

        await DeleteTheDepartingAccountAsync(w, DeletionPath.Self);

        (await LastStartedAtAsync(w.PdfId, w.OtherId)).Should().BeNull("a run without its author holds back no admin");
        (await DocumentCountAsync(w.OtherId)).Should().Be(0, "a document without its author counts for nobody");
    }

    private Task<DateTime?> LastStartedAtAsync(Guid pdfId, Guid adminId) =>
        WithScopeAsync((_, services) => services.GetRequiredService<IEvaluationRateLimitStore>()
            .GetLastStartedAtAsync(pdfId, adminId, TimeSpan.FromHours(1), Ct));

    private Task<int> DocumentCountAsync(Guid userId) =>
        WithScopeAsync((_, services) => services.GetRequiredService<ISharedGameDocumentRepository>()
            .CountByUserAsync(userId, Ct));

    // ---- seeding ----

    private sealed record World(
        Guid DepartingId,
        string DepartingToken,
        Guid OtherId,
        string OtherToken,
        Guid GameId,
        Guid PdfId,
        Guid SeedDraftId,
        Guid EvaluationId,
        Guid TemplateId,
        Guid ScenarioId,
        string ScenarioName,
        Guid AnalysisId,
        Guid DeleteRequestId,
        Guid DocumentId);

    /// <summary>
    /// Due admin. Il gioco e il PDF sono dell'admin che resta; le sette tracce le ha lasciate quello che se ne va.
    /// </summary>
    private async Task<World> SeedWorldAsync()
    {
        var (departing, departingToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var (other, otherToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var gameId = await WithDbAsync(db => TestSessionHelper.SeedSharedGameAsync(db, $"Catan {Guid.NewGuid():N}"));
        var pdfId = Guid.NewGuid();
        var scenarioName = $"Saluto {Guid.NewGuid():N}"[..15];

        var draftId = Guid.NewGuid();
        await WithDbAsync(async db =>
        {
            db.Set<PdfDocumentEntity>().Add(new PdfDocumentEntity
            {
                Id = pdfId,
                SharedGameId = gameId,
                FileName = "catan-rulebook.pdf",
                FilePath = $"/tmp/tests/{pdfId}.pdf",
                FileSizeBytes = 2048,
                ContentType = "application/pdf",
                UploadedByUserId = other,
                UploadedAt = DateTime.UtcNow,
                ProcessingState = "Ready",
                Language = "en",
                IsActiveForRag = true,
                LicenseType = 0,
                DocumentCategory = "Rulebook",
            });
            db.CatalogSeedDrafts.Add(new CatalogSeedDraftEntity
            {
                Id = draftId,
                BggId = 13,
                Status = "Pending",
                CreatedByUserId = departing,
                CreatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync(Ct);
            return 0;
        });

        var ids = await WithScopeAsync(async (db, services) =>
        {
            var evaluation = DocumentEvaluationRun.Create(pdfId, "v1", departing, reuseSeed: 7);
            evaluation.MarkFailed("Il goldset non si è generato");
            await services.GetRequiredService<IEvaluationRepository>().AddAsync(evaluation, Ct);

            using var schema = JsonDocument.Parse("""{"type":"object"}""");
            var template = GameStateTemplate.CreateManual(gameId, "Plancia", schema, departing, version: "1.0");
            template.SetAsActive();
            await services.GetRequiredService<IGameStateTemplateRepository>().AddAsync(template, Ct);

            var analysis = RulebookAnalysis.CreateFromAI(
                gameId, pdfId, "Catan", "Si commercia e si costruisce", ["Commercio"], victoryConditions: null,
                resources: [], gamePhases: [], commonQuestions: [], confidenceScore: 0.9m, departing, version: "1.0");
            analysis.SetAsActive(); // la rotta di lettura mostra solo l'analisi attiva
            await services.GetRequiredService<IRulebookAnalysisRepository>().AddAsync(analysis, Ct);

            var deleteRequest = SharedGameDeleteRequest.Create(gameId, departing, "È un doppione");
            await services.GetRequiredService<ISharedGameDeleteRequestRepository>().AddAsync(deleteRequest, Ct);

            var document = SharedGameDocument.Create(gameId, pdfId, SharedGameDocumentType.Rulebook, "1.0", departing);
            await services.GetRequiredService<ISharedGameDocumentRepository>().AddAsync(document, Ct);

            await db.SaveChangesAsync(Ct);

            // Il repository degli scenari salva da sé.
            var scenario = PlaygroundTestScenario.Create(
                scenarioName, "Un saluto", ScenarioCategory.Greeting,
                [new ScenarioMessage { Role = "user", Content = "Ciao" }], departing);
            await services.GetRequiredService<IPlaygroundTestScenarioRepository>().AddAsync(scenario, Ct);

            return (Evaluation: evaluation.Id, Template: template.Id, Analysis: analysis.Id,
                DeleteRequest: deleteRequest.Id, Document: document.Id, Scenario: scenario.Id);
        });

        return new World(departing, departingToken, other, otherToken, gameId, pdfId, draftId, ids.Evaluation,
            ids.Template, ids.Scenario, scenarioName, ids.Analysis, ids.DeleteRequest, ids.Document);
    }

    private async Task DeleteTheDepartingAccountAsync(World w, DeletionPath path)
    {
        var response = path == DeletionPath.Self
            ? await SendAsync(w.DepartingToken, HttpMethod.Delete, "/api/v1/users/me")
            : await SendAsync(w.OtherToken, HttpMethod.Delete, $"/api/v1/admin/users/{w.DepartingId}");

        response.IsSuccessStatusCode.Should().BeTrue(
            $"the account must be deletable: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        (await WithDbAsync(db => db.Users.AnyAsync(u => u.Id == w.DepartingId, Ct))).Should().BeFalse("the account is gone");
    }

    // ---- plumbing ----

    private async Task<JsonElement> ReadJsonAsync(string token, string uri)
    {
        var response = await SendAsync(token, HttpMethod.Get, uri);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, $"{uri} must stay readable for the others: {body}");
        using var json = JsonDocument.Parse(body);
        return json.RootElement.Clone();
    }

    private async Task<T> WithDbAsync<T>(Func<MeepleAiDbContext, Task<T>> work)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>());
    }

    private async Task<T> WithScopeAsync<T>(Func<MeepleAiDbContext, IServiceProvider, Task<T>> work)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>(), scope.ServiceProvider);
    }

    private async Task WithScopeAsync(Func<MeepleAiDbContext, IServiceProvider, Task> work)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await work(scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>(), scope.ServiceProvider);
    }

    private async Task<HttpResponseMessage> SendAsync(string token, HttpMethod method, string uri, object? body = null)
    {
        var client = _factory.CreateClient();
        var request = body is null
            ? TestSessionHelper.CreateAuthenticatedRequest(method, uri, token)
            : TestSessionHelper.CreateAuthenticatedRequest(method, uri, token, body);
        return await client.SendAsync(request, Ct);
    }
}
