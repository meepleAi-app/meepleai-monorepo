using Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;
using Api.BoundedContexts.KnowledgeBase.Application.Queries.GetRulesReadyGameIds;
using Api.BoundedContexts.UserLibrary.Application.Queries.GetLibraryHome;
using Api.BoundedContexts.UserLibrary.Domain.Enums;
using Api.Infrastructure;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Entities.UserLibrary;
using Api.Services.Pdf;
using Api.SharedKernel.Domain.Covers;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using MediatR;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.UserLibrary.Application.Queries.GetLibraryHome;

/// <summary>
/// #5464: la lettura della home della libreria. I giochi (catalogo e privati) si leggono dal database; «regole
/// pronte» e «attività di gioco» vengono da altri due contesti, quindi da <see cref="IMediator"/>, una <c>Send</c>
/// ciascuna con tutti gli id. Il mediator qui è un doppio: dice cosa risponderebbero i due contesti, e la verifica sta
/// su cosa il gestore chiede e su come ne mette insieme le risposte.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "UserLibrary")]
[Trait("Issue", "5464")]
public sealed class GetLibraryHomeQueryHandlerTests : IDisposable
{
    private const string Role = "User";

    private static readonly Guid UserId = Guid.NewGuid();

    private readonly MeepleAiDbContext _db = TestDbContextFactory.CreateInMemoryDbContext();
    private readonly Mock<IMediator> _mediator = new();
    private readonly Mock<IBlobStorageService> _blobStorage = new();
    private readonly GetLibraryHomeQueryHandler _sut;

    public GetLibraryHomeQueryHandlerTests()
    {
        // Senza una risposta dei due contesti nessun gioco ha regole pronte né partite.
        ReturnRulesReady();
        ReturnActivity();
        _sut = new GetLibraryHomeQueryHandler(_db, _blobStorage.Object, _mediator.Object);
    }

    public void Dispose() => _db.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Lists_the_callers_catalog_and_private_games_only()
    {
        var azul = await SeedCatalogGameAsync("Azul");
        await SeedLibraryEntryAsync(azul, UserId);
        var prototype = await SeedPrivateGameAsync("Il prototipo", UserId);

        var otherUser = Guid.NewGuid();
        var notInMyLibrary = await SeedCatalogGameAsync("Wingspan");
        await SeedLibraryEntryAsync(notInMyLibrary, otherUser);
        await SeedPrivateGameAsync("Il prototipo di un altro", otherUser);
        var withdrawn = await SeedCatalogGameAsync("Ritirato", game => game.IsDeleted = true);
        // La voce c'è anche sul gioco cancellato: a tenerlo fuori dev'essere la cancellazione, non la voce che manca.
        await SeedLibraryEntryAsync(withdrawn, UserId);

        var home = await _sut.Handle(new GetLibraryHomeQuery(UserId, Role), Ct);

        home.Games.Select(g => (g.GameId, g.IsPrivate, g.Title))
            .Should().BeEquivalentTo(new[]
            {
                (azul, false, "Azul"),
                (prototype, true, "Il prototipo"),
            });
    }

    [Fact]
    public async Task Private_game_is_terracotta_with_its_own_image()
    {
        const string Image = "https://images.example.test/prototipo.png";
        const string Thumbnail = "https://images.example.test/prototipo-thumb.png";
        var withImage = await SeedPrivateGameAsync("Con l'immagine", UserId, imageUrl: Image, thumbnailUrl: Thumbnail);
        var thumbnailOnly = await SeedPrivateGameAsync("Solo la miniatura", UserId, imageUrl: null, thumbnailUrl: Thumbnail);

        var home = await _sut.Handle(new GetLibraryHomeQuery(UserId, Role), Ct);

        home.Games.Should().OnlyContain(g => g.Tint == GameTint.Terracotta);
        home.Games.Single(g => g.GameId == withImage).CoverUrl.Should().Be(Image);
        home.Games.Single(g => g.GameId == thumbnailOnly).CoverUrl.Should().Be(Thumbnail);
    }

    [Fact]
    public async Task Catalog_game_carries_its_effective_tint()
    {
        var gameId = await SeedCatalogGameAsync("Carcassonne", game =>
        {
            game.TintOverride = GameTint.Bosco;
            game.TintAuto = GameTint.Notte;
        });
        await SeedLibraryEntryAsync(gameId, UserId);

        var home = await _sut.Handle(new GetLibraryHomeQuery(UserId, Role), Ct);

        home.Games.Should().ContainSingle().Which.Tint.Should().Be(GameTint.Bosco);
    }

    /// <summary>
    /// La copertina di un gioco del catalogo è quella della card per questo utente: la sua (L3) vince su quella del
    /// PDF, quindi il gestore ha passato al risolutore la voce di libreria del chiamante, e le caratteristiche del
    /// gioco sono quelle del catalogo.
    /// </summary>
    [Fact]
    public async Task Catalog_game_carries_the_callers_card_cover_and_the_players()
    {
        const string PersonalCover = "https://storage.example.test/personale";
        var gameId = await SeedCatalogGameAsync("Carcassonne", game =>
        {
            game.PdfCoverR2Key = $"pdf-covers/{game.Id:N}";
            game.MinPlayers = 2;
            game.MaxPlayers = 5;
        });
        var personalKey = $"user-covers/{UserId:N}/{gameId:N}";
        await SeedLibraryEntryAsync(gameId, UserId, customCoverR2Key: personalKey);
        _blobStorage
            .Setup(b => b.GetPresignedUrlForRawKeyAsync(It.Is<string>(key => key.Contains(personalKey)), It.IsAny<int?>()))
            .ReturnsAsync(PersonalCover);

        var home = await _sut.Handle(new GetLibraryHomeQuery(UserId, Role), Ct);

        var game = home.Games.Should().ContainSingle().Subject;
        game.CoverUrl.Should().Be(PersonalCover);
        game.MinPlayers.Should().Be(2);
        game.MaxPlayers.Should().Be(5);
    }

    [Fact]
    public async Task Rules_ready_and_activity_come_from_the_two_queries()
    {
        var a = await SeedCatalogGameAsync("Azul");
        var b = await SeedCatalogGameAsync("Brass");
        var c = await SeedPrivateGameAsync("Il prototipo", UserId);
        await SeedLibraryEntryAsync(a, UserId);
        await SeedLibraryEntryAsync(b, UserId);
        var completedAt = new DateTime(2026, 12, 14, 21, 30, 0, DateTimeKind.Utc);
        ReturnRulesReady(a);
        ReturnActivity(
            new GamePlayActivityDto(a, PrivateGameId: null, completedAt, HasUnfinished: false),
            new GamePlayActivityDto(b, PrivateGameId: null, LastCompletedAt: null, HasUnfinished: true));

        var home = await _sut.Handle(new GetLibraryHomeQuery(UserId, Role), Ct);

        var gameA = home.Games.Single(g => g.GameId == a);
        gameA.RulesReady.Should().BeTrue();
        gameA.LastCompletedAt.Should().Be(completedAt);
        gameA.InProgress.Should().BeFalse();

        var gameB = home.Games.Single(g => g.GameId == b);
        gameB.InProgress.Should().BeTrue();
        gameB.RulesReady.Should().BeFalse();
        gameB.LastCompletedAt.Should().BeNull();

        var gameC = home.Games.Single(g => g.GameId == c);
        gameC.RulesReady.Should().BeFalse();
        gameC.LastCompletedAt.Should().BeNull();
        gameC.InProgress.Should().BeFalse();
    }

    /// <summary>
    /// L'attività di un gioco privato sta sotto <c>PrivateGameId</c>, quella di un gioco del catalogo sotto
    /// <c>GameId</c>: ognuna si legge con l'id del suo tipo.
    /// </summary>
    [Fact]
    public async Task Activity_of_a_private_game_is_read_by_its_private_id()
    {
        var catalog = await SeedCatalogGameAsync("Azul");
        await SeedLibraryEntryAsync(catalog, UserId);
        var prototype = await SeedPrivateGameAsync("Il prototipo", UserId);
        var completedAt = new DateTime(2026, 12, 14, 21, 30, 0, DateTimeKind.Utc);
        ReturnRulesReady(prototype);
        ReturnActivity(new GamePlayActivityDto(GameId: null, prototype, completedAt, HasUnfinished: true));

        var home = await _sut.Handle(new GetLibraryHomeQuery(UserId, Role), Ct);

        var game = home.Games.Single(g => g.GameId == prototype);
        game.RulesReady.Should().BeTrue();
        game.LastCompletedAt.Should().Be(completedAt);
        game.InProgress.Should().BeTrue();
        var azul = home.Games.Single(g => g.GameId == catalog);
        azul.LastCompletedAt.Should().BeNull();
        azul.InProgress.Should().BeFalse();
    }

    [Fact]
    public async Task Asks_each_query_once_with_every_id()
    {
        var azul = await SeedCatalogGameAsync("Azul");
        var brass = await SeedCatalogGameAsync("Brass");
        await SeedLibraryEntryAsync(azul, UserId);
        await SeedLibraryEntryAsync(brass, UserId);
        var prototype = await SeedPrivateGameAsync("Il prototipo", UserId);

        await _sut.Handle(new GetLibraryHomeQuery(UserId, Role), Ct);

        _mediator.Verify(
            m => m.Send(
                It.Is<GetRulesReadyGameIdsQuery>(q =>
                    q.UserId == UserId
                    && q.UserRole == Role
                    && q.SharedGameIds.Count == 2
                    && q.SharedGameIds.Contains(azul)
                    && q.SharedGameIds.Contains(brass)
                    && q.PrivateGameIds.Count == 1
                    && q.PrivateGameIds.Contains(prototype)),
                It.IsAny<CancellationToken>()),
            Times.Once);
        _mediator.Verify(
            m => m.Send(
                It.Is<GetMyPlayActivityByGameQuery>(q => q.UserId == UserId),
                It.IsAny<CancellationToken>()),
            Times.Once);
        _mediator.VerifyNoOtherCalls();
    }

    // ─── Helpers ───────────────────────────────────────────────────────────────

    private void ReturnRulesReady(params Guid[] gameIds) =>
        _mediator
            .Setup(m => m.Send(It.IsAny<GetRulesReadyGameIdsQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlySet<Guid>)gameIds.ToHashSet());

    private void ReturnActivity(params GamePlayActivityDto[] rows) =>
        _mediator
            .Setup(m => m.Send(It.IsAny<GetMyPlayActivityByGameQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<GamePlayActivityDto>)rows.ToList());

    private async Task<Guid> SeedCatalogGameAsync(string title, Action<SharedGameEntity>? configure = null)
    {
        var game = new SharedGameEntity
        {
            Id = Guid.NewGuid(),
            Title = title,
            Description = "Unit test game",
            ImageUrl = string.Empty,
            ThumbnailUrl = string.Empty,
            YearPublished = 2024,
            MinPlayers = 2,
            MaxPlayers = 4,
            PlayingTimeMinutes = 45,
            MinAge = 8,
            Status = 1,
            CreatedBy = Guid.NewGuid(),
            CreatedAt = DateTime.UtcNow,
        };
        configure?.Invoke(game);
        _db.SharedGames.Add(game);
        await _db.SaveChangesAsync(Ct);
        return game.Id;
    }

    private async Task SeedLibraryEntryAsync(Guid sharedGameId, Guid userId, string? customCoverR2Key = null)
    {
        _db.UserLibraryEntries.Add(new UserLibraryEntryEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            SharedGameId = sharedGameId,
            AddedAt = DateTime.UtcNow,
            CustomCoverR2Key = customCoverR2Key,
        });
        await _db.SaveChangesAsync(Ct);
    }

    private async Task<Guid> SeedPrivateGameAsync(
        string title, Guid ownerId, string? imageUrl = null, string? thumbnailUrl = null)
    {
        var game = new PrivateGameEntity
        {
            Id = Guid.NewGuid(),
            OwnerId = ownerId,
            Title = title,
            MinPlayers = 1,
            MaxPlayers = 4,
            Source = PrivateGameSource.Manual,
            ImageUrl = imageUrl,
            ThumbnailUrl = thumbnailUrl,
        };
        _db.PrivateGames.Add(game);
        await _db.SaveChangesAsync(Ct);
        return game.Id;
    }
}
