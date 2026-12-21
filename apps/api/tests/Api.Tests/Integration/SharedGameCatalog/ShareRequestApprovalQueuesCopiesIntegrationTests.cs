using Api.BoundedContexts.DocumentProcessing.Domain.Enums;
using Api.BoundedContexts.SharedGameCatalog.Application.Commands;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Domain.Repositories;
using Api.BoundedContexts.SharedGameCatalog.Domain.ValueObjects;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Services.Pdf;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Xunit;

namespace Api.Tests.Integration.SharedGameCatalog;

/// <summary>
/// Host e database una volta per classe (#4050). Il servizio dei documenti è quello vero; lo storage è un doppio che
/// restituisce dei byte per ogni sorgente e accetta ogni scrittura. Gli hosted service sono spenti dall'host, quindi
/// nessun worker prende il job: resta <c>Queued</c>, e lo si può leggere.
/// </summary>
public sealed class ShareRequestCopyQueueHostFixture(SharedTestcontainersFixture shared)
    : IntegrationHostFixture(shared, "share_copy_queue")
{
    protected override WebApplicationFactory<Program> ConfigureHost(WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IBlobStorageService>();
            services.AddSingleton(CreateStorage().Object);
        }));

    private static Mock<IBlobStorageService> CreateStorage()
    {
        var storage = new Mock<IBlobStorageService>();
        storage
            .Setup(s => s.RetrieveAsync(It.IsAny<string>(), BlobCategory.Pdf, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream("%PDF-1.4 a rulebook attached to a share request"u8.ToArray()));
        storage
            .Setup(s => s.StoreAsync(
                It.IsAny<Stream>(), It.IsAny<string>(), BlobCategory.Pdf, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Stream _, string fileName, BlobCategory _, string key, CancellationToken _) =>
            {
                var fileId = Guid.NewGuid().ToString("N");
                return new BlobStorageResult(true, fileId, $"pdfs/{key}/{fileId}_{fileName}", 48);
            });
        return storage;
    }
}

/// <summary>
/// #5279 — i PDF copiati sul gioco condiviso all'approvazione di una share request restavano senza indice, e nessuno
/// li metteva in coda. La copia prendeva lo stato della sorgente: <c>Ready</c> senza niente da cercare, oppure uno
/// stato intermedio da cui nessun job l'avrebbe spostata. Ora la copia parte <c>Pending</c> e il suo job è salvato con
/// l'approvazione, a nome di chi approva.
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("BoundedContext", "SharedGameCatalog")]
[Trait("Issue", "5279")]
public sealed class ShareRequestApprovalQueuesCopiesIntegrationTests : IClassFixture<ShareRequestCopyQueueHostFixture>
{
    private readonly WebApplicationFactory<Program> _factory;

    public ShareRequestApprovalQueuesCopiesIntegrationTests(ShareRequestCopyQueueHostFixture host)
    {
        _factory = host.Factory;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ApprovingARequestWithAReadyDocument_QueuesItsCopy_InsteadOfCopyingReadyWithNoIndex()
    {
        var (userId, adminId, gameId) = await SeedAsync();
        var sourceId = await SeedSourceAsync(userId, nameof(PdfProcessingState.Ready));
        var requestId = await SaveInReviewAsync(userId, gameId, sourceId, adminId);

        await ApproveAsync(requestId, adminId);

        await AssertTheCopyIsQueuedAsync(sourceId, gameId, adminId);
    }

    [Fact]
    public async Task ApprovingARequestWithADocumentStillInThePipeline_QueuesItsCopy_InsteadOfLeavingItThere()
    {
        var (userId, adminId, gameId) = await SeedAsync();
        var sourceId = await SeedSourceAsync(userId, nameof(PdfProcessingState.Embedding));
        var requestId = await SaveInReviewAsync(userId, gameId, sourceId, adminId);

        await ApproveAsync(requestId, adminId);

        await AssertTheCopyIsQueuedAsync(sourceId, gameId, adminId);
    }

    private async Task AssertTheCopyIsQueuedAsync(Guid sourceId, Guid gameId, Guid adminId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var copy = await db.PdfDocuments.AsNoTracking().SingleAsync(p => p.SourceDocumentId == sourceId, Ct);
        copy.SharedGameId.Should().Be(gameId);
        copy.ProcessingState.Should().Be(nameof(PdfProcessingState.Pending));
        copy.ProcessedAt.Should().BeNull();
        copy.IsActiveForRag.Should().BeTrue();

        var job = await db.ProcessingJobs.AsNoTracking().SingleAsync(j => j.PdfDocumentId == copy.Id, Ct);
        job.Status.Should().Be(nameof(JobStatus.Queued));
        job.UserId.Should().Be(adminId);

        // The source is the contributor's: neither copied over nor queued again.
        (await db.ProcessingJobs.AsNoTracking().AnyAsync(j => j.PdfDocumentId == sourceId, Ct)).Should().BeFalse();
    }

    private async Task<(Guid UserId, Guid AdminId, Guid GameId)> SeedAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (userId, _) = await TestSessionHelper.CreateUserSessionAsync(db, cancellationToken: Ct);
        var (adminId, _) = await TestSessionHelper.CreateAdminSessionAsync(db, cancellationToken: Ct);
        var gameId = await TestSessionHelper.SeedSharedGameAsync(db, $"Gioco 5279 {Guid.NewGuid():N}");
        return (userId, adminId, gameId);
    }

    private async Task<Guid> SeedSourceAsync(Guid userId, string processingState)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var isReady = processingState == nameof(PdfProcessingState.Ready);
        var source = new PdfDocumentEntity
        {
            FileName = "regolamento-5279.pdf",
            FilePath = $"pdfs/{Guid.NewGuid():N}/{Guid.NewGuid():N}_regolamento-5279.pdf",
            FileSizeBytes = 48,
            UploadedByUserId = userId,
            UploadedAt = DateTime.UtcNow,
            ProcessingState = processingState,
            PageCount = isReady ? 12 : null,
            ProcessedAt = isReady ? DateTime.UtcNow : null,
        };
        db.PdfDocuments.Add(source);
        await db.SaveChangesAsync(Ct);
        return source.Id;
    }

    private async Task<Guid> SaveInReviewAsync(Guid userId, Guid gameId, Guid sourceId, Guid adminId)
    {
        var request = ShareRequest.Create(userId, gameId, ContributionType.NewGame);
        request.AttachDocument(sourceId, "regolamento-5279.pdf", "application/pdf", 48);
        request.StartReview(adminId);
        using var scope = _factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IShareRequestRepository>().AddAsync(request, Ct);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(Ct);
        return request.Id;
    }

    private async Task ApproveAsync(Guid requestId, Guid adminId)
    {
        using var scope = _factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IMediator>().Send(
            new ApproveShareRequestCommand(requestId, adminId, null, "Approvata"), Ct);
    }
}
