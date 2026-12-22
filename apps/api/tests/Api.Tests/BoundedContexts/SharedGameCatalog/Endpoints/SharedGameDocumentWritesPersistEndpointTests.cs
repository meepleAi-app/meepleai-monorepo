using System.Net;
using Api.BoundedContexts.SharedGameCatalog.Application.Commands;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.BoundedContexts.SharedGameCatalog.Endpoints;

/// <summary>
/// La fixture di <see cref="SharedGameDocumentWritesPersistEndpointTests"/>: host per classe, database per test.
/// </summary>
public sealed class SharedGameDocumentWritesHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "sgdoc_writes");

/// <summary>
/// #5544 — l'approvazione di un documento del catalogo per il RAG rispondeva 204 e non scriveva niente.
/// </summary>
/// <remarks>
/// <c>SharedGameDocumentRepository</c> legge <c>AsNoTracking</c> e restituisce un oggetto di dominio staccato. Il
/// gestore dell'approvazione lo cambiava e chiamava solo <c>SaveChangesAsync</c>, che non aveva niente da salvare:
/// <c>approved_by</c> restava NULL, mentre <c>DocumentApprovedForRagEvent</c> partiva lo stesso. In più il mapper non
/// portava i quattro campi dell'approvazione in nessuna delle due direzioni: chi rileggeva un documento lo trovava
/// sempre «Pending», e l'unico <c>Update</c> del repository, usato dall'attivazione di una versione e dalla rimozione
/// col RAG, riscriveva la riga intera con quei campi azzerati.
/// <para>
/// Un repository finto che conta le chiamate a <c>SaveChangesAsync</c> passerebbe anche col difetto, quindi ogni
/// caso qui rilegge la riga dal database, da un altro scope.
/// </para>
/// </remarks>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "SharedGameCatalog")]
[Trait("Issue", "5544")]
public sealed class SharedGameDocumentWritesPersistEndpointTests
    : IClassFixture<SharedGameDocumentWritesHostFixture>, IAsyncLifetime
{
    private const int Pending = (int)DocumentApprovalStatus.Pending;
    private const int Approved = (int)DocumentApprovalStatus.Approved;

    private readonly SharedGameDocumentWritesHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private Guid _adminId;
    private string _adminToken = null!;

    public SharedGameDocumentWritesPersistEndpointTests(SharedGameDocumentWritesHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    public async ValueTask InitializeAsync()
    {
        // 🔴 BeginTestAsync DEVE precedere l'uso di _factory (#4050).
        await _hostFixture.BeginTestAsync();
        _factory = _hostFixture.Factory;

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        (_adminId, _adminToken) = await TestSessionHelper.CreateAdminSessionAsync(db, cancellationToken: Ct);

        _client = _factory.CreateClient();
    }

    public ValueTask DisposeAsync()
    {
        _client?.Dispose();
        return ValueTask.CompletedTask;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Approve_SavesTheApproverTheTimeAndTheStatus()
    {
        var gameId = await SeedGameAsync();
        var documentId = await SeedDocumentAsync(gameId, "1.0", isActive: true);

        var before = DateTime.UtcNow;
        var response = await _client.SendAsync(TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Post, ApproveRoute(gameId, documentId), _adminToken, new { notes = "ok per il RAG" }), Ct);
        var after = DateTime.UtcNow;

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));

        var saved = await ReadDocumentAsync(documentId);
        saved.ApprovalStatus.Should().Be(Approved, "the approval must be written, not only answered");
        saved.ApprovedBy.Should().Be(_adminId);
        saved.ApprovedAt.Should().NotBeNull();
        saved.ApprovedAt!.Value.Should().BeOnOrAfter(before.AddSeconds(-1)).And.BeOnOrBefore(after.AddSeconds(1));
        saved.ApprovalNotes.Should().Be("ok per il RAG");
    }

    [Fact]
    public async Task Approve_OfADocumentAlreadyApproved_Returns409_AndKeepsTheFirstApproval()
    {
        // Il dominio rifiuta di approvare due volte, ma lo vede solo se chi rilegge il documento trova lo stato
        // salvato: col mapper di prima ogni documento tornava «Pending», e la seconda approvazione passava.
        var gameId = await SeedGameAsync();
        var firstApprover = await SeedUserAsync();
        var approvedAt = DateTime.UtcNow.AddDays(-3);
        var documentId = await SeedDocumentAsync(
            gameId, "1.0", isActive: true, approvalStatus: Approved, approvedBy: firstApprover, approvedAt: approvedAt,
            approvalNotes: "prima approvazione");

        var response = await _client.SendAsync(TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Post, ApproveRoute(gameId, documentId), _adminToken, new { notes = "seconda" }), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict, await response.Content.ReadAsStringAsync(Ct));

        var saved = await ReadDocumentAsync(documentId);
        saved.ApprovalStatus.Should().Be(Approved);
        saved.ApprovedBy.Should().Be(firstApprover);
        saved.ApprovedAt.Should().BeCloseTo(approvedAt, TimeSpan.FromSeconds(1));
        saved.ApprovalNotes.Should().Be("prima approvazione");
    }

    [Fact]
    public async Task Approve_InTheScopeThatLinkedTheDocument_SavesTheApproval()
    {
        // La forma della procedura guidata del RAG per un admin (AddRagToSharedGameCommandHandler): il collegamento
        // e l'approvazione partono nello stesso scope, quindi il contesto traccia già la riga appena aggiunta.
        var gameId = await SeedGameAsync();
        var pdfId = await SeedPdfAsync(gameId);

        Guid documentId;
        using (var scope = _factory.Services.CreateScope())
        {
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
            documentId = await mediator.Send(
                new AddDocumentToSharedGameCommand(
                    gameId, pdfId, SharedGameDocumentType.Rulebook, "1.0", Tags: null, SetAsActive: true, _adminId),
                Ct);
            await mediator.Send(
                new ApproveDocumentForRagProcessingCommand(documentId, _adminId, "Auto-approved via RAG wizard (admin)"),
                Ct);
        }

        var saved = await ReadDocumentAsync(documentId);
        saved.IsActive.Should().BeTrue();
        saved.ApprovalStatus.Should().Be(Approved);
        saved.ApprovedBy.Should().Be(_adminId);
        saved.ApprovedAt.Should().NotBeNull();
        saved.ApprovalNotes.Should().Be("Auto-approved via RAG wizard (admin)");
    }

    [Fact]
    public async Task SetActive_KeepsTheApprovalOfTheDocument()
    {
        // L'attivazione passava da Update(MapToEntity(...)), che segna modificate tutte le colonne: quelle
        // dell'approvazione, che il mapper lasciava al default, tornavano a «Pending» e NULL.
        var gameId = await SeedGameAsync();
        var approver = await SeedUserAsync();
        var approvedAt = DateTime.UtcNow.AddDays(-1);
        var v1 = await SeedDocumentAsync(gameId, "1.0", isActive: true);
        var v2 = await SeedDocumentAsync(
            gameId, "2.0", isActive: false, approvalStatus: Approved, approvedBy: approver, approvedAt: approvedAt,
            approvalNotes: "approvata prima di attivarla");

        var response = await _client.SendAsync(TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Post, $"/api/v1/admin/shared-games/{gameId}/documents/{v2}/set-active", _adminToken), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));

        var activated = await ReadDocumentAsync(v2);
        activated.IsActive.Should().BeTrue();
        activated.ApprovalStatus.Should().Be(Approved, "activating a version must not reset its approval");
        activated.ApprovedBy.Should().Be(approver);
        activated.ApprovedAt.Should().BeCloseTo(approvedAt, TimeSpan.FromSeconds(1));
        activated.ApprovalNotes.Should().Be("approvata prima di attivarla");

        (await ReadDocumentAsync(v1)).IsActive.Should().BeFalse();
    }

    [Fact]
    public async Task RemoveWithRag_OfTheActiveVersion_PromotesTheNextOne_KeepingItsApproval()
    {
        // La rimozione completa di una versione attiva promuove l'ultima rimasta dello stesso tipo. La promozione
        // passava dallo stesso Update che azzerava l'approvazione.
        var gameId = await SeedGameAsync();
        var approver = await SeedUserAsync();
        var approvedAt = DateTime.UtcNow.AddDays(-2);
        var v1 = await SeedDocumentAsync(gameId, "1.0", isActive: true, createdAt: DateTime.UtcNow.AddDays(-10));
        var v2 = await SeedDocumentAsync(
            gameId, "2.0", isActive: false, createdAt: DateTime.UtcNow.AddDays(-5), approvalStatus: Approved,
            approvedBy: approver, approvedAt: approvedAt, approvalNotes: "la prossima");

        var response = await _client.SendAsync(TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Delete, $"/api/v1/admin/shared-games/{gameId}/documents/{v1}/full", _adminToken), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        (await db.SharedGameDocuments.AsNoTracking().AnyAsync(d => d.Id == v1, Ct)).Should().BeFalse();

        var promoted = await ReadDocumentAsync(v2);
        promoted.IsActive.Should().BeTrue("removing the active version promotes the next one");
        promoted.ApprovalStatus.Should().Be(Approved, "the promotion must not reset the approval");
        promoted.ApprovedBy.Should().Be(approver);
        promoted.ApprovedAt.Should().BeCloseTo(approvedAt, TimeSpan.FromSeconds(1));
        promoted.ApprovalNotes.Should().Be("la prossima");
    }

    [Fact]
    public async Task Approve_OfAPendingDocument_LeavesTheOtherVersionsAlone()
    {
        // Il salvataggio tocca la sola riga approvata: le altre versioni dello stesso gioco restano come sono.
        var gameId = await SeedGameAsync();
        var v1 = await SeedDocumentAsync(gameId, "1.0", isActive: true);
        var v2 = await SeedDocumentAsync(gameId, "2.0", isActive: false);

        var response = await _client.SendAsync(TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Post, ApproveRoute(gameId, v2), _adminToken, new { notes = (string?)null }), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));

        var approved = await ReadDocumentAsync(v2);
        approved.ApprovalStatus.Should().Be(Approved);
        approved.IsActive.Should().BeFalse("approving a version does not activate it");

        var other = await ReadDocumentAsync(v1);
        other.ApprovalStatus.Should().Be(Pending);
        other.ApprovedBy.Should().BeNull();
        other.IsActive.Should().BeTrue();
    }

    private static string ApproveRoute(Guid gameId, Guid documentId) =>
        $"/api/v1/admin/shared-games/{gameId}/documents/{documentId}/approve";

    private async Task<Guid> SeedGameAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await TestSessionHelper.SeedSharedGameAsync(db, $"Gioco 5544 {Guid.NewGuid():N}");
    }

    private async Task<Guid> SeedUserAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (userId, _) = await TestSessionHelper.CreateAdminSessionAsync(db, cancellationToken: Ct);
        return userId;
    }

    private async Task<Guid> SeedPdfAsync(Guid gameId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var pdfId = Guid.NewGuid();
        db.Set<PdfDocumentEntity>().Add(new PdfDocumentEntity
        {
            Id = pdfId,
            SharedGameId = gameId,
            FileName = $"rulebook-5544-{pdfId:N}.pdf",
            FilePath = $"/tmp/tests/{pdfId}.pdf",
            FileSizeBytes = 2048,
            ContentType = "application/pdf",
            UploadedByUserId = _adminId,
            UploadedAt = DateTime.UtcNow,
            ProcessingState = "Ready",
            Language = "en",
            LicenseType = 0,
            DocumentCategory = "Rulebook",
        });
        await db.SaveChangesAsync(Ct);
        return pdfId;
    }

    private async Task<Guid> SeedDocumentAsync(
        Guid gameId,
        string version,
        bool isActive,
        DateTime? createdAt = null,
        int approvalStatus = Pending,
        Guid? approvedBy = null,
        DateTime? approvedAt = null,
        string? approvalNotes = null)
    {
        var pdfId = await SeedPdfAsync(gameId);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var documentId = Guid.NewGuid();
        db.Set<SharedGameDocumentEntity>().Add(new SharedGameDocumentEntity
        {
            Id = documentId,
            SharedGameId = gameId,
            PdfDocumentId = pdfId,
            DocumentType = (int)SharedGameDocumentType.Rulebook,
            Version = version,
            IsActive = isActive,
            CreatedAt = createdAt ?? DateTime.UtcNow,
            CreatedBy = _adminId,
            ApprovalStatus = approvalStatus,
            ApprovedBy = approvedBy,
            ApprovedAt = approvedAt,
            ApprovalNotes = approvalNotes,
        });
        await db.SaveChangesAsync(Ct);
        return documentId;
    }

    private async Task<SharedGameDocumentEntity> ReadDocumentAsync(Guid documentId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await db.SharedGameDocuments.AsNoTracking().SingleAsync(d => d.Id == documentId, Ct);
    }
}
