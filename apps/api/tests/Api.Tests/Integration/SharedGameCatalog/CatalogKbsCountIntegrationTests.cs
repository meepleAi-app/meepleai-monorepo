using Api.BoundedContexts.GameManagement.Application.Queries;
using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.SharedGameCatalog.Application;
using Api.BoundedContexts.SharedGameCatalog.Application.Queries;
using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Infrastructure.Repositories;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Persistence;
using Api.Services.Pdf;
using Api.SharedKernel.Application;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.Integration.SharedGameCatalog;

/// <summary>
/// #5288: every number of knowledge bases the catalog shows is the rule of the <c>has_knowledge_base</c> flag (#5280) —
/// the game's PDFs that answer everyone: public (ADR-101), not tied to a private game, with a searchable index
/// (<c>KbIndex</c>: a completed vector_document with at least one chunk, of a PDF active for RAG), whatever the PDF's
/// processing state. One function, <c>KbIndex.PublicCatalogPdfs</c>.
/// </summary>
/// <remarks>
/// <para>
/// Before, each handler counted the completed vector_documents carrying the game's id (the search counted them in any
/// state): another user's private upload, an empty index or a PDF taken out of the search gave a catalog card a KB,
/// and an index written by the RAG import, which does not fill <c>vector_documents.shared_game_id</c>, gave none.
/// </para>
/// <para>
/// The same matrix runs through each handler. The projections nest the rule's subqueries inside a <c>Count</c>, which
/// only Postgres proves: the InMemory suites of the search skip their projection tests.
/// </para>
/// </remarks>
[Collection("Integration-GroupD")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "SharedGameCatalog")]
[Trait("Issue", "5288")]
public sealed class CatalogKbsCountIntegrationTests : IAsyncLifetime
{
    private readonly SharedTestcontainersFixture _fixture;
    private readonly string _databaseName = $"test_kbs_count_{Guid.NewGuid():N}";
    private MeepleAiDbContext _db = null!;
    private Guid _staff;
    private Guid _player;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The KBs each game of <see cref="SeedMatrixAsync"/> has for everyone.</summary>
    private static readonly Dictionary<string, int> ExpectedKbs = new()
    {
        ["two public, one private"] = 2,
        ["only private uploads"] = 0,
        ["empty index"] = 0,
        ["index still processing"] = 0,
        ["failed index"] = 0,
        ["taken out of the search"] = 0,
        ["tied to a private game"] = 0,
        ["ready, no index"] = 0,
        ["reindex in the queue"] = 1,
        ["failed reindex, index kept"] = 1,
        ["imported index"] = 1,
        ["no pdf"] = 0,
        ["indexed long ago"] = 1,
        ["two public, indexed long ago"] = 2,
        ["one new, one old"] = 2,
        ["uploads in progress"] = 0,
        ["re-embedded this week"] = 1,
        ["two public, reindexed this week"] = 2,
    };

    /// <summary>
    /// The KBs of <see cref="SeedMatrixAsync"/> first indexed in the last week, for everyone. #5324: a reindex, a retry
    /// or a re-embedding of this week does not make an old KB new.
    /// </summary>
    private static readonly Dictionary<string, int> ExpectedNewKbs = new()
    {
        ["two public, one private"] = 2,
        ["only private uploads"] = 0,
        ["empty index"] = 0,
        ["index still processing"] = 0,
        ["failed index"] = 0,
        ["taken out of the search"] = 0,
        ["tied to a private game"] = 0,
        ["ready, no index"] = 0,
        ["reindex in the queue"] = 1,
        ["failed reindex, index kept"] = 1,
        ["imported index"] = 1,
        ["no pdf"] = 0,
        ["indexed long ago"] = 0,
        ["two public, indexed long ago"] = 0,
        ["one new, one old"] = 1,
        ["uploads in progress"] = 0,
        ["re-embedded this week"] = 0,
        ["two public, reindexed this week"] = 0,
    };

    /// <summary>The uploads of <see cref="SeedMatrixAsync"/> still on their way to a KB, for everyone (kb-status).</summary>
    private static readonly Dictionary<string, int> ExpectedProcessing =
        ExpectedKbs.Keys.ToDictionary(title => title, title => title == "uploads in progress" ? 1 : 0);

    public CatalogKbsCountIntegrationTests(SharedTestcontainersFixture fixture) => _fixture = fixture;

    public async ValueTask InitializeAsync()
    {
        var connectionString = await _fixture.CreateIsolatedDatabaseAsync(_databaseName);
        _db = _fixture.CreateDbContext(connectionString);
        await _db.Database.MigrateAsync(Ct);

        _staff = Guid.NewGuid();
        _player = Guid.NewGuid();
        _db.Users.AddRange(
            new UserEntity { Id = _staff, Email = $"staff-{_staff:N}@test.local", CreatedAt = DateTime.UtcNow },
            new UserEntity { Id = _player, Email = $"player-{_player:N}@test.local", CreatedAt = DateTime.UtcNow });
        await _db.SaveChangesAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _fixture.DropIsolatedDatabaseAsync(_databaseName);
    }

    [Fact]
    public async Task Search_CountsThePdfsThatAnswerEveryone()
    {
        await SeedMatrixAsync();

        var page = await SearchHandler().Handle(Search(), Ct);

        page.Items.ToDictionary(g => g.Title, g => g.KbsCount).Should().BeEquivalentTo(ExpectedKbs);
    }

    [Fact]
    public async Task Search_NewThisWeek_CountsOnlyTheNewKbsOfEveryone()
    {
        await SeedMatrixAsync();

        var page = await SearchHandler().Handle(Search(), Ct);
        page.Items.ToDictionary(g => g.Title, g => g.NewThisWeekCount).Should().BeEquivalentTo(ExpectedNewKbs);

        // The «new» chip filters on the same sum (threshold 2): two private uploads of the week do not make a game new.
        var news = await SearchHandler().Handle(Search() with { IsNew = true }, Ct);
        news.Items.Select(g => g.Title).Should().BeEquivalentTo(
            ExpectedNewKbs.Where(e => e.Value >= 2).Select(e => e.Key));
        // And «not new» is the rest: the same sum, on the other side of the threshold.
        var notNew = await SearchHandler().Handle(Search() with { IsNew = false }, Ct);
        notNew.Items.Select(g => g.Title).Should().BeEquivalentTo(
            ExpectedNewKbs.Where(e => e.Value < 2).Select(e => e.Key));
    }

    [Fact]
    [Trait("Issue", "5324")]
    public async Task Search_SortNew_OrdersByTheKbsFirstIndexedThisWeek()
    {
        // No test covered the «New» order. It sorts on NewThisWeekCount, then the newest game first: a game whose KBs
        // were only reindexed this week has no new KB, and goes with the games that have none.
        var games = await SeedMatrixAsync();
        var created = games.Keys.ToList();

        var page = await SearchHandler().Handle(Search() with { SortBy = "New", SortDescending = true }, Ct);

        page.Items.Select(g => g.Title).Should().Equal(
            created.OrderByDescending(title => ExpectedNewKbs[title]).ThenByDescending(created.IndexOf));
    }

    [Fact]
    public async Task Search_KbsCount_AgreesWithTheCatalogFlag()
    {
        var games = await SeedMatrixAsync();
        var projection = new CatalogKbFlagProjection(_db, Mock.Of<ISharedGameCacheInvalidator>(), TimeProvider.System);
        foreach (var game in games.Values)
            await projection.RecomputeAsync(game, Ct);

        var page = await SearchHandler().Handle(Search(), Ct);

        page.Items.Should().OnlyContain(g => (g.KbsCount > 0) == g.HasKnowledgeBase);
        var aiReady = await SearchHandler().Handle(Search() with { HasKnowledgeBase = true }, Ct);
        aiReady.Items.Select(g => g.Title).Should().BeEquivalentTo(ExpectedKbs.Where(e => e.Value > 0).Select(e => e.Key));
    }

    [Fact]
    public async Task Detail_CountsAndListsThePdfsThatAnswerEveryone()
    {
        var games = await SeedMatrixAsync();
        var handler = new GetSharedGameByIdQueryHandler(
            new SharedGameRepository(_db, Mock.Of<IDomainEventCollector>()),
            _db,
            Mock.Of<IBlobStorageService>(),
            CreateHybridCache(),
            new ConfigurationBuilder().Build(),
            NullLogger<GetSharedGameByIdQueryHandler>.Instance);

        var kbs = new Dictionary<string, int>();
        var listed = new Dictionary<string, int>();
        var hasKb = new Dictionary<string, bool>();
        var isNew = new Dictionary<string, bool>();
        foreach (var (title, id) in games)
        {
            var detail = (await handler.Handle(new GetSharedGameByIdQuery(id), Ct))!;
            kbs[title] = detail.KbsCount;
            listed[title] = detail.Kbs?.Count ?? 0;
            hasKb[title] = detail.HasKnowledgeBase;
            isNew[title] = detail.IsNew;
        }

        kbs.Should().BeEquivalentTo(ExpectedKbs);
        listed.Should().BeEquivalentTo(ExpectedKbs, "the Knowledge tab lists the KBs it counts, and no one else's upload");
        hasKb.Should().BeEquivalentTo(ExpectedKbs.ToDictionary(e => e.Key, e => e.Value > 0));
        isNew.Should().BeEquivalentTo(ExpectedNewKbs.ToDictionary(e => e.Key, e => e.Value >= 2));
    }

    [Fact]
    public async Task AdminLists_CountThePdfsThatAnswerEveryone()
    {
        await SeedMatrixAsync();
        var titles = TitleResolver();

        var all = await new GetAllSharedGamesQueryHandler(
                _db, Mock.Of<IBlobStorageService>(), NullLogger<GetAllSharedGamesQueryHandler>.Instance, titles)
            .Handle(new GetAllSharedGamesQuery(GameStatus.Published, PageNumber: 1, PageSize: 100), Ct);
        var filtered = await new GetFilteredSharedGamesQueryHandler(
                _db, Mock.Of<IBlobStorageService>(), NullLogger<GetFilteredSharedGamesQueryHandler>.Instance, titles)
            .Handle(new GetFilteredSharedGamesQuery(GameStatus.Published, PageNumber: 1, PageSize: 100), Ct);

        all.Items.ToDictionary(g => g.Title, g => g.KbsCount).Should().BeEquivalentTo(ExpectedKbs);
        filtered.Items.ToDictionary(g => g.Title, g => g.KbsCount).Should().BeEquivalentTo(ExpectedKbs);
    }

    [Fact]
    public async Task GameDetails_CountThePdfsThatAnswerEveryone()
    {
        var games = await SeedMatrixAsync();
        var coreData = new Mock<IGameCoreDataProvider>();
        coreData.Setup(p => p.GetCoreDataAsync(It.IsAny<GameRef>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GameCoreData.Create("Any", 2024, 1, 4, 60, 10));
        var sessions = new Mock<IGameSessionRepository>();
        sessions.Setup(r => r.FindByGameIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GameSession>());
        var handler = new GetGameDetailsQueryHandler(coreData.Object, sessions.Object, _db);

        var kbs = new Dictionary<string, int>();
        foreach (var (title, id) in games)
            kbs[title] = (await handler.Handle(new GetGameDetailsQuery(id), Ct))!.KbsCount;

        kbs.Should().BeEquivalentTo(ExpectedKbs);
    }

    [Fact]
    public async Task KbStatus_HasAKb_WhenAPdfAnswersEveryone()
    {
        var games = await SeedMatrixAsync();
        var handler = new GetSharedGameKbStatusQueryHandler(_db);

        var indexed = new Dictionary<string, int>();
        var hasKb = new Dictionary<string, bool>();
        var processing = new Dictionary<string, int>();
        foreach (var (title, id) in games)
        {
            var status = await handler.Handle(new GetSharedGameKbStatusQuery(id), Ct);
            indexed[title] = status.IndexedCount;
            hasKb[title] = status.HasKb;
            processing[title] = status.ProcessingCount;
        }

        indexed.Should().BeEquivalentTo(ExpectedKbs);
        hasKb.Should().BeEquivalentTo(ExpectedKbs.ToDictionary(e => e.Key, e => e.Value > 0));
        // The answer takes no user, so it is the same for everyone: a KB on its way is a public upload, not another
        // user's private one, nor one tied to a private game (review of #5288).
        processing.Should().BeEquivalentTo(ExpectedProcessing);
    }

    // --- Seed ------------------------------------------------------------------------------------------------------------

    /// <summary>One published game per case, by title. Unless a case says otherwise, an index settled an hour ago.</summary>
    private async Task<Dictionary<string, Guid>> SeedMatrixAsync()
    {
        var games = new Dictionary<string, Guid>();
        async Task<Guid> Game(string title) => games[title] = await AddGameAsync(title);

        var a = await Game("two public, one private");
        await AddPdfAsync(a, isPublic: true);
        await AddPdfAsync(a, isPublic: true);
        await AddPdfAsync(a, isPublic: false);

        var b = await Game("only private uploads");
        await AddPdfAsync(b, isPublic: false);
        await AddPdfAsync(b, isPublic: false);

        await AddPdfAsync(await Game("empty index"), isPublic: true, chunks: 0);
        await AddPdfAsync(await Game("index still processing"), isPublic: true, indexStatus: "processing");
        await AddPdfAsync(await Game("failed index"), isPublic: true, indexStatus: "failed", processingState: "Failed");
        await AddPdfAsync(await Game("taken out of the search"), isPublic: true, isActiveForRag: false);
        await AddPdfAsync(await Game("tied to a private game"), isPublic: true, privateGameId: Guid.NewGuid());
        await AddPdfAsync(await Game("ready, no index"), isPublic: true, indexStatus: null);
        await AddPdfAsync(await Game("reindex in the queue"), isPublic: true, processingState: "Pending");
        await AddPdfAsync(await Game("failed reindex, index kept"), isPublic: true, processingState: "Failed");
        await AddPdfAsync(await Game("imported index"), isPublic: true, indexCarriesTheGame: false);
        await Game("no pdf");
        await AddPdfAsync(await Game("indexed long ago"), isPublic: true, indexedAt: DateTime.UtcNow.AddDays(-30));

        // «New» is a threshold of two: these cross it, so the 7-day window and the index of each PDF are seen.
        var c = await Game("two public, indexed long ago");
        await AddPdfAsync(c, isPublic: true, indexedAt: DateTime.UtcNow.AddDays(-30));
        await AddPdfAsync(c, isPublic: true, indexedAt: DateTime.UtcNow.AddDays(-30));

        var d = await Game("one new, one old");
        await AddPdfAsync(d, isPublic: true);
        await AddPdfAsync(d, isPublic: true, indexedAt: DateTime.UtcNow.AddDays(-30));

        // First ingests in flight: no index yet.
        var e = await Game("uploads in progress");
        await AddPdfAsync(e, isPublic: true, indexStatus: null, processingState: "Extracting");
        await AddPdfAsync(e, isPublic: false, indexStatus: null, processingState: "Extracting");
        await AddPdfAsync(e, isPublic: true, indexStatus: null, processingState: "Extracting", privateGameId: Guid.NewGuid());

        // #5324: written again this week (IndexedAt), first indexed a month ago (FirstIndexedAt). Two of them would
        // cross the threshold of «new» if the last write counted.
        await AddPdfAsync(await Game("re-embedded this week"), isPublic: true, firstIndexedAt: DateTime.UtcNow.AddDays(-30));
        var f = await Game("two public, reindexed this week");
        await AddPdfAsync(f, isPublic: true, firstIndexedAt: DateTime.UtcNow.AddDays(-30));
        await AddPdfAsync(f, isPublic: true, firstIndexedAt: DateTime.UtcNow.AddDays(-30));

        return games;
    }

    private async Task<Guid> AddGameAsync(string title)
    {
        var id = Guid.NewGuid();
        _db.SharedGames.Add(new SharedGameEntity
        {
            Id = id,
            Title = title,
            YearPublished = 2024,
            Description = string.Empty,
            ImageUrl = string.Empty,
            ThumbnailUrl = string.Empty,
            MinPlayers = 1,
            MaxPlayers = 4,
            PlayingTimeMinutes = 60,
            MinAge = 10,
            Status = (int)GameStatus.Published,
            CreatedBy = _staff,
            CreatedAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync(Ct);
        return id;
    }

    /// <summary>A PDF of <paramref name="game"/>, by default Ready with a searchable index of three chunks.</summary>
    /// <param name="isPublic">A staff upload (public) or a player's own (not public).</param>
    /// <param name="indexStatus">The vector_document's status; <c>null</c> for no vector_document.</param>
    /// <param name="firstIndexedAt">The first completion of the index (#5324), when it is older than its last one.</param>
    /// <param name="indexCarriesTheGame">
    /// <c>false</c> for an index written by the RAG import, which sets <c>vector_documents.game_id</c> and not
    /// <c>shared_game_id</c>: the PDF says which game it is.
    /// </param>
    private async Task AddPdfAsync(
        Guid game,
        bool isPublic,
        string? indexStatus = KbIndex.CompletedStatus,
        int chunks = 3,
        string processingState = "Ready",
        Guid? privateGameId = null,
        bool isActiveForRag = true,
        bool indexCarriesTheGame = true,
        DateTime? indexedAt = null,
        DateTime? firstIndexedAt = null)
    {
        var pdfId = Guid.NewGuid();
        _db.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = pdfId,
            FileName = $"rules-{pdfId:N}.pdf",
            FilePath = $"/tmp/rules-{pdfId:N}.pdf",
            FileSizeBytes = 2048,
            ContentType = "application/pdf",
            UploadedByUserId = isPublic ? _staff : _player,
            UploadedAt = DateTime.UtcNow.AddDays(-40),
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
                GameId = game,
                SharedGameId = indexCarriesTheGame ? game : null,
                ChunkCount = chunks,
                TotalCharacters = chunks * 100,
                IndexingStatus = indexStatus,
                IndexedAt = indexedAt ?? DateTime.UtcNow.AddHours(-1),
                // #5324: unless a case says otherwise, the index was written once, so its first date is its last.
                FirstIndexedAt = firstIndexedAt ?? indexedAt ?? DateTime.UtcNow.AddHours(-1),
                EmbeddingModel = "test-model",
                EmbeddingDimensions = 768,
            });
        }
        await _db.SaveChangesAsync(Ct);
    }

    // --- Handlers --------------------------------------------------------------------------------------------------------

    private SearchSharedGamesQueryHandler SearchHandler() => new(
        _db,
        Mock.Of<IBlobStorageService>(),
        CreateHybridCache(),
        new ConfigurationBuilder().Build(),
        NullLogger<SearchSharedGamesQueryHandler>.Instance,
        TitleResolver());

    private static SearchSharedGamesQuery Search() => new(
        SearchTerm: null,
        CategoryIds: null,
        MechanicIds: null,
        MinPlayers: null,
        MaxPlayers: null,
        MaxPlayingTime: null,
        MinComplexity: null,
        MaxComplexity: null,
        Status: null,
        PageNumber: 1,
        PageSize: 100);

    private static IGameTitleResolver TitleResolver()
    {
        var resolver = new Mock<IGameTitleResolver>();
        resolver
            .Setup(r => r.EnrichAsync(It.IsAny<IReadOnlyList<SharedGameDto>>(), It.IsAny<CancellationToken>()))
            .Returns<IReadOnlyList<SharedGameDto>, CancellationToken>((games, _) => Task.FromResult(games));
        return resolver.Object;
    }

    private static HybridCache CreateHybridCache()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IMemoryCache, MemoryCache>();
        services.AddSingleton<IDistributedCache>(new MemoryDistributedCache(
            Microsoft.Extensions.Options.Options.Create(new MemoryDistributedCacheOptions())));
        services.AddHybridCache();
        return services.BuildServiceProvider().GetRequiredService<HybridCache>();
    }
}
