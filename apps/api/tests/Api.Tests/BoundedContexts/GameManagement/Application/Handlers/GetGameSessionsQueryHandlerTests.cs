using Api.BoundedContexts.GameManagement.Application.Commands;
using Api.BoundedContexts.GameManagement.Application.Queries;
using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.BoundedContexts.GameManagement.Domain.ValueObjects;
using Moq;
using Xunit;
using FluentAssertions;
using Api.Tests.Constants;

namespace Api.Tests.BoundedContexts.GameManagement.Application.Handlers;

/// <summary>
/// Tests for GetGameSessionsQueryHandler.
/// </summary>
[Trait("Category", TestCategories.Unit)]
public class GetGameSessionsQueryHandlerTests
{
    private readonly Mock<IGameSessionRepository> _sessionRepositoryMock;
    private readonly Mock<ILiveSessionLinkReader> _liveLinksMock;
    private readonly GetGameSessionsQueryHandler _handler;

    /// <summary>
    /// #5230: il proprietario di cui la query chiede le sessioni.
    ///
    /// <para>⚠️ Questi test montano un <c>Mock&lt;IGameSessionRepository&gt;</c>, quindi qui si
    /// può verificare che l'handler <b>propaghi</b> questo id al repository — mai che il
    /// repository filtri davvero: un mock restituisce ciò che gli si dice. La guardia contro
    /// il difetto di #5230 è in <c>Integration/GameManagement/SessionListReadsOwnerScopeTests</c>,
    /// che passa dall'HTTP e gira contro il database.</para>
    /// </summary>
    private static readonly Guid Owner = Guid.NewGuid();

    public GetGameSessionsQueryHandlerTests()
    {
        _sessionRepositoryMock = new Mock<IGameSessionRepository>();
        _liveLinksMock = new Mock<ILiveSessionLinkReader>();
        _liveLinksMock
            .Setup(r => r.GetLiveSessionIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Guid>());
        _handler = new GetGameSessionsQueryHandler(_sessionRepositoryMock.Object, _liveLinksMock.Object);
    }

    [Fact]
    public async Task Handle_WithExistingSessions_ReturnsSessionList()
    {
        // Arrange
        var gameId = Guid.NewGuid();
        var sessions = new List<GameSession>
        {
            CreateSession(gameId),
            CreateSession(gameId)
        };
        var query = new GetGameSessionsQuery(Owner, gameId);

        _sessionRepositoryMock
            .Setup(r => r.FindByOwnerAndGameIdAsync(Owner, gameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessions);

        // Act
        var result = await _handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Count.Should().Be(2);
    }

    [Fact]
    public async Task Handle_WithNoSessions_ReturnsEmptyList()
    {
        // Arrange
        var gameId = Guid.NewGuid();
        var query = new GetGameSessionsQuery(Owner, gameId);

        _sessionRepositoryMock
            .Setup(r => r.FindByOwnerAndGameIdAsync(Owner, gameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GameSession>());

        // Act
        var result = await _handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_WithPagination_ReturnsPagedResults()
    {
        // Arrange
        var gameId = Guid.NewGuid();
        var sessions = Enumerable.Range(1, 10).Select(_ => CreateSession(gameId)).ToList();
        var query = new GetGameSessionsQuery(Owner, gameId, PageNumber: 2, PageSize: 3);

        _sessionRepositoryMock
            .Setup(r => r.FindByOwnerAndGameIdAsync(Owner, gameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessions);

        // Act
        var result = await _handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Count.Should().Be(3); // Page 2 with size 3 should return 3 items (items 4-6)
    }

    [Fact]
    public async Task Handle_WithoutPagination_ReturnsAllSessions()
    {
        // Arrange
        var gameId = Guid.NewGuid();
        var sessions = Enumerable.Range(1, 5).Select(_ => CreateSession(gameId)).ToList();
        var query = new GetGameSessionsQuery(Owner, gameId);

        _sessionRepositoryMock
            .Setup(r => r.FindByOwnerAndGameIdAsync(Owner, gameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessions);

        // Act
        var result = await _handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Count.Should().Be(5);
    }

    [Fact]
    public async Task Handle_WithInvalidPageSize_ThrowsArgumentException()
    {
        // Arrange
        var gameId = Guid.NewGuid();
        var query = new GetGameSessionsQuery(Owner, gameId, PageSize: 0);

        // Act & Assert
        var act =
            () => _handler.Handle(query, TestContext.Current.CancellationToken);
        var exception = (await act.Should().ThrowAsync<ArgumentException>()).Which;

        exception.Message.Should().Contain("positive");
    }

    [Fact]
    public async Task Handle_WithPageSizeExceeding1000_ThrowsArgumentException()
    {
        // Arrange
        var gameId = Guid.NewGuid();
        var query = new GetGameSessionsQuery(Owner, gameId, PageSize: 1001);

        // Act & Assert
        var act =
            () => _handler.Handle(query, TestContext.Current.CancellationToken);
        var exception = (await act.Should().ThrowAsync<ArgumentException>()).Which;

        exception.Message.Should().Contain("1000");
    }

    [Fact]
    public async Task Handle_WithInvalidPageNumber_ThrowsArgumentException()
    {
        // Arrange
        var gameId = Guid.NewGuid();
        var query = new GetGameSessionsQuery(Owner, gameId, PageNumber: 0);

        // Act & Assert
        var act =
            () => _handler.Handle(query, TestContext.Current.CancellationToken);
        var exception = (await act.Should().ThrowAsync<ArgumentException>()).Which;

        exception.Message.Should().Contain("1-based");
    }

    [Fact]
    public async Task Handle_WithCancellationToken_PassesToRepository()
    {
        // Arrange
        var gameId = Guid.NewGuid();
        var query = new GetGameSessionsQuery(Owner, gameId);
        using var cts = new CancellationTokenSource();
        var token = cts.Token;

        _sessionRepositoryMock
            .Setup(r => r.FindByOwnerAndGameIdAsync(Owner, gameId, token))
            .ReturnsAsync(new List<GameSession>());

        // Act
        await _handler.Handle(query, token);

        // Assert
        _sessionRepositoryMock.Verify(r => r.FindByOwnerAndGameIdAsync(Owner, gameId, token), Times.Once);
    }

    [Fact]
    public async Task Handle_WithLastPage_ReturnsRemainingItems()
    {
        // Arrange
        var gameId = Guid.NewGuid();
        var sessions = Enumerable.Range(1, 10).Select(_ => CreateSession(gameId)).ToList();
        var query = new GetGameSessionsQuery(Owner, gameId, PageNumber: 4, PageSize: 3);

        _sessionRepositoryMock
            .Setup(r => r.FindByOwnerAndGameIdAsync(Owner, gameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessions);

        // Act
        var result = await _handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Should().ContainSingle(); // Page 4 with size 3 should return 1 item (item 10)
    }

    // ──────────────────────────────────────────────────────────────────────────
    // #5230 — le due cose che a questo livello SONO esprimibili.
    // ──────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "#5230: l'handler propaga OwnerUserId e GameId al repository, senza scambiarli")]
    public async Task Handle_ForwardsOwnerUserId_ToTheRepository()
    {
        // Due Guid adiacenti: un handler che li scambiasse compilerebbe. Proprietario e gioco
        // sono distinti fra loro e da `Owner`, così la Verify sotto coglie anche lo scambio.
        var owner = Guid.NewGuid();
        var gameId = Guid.NewGuid();
        var query = new GetGameSessionsQuery(OwnerUserId: owner, GameId: gameId);

        _sessionRepositoryMock
            .Setup(r => r.FindByOwnerAndGameIdAsync(owner, gameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GameSession>());

        await _handler.Handle(query, TestContext.Current.CancellationToken);

        _sessionRepositoryMock.Verify(
            r => r.FindByOwnerAndGameIdAsync(owner, gameId, It.IsAny<CancellationToken>()), Times.Once);

        // La lettura non filtrata resta nell'interfaccia per il conteggio della pagina del
        // gioco (GetGameDetailsQueryHandler): questo elenco non deve passarci.
        _sessionRepositoryMock.Verify(
            r => r.FindByGameIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "#5230: OwnerUserId vuoto viene rifiutato e il repository non viene toccato")]
    public async Task Handle_WithEmptyOwner_Throws_AndDoesNotQuery()
    {
        var query = new GetGameSessionsQuery(Guid.Empty, Guid.NewGuid());

        var act = () => _handler.Handle(query, TestContext.Current.CancellationToken);
        var exception = (await act.Should().ThrowAsync<ArgumentException>()).Which;

        exception.Message.Should().Contain("OwnerUserId");

        _sessionRepositoryMock.Verify(
            r => r.FindByOwnerAndGameIdAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _sessionRepositoryMock.Verify(
            r => r.FindByGameIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private static GameSession CreateSession(Guid gameId)
    {
        var players = new List<SessionPlayer>
        {
            new SessionPlayer("Player 1", 1, "Red")
        };

        return new GameSession(
            id: Guid.NewGuid(),
            gameId: gameId,
            players: players
        );
    }
}
