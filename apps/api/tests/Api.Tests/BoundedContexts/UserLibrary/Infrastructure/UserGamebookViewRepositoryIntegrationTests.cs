using Api.BoundedContexts.SessionTracking.Domain.Entities;
using Api.BoundedContexts.UserLibrary.Domain.Enums;
using Api.BoundedContexts.UserLibrary.Domain.ValueObjects;
using Api.BoundedContexts.UserLibrary.Infrastructure.Persistence;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.UserLibrary;
using Api.Infrastructure.Persistence;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.UserLibrary.Infrastructure;

/// <summary>
/// Integration tests for <see cref="UserGamebookViewRepository"/> against a real
/// PostgreSQL provider (Testcontainers).
///
/// Issue #2850 / finding #M: <c>GET /api/v1/gamebooks</c> returned 500 with EF Core
/// <c>SelectExpression.ApplySetOperation</c>. Root cause: the repository composed the
/// shared-side and private-side projections with a DB-side <c>IQueryable.Concat</c>
/// (SQL UNION ALL). Both projections carry many correlated <c>let</c> subqueries
/// (Any/Max/Count), and EF Core cannot reconcile the two projection shapes across a
/// set operation, throwing at query-compilation time — <b>regardless of row count</b>.
///
/// These tests MUST run against Npgsql (not EF InMemory), because InMemory does not
/// translate set operations to SQL and therefore never reproduces the crash.
/// </summary>
[Trait("Category", TestCategories.Integration)]
[Trait("BoundedContext", "UserLibrary")]
[Collection("Integration-GroupC")]
public sealed class UserGamebookViewRepositoryIntegrationTests : IAsyncLifetime
{
    private readonly SharedTestcontainersFixture _fixture;
    private MeepleAiDbContext? _dbContext;
    private readonly string _databaseName = $"test_gamebookview_{Guid.NewGuid():N}";

    public UserGamebookViewRepositoryIntegrationTests(SharedTestcontainersFixture fixture)
    {
        _fixture = fixture;
    }

    public async ValueTask InitializeAsync()
    {
        var connectionString = await _fixture.CreateIsolatedDatabaseAsync(_databaseName);
        await TestcontainersWaitHelpers.WaitForPostgresReadyAsync(connectionString);
        _dbContext = await Api.Tests.Infrastructure.TestHelpers.CreateDbContextAndMigrateAsync(connectionString);
    }

    public async ValueTask DisposeAsync()
    {
        if (_dbContext != null)
        {
            await _dbContext.DisposeAsync();
        }

        await _fixture.DropIsolatedDatabaseAsync(_databaseName);
    }

    /// <summary>
    /// Core regression: with no data at all, the query must still <b>compile and run</b>.
    /// Before the fix this threw the <c>ApplySetOperation</c> exception at execution time
    /// (the failure is in SQL generation of the <c>Concat</c>, independent of rows).
    /// </summary>
    [Fact]
    public async Task GetGamebookEntriesAsync_WithNoData_DoesNotThrowAndReturnsEmpty()
    {
        var repository = new UserGamebookViewRepository(_dbContext!);

        var act = async () => await repository.GetGamebookEntriesAsync(
            Guid.NewGuid(), TestContext.Current.CancellationToken);

        var result = await act.Should().NotThrowAsync();
        result.Subject.Should().BeEmpty();
    }

    /// <summary>
    /// Correctness: a private-game library entry (PrivateGameId set) is returned and
    /// mapped from the PrivateGame row. Also exercises the two-query composition end to end.
    /// </summary>
    [Fact]
    public async Task GetGamebookEntriesAsync_WithPrivateGameEntry_ReturnsMappedItem()
    {
        var userId = Guid.NewGuid();
        var privateGameId = Guid.NewGuid();

        _dbContext!.Users.Add(new UserEntity
        {
            Id = userId,
            Email = $"gamebookview_{userId:N}@meepleai.test",
            DisplayName = "Gamebook View Test User",
            PasswordHash = "test-hash",
            Role = "user",
            Tier = "free",
            CreatedAt = DateTime.UtcNow,
        });

        _dbContext.PrivateGames.Add(new PrivateGameEntity
        {
            Id = privateGameId,
            OwnerId = userId,
            Title = "HP-TEST Private Gamebook",
            YearPublished = 2021,
            ImageUrl = "https://example.test/cover.webp",
            MinPlayers = 1,
            MaxPlayers = 4,
            Source = PrivateGameSource.Manual,
            CreatedAt = DateTime.UtcNow,
        });

        _dbContext.UserLibraryEntries.Add(new UserLibraryEntryEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            PrivateGameId = privateGameId, // XOR: private side only (SharedGameId null)
            CurrentState = (int)GameStateType.Owned,
            StateChangedAt = DateTime.UtcNow,
            AddedAt = DateTime.UtcNow,
        });

        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        var repository = new UserGamebookViewRepository(_dbContext);

        var result = await repository.GetGamebookEntriesAsync(userId, TestContext.Current.CancellationToken);

        result.Should().HaveCount(1);
        var item = result[0];
        item.GameId.Should().Be(privateGameId);
        item.Title.Should().Be("HP-TEST Private Gamebook");
        item.Year.Should().Be(2021);
        item.HasPrivatePdf.Should().BeTrue();
        item.HasActiveCampaign.Should().BeFalse();
    }

    /// <summary>
    /// #5281: on a catalog game the card counts the PDFs the answers read for the user (ADR-101): the public ones and their
    /// own. Another user's private upload, indexed, processing or failed, gave the card a "ready", an "indexing" or an
    /// "error" it does not have for them, and its chunks to the size of the knowledge base.
    /// #5288: "ready" is a searchable index, so the PDFs that prove the visibility of "ready" and of the chunks have one.
    /// </summary>
    [Fact]
    [Trait("Issue", "5281")]
    [Trait("Issue", "5288")]
    public async Task GetGamebookEntriesAsync_OnACatalogGame_CountsThePdfsTheUserMayRead()
    {
        var ct = TestContext.Current.CancellationToken;
        var me = await SeedUserAsync("me");
        var someoneElse = await SeedUserAsync("other");
        var gameId = await SeedGamebookAsync(me, onAPrivateGame: false, "HP-TEST Catalog Gamebook");
        AddPdf(gameId, someoneElse, "Ready", isPublic: true, chunks: 2, indexStatus: KbIndex.CompletedStatus); // the catalog's
        AddPdf(gameId, me, "Ready", isPublic: false, chunks: 1, indexStatus: KbIndex.CompletedStatus);          // mine, indexed
        AddPdf(gameId, me, "Indexing", isPublic: false, chunks: 0);                                              // mine, processing
        AddPdf(gameId, someoneElse, "Ready", isPublic: false, chunks: 5, indexStatus: KbIndex.CompletedStatus); // theirs, indexed
        AddPdf(gameId, someoneElse, "Indexing", isPublic: false, chunks: 0);                                     // theirs, processing
        AddPdf(gameId, someoneElse, "Failed", isPublic: false, chunks: 0);                                       // theirs, failed
        await _dbContext!.SaveChangesAsync(ct);
        _dbContext.ChangeTracker.Clear();

        var result = await new UserGamebookViewRepository(_dbContext).GetGamebookEntriesAsync(me, ct);

        var item = result.Should().ContainSingle().Subject;
        item.GameId.Should().Be(gameId);
        item.ReadyPdfCount.Should().Be(2, "the public one and mine; theirs is not read for me");
        item.IndexingPdfCount.Should().Be(1, "mine; their upload in progress is not mine to wait for");
        item.FailedPdfCount.Should().Be(0, "their failed upload is no error of my gamebook");
        item.ChunkCount.Should().Be(3, "the chunks of the public PDF and of mine");
    }

    /// <summary>
    /// #5288: a PDF counts as ready when its index is searchable (<c>KbIndex</c>), whatever its processing state. A queued
    /// reindex puts an indexed PDF back to <c>Pending</c> and a failed one leaves it <c>Failed</c>, both with the old index
    /// the answers still read: ready. A <c>Ready</c> PDF with no index is not ready, and not indexing either: the counts of
    /// work in progress and of failures stay those of the state (the decision on #5288). A PDF taken out of the search
    /// (#5289) is not part of the knowledge base and counts nowhere. The chunks are those of the
    /// searchable index. Before #5288 the state decided, the PDF out of the search counted, and on a private game the
    /// chunks were always 0. The neighbour gamebook keeps every count per game.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Issue", "5288")]
    public async Task GetGamebookEntriesAsync_CountsAPdfAsReady_WhenItsIndexIsSearchable(bool onAPrivateGame)
    {
        var ct = TestContext.Current.CancellationToken;
        var me = await SeedUserAsync("me");
        var gameId = await SeedGamebookAsync(me, onAPrivateGame, "HP-TEST Indexed Gamebook");
        AddGamePdf(onAPrivateGame, gameId, me, "Ready", chunks: 4);                                       // no index yet
        AddGamePdf(onAPrivateGame, gameId, me, "Pending", chunks: 2, KbIndex.CompletedStatus);             // queued reindex
        AddGamePdf(onAPrivateGame, gameId, me, "Failed", chunks: 3, KbIndex.CompletedStatus);              // failed reindex
        AddGamePdf(onAPrivateGame, gameId, me, "Ready", chunks: 5, KbIndex.CompletedStatus, isActiveForRag: false);
        AddGamePdf(onAPrivateGame, gameId, me, "Indexing", chunks: 1);                                    // first processing
        var neighbourId = await SeedGamebookAsync(me, onAPrivateGame, "HP-TEST Neighbour Gamebook");
        AddGamePdf(onAPrivateGame, neighbourId, me, "Ready", chunks: 7, KbIndex.CompletedStatus);
        await _dbContext!.SaveChangesAsync(ct);
        _dbContext.ChangeTracker.Clear();

        var result = await new UserGamebookViewRepository(_dbContext).GetGamebookEntriesAsync(me, ct);

        result.Should().HaveCount(2);
        var item = result.Single(i => i.GameId == gameId);
        item.ReadyPdfCount.Should().Be(2, "the queued and the failed reindex keep a searchable index");
        item.IndexingPdfCount.Should().Be(1, "the PDF being processed; the Ready one without an index is not in progress");
        item.FailedPdfCount.Should().Be(0, "the failed reindex kept its index, and is ready");
        item.ChunkCount.Should().Be(5, "the chunks of the two searchable indexes; the others are not searched");
        var neighbour = result.Single(i => i.GameId == neighbourId);
        (neighbour.ReadyPdfCount, neighbour.IndexingPdfCount, neighbour.FailedPdfCount, neighbour.ChunkCount)
            .Should().Be((1, 0, 0, 7), "each gamebook counts the PDFs and the chunks of its own game");
    }

    /// <summary>
    /// #5288: the PDFs with no searchable index count by their state. A failed one is an error, one being uploaded is in
    /// progress, and one taken out of the search (#5289) is nothing. A <c>Ready</c> one — an empty index, an index being
    /// rewritten — is neither: nothing in its state is under way.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Issue", "5288")]
    public async Task GetGamebookEntriesAsync_APdfWithNoSearchableIndex_CountsByItsState(bool onAPrivateGame)
    {
        var ct = TestContext.Current.CancellationToken;
        var me = await SeedUserAsync("me");
        var gameId = await SeedGamebookAsync(me, onAPrivateGame, "HP-TEST Unindexed Gamebook");
        AddGamePdf(onAPrivateGame, gameId, me, "Failed", chunks: 0);
        AddGamePdf(onAPrivateGame, gameId, me, "Failed", chunks: 0, isActiveForRag: false);
        AddGamePdf(onAPrivateGame, gameId, me, "Uploading", chunks: 0);
        AddGamePdf(onAPrivateGame, gameId, me, "Ready", chunks: 0, KbIndex.CompletedStatus);
        AddGamePdf(onAPrivateGame, gameId, me, "Ready", chunks: 3, "processing");
        await _dbContext!.SaveChangesAsync(ct);
        _dbContext.ChangeTracker.Clear();

        var result = await new UserGamebookViewRepository(_dbContext).GetGamebookEntriesAsync(me, ct);

        var item = result.Should().ContainSingle().Subject;
        item.ReadyPdfCount.Should().Be(0, "no index here is searchable");
        item.IndexingPdfCount.Should().Be(1, "the upload; the Ready PDFs without a searchable index are not in progress");
        item.FailedPdfCount.Should().Be(1, "the active failed PDF; the one out of the search is not counted");
        item.ChunkCount.Should().Be(0, "the index being rewritten is not searched yet");
    }

    /// <summary>
    /// #5288: the card's status is also what opens <c>/library/{gameId}/play</c>, which skips the KB gate (#2917). A game
    /// whose only PDFs are <c>Ready</c> without a searchable index — the demo seed, a
    /// share-request copy made before #5279, an empty index: nothing will index them — counts none, so the card falls
    /// back to "ready" and stays playable, as before #5288. Counted as indexing, it would wait for an index that never
    /// comes (review of #5288).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Issue", "5288")]
    public async Task GetGamebookEntriesAsync_OnlyReadyPdfsWithoutASearchableIndex_CountNowhere(bool onAPrivateGame)
    {
        var ct = TestContext.Current.CancellationToken;
        var me = await SeedUserAsync("me");
        var gameId = await SeedGamebookAsync(me, onAPrivateGame, "HP-TEST Seeded Gamebook");
        AddGamePdf(onAPrivateGame, gameId, me, "Ready", chunks: 0);
        AddGamePdf(onAPrivateGame, gameId, me, "Ready", chunks: 0, KbIndex.CompletedStatus);
        await _dbContext!.SaveChangesAsync(ct);
        _dbContext.ChangeTracker.Clear();

        var result = await new UserGamebookViewRepository(_dbContext).GetGamebookEntriesAsync(me, ct);

        var item = result.Should().ContainSingle().Subject;
        (item.ReadyPdfCount, item.IndexingPdfCount, item.FailedPdfCount)
            .Should().Be((0, 0, 0), "no index will come for them: the card falls back to \"ready\", and /play opens");
    }

    /// <summary>
    /// #5288, decided in review: a <c>Ready</c> PDF without a searchable index does not hide a failed one. The card
    /// says "error", as for a game whose only PDF failed, and <c>/play</c> stays locked as it is for that game (#2917).
    /// Before #5288 the Ready PDF made the card "ready". Separating the playability from the KB status is a frontend
    /// change.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Issue", "5288")]
    public async Task GetGamebookEntriesAsync_AReadyPdfWithoutAnIndex_DoesNotHideAFailedOne(bool onAPrivateGame)
    {
        var ct = TestContext.Current.CancellationToken;
        var me = await SeedUserAsync("me");
        var gameId = await SeedGamebookAsync(me, onAPrivateGame, "HP-TEST Seeded And Failed Gamebook");
        AddGamePdf(onAPrivateGame, gameId, me, "Ready", chunks: 0);
        AddGamePdf(onAPrivateGame, gameId, me, "Failed", chunks: 0);
        await _dbContext!.SaveChangesAsync(ct);
        _dbContext.ChangeTracker.Clear();

        var result = await new UserGamebookViewRepository(_dbContext).GetGamebookEntriesAsync(me, ct);

        var item = result.Should().ContainSingle().Subject;
        (item.ReadyPdfCount, item.IndexingPdfCount, item.FailedPdfCount)
            .Should().Be((0, 0, 1), "only the failure counts: the card says \"error\", as with the failed PDF alone");
    }

    /// <summary>
    /// #5288 (#4244): a private PDF's chunks carry <c>PrivateGameId</c>; <c>text_chunks.GameId</c> is an FK to
    /// <c>shared_games</c> and stays null for them. Counting the private side by <c>GameId</c> gave every private
    /// gamebook 0 chunks.
    /// </summary>
    [Fact]
    [Trait("Issue", "5288")]
    public async Task GetGamebookEntriesAsync_OnAPrivateGame_CountsTheChunksOfItsIndex()
    {
        var ct = TestContext.Current.CancellationToken;
        var me = await SeedUserAsync("me");
        var privateGameId = await SeedGamebookAsync(me, onAPrivateGame: true, "HP-TEST Private Indexed Gamebook");
        AddPrivatePdf(privateGameId, me, "Ready", chunks: 3, KbIndex.CompletedStatus);
        await _dbContext!.SaveChangesAsync(ct);
        _dbContext.ChangeTracker.Clear();

        var result = await new UserGamebookViewRepository(_dbContext).GetGamebookEntriesAsync(me, ct);

        var item = result.Should().ContainSingle().Subject;
        item.GameId.Should().Be(privateGameId);
        item.ReadyPdfCount.Should().Be(1);
        item.ChunkCount.Should().Be(3, "the chunks of the private PDF's index, found by PrivateGameId");
    }

    private async Task<Guid> SeedUserAsync(string tag)
    {
        var id = Guid.NewGuid();
        _dbContext!.Users.Add(new UserEntity
        {
            Id = id,
            Email = $"gamebookview_{tag}_{id:N}@meepleai.test",
            DisplayName = "Gamebook View Test User",
            PasswordHash = "test-hash",
            Role = "user",
            Tier = "free",
            CreatedAt = DateTime.UtcNow,
        });
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return id;
    }

    /// <summary>
    /// A gamebook of <paramref name="userId"/>: a catalog game in their library with a campaign under way (the shared
    /// side lists it), or a private game of theirs in their library. Returns the game's id.
    /// </summary>
    private async Task<Guid> SeedGamebookAsync(Guid userId, bool onAPrivateGame, string title)
    {
        Guid gameId;
        if (onAPrivateGame)
        {
            gameId = Guid.NewGuid();
            _dbContext!.PrivateGames.Add(new PrivateGameEntity
            {
                Id = gameId,
                OwnerId = userId,
                Title = title,
                MinPlayers = 1,
                MaxPlayers = 4,
                Source = PrivateGameSource.Manual,
                CreatedAt = DateTime.UtcNow,
            });
        }
        else
        {
            gameId = await TestSessionHelper.SeedSharedGameAsync(_dbContext!, title);
            _dbContext!.GamebookCampaignSessions.Add(
                GamebookCampaignSession.Create(GameRef.Shared(gameId), userId, "Campaign"));
        }

        _dbContext.UserLibraryEntries.Add(new UserLibraryEntryEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            SharedGameId = onAPrivateGame ? null : gameId,
            PrivateGameId = onAPrivateGame ? gameId : null,
            CurrentState = (int)GameStateType.Owned,
            StateChangedAt = DateTime.UtcNow,
            AddedAt = DateTime.UtcNow,
        });
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return gameId;
    }

    /// <summary>A PDF of the gamebook's game: public on a catalog game, its owner's on a private one.</summary>
    private void AddGamePdf(
        bool onAPrivateGame,
        Guid gameId,
        Guid uploader,
        string state,
        int chunks,
        string? indexStatus = null,
        bool isActiveForRag = true)
    {
        if (onAPrivateGame)
        {
            AddPrivatePdf(gameId, uploader, state, chunks, indexStatus, isActiveForRag);
        }
        else
        {
            AddPdf(gameId, uploader, state, isPublic: true, chunks, indexStatus, isActiveForRag);
        }
    }

    /// <summary>A PDF of the catalog game <paramref name="gameId"/>.</summary>
    private void AddPdf(
        Guid gameId,
        Guid uploader,
        string state,
        bool isPublic,
        int chunks,
        string? indexStatus = null,
        bool isActiveForRag = true) =>
        AddPdfCore(gameId, privateGameId: null, uploader, state, isPublic, chunks, indexStatus, isActiveForRag);

    /// <summary>A PDF of the private game <paramref name="privateGameId"/>, private like its owner's uploads.</summary>
    private void AddPrivatePdf(
        Guid privateGameId,
        Guid owner,
        string state,
        int chunks,
        string? indexStatus = null,
        bool isActiveForRag = true) =>
        AddPdfCore(sharedGameId: null, privateGameId, owner, state, isPublic: false, chunks, indexStatus, isActiveForRag);

    /// <summary>
    /// A PDF with <paramref name="chunks"/> text chunks and, when <paramref name="indexStatus"/> is set, a vector_document
    /// of as many chunks. Both are written the way <c>IndexPdfCommandHandler</c> writes them: the shared game in
    /// <c>GameId</c> and <c>SharedGameId</c>, the private game in its own column (#4244 — <c>GameId</c> is an FK to
    /// <c>shared_games</c>, <c>PrivateGameId</c> one to <c>private_games</c>).
    /// </summary>
    private void AddPdfCore(
        Guid? sharedGameId,
        Guid? privateGameId,
        Guid uploader,
        string state,
        bool isPublic,
        int chunks,
        string? indexStatus,
        bool isActiveForRag)
    {
        var pdfId = Guid.NewGuid();
        _dbContext!.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = pdfId,
            SharedGameId = sharedGameId,
            PrivateGameId = privateGameId,
            UploadedByUserId = uploader,
            IsPublic = isPublic,
            IsActiveForRag = isActiveForRag,
            FileName = $"{state}.pdf",
            FilePath = $"/test/{pdfId:N}.pdf",
            FileSizeBytes = 1024,
            ContentType = "application/pdf",
            UploadedAt = DateTime.UtcNow,
            ProcessingState = state,
        });
        if (indexStatus is not null)
        {
            _dbContext.VectorDocuments.Add(new VectorDocumentEntity
            {
                Id = Guid.NewGuid(),
                GameId = sharedGameId,
                SharedGameId = sharedGameId,
                PrivateGameId = privateGameId,
                PdfDocumentId = pdfId,
                ChunkCount = chunks,
                TotalCharacters = chunks * 7,
                IndexingStatus = indexStatus,
                IndexedAt = DateTime.UtcNow,
                EmbeddingModel = "test-model",
                EmbeddingDimensions = 1024,
            });
        }

        for (var i = 0; i < chunks; i++)
        {
            _dbContext.TextChunks.Add(new TextChunkEntity
            {
                Id = Guid.NewGuid(),
                PdfDocumentId = pdfId,
                GameId = sharedGameId,
                SharedGameId = sharedGameId,
                PrivateGameId = privateGameId,
                Content = $"chunk {i}",
                ChunkIndex = i,
                CharacterCount = 7,
            });
        }
    }
}
