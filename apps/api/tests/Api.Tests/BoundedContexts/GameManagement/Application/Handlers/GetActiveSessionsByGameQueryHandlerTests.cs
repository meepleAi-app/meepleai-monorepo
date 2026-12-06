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
/// Tests for GetActiveSessionsByGameQueryHandler.
/// </summary>
[Trait("Category", TestCategories.Unit)]
public class GetActiveSessionsByGameQueryHandlerTests
{
    private readonly Mock<IGameSessionRepository> _sessionRepositoryMock;
    private readonly GetActiveSessionsByGameQueryHandler _handler;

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

    public GetActiveSessionsByGameQueryHandlerTests()
    {
        _sessionRepositoryMock = new Mock<IGameSessionRepository>();
        _handler = new GetActiveSessionsByGameQueryHandler(_sessionRepositoryMock.Object);
    }

    [Fact]
    public async Task Handle_WithActiveSessions_ReturnsSessionList()
    {
        // Arrange
        var gameId = Guid.NewGuid();
        var sessions = new List<GameSession>
        {
            CreateActiveSession(gameId),
            CreateActiveSession(gameId)
        };
        var query = new GetActiveSessionsByGameQuery(Owner, gameId);

        _sessionRepositoryMock
            .Setup(r => r.FindActiveByGameIdAsync(Owner, gameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessions);

        // Act
        var result = await _handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Count.Should().Be(2);
        result.Should().OnlyContain(dto => dto.GameId == gameId);
    }

    [Fact]
    public async Task Handle_WithNoActiveSessions_ReturnsEmptyList()
    {
        // Arrange
        var gameId = Guid.NewGuid();
        var query = new GetActiveSessionsByGameQuery(Owner, gameId);

        _sessionRepositoryMock
            .Setup(r => r.FindActiveByGameIdAsync(Owner, gameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GameSession>());

        // Act
        var result = await _handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_MapsPlayersCorrectly()
    {
        // Arrange
        var gameId = Guid.NewGuid();
        var players = new List<SessionPlayer>
        {
            new SessionPlayer("Alice", 1, "Red"),
            new SessionPlayer("Bob", 2, "Blue")
        };

        var session = new GameSession(
            id: Guid.NewGuid(),
            gameId: gameId,
            players: players
        );

        var sessions = new List<GameSession> { session };
        var query = new GetActiveSessionsByGameQuery(Owner, gameId);

        _sessionRepositoryMock
            .Setup(r => r.FindActiveByGameIdAsync(Owner, gameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessions);

        // Act
        var result = await _handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Should().ContainSingle();
        result[0].Players.Count.Should().Be(2);
        result[0].Players[0].PlayerName.Should().Be("Alice");
        result[0].Players[1].PlayerName.Should().Be("Bob");
    }

    [Fact]
    public async Task Handle_WithCancellationToken_PassesToRepository()
    {
        // Arrange
        var gameId = Guid.NewGuid();
        var query = new GetActiveSessionsByGameQuery(Owner, gameId);
        using var cts = new CancellationTokenSource();
        var token = cts.Token;

        _sessionRepositoryMock
            .Setup(r => r.FindActiveByGameIdAsync(Owner, gameId, token))
            .ReturnsAsync(new List<GameSession>());

        // Act
        await _handler.Handle(query, token);

        // Assert
        _sessionRepositoryMock.Verify(r => r.FindActiveByGameIdAsync(Owner, gameId, token), Times.Once);
    }

    [Fact]
    public async Task Handle_WithDifferentGameIds_OnlyReturnsMatchingGame()
    {
        // Arrange
        var gameId1 = Guid.NewGuid();
        var gameId2 = Guid.NewGuid();
        var session1 = CreateActiveSession(gameId1);
        var query = new GetActiveSessionsByGameQuery(Owner, gameId1);

        _sessionRepositoryMock
            .Setup(r => r.FindActiveByGameIdAsync(Owner, gameId1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GameSession> { session1 });

        // Act
        var result = await _handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Should().ContainSingle();
        result[0].GameId.Should().Be(gameId1);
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
        var query = new GetActiveSessionsByGameQuery(OwnerUserId: owner, GameId: gameId);

        _sessionRepositoryMock
            .Setup(r => r.FindActiveByGameIdAsync(owner, gameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GameSession>());

        await _handler.Handle(query, TestContext.Current.CancellationToken);

        _sessionRepositoryMock.Verify(
            r => r.FindActiveByGameIdAsync(owner, gameId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "#5230: OwnerUserId vuoto viene rifiutato e il repository non viene toccato")]
    public async Task Handle_WithEmptyOwner_Throws_AndDoesNotQuery()
    {
        var query = new GetActiveSessionsByGameQuery(Guid.Empty, Guid.NewGuid());

        var act = () => _handler.Handle(query, TestContext.Current.CancellationToken);
        var exception = (await act.Should().ThrowAsync<ArgumentException>()).Which;

        exception.Message.Should().Contain("OwnerUserId");

        _sessionRepositoryMock.Verify(
            r => r.FindActiveByGameIdAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    private static GameSession CreateActiveSession(Guid gameId)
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
