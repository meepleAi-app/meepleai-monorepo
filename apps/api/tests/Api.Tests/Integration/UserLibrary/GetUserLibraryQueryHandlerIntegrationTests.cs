using Api.BoundedContexts.SharedGameCatalog.Infrastructure.Repositories;
using Api.BoundedContexts.UserLibrary.Application.DTOs;
using Api.BoundedContexts.UserLibrary.Application.Queries;
using Api.BoundedContexts.UserLibrary.Domain.ValueObjects;
using Api.BoundedContexts.UserLibrary.Infrastructure.Persistence;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Entities.UserLibrary;
using Api.Services.Pdf;
using Api.SharedKernel.Application.Services;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Moq;
using Xunit;

namespace Api.Tests.Integration.UserLibrary;

/// <summary>
/// Integration tests for <see cref="GetUserLibraryQueryHandler"/> that exercise the
/// PostgreSQL-specific <c>EF.Functions.ILike</c> case-insensitive search filter.
///
/// Lives here (not next to the Unit class) because EF InMemory provider does not
/// translate <c>ILike</c>, so the search-filter scenario cannot run against InMemory.
///
/// Issue #2089 — Task 3.5: BE search param coverage for GamePicker unification.
/// </summary>
[Trait("Category", TestCategories.Integration)]
[Trait("BoundedContext", "UserLibrary")]
[Collection("Integration-GroupC")]
public class GetUserLibraryQueryHandlerIntegrationTests : IAsyncLifetime
{
    private readonly SharedTestcontainersFixture _fixture;
    private MeepleAiDbContext? _dbContext;
    private string? _connectionString;
    private readonly string _databaseName = $"test_getuserlibrary_ilike_{Guid.NewGuid():N}";
    private Guid _someoneElseId;

    public GetUserLibraryQueryHandlerIntegrationTests(SharedTestcontainersFixture fixture)
    {
        _fixture = fixture;
    }

    public async ValueTask InitializeAsync()
    {
        _connectionString = await _fixture.CreateIsolatedDatabaseAsync(_databaseName);
        await TestcontainersWaitHelpers.WaitForPostgresReadyAsync(_connectionString);
        _dbContext = await Api.Tests.Infrastructure.TestHelpers.CreateDbContextAndMigrateAsync(_connectionString);
    }

    public async ValueTask DisposeAsync()
    {
        if (_dbContext != null)
        {
            await _dbContext.DisposeAsync();
        }

        await _fixture.DropIsolatedDatabaseAsync(_databaseName);
    }

    [Fact]
    public async Task GetUserLibraryPaginated_WithSearchParam_ReturnsCaseInsensitiveMatches()
    {
        // Arrange
        var userId = await SeedUserAndLibraryAsync(new[] { "Wingspan", "Catan", "Wingspan: Oceania", "Pandemic" });

        var repository = new UserLibraryRepository(
            _dbContext!,
            Mock.Of<IDomainEventCollector>());

        // Act — Postgres provider translates EF.Functions.ILike to SQL ILIKE.
        // ILike is case-insensitive so "wingspan" matches both "Wingspan" and "Wingspan: Oceania".
        var (entries, total) = await repository.GetUserLibraryPaginatedAsync(
            userId,
            search: "wingspan",
            favoritesOnly: null,
            stateFilter: null,
            hasKb: null,
            sortBy: "addedAt",
            descending: true,
            page: 1,
            pageSize: 50,
            cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        total.Should().Be(2);
        entries.Should().HaveCount(2);
    }

    [Fact]
    public async Task GetUserLibraryPaginated_WithSearchParam_ReturnsPartialMatch()
    {
        // Arrange
        var userId = await SeedUserAndLibraryAsync(new[] { "Catan", "Catan: Cities & Knights", "Pandemic" });

        var repository = new UserLibraryRepository(
            _dbContext!,
            Mock.Of<IDomainEventCollector>());

        // Act — partial match "cat" should hit both Catan variants but NOT Pandemic
        var (entries, total) = await repository.GetUserLibraryPaginatedAsync(
            userId,
            search: "cat",
            favoritesOnly: null,
            stateFilter: null,
            hasKb: null,
            sortBy: "addedAt",
            descending: true,
            page: 1,
            pageSize: 50,
            cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        total.Should().Be(2);
        entries.Should().HaveCount(2);
    }

    [Fact]
    public async Task GetUserLibraryPaginated_WithSearchParam_NoMatch_ReturnsEmpty()
    {
        // Arrange
        var userId = await SeedUserAndLibraryAsync(new[] { "Catan", "Pandemic" });

        var repository = new UserLibraryRepository(
            _dbContext!,
            Mock.Of<IDomainEventCollector>());

        // Act
        var (entries, total) = await repository.GetUserLibraryPaginatedAsync(
            userId,
            search: "nonexistent",
            favoritesOnly: null,
            stateFilter: null,
            hasKb: null,
            sortBy: "addedAt",
            descending: true,
            page: 1,
            pageSize: 50,
            cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        total.Should().Be(0);
        entries.Should().BeEmpty();
    }

    [Fact]
    public async Task GetUserLibraryPaginated_WithNullSearch_ReturnsAllEntries()
    {
        // Arrange
        var userId = await SeedUserAndLibraryAsync(new[] { "Wingspan", "Catan", "Pandemic" });

        var repository = new UserLibraryRepository(
            _dbContext!,
            Mock.Of<IDomainEventCollector>());

        // Act — null search => no filter
        var (entries, total) = await repository.GetUserLibraryPaginatedAsync(
            userId,
            search: null,
            favoritesOnly: null,
            stateFilter: null,
            hasKb: null,
            sortBy: "addedAt",
            descending: true,
            page: 1,
            pageSize: 50,
            cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        total.Should().Be(3);
        entries.Should().HaveCount(3);
    }

    // === #4227, #5267: «ha una KB» in libreria ===
    // Un gioco ha una KB quando almeno un PDF del gioco condiviso ha un vector_document completato
    // con almeno un chunk: è ciò che la ricerca vettoriale trova. Lo stato del PDF non basta (un
    // PDF Ready senza indice, #5267) e non serve (un reindex rimette Pending e lascia l'indice).
    // Il filtro del repository e i conteggi dell'handler devono dire la stessa cosa.

    /// <summary>
    /// Un PDF del gioco. <c>IndexStatus</c> null = nessun vector_document. <c>Private</c> = PDF di un gioco privato.
    /// <c>BySomeoneElse</c> = caricato da un altro utente invece che da chi ha la libreria; <c>IsPublic</c> come la
    /// colonna (#5281).
    /// </summary>
    private sealed record KbPdf(
        string State, string? IndexStatus = null, int Chunks = 0, bool Private = false,
        bool BySomeoneElse = false, bool IsPublic = false);

    private static readonly (string Title, KbPdf[] Pdfs)[] KbLibrary =
    [
        ("Indexed", [new("Ready", "completed", 12)]),
        ("Indexed after a failure", [new("Failed"), new("Ready", "completed", 8)]),
        ("Reindexing", [new("Pending", "completed", 12)]),
        ("Ready without index", [new("Ready")]),
        ("Completed without chunks", [new("Ready", "completed", 0)]),
        ("Indexing", [new("Embedding", "processing", 12)]),
        ("Index failed", [new("Failed", "failed", 12)]),
        ("Private PDF only", [new("Ready", "completed", 12, Private: true)]),
        ("Two indexed, one without index", [new("Ready", "completed", 12), new("Ready", "completed", 5), new("Ready")]),
        // Stati che nessun percorso scrive più, e il maiuscolo: il PDF è fuori dalla pipeline.
        ("Legacy states", [new("indexed"), new("completed"), new("READY")]),
        ("No PDF", []),
    ];

    private static readonly string[] GamesWithKb =
        ["Indexed", "Indexed after a failure", "Reindexing", "Two indexed, one without index"];

    [Fact]
    public async Task GetUserLibraryPaginated_HasKbTrue_ReturnsOnlyGamesWithAnIndexedPdf()
    {
        var userId = await SeedKbLibraryAsync(KbLibrary);
        var repository = new UserLibraryRepository(_dbContext!, Mock.Of<IDomainEventCollector>());

        var (entries, total) = await repository.GetUserLibraryPaginatedAsync(
            userId, search: null, favoritesOnly: null, stateFilter: null, hasKb: true,
            sortBy: "addedAt", descending: true, page: 1, pageSize: 50,
            cancellationToken: TestContext.Current.CancellationToken);

        total.Should().Be(GamesWithKb.Length);
        TitlesOf(entries).Should().BeEquivalentTo(GamesWithKb);
    }

    [Fact]
    public async Task GetUserLibraryPaginated_HasKbFalse_ReturnsTheComplement()
    {
        var userId = await SeedKbLibraryAsync(KbLibrary);
        var repository = new UserLibraryRepository(_dbContext!, Mock.Of<IDomainEventCollector>());

        var (entries, total) = await repository.GetUserLibraryPaginatedAsync(
            userId, search: null, favoritesOnly: null, stateFilter: null, hasKb: false,
            sortBy: "addedAt", descending: true, page: 1, pageSize: 50,
            cancellationToken: TestContext.Current.CancellationToken);

        var withoutKb = KbLibrary.Select(g => g.Title).Except(GamesWithKb).ToArray();
        total.Should().Be(withoutKb.Length);
        TitlesOf(entries).Should().BeEquivalentTo(withoutKb);
    }

    [Fact]
    public async Task GetUserLibraryPaginated_HasKbTrue_CountsTheWholeLibrary_NotOnePage()
    {
        // Il motivo del filtro lato server: il totale e le pagine valgono per tutta la libreria,
        // non per la pagina che il client ha ricevuto.
        var userId = await SeedKbLibraryAsync(KbLibrary);
        var repository = new UserLibraryRepository(_dbContext!, Mock.Of<IDomainEventCollector>());

        var (entries, total) = await repository.GetUserLibraryPaginatedAsync(
            userId, search: null, favoritesOnly: null, stateFilter: null, hasKb: true,
            sortBy: "title", descending: false, page: 2, pageSize: 2,
            cancellationToken: TestContext.Current.CancellationToken);

        total.Should().Be(GamesWithKb.Length);
        TitlesOf(entries).Should().Equal("Reindexing", "Two indexed, one without index");
    }

    [Fact]
    public async Task GetUserLibrary_KbCounts_FollowTheIndex_AndAgreeWithTheFilter()
    {
        // #5267: il conteggio dei PDF indicizzati segue l'indice, il conteggio di quelli in
        // elaborazione segue lo stato del PDF. HasKb dell'handler e il filtro del repository
        // vanno d'accordo gioco per gioco.
        var userId = await SeedKbLibraryAsync(KbLibrary);
        var collector = Mock.Of<IDomainEventCollector>();
        var handler = new GetUserLibraryQueryHandler(
            new UserLibraryRepository(_dbContext!, collector),
            new SharedGameRepository(_dbContext!, collector),
            _dbContext!,
            Mock.Of<IBlobStorageService>());

        var result = await handler.Handle(
            new GetUserLibraryQuery(userId, PageSize: 50),
            TestContext.Current.CancellationToken);

        var byTitle = result.Items.ToDictionary(i => i.GameTitle);
        byTitle.Should().HaveCount(KbLibrary.Length);

        byTitle.Where(kv => kv.Value.HasKb).Select(kv => kv.Key)
            .Should().BeEquivalentTo(GamesWithKb, "HasKb must say what the hasKb filter says");

        // (indicizzati, in elaborazione, schede) per gioco
        Counts(byTitle["Indexed"]).Should().Be((1, 0, 1));
        Counts(byTitle["Indexed after a failure"]).Should().Be((1, 0, 2));
        Counts(byTitle["Reindexing"]).Should().Be((1, 1, 1), "a reindex keeps the index and is in progress");
        Counts(byTitle["Ready without index"]).Should().Be((0, 0, 1), "Ready is not an index (#5267)");
        Counts(byTitle["Completed without chunks"]).Should().Be((0, 0, 1));
        Counts(byTitle["Indexing"]).Should().Be((0, 1, 1));
        Counts(byTitle["Index failed"]).Should().Be((0, 0, 1));
        Counts(byTitle["Private PDF only"]).Should().Be((0, 0, 0), "a private game's PDF is not the shared game's");
        Counts(byTitle["Two indexed, one without index"]).Should().Be((2, 0, 3), "the count is exact, not a flag");
        Counts(byTitle["Legacy states"]).Should().Be((0, 0, 3), "legacy and upper-case finished states are not processing");
        Counts(byTitle["No PDF"]).Should().Be((0, 0, 0));

        static (int Indexed, int Processing, int Cards) Counts(UserLibraryEntryDto dto) =>
            (dto.KbIndexedCount, dto.KbProcessingCount, dto.KbCardCount);
    }

    // === #5281: «ha una KB» per chi ha la libreria ===
    // Un PDF conta nella libreria di un utente quando lui lo può leggere: pubblico, o caricato da lui
    // (PdfVisibility, ADR-101). Il PDF privato di un altro, indicizzato, in elaborazione o fallito, non dà
    // la KB al gioco e non entra in nessun conteggio; il mio PDF privato indicizzato sì.

    private static readonly (string Title, KbPdf[] Pdfs)[] VisibilityLibrary =
    [
        ("Their private, indexed", [new("Ready", "completed", 12, BySomeoneElse: true)]),
        ("Their private, processing", [new("Embedding", "processing", 12, BySomeoneElse: true)]),
        ("Their private, failed", [new("Failed", "failed", 12, BySomeoneElse: true)]),
        ("Their public, indexed", [new("Ready", "completed", 12, BySomeoneElse: true, IsPublic: true)]),
        ("My private, indexed", [new("Ready", "completed", 12)]),
        ("Public indexed, their private processing",
            [new("Ready", "completed", 12, BySomeoneElse: true, IsPublic: true), new("Embedding", "processing", 12, BySomeoneElse: true)]),
    ];

    private static readonly string[] GamesWithAVisibleKb =
        ["Their public, indexed", "My private, indexed", "Public indexed, their private processing"];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetUserLibraryPaginated_HasKb_ReadsOnlyThePdfsTheUserMayRead(bool hasKb)
    {
        var userId = await SeedKbLibraryAsync(VisibilityLibrary);
        var repository = new UserLibraryRepository(_dbContext!, Mock.Of<IDomainEventCollector>());

        var (entries, total) = await repository.GetUserLibraryPaginatedAsync(
            userId, search: null, favoritesOnly: null, stateFilter: null, hasKb: hasKb,
            sortBy: "addedAt", descending: true, page: 1, pageSize: 50,
            cancellationToken: TestContext.Current.CancellationToken);

        var expected = hasKb
            ? GamesWithAVisibleKb
            : VisibilityLibrary.Select(g => g.Title).Except(GamesWithAVisibleKb).ToArray();
        total.Should().Be(expected.Length);
        TitlesOf(entries).Should().BeEquivalentTo(expected, "another user's private PDF is not a KB in my library");
    }

    [Fact]
    public async Task GetUserLibrary_KbCounts_CountOnlyThePdfsTheUserMayRead()
    {
        var userId = await SeedKbLibraryAsync(VisibilityLibrary);
        var collector = Mock.Of<IDomainEventCollector>();
        var handler = new GetUserLibraryQueryHandler(
            new UserLibraryRepository(_dbContext!, collector),
            new SharedGameRepository(_dbContext!, collector),
            _dbContext!,
            Mock.Of<IBlobStorageService>());

        var result = await handler.Handle(
            new GetUserLibraryQuery(userId, PageSize: 50),
            TestContext.Current.CancellationToken);

        var byTitle = result.Items.ToDictionary(i => i.GameTitle);
        byTitle.Should().HaveCount(VisibilityLibrary.Length);
        byTitle.Where(kv => kv.Value.HasKb).Select(kv => kv.Key)
            .Should().BeEquivalentTo(GamesWithAVisibleKb, "HasKb must say what the hasKb filter says");

        // (indicizzati, in elaborazione, schede) per gioco
        Counts(byTitle["Their private, indexed"]).Should().Be((0, 0, 0), "another user's private PDF is not mine");
        Counts(byTitle["Their private, processing"]).Should().Be((0, 0, 0), "nor is it processing for me");
        Counts(byTitle["Their private, failed"]).Should().Be((0, 0, 0), "nor is it a card of mine");
        Counts(byTitle["Their public, indexed"]).Should().Be((1, 0, 1));
        Counts(byTitle["My private, indexed"]).Should().Be((1, 0, 1), "my own private PDF is mine");
        Counts(byTitle["Public indexed, their private processing"]).Should().Be((1, 0, 1));

        static (int Indexed, int Processing, int Cards) Counts(UserLibraryEntryDto dto) =>
            (dto.KbIndexedCount, dto.KbProcessingCount, dto.KbCardCount);
    }

    [Fact]
    public async Task TheSamePrivatePdf_IsAKbInItsUploadersLibrary_AndNotInMine()
    {
        var userId = await SeedKbLibraryAsync(VisibilityLibrary);
        var gameId = _dbContext!.SharedGames.Single(g => g.Title == "Their private, indexed").Id;
        _dbContext.UserLibraryEntries.Add(new UserLibraryEntryEntity
        {
            Id = Guid.NewGuid(),
            UserId = _someoneElseId,
            SharedGameId = gameId,
            CurrentState = (int)GameStateType.Owned,
            StateChangedAt = DateTime.UtcNow,
            AddedAt = DateTime.UtcNow,
        });
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        var repository = new UserLibraryRepository(_dbContext, Mock.Of<IDomainEventCollector>());

        var (theirs, _) = await repository.GetUserLibraryPaginatedAsync(
            _someoneElseId, search: null, favoritesOnly: null, stateFilter: null, hasKb: true,
            sortBy: "addedAt", descending: true, page: 1, pageSize: 50,
            cancellationToken: TestContext.Current.CancellationToken);
        var (mine, _) = await repository.GetUserLibraryPaginatedAsync(
            userId, search: null, favoritesOnly: null, stateFilter: null, hasKb: true,
            sortBy: "addedAt", descending: true, page: 1, pageSize: 50,
            cancellationToken: TestContext.Current.CancellationToken);

        theirs.Select(e => e.GameId).Should().Equal(gameId);
        mine.Select(e => e.GameId).Should().NotContain(gameId);
    }

    private IEnumerable<string> TitlesOf(IEnumerable<Api.BoundedContexts.UserLibrary.Domain.Entities.UserLibraryEntry> entries)
    {
        var ids = entries.Select(e => e.GameId).ToList();
        var titles = _dbContext!.SharedGames.Where(g => ids.Contains(g.Id)).ToDictionary(g => g.Id, g => g.Title);
        return ids.Select(id => titles[id]);
    }

    private async Task<Guid> SeedKbLibraryAsync((string Title, KbPdf[] Pdfs)[] games)
    {
        var userId = await SeedUserAndLibraryAsync(games.Select(g => g.Title).ToArray());
        _someoneElseId = await SeedUserAsync();
        var gameIdByTitle = _dbContext!.SharedGames
            .Where(g => g.CreatedBy == userId)
            .ToDictionary(g => g.Title, g => g.Id);

        foreach (var (title, pdfs) in games)
        {
            foreach (var pdf in pdfs)
            {
                var pdfId = Guid.NewGuid();
                var sharedGameId = gameIdByTitle[title];
                _dbContext.PdfDocuments.Add(new PdfDocumentEntity
                {
                    Id = pdfId,
                    SharedGameId = sharedGameId,
                    PrivateGameId = pdf.Private ? Guid.NewGuid() : null,
                    FileName = "rules.pdf",
                    FilePath = "/uploads/rules.pdf",
                    UploadedByUserId = pdf.BySomeoneElse ? _someoneElseId : userId,
                    IsPublic = pdf.IsPublic,
                    ProcessingState = pdf.State,
                });

                if (pdf.IndexStatus is null)
                {
                    continue;
                }

                // Come la riga che lascia IndexPdfCommandHandler (GameId e SharedGameId dal PDF),
                // con lo stato e i chunk del caso. PrivateGameId resta null: ha una chiave esterna
                // verso private_games, e il criterio legge il PrivateGameId del PDF.
                _dbContext.VectorDocuments.Add(new VectorDocumentEntity
                {
                    Id = Guid.NewGuid(),
                    GameId = sharedGameId,
                    SharedGameId = sharedGameId,
                    PdfDocumentId = pdfId,
                    IndexingStatus = pdf.IndexStatus,
                    ChunkCount = pdf.Chunks,
                    IndexedAt = pdf.IndexStatus == "completed" ? DateTime.UtcNow : null,
                });
            }
        }

        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        return userId;
    }

    /// <summary>Another user, who uploads PDFs on the games of the library (#5281).</summary>
    private async Task<Guid> SeedUserAsync()
    {
        var userId = Guid.NewGuid();
        _dbContext!.Users.Add(new UserEntity
        {
            Id = userId,
            Email = $"test_{Guid.NewGuid():N}@example.com",
            DisplayName = "Someone else",
            PasswordHash = "hashedpassword",
            Role = "User",
            Tier = "Free",
            CreatedAt = DateTime.UtcNow
        });
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        return userId;
    }

    private async Task<Guid> SeedUserAndLibraryAsync(string[] gameTitles)
    {
        var userId = Guid.NewGuid();
        _dbContext!.Users.Add(new UserEntity
        {
            Id = userId,
            Email = $"test_{Guid.NewGuid():N}@example.com",
            DisplayName = "Test User",
            PasswordHash = "hashedpassword",
            Role = "User",
            Tier = "Free",
            CreatedAt = DateTime.UtcNow
        });

        for (var i = 0; i < gameTitles.Length; i++)
        {
            var gameId = Guid.NewGuid();
            _dbContext.SharedGames.Add(new SharedGameEntity
            {
                Id = gameId,
                Title = gameTitles[i],
                YearPublished = 2020,
                MinPlayers = 2,
                MaxPlayers = 4,
                PlayingTimeMinutes = 60,
                MinAge = 10,
                ImageUrl = string.Empty,
                ThumbnailUrl = string.Empty,
                Description = string.Empty,
                CreatedBy = userId,
                CreatedAt = DateTime.UtcNow
            });

            _dbContext.UserLibraryEntries.Add(new UserLibraryEntryEntity
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                SharedGameId = gameId,
                CurrentState = (int)GameStateType.Owned,
                StateChangedAt = DateTime.UtcNow,
                AddedAt = DateTime.UtcNow.AddDays(-i)
            });
        }

        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        return userId;
    }
}
