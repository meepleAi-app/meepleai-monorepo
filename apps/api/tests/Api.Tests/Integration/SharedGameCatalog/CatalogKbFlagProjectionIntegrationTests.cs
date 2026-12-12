using Api.BoundedContexts.DocumentProcessing.Application.Jobs;
using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using Quartz;
using Xunit;

namespace Api.Tests.Integration.SharedGameCatalog;

/// <summary>
/// #5280: <c>shared_games.has_knowledge_base</c> follows its source, in both directions. A catalog game has a KB when
/// one of its PDFs, not tied to a private game and public (ADR-101), has a searchable index — a completed
/// vector_document with at least one chunk (<c>KbIndex</c>, the criterion of the library, #5267). Before, the writers set
/// the flag to true for any indexed document, or any <c>Ready</c> PDF, and never back: a user's private upload or a
/// seed row with no index made a game «AI ready» for everyone.
/// </summary>
/// <remarks>
/// The writes are <c>ExecuteUpdate</c> statements with the predicate inside, so they need Postgres. They also replace
/// the NoTracking regression of #2248 this class used to hold: with no entity loaded, there is nothing to track.
/// </remarks>
[Collection("Integration-GroupD")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "SharedGameCatalog")]
[Trait("Issue", "5280")]
public sealed class CatalogKbFlagProjectionIntegrationTests : IAsyncLifetime
{
    private readonly SharedTestcontainersFixture _fixture;
    private readonly Mock<ISharedGameCacheInvalidator> _caches = new();
    private string _databaseName = string.Empty;
    private ServiceProvider? _serviceProvider;
    private MeepleAiDbContext? _db;
    private Guid _uploader;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public CatalogKbFlagProjectionIntegrationTests(SharedTestcontainersFixture fixture) => _fixture = fixture;

    public async ValueTask InitializeAsync()
    {
        _databaseName = $"test_kb_flag_{Guid.NewGuid():N}";
        var connectionString = await _fixture.CreateIsolatedDatabaseAsync(_databaseName);

        var services = IntegrationServiceCollectionBuilder.CreateBase(connectionString);
        _serviceProvider = services.BuildServiceProvider();
        _db = _serviceProvider.GetRequiredService<MeepleAiDbContext>();

        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                await _db.Database.MigrateAsync(Ct);
                break;
            }
            catch (NpgsqlException) when (attempt < 2)
            {
                await Task.Delay(500, Ct);
            }
        }

        _uploader = Guid.NewGuid();
        _db.Users.Add(new UserEntity { Id = _uploader, Email = $"uploader-{_uploader:N}@test.local", CreatedAt = DateTime.UtcNow });
        await _db.SaveChangesAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_db is not null)
            await _db.DisposeAsync();
        if (_serviceProvider is not null)
            await _serviceProvider.DisposeAsync();
        if (!string.IsNullOrEmpty(_databaseName))
        {
            try { await _fixture.DropIsolatedDatabaseAsync(_databaseName); }
            catch { /* best-effort cleanup */ }
        }
    }

    private CatalogKbFlagProjection Projection() => new(_db!, _caches.Object, TimeProvider.System);

    // --- RecomputeAsync: when the source raises the flag ---------------------------------------------------------------

    [Fact]
    public async Task APublicIndexedPdf_RaisesTheFlag_AndEvictsTheCatalogCaches()
    {
        var game = await AddGameAsync(hasKb: false);
        await AddPdfAsync(game, isPublic: true);

        (await Projection().RecomputeAsync(game, Ct)).Should().BeTrue();

        (await FlagOfAsync(game)).Should().BeTrue();
        _caches.Verify(c => c.EvictDetailAndListAsync(game, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AUsersPrivateIndexedPdf_DoesNotRaiseTheFlag()
    {
        // The case of #5280: one user's private upload on a catalog game made it «AI ready» for everyone.
        var game = await AddGameAsync(hasKb: false);
        await AddPdfAsync(game, isPublic: false);

        (await Projection().RecomputeAsync(game, Ct)).Should().BeNull();

        (await FlagOfAsync(game)).Should().BeFalse();
        // The flag stays, the caches go: the KB counts they show read the same rule (#5288).
        _caches.Verify(c => c.EvictDetailAndListAsync(game, It.IsAny<CancellationToken>()), Times.Once);
        _caches.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AReadyPublicPdfWithNoIndex_DoesNotRaiseTheFlag()
    {
        // The demo seed's rows, a share-request copy waiting for its job: Ready, and nothing to search.
        var game = await AddGameAsync(hasKb: false);
        await AddPdfAsync(game, isPublic: true, indexStatus: null);

        (await Projection().RecomputeAsync(game, Ct)).Should().BeNull();

        (await FlagOfAsync(game)).Should().BeFalse();
    }

    [Theory]
    [InlineData("processing", 3)]
    [InlineData("failed", 3)]
    [InlineData("completed", 0)]
    public async Task AnIndexThatIsNotSearchable_DoesNotRaiseTheFlag(string status, int chunks)
    {
        var game = await AddGameAsync(hasKb: false);
        await AddPdfAsync(game, isPublic: true, indexStatus: status, chunks: chunks);

        (await Projection().RecomputeAsync(game, Ct)).Should().BeNull();

        (await FlagOfAsync(game)).Should().BeFalse();
    }

    [Fact]
    public async Task APublicIndexedPdfTiedToAPrivateGame_DoesNotRaiseTheCatalogGamesFlag()
    {
        // #5290: a library entry's "private" PDF names the catalog game too; it is the private game's.
        var game = await AddGameAsync(hasKb: false);
        await AddPdfAsync(game, isPublic: true, privateGameId: Guid.NewGuid());

        (await Projection().RecomputeAsync(game, Ct)).Should().BeNull();

        (await FlagOfAsync(game)).Should().BeFalse();
    }

    [Fact]
    public async Task APublicIndexedPdf_NextToAPrivateOne_RaisesTheFlag()
    {
        var game = await AddGameAsync(hasKb: false);
        await AddPdfAsync(game, isPublic: false);
        await AddPdfAsync(game, isPublic: true);

        (await Projection().RecomputeAsync(game, Ct)).Should().BeTrue();
    }

    [Fact]
    public async Task APublicIndexedPdfTakenOutOfTheSearch_DoesNotRaiseTheFlag()
    {
        // #5289: the search does not read it, so the game does not answer from it.
        var game = await AddGameAsync(hasKb: false);
        await AddPdfAsync(game, isPublic: true, isActiveForRag: false);

        (await Projection().RecomputeAsync(game, Ct)).Should().BeNull();

        (await FlagOfAsync(game)).Should().BeFalse();
    }

    [Fact]
    public async Task TakingTheLastPublicIndexOutOfTheSearch_LowersTheFlag()
    {
        var game = await AddGameAsync(hasKb: true);
        await AddPdfAsync(game, isPublic: true, isActiveForRag: false);

        (await Projection().RecomputeAsync(game, Ct)).Should().BeFalse();
    }

    [Fact]
    public async Task AnotherGamesPdf_DoesNotRaiseTheFlag()
    {
        var game = await AddGameAsync(hasKb: false);
        var other = await AddGameAsync(hasKb: false);
        await AddPdfAsync(other, isPublic: true);

        (await Projection().RecomputeAsync(game, Ct)).Should().BeNull();

        (await FlagOfAsync(game)).Should().BeFalse();
        (await FlagOfAsync(other)).Should().BeFalse("only the game recomputed is written");
    }

    // --- RecomputeAsync: the other direction, and no change -----------------------------------------------------------

    [Fact]
    public async Task AGameWithNoPublicIndexLeft_IsLowered_AndTheCachesEvicted()
    {
        // The flag used to go one way only: a game whose last public PDF was made private, deleted or reindexed kept it.
        var game = await AddGameAsync(hasKb: true);
        await AddPdfAsync(game, isPublic: false);

        (await Projection().RecomputeAsync(game, Ct)).Should().BeFalse();

        (await FlagOfAsync(game)).Should().BeFalse();
        _caches.Verify(c => c.EvictDetailAndListAsync(game, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("processing", 3, false)]
    [InlineData("completed", 0, false)]
    [InlineData("completed", 3, true)]
    public async Task AGameWhosePublicIndexIsNoLongerSearchable_IsLowered(string status, int chunks, bool onAPrivateGame)
    {
        // The other ways the source goes: a reindex that marks the index processing, an index with no chunk left, a PDF
        // tied to a private game.
        var game = await AddGameAsync(hasKb: true);
        await AddPdfAsync(game, isPublic: true, indexStatus: status, chunks: chunks, privateGameId: onAPrivateGame ? Guid.NewGuid() : null);

        (await Projection().RecomputeAsync(game, Ct)).Should().BeFalse();

        (await FlagOfAsync(game)).Should().BeFalse();
    }

    [Fact]
    public async Task AReindexThatPutsThePdfBackToPending_KeepsTheFlag_WhileTheIndexIsSearchable()
    {
        // #5267: the queued reindex puts the PDF back to Pending while its completed index stays searchable.
        var game = await AddGameAsync(hasKb: true);
        await AddPdfAsync(game, isPublic: true, processingState: "Pending");

        (await Projection().RecomputeAsync(game, Ct)).Should().BeNull();

        (await FlagOfAsync(game)).Should().BeTrue();
        // The flag stays, the caches go: the KB counts they show read the same rule (#5288).
        _caches.Verify(c => c.EvictDetailAndListAsync(game, It.IsAny<CancellationToken>()), Times.Once);
        _caches.VerifyNoOtherCalls();
    }

    [Fact]
    [Trait("Issue", "5288")]
    public async Task AFlagThatAlreadyMatches_IsNotWritten_ButTheCachesAreEvicted()
    {
        // #5288: every KbsCount of the catalog is this rule, so a change that keeps the flag can still change the count
        // the list and the detail show (a second public PDF, one of two made private): they go every time.
        var game = await AddGameAsync(hasKb: true);
        await AddPdfAsync(game, isPublic: true);

        (await Projection().RecomputeAsync(game, Ct)).Should().BeNull();

        _caches.Verify(c => c.EvictDetailAndListAsync(game, It.IsAny<CancellationToken>()), Times.Once);
        _caches.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AGameThatDoesNotExist_ChangesNothing()
    {
        var game = Guid.NewGuid();

        (await Projection().RecomputeAsync(game, Ct)).Should().BeNull();

        (await _db!.SharedGames.AnyAsync(g => g.Id == game, Ct)).Should().BeFalse();
    }

    // --- ReconcileAsync -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Reconcile_RaisesAndLowersWhatDiffersFromTheSource_AndLeavesTheRest()
    {
        var toRaise = await AddGameAsync(hasKb: false);
        await AddPdfAsync(toRaise, isPublic: true);
        var toLower = await AddGameAsync(hasKb: true);
        await AddPdfAsync(toLower, isPublic: false);
        var alreadyUp = await AddGameAsync(hasKb: true);
        await AddPdfAsync(alreadyUp, isPublic: true);
        var alreadyDown = await AddGameAsync(hasKb: false);
        await AddPdfAsync(alreadyDown, isPublic: true, indexStatus: null);

        var result = await Projection().ReconcileAsync(maxGamesPerDirection: 100, Ct);

        result.RaisedGameIds.Should().Equal(toRaise);
        result.Raised.Should().Be(1);
        result.LoweredGameIds.Should().Equal(toLower);
        result.Lowered.Should().Be(1);
        (await FlagOfAsync(toRaise)).Should().BeTrue();
        (await FlagOfAsync(toLower)).Should().BeFalse();
        (await FlagOfAsync(alreadyUp)).Should().BeTrue();
        (await FlagOfAsync(alreadyDown)).Should().BeFalse();
        _caches.Verify(
            c => c.EvictDetailsAndListAsync(
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 2 && ids.Contains(toRaise) && ids.Contains(toLower)),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Reconcile_DoesNotRaiseForAFreshIndex_WhichTheIndexingEventRaises()
    {
        // Review of #5280: the pipeline commits the completed index, then publishes the event whose handler raises the
        // flag. A reconciliation in between would raise it itself and report a broken event chain.
        var fresh = await AddGameAsync(hasKb: false);
        await AddPdfAsync(fresh, isPublic: true, freshIndex: true);

        (await Projection().ReconcileAsync(maxGamesPerDirection: 100, Ct)).Should().Be(CatalogKbFlagReconciliation.None);

        (await FlagOfAsync(fresh)).Should().BeFalse();
        (await Projection().RecomputeAsync(fresh, Ct)).Should().BeTrue("the event's recompute has no grace period");
    }

    [Fact]
    public async Task Reconcile_StillLowersAGameWhoseOnlyIndexIsFreshButPrivate()
    {
        // The grace period is for raises only: a lowering is never a false alarm.
        var game = await AddGameAsync(hasKb: true);
        await AddPdfAsync(game, isPublic: false, freshIndex: true);

        var result = await Projection().ReconcileAsync(maxGamesPerDirection: 100, Ct);

        result.Lowered.Should().Be(1);
        (await FlagOfAsync(game)).Should().BeFalse();
    }

    [Fact]
    public async Task Reconcile_IsBoundedPerDirection()
    {
        var first = await AddGameAsync(hasKb: false);
        await AddPdfAsync(first, isPublic: true);
        var second = await AddGameAsync(hasKb: false);
        await AddPdfAsync(second, isPublic: true);

        var result = await Projection().ReconcileAsync(maxGamesPerDirection: 1, Ct);

        result.Raised.Should().Be(1);
        (await FlagOfAsync(first) ^ await FlagOfAsync(second)).Should().BeTrue("one game per run, the other next time");

        var next = await Projection().ReconcileAsync(maxGamesPerDirection: 1, Ct);

        next.Raised.Should().Be(1);
        (await FlagOfAsync(first) && await FlagOfAsync(second)).Should().BeTrue();
    }

    [Fact]
    public async Task Reconcile_WithNothingToChange_EvictsNothing()
    {
        var game = await AddGameAsync(hasKb: true);
        await AddPdfAsync(game, isPublic: true);

        (await Projection().ReconcileAsync(maxGamesPerDirection: 100, Ct)).Should().Be(CatalogKbFlagReconciliation.None);

        _caches.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TheJob_OnARealDatabase_PersistsBothDirections()
    {
        // What the job of #2248 was tested for: the repair is persisted, not lost on a NoTracking context.
        var toRaise = await AddGameAsync(hasKb: false);
        await AddPdfAsync(toRaise, isPublic: true);
        var toLower = await AddGameAsync(hasKb: true);

        var job = new KbFlagDriftAuditJob(Projection(), NullLogger<KbFlagDriftAuditJob>.Instance);
        var context = new Mock<IJobExecutionContext>();
        context.SetupGet(c => c.CancellationToken).Returns(Ct);
        context.SetupProperty(c => c.Result);

        await job.Execute(context.Object);

        (await FlagOfAsync(toRaise)).Should().BeTrue();
        (await FlagOfAsync(toLower)).Should().BeFalse();
        context.Object.Result.Should().BeEquivalentTo(new { RepairedGames = 1, LoweredGames = 1 });
    }

    // --- Seed and read --------------------------------------------------------------------------------------------------

    private async Task<Guid> AddGameAsync(bool hasKb)
    {
        var id = Guid.NewGuid();
        _db!.SharedGames.Add(new SharedGameEntity
        {
            Id = id,
            Title = $"Game {id:N}",
            YearPublished = 2024,
            Description = string.Empty,
            ImageUrl = string.Empty,
            ThumbnailUrl = string.Empty,
            MinPlayers = 1,
            MaxPlayers = 4,
            PlayingTimeMinutes = 60,
            MinAge = 10,
            Status = 1,
            CreatedBy = _uploader,
            CreatedAt = DateTime.UtcNow,
            HasKnowledgeBase = hasKb,
        });
        await _db.SaveChangesAsync(Ct);
        return id;
    }

    /// <summary>A PDF of <paramref name="game"/>, by default Ready with a searchable index.</summary>
    /// <param name="indexStatus">The vector_document's status; <c>null</c> for no vector_document.</param>
    private async Task AddPdfAsync(
        Guid game,
        bool isPublic,
        string? indexStatus = "completed",
        int chunks = 3,
        string processingState = "Ready",
        Guid? privateGameId = null,
        bool freshIndex = false,
        bool isActiveForRag = true)
    {
        var pdfId = Guid.NewGuid();
        _db!.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = pdfId,
            FileName = $"rules-{pdfId:N}.pdf",
            FilePath = $"/tmp/rules-{pdfId:N}.pdf",
            FileSizeBytes = 2048,
            ContentType = "application/pdf",
            UploadedByUserId = _uploader,
            UploadedAt = DateTime.UtcNow,
            ProcessingState = processingState,
            SharedGameId = game,
            PrivateGameId = privateGameId,
            IsPublic = isPublic,
            IsActiveForRag = isActiveForRag,
            Language = "en",
        });
        if (indexStatus is not null)
        {
            _db.VectorDocuments.Add(new VectorDocumentEntity
            {
                Id = Guid.NewGuid(),
                PdfDocumentId = pdfId,
                SharedGameId = game,
                ChunkCount = chunks,
                TotalCharacters = chunks * 100,
                IndexingStatus = indexStatus,
                // An index settled an hour ago, unless the test needs one the indexing event is still raising.
                IndexedAt = freshIndex ? DateTime.UtcNow : DateTime.UtcNow.AddHours(-1),
                EmbeddingModel = "test-model",
                EmbeddingDimensions = 768,
            });
        }
        await _db.SaveChangesAsync(Ct);
    }

    private async Task<bool> FlagOfAsync(Guid game) =>
        await _db!.SharedGames.AsNoTracking().Where(g => g.Id == game).Select(g => g.HasKnowledgeBase).SingleAsync(Ct);
}
