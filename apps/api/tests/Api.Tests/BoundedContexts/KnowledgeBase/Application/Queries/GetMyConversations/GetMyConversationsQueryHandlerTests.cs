using Api.BoundedContexts.KnowledgeBase.Application.Queries.GetMyConversations;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.Infrastructure;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Entities.UserLibrary;
using Api.Services.Pdf;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Queries.GetMyConversations;

/// <summary>
/// #5400: «Le tue conversazioni» legge le righe dal repository e poi, in blocco, i giochi e le voci di libreria del
/// chiamante. Fra le due letture il gioco può uscire dalla libreria: la riga allora non si può più riaprire nella chat
/// del gioco (la rotta manda un gioco del catalogo fuori dalla libreria a <c>/games/{id}</c>), e il gestore la salta,
/// come salta quella di un gioco cancellato nello stesso intervallo.
/// </summary>
/// <remarks>
/// Il filtro vero sta nella query del repository (<c>MyConversationsEndpointTests</c>); qui il repository è un doppio
/// che restituisce la riga come se l'avesse letta prima della rimozione.
/// </remarks>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5400")]
public sealed class GetMyConversationsQueryHandlerTests : IDisposable
{
    private static readonly Guid UserId = Guid.NewGuid();

    private readonly MeepleAiDbContext _db = TestDbContextFactory.CreateInMemoryDbContext();
    private readonly Mock<IChatThreadRepository> _threads = new();
    private readonly GetMyConversationsQueryHandler _sut;

    public GetMyConversationsQueryHandlerTests()
    {
        _sut = new GetMyConversationsQueryHandler(_threads.Object, _db, Mock.Of<IBlobStorageService>());
    }

    public void Dispose() => _db.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ACatalogRow_WhoseGameLeftTheLibraryBetweenTheTwoReads_IsSkipped()
    {
        var gameId = await SeedCatalogGameAsync("Azul");
        ReturnRows(CatalogRow(gameId));

        var list = await _sut.Handle(new GetMyConversationsQuery(UserId, 1, 50), Ct);

        list.Items.Should().BeEmpty("the game is no longer in the caller's library");
    }

    /// <summary>The same row, with the caller's entry still there: the skip above is the missing entry, nothing else.</summary>
    [Fact]
    public async Task ACatalogRow_WithTheCallersEntry_IsListed()
    {
        var gameId = await SeedCatalogGameAsync("Azul");
        await SeedLibraryEntryAsync(gameId, UserId);
        var row = CatalogRow(gameId);
        ReturnRows(row);

        var list = await _sut.Handle(new GetMyConversationsQuery(UserId, 1, 50), Ct);

        list.Items.Should().ContainSingle().Which.Id.Should().Be(row.Id);
    }

    [Fact]
    public async Task ACatalogRow_WithOnlyAnotherUsersEntry_IsSkipped()
    {
        var gameId = await SeedCatalogGameAsync("Azul");
        await SeedLibraryEntryAsync(gameId, Guid.NewGuid());
        ReturnRows(CatalogRow(gameId));

        var list = await _sut.Handle(new GetMyConversationsQuery(UserId, 1, 50), Ct);

        list.Items.Should().BeEmpty("another user's entry does not put the game in the caller's library");
    }

    private static ConversationRow CatalogRow(Guid gameId) =>
        new(Guid.NewGuid(), Title: null, DateTime.UtcNow, SharedGameId: gameId, PrivateGameId: null, "Chi comincia?");

    private void ReturnRows(params ConversationRow[] rows) =>
        _threads
            .Setup(r => r.FindConversationsAsync(UserId, 1, 50, It.IsAny<CancellationToken>()))
            .ReturnsAsync((rows, rows.Length));

    private async Task<Guid> SeedCatalogGameAsync(string title)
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
        _db.SharedGames.Add(game);
        await _db.SaveChangesAsync(Ct);
        return game.Id;
    }

    private async Task SeedLibraryEntryAsync(Guid sharedGameId, Guid userId)
    {
        _db.UserLibraryEntries.Add(new UserLibraryEntryEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            SharedGameId = sharedGameId,
            AddedAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync(Ct);
    }
}
