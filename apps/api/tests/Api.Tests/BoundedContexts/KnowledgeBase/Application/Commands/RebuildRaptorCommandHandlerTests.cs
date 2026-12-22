using Api.BoundedContexts.KnowledgeBase.Application.Commands;
using Api.BoundedContexts.KnowledgeBase.Domain.Services.Enhancements;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.KnowledgeBase;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Entities.UserLibrary;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Services;
using Api.Tests.Constants;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Commands;

/// <summary>
/// #5341: <see cref="RebuildRaptorCommandHandler"/> rewrites a game's RAPTOR summaries, with LLM calls in the request,
/// only for who may rebuild the game's KB (the rule of the reindex, #5332): the owner of a private game, the staff (editor
/// or above) of a catalog game. It was guarded by the READ gate of the RAG (B6), which lets in everyone on a game with
/// public RAG; then the plan let every premium user through. The rule comes first, the plan after; the PDFs are the KB's,
/// never another user's private upload on the game.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5341")]
public sealed class RebuildRaptorCommandHandlerTests : IDisposable
{
    private readonly SummarySaveFailer _failer = new();
    private readonly MeepleAiDbContext _db;
    private readonly Mock<ITierEnforcementService> _tier = new();
    private readonly Mock<IRaptorIndexer> _indexer = new();
    private readonly ErrorLogger _logger = new();
    private readonly Guid _userId = Guid.NewGuid();

    public RebuildRaptorCommandHandlerTests()
    {
        _db = new MeepleAiDbContext(
            new DbContextOptionsBuilder<MeepleAiDbContext>()
                .UseInMemoryDatabase($"RebuildRaptor_{Guid.NewGuid()}")
                .AddInterceptors(_failer)
                .Options,
            Mock.Of<IMediator>(),
            Mock.Of<IDomainEventCollector>());
        _tier.Setup(t => t.CanPerformAsync(It.IsAny<Guid>(), TierAction.RaptorRebuild, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _indexer.Setup(i => i.BuildTreeAsync(
                It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RaptorTreeResult(1, 1, [new RaptorSummaryNode(1, 0, "Fresh summary.", 4)]));
    }

    public void Dispose() => _db.Dispose();

    private RebuildRaptorCommandHandler Sut(IRaptorIndexer? indexer = null) =>
        new(_db, _tier.Object, _logger, indexer ?? _indexer.Object);

    [Theory]
    [InlineData("User")]
    [InlineData("Creator")]
    [InlineData(null)]
    public async Task ACatalogGameWithPublicRag_IsNotEveryonesToRebuild(string? role)
    {
        var game = SeedCatalogGame();

        var refused = () => Sut().Handle(new RebuildRaptorCommand(game.Id, _userId, role), TestContext.Current.CancellationToken);

        await refused.Should().ThrowAsync<AccessDeniedException>();
        ShouldHaveDoneNothing();
    }

    [Fact]
    public async Task AnAdmin_DoesNotRebuildSomeoneElsesPrivateGame()
    {
        var gameId = SeedPrivateGame(ownerId: Guid.NewGuid());

        var refused = () => Sut().Handle(new RebuildRaptorCommand(gameId, _userId, "Admin"), TestContext.Current.CancellationToken);

        await refused.Should().ThrowAsync<AccessDeniedException>();
        ShouldHaveDoneNothing();
    }

    [Fact]
    public async Task AnUnknownGame_IsRefused_EvenToStaff()
    {
        var refused = () => Sut().Handle(
            new RebuildRaptorCommand(Guid.NewGuid(), _userId, "SuperAdmin"), TestContext.Current.CancellationToken);

        await refused.Should().ThrowAsync<AccessDeniedException>();
        ShouldHaveDoneNothing();
    }

    [Fact]
    public async Task AnEditor_RebuildsTheCatalogKb_AndLeavesAnotherUsersPrivateUploadAlone()
    {
        var game = SeedCatalogGame();

        var result = await Sut().Handle(new RebuildRaptorCommand(game.Id, _userId, "Editor"), TestContext.Current.CancellationToken);

        result.Status.Should().Be("completed");
        result.PdfCount.Should().Be(1, "the catalog's KB: its public PDF with chunks");
        _logger.Errors.Should().BeEmpty("a PDF that fails is logged and skipped, which would hide the rebuild here");
        _indexer.Verify(i => i.BuildTreeAsync(
            game.PublicPdf, game.Id, It.IsAny<IReadOnlyList<string>>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Once);
        _indexer.Verify(i => i.BuildTreeAsync(
            It.Is<Guid>(id => id != game.PublicPdf), It.IsAny<Guid>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<int>(),
            It.IsAny<CancellationToken>()), Times.Never);

        var summaries = await _db.RaptorSummaries.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken);
        summaries.Where(s => s.PdfDocumentId == game.PublicPdf).Select(s => s.SummaryText)
            .Should().Equal(new[] { "Fresh summary." }, "the rebuilt PDF loses its old summary and gets the new one");
        summaries.Where(s => s.PdfDocumentId == game.PrivateUpload).Select(s => s.SummaryText)
            .Should().Equal(new[] { "Old summary." }, "another user's private upload is not the staff's to rewrite");
    }

    [Fact]
    public async Task ThePrivateGameOwner_PassesTheGates_AndNothingIsSentToTheModel()
    {
        // A summary row hangs off a catalog game (FK on shared_games): a private game's cannot be stored.
        var gameId = SeedPrivateGame(ownerId: _userId);

        var result = await Sut().Handle(new RebuildRaptorCommand(gameId, _userId, "User"), TestContext.Current.CancellationToken);

        result.Status.Should().Be("completed");
        result.PdfCount.Should().Be(0);
        _tier.Verify(t => t.CanPerformAsync(_userId, TierAction.RaptorRebuild, It.IsAny<CancellationToken>()), Times.Once);
        _indexer.VerifyNoOtherCalls();
    }

    /// <summary>
    /// #5397 (#5286: no purchase offers, anywhere): a plan without the rebuild is told so, and offered no plan.
    /// </summary>
    [Fact]
    [Trait("Issue", "5397")]
    public async Task Handle_APlanWithoutTheRebuild_IsRefusedWithoutAnOffer()
    {
        var game = SeedCatalogGame();
        _tier.Setup(t => t.CanPerformAsync(_userId, TierAction.RaptorRebuild, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var locked = await Assert.ThrowsAsync<TierFeatureLockedException>(() => Sut().Handle(
            new RebuildRaptorCommand(GameId: game.Id, UserId: _userId, UserRole: "Editor"),
            TestContext.Current.CancellationToken));

        locked.Message.Should().Contain("not available on your current plan");
        locked.Message.Should().NotContainEquivalentOf("premium")
            .And.NotContainEquivalentOf("subscription")
            .And.NotContainEquivalentOf("upgrade");
        _indexer.VerifyNoOtherCalls();
    }

    /// <summary>
    /// #5477: a PDF whose summaries cannot be saved (here as when it is deleted during the run, a foreign key that
    /// fails every time) is logged and skipped, and the next one is rebuilt. The failed save used to leave its rows in
    /// the change tracker, so the next PDF's save sent them again and failed too, and so on to the last PDF, while the
    /// response still said "completed".
    /// </summary>
    [Fact]
    [Trait("Issue", "5477")]
    public async Task APdfWhoseSummariesCannotBeSaved_DoesNotStopTheNextOne()
    {
        var game = SeedCatalogGame(publicPdfs: 2);
        _failer.Enabled = true;

        var result = await Sut().Handle(new RebuildRaptorCommand(game.Id, _userId, "Editor"), TestContext.Current.CancellationToken);

        result.Status.Should().Be("completed");
        _failer.FailingPdf.Should().NotBeNull("the case means something only if a save failed");
        var other = game.PublicPdfs.Single(pdf => pdf != _failer.FailingPdf);
        _logger.Errors.Should().ContainSingle("only the PDF whose save fails is skipped");
        var summaries = await _db.RaptorSummaries.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken);
        summaries.Where(s => s.PdfDocumentId == other).Select(s => s.SummaryText)
            .Should().Equal(new[] { "Fresh summary." }, "the next PDF loses its old summary and gets the new one");
    }

    private void ShouldHaveDoneNothing()
    {
        _tier.Verify(
            t => t.CanPerformAsync(It.IsAny<Guid>(), It.IsAny<TierAction>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "the plan is not consulted for who may not rebuild");
        _indexer.VerifyNoOtherCalls();
    }

    private sealed record CatalogGame(Guid Id, IReadOnlyList<Guid> PublicPdfs, Guid PrivateUpload)
    {
        public Guid PublicPdf => PublicPdfs.Single();
    }

    /// <summary>
    /// When enabled, fails every save that adds the summaries of one PDF, the first whose summaries are saved: as a
    /// foreign key does when that PDF is deleted during the run. Inert otherwise.
    /// </summary>
    private sealed class SummarySaveFailer : SaveChangesInterceptor
    {
        public bool Enabled { get; set; }

        public Guid? FailingPdf { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Enabled && eventData.Context is { } context)
            {
                var added = context.ChangeTracker.Entries<RaptorSummaryEntity>()
                    .Where(e => e.State == EntityState.Added)
                    .Select(e => e.Entity.PdfDocumentId)
                    .ToList();
                FailingPdf ??= added.Count > 0 ? added[0] : null;
                if (FailingPdf is { } failing && added.Contains(failing))
                {
                    throw new DbUpdateException("foreign key violation injected by the test");
                }
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    /// <summary>The handler logs and skips a PDF that fails: the errors it logged, with their exception.</summary>
    private sealed class ErrorLogger : ILogger<RebuildRaptorCommandHandler>
    {
        private readonly List<string> _errors = new();

        public IReadOnlyList<string> Errors => _errors;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
                _errors.Add($"{formatter(state, exception)} | {exception}");
        }
    }

    /// <summary>A catalog game with public RAG: public PDFs and another user's private upload, all with chunks and an old summary.</summary>
    private CatalogGame SeedCatalogGame(int publicPdfs = 1)
    {
        var gameId = Guid.NewGuid();
        _db.SharedGames.Add(new SharedGameEntity
        {
            Id = gameId,
            Title = "Catalog game",
            Description = string.Empty,
            ImageUrl = string.Empty,
            ThumbnailUrl = string.Empty,
            IsRagPublic = true,
            CreatedBy = Guid.NewGuid(),
            CreatedAt = DateTime.UtcNow,
        });
        var publicPdfIds = Enumerable.Range(0, publicPdfs)
            .Select(_ => AddPdf(sharedGameId: gameId, privateGameId: null, isPublic: true))
            .ToList();
        var privateUpload = AddPdf(sharedGameId: gameId, privateGameId: null, isPublic: false);
        foreach (var pdf in publicPdfIds.Append(privateUpload))
        {
            _db.RaptorSummaries.Add(new RaptorSummaryEntity
            {
                Id = Guid.NewGuid(),
                PdfDocumentId = pdf,
                GameId = gameId,
                TreeLevel = 1,
                ClusterIndex = 0,
                SummaryText = "Old summary.",
                SourceChunkCount = 4,
                CreatedAt = DateTime.UtcNow.AddDays(-1),
            });
        }
        _db.SaveChanges();
        // The handler reads with a context of its own request: none of these rows tracked.
        _db.ChangeTracker.Clear();
        return new CatalogGame(gameId, publicPdfIds, privateUpload);
    }

    private Guid SeedPrivateGame(Guid ownerId)
    {
        var gameId = Guid.NewGuid();
        _db.PrivateGames.Add(new PrivateGameEntity { Id = gameId, OwnerId = ownerId, Title = "Private game" });
        AddPdf(sharedGameId: null, privateGameId: gameId, isPublic: false);
        _db.SaveChanges();
        _db.ChangeTracker.Clear();
        return gameId;
    }

    /// <summary>A PDF with text and four chunks: RAPTOR skips a PDF with fewer.</summary>
    private Guid AddPdf(Guid? sharedGameId, Guid? privateGameId, bool isPublic)
    {
        var id = Guid.NewGuid();
        _db.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = id,
            FileName = "rules.pdf",
            FilePath = "rules.pdf",
            ContentType = "application/pdf",
            UploadedByUserId = Guid.NewGuid(),
            SharedGameId = sharedGameId,
            PrivateGameId = privateGameId,
            IsPublic = isPublic,
            ExtractedText = "Rules.",
            ProcessingState = "Ready",
        });
        for (var i = 0; i < 4; i++)
        {
            _db.TextChunks.Add(new TextChunkEntity
            {
                Id = Guid.NewGuid(),
                PdfDocumentId = id,
                GameId = sharedGameId,
                SharedGameId = sharedGameId,
                PrivateGameId = privateGameId,
                Content = $"Chunk {i}.",
                ChunkIndex = i,
                CharacterCount = 8,
            });
        }
        return id;
    }
}
