using Api.BoundedContexts.DocumentProcessing.Domain.Events;
using Api.BoundedContexts.SharedGameCatalog.Application.EventHandlers;
using Api.BoundedContexts.SharedGameCatalog.Domain.Aggregates;
using Api.BoundedContexts.SharedGameCatalog.Domain.Repositories;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Services;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.SharedGameCatalog.Application.EventHandlers;

[Trait("Category", "Unit")]
[Trait("BoundedContext", "SharedGameCatalog")]
public sealed class PdfCoverGeneratedEventHandlerTests : IDisposable
{
    private readonly MeepleAiDbContext _db = TestDbContextFactory.CreateInMemoryDbContext();
    private readonly Mock<ISharedGameRepository> _repo = new();
    private readonly Mock<IUnitOfWork> _uow = new();
    private readonly Mock<IHybridCacheService> _cache = new();
    private readonly Mock<ILogger<PdfCoverGeneratedEventHandler>> _logger = new();

    public PdfCoverGeneratedEventHandlerTests()
    {
        _cache.Setup(c => c.RemoveByTagAcrossReplicasAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
              .ReturnsAsync(0);
    }

    public void Dispose() => _db.Dispose();

    private PdfCoverGeneratedEventHandler Handler() =>
        new(_db, _repo.Object, _uow.Object, _cache.Object, new PassthroughRetryPolicy(), _logger.Object);

    /// <summary>A PDF of <paramref name="sharedGameId"/>; public unless said otherwise, as a staff upload is born.</summary>
    private Guid SeedPdf(Guid sharedGameId, bool isPublic = true, Guid? privateGameId = null)
    {
        var pdfId = Guid.NewGuid();
        _db.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = pdfId,
            SharedGameId = sharedGameId,
            PrivateGameId = privateGameId,
            IsPublic = isPublic,
            FileName = "rules.pdf",
            FilePath = $"/uploads/{pdfId:N}_rules.pdf",
            UploadedByUserId = Guid.NewGuid(),
            ProcessingState = "Ready",
        });
        _db.SaveChanges();
        return pdfId;
    }

    [Fact]
    public async Task Handle_NullSharedGameId_SkipsAndDoesNotCallRepo()
    {
        // Arrange
        var evt = new PdfCoverGeneratedEvent(Guid.NewGuid(), sharedGameId: null, "key", 0);

        // Act
        await Handler().Handle(evt, default);

        // Assert
        _repo.Verify(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_SharedGameNotFound_LogsAndReturns()
    {
        // Arrange
        var sgId = Guid.NewGuid();
        _repo.Setup(r => r.GetByIdAsync(sgId, It.IsAny<CancellationToken>()))
             .ReturnsAsync((SharedGame?)null);
        var evt = new PdfCoverGeneratedEvent(SeedPdf(sgId), sgId, "key", 0);

        // Act
        await Handler().Handle(evt, default);

        // Assert
        _uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_HappyPath_SetsKeyAndSaves()
    {
        // Arrange
        var sgId = Guid.NewGuid();
        var game = CreateValidGame();
        _repo.Setup(r => r.GetByIdAsync(sgId, It.IsAny<CancellationToken>()))
             .ReturnsAsync(game);
        var evt = new PdfCoverGeneratedEvent(SeedPdf(sgId), sgId, "new-key", 0);

        // Act
        await Handler().Handle(evt, default);

        // Assert
        game.PdfCoverR2Key.Should().Be("new-key");
        _uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_AlreadySameKey_SkipsSave()
    {
        // Arrange
        var sgId = Guid.NewGuid();
        var game = CreateValidGame();
        game.SetPdfCoverR2Key("existing-key");
        _repo.Setup(r => r.GetByIdAsync(sgId, It.IsAny<CancellationToken>()))
             .ReturnsAsync(game);
        var evt = new PdfCoverGeneratedEvent(SeedPdf(sgId), sgId, "existing-key", 0);

        // Act
        await Handler().Handle(evt, default);

        // Assert
        _uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_DifferentKey_Overwrites()
    {
        // Arrange
        var sgId = Guid.NewGuid();
        var game = CreateValidGame();
        game.SetPdfCoverR2Key("old-key");
        _repo.Setup(r => r.GetByIdAsync(sgId, It.IsAny<CancellationToken>()))
             .ReturnsAsync(game);
        var evt = new PdfCoverGeneratedEvent(SeedPdf(sgId), sgId, "new-key", 0);

        // Act
        await Handler().Handle(evt, default);

        // Assert
        game.PdfCoverR2Key.Should().Be("new-key");
        _uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_DifferentKey_InvalidatesSearchAndDetailCache()
    {
        // Issue #3143: propagating a new PDF cover onto an existing game must evict the
        // catalog read-model caches so the new coverUrl is served immediately.
        var sgId = Guid.NewGuid();
        var game = CreateValidGame();
        game.SetPdfCoverR2Key("old-key");
        _repo.Setup(r => r.GetByIdAsync(sgId, It.IsAny<CancellationToken>())).ReturnsAsync(game);
        var evt = new PdfCoverGeneratedEvent(SeedPdf(sgId), sgId, "new-key", 0);

        await Handler().Handle(evt, default);

        _cache.Verify(c => c.RemoveByTagAcrossReplicasAsync("search-games", It.IsAny<CancellationToken>()), Times.Once);
        _cache.Verify(c => c.RemoveByTagAcrossReplicasAsync($"shared-game:{sgId}", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_AlreadySameKey_DoesNotInvalidateCache()
    {
        // No-op path (key unchanged) must NOT evict.
        var sgId = Guid.NewGuid();
        var game = CreateValidGame();
        game.SetPdfCoverR2Key("existing-key");
        _repo.Setup(r => r.GetByIdAsync(sgId, It.IsAny<CancellationToken>())).ReturnsAsync(game);
        var evt = new PdfCoverGeneratedEvent(SeedPdf(sgId), sgId, "existing-key", 0);

        await Handler().Handle(evt, default);

        _cache.Verify(c => c.RemoveByTagAcrossReplicasAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>A PDF whose page must not become the catalog game's cover.</summary>
    public enum NotACoverSource
    {
        NotPublic,
        PublicOnAPrivateGame,
        Missing,
    }

    [Theory]
    [InlineData(NotACoverSource.NotPublic)]
    [InlineData(NotACoverSource.PublicOnAPrivateGame)]
    [InlineData(NotACoverSource.Missing)]
    public async Task Handle_APdfThatIsNotAPublicPdfOfTheCatalogGame_DoesNotBecomeItsCover(NotACoverSource source)
    {
        // #5281: the catalog cover is shown to everyone. The pipeline and the backfill made a page of a user's own upload
        // on a catalog game the game's cover; the PDF keeps it as its own cover, the game does not take it.
        var sgId = Guid.NewGuid();
        var game = CreateValidGame();
        game.SetPdfCoverR2Key("old-key");
        _repo.Setup(r => r.GetByIdAsync(sgId, It.IsAny<CancellationToken>())).ReturnsAsync(game);
        var pdfId = source switch
        {
            NotACoverSource.NotPublic => SeedPdf(sgId, isPublic: false),
            NotACoverSource.PublicOnAPrivateGame => SeedPdf(sgId, isPublic: true, privateGameId: Guid.NewGuid()),
            _ => Guid.NewGuid(),
        };

        await Handler().Handle(new PdfCoverGeneratedEvent(pdfId, sgId, "new-key", 0), default);

        game.PdfCoverR2Key.Should().Be("old-key");
        _uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
        _cache.Verify(c => c.RemoveByTagAcrossReplicasAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_APdfMadePrivateBeforeTheEventIsHandled_DoesNotBecomeTheCover()
    {
        // The visibility is read when the event is handled: the outbox may deliver it later than it was raised.
        var sgId = Guid.NewGuid();
        var game = CreateValidGame();
        _repo.Setup(r => r.GetByIdAsync(sgId, It.IsAny<CancellationToken>())).ReturnsAsync(game);
        var pdfId = SeedPdf(sgId);
        var evt = new PdfCoverGeneratedEvent(pdfId, sgId, "new-key", 0);
        var row = await _db.PdfDocuments.FindAsync([pdfId], TestContext.Current.CancellationToken);
        row!.IsPublic = false;
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await Handler().Handle(evt, default);

        game.PdfCoverR2Key.Should().BeNull();
        _uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    // Inlined from SharedGameTests.CreateValidGame (same assembly, Task 5 pattern).
    private static SharedGame CreateValidGame() =>
        SharedGame.Create(
            title: "Test Game",
            yearPublished: 2020,
            description: "Test description",
            minPlayers: 2,
            maxPlayers: 4,
            playingTimeMinutes: 60,
            minAge: 10,
            complexityRating: 2.5m,
            averageRating: 7.5m,
            imageUrl: "https://example.com/image.jpg",
            thumbnailUrl: "https://example.com/thumb.jpg",
            rules: null,
            createdBy: Guid.NewGuid());
}
