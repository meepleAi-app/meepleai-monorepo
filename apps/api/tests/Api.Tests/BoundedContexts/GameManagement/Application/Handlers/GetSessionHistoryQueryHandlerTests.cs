using Api.BoundedContexts.GameManagement.Application.Commands;
using Api.BoundedContexts.GameManagement.Application.Queries;
using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.Tests.BoundedContexts.GameManagement.TestHelpers;
using Moq;
using Xunit;
using FluentAssertions;
using Api.Tests.Constants;

namespace Api.Tests.BoundedContexts.GameManagement.Application.Handlers;

/// <summary>
/// Comprehensive tests for GetSessionHistoryQueryHandler.
/// Tests session history retrieval with filtering, pagination, and validation.
/// </summary>
[Trait("Category", TestCategories.Unit)]
public class GetSessionHistoryQueryHandlerTests
{
    private readonly Mock<IGameSessionRepository> _sessionRepositoryMock;
    private readonly Mock<IHistorySessionScoreProvider> _scoreProviderMock;
    private readonly Mock<ILiveSessionLinkReader> _liveLinksMock;
    private readonly GetSessionHistoryQueryHandler _handler;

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

    public GetSessionHistoryQueryHandlerTests()
    {
        _sessionRepositoryMock = new Mock<IGameSessionRepository>();
        _scoreProviderMock = new Mock<IHistorySessionScoreProvider>();
        // Default: no scores resolved — history DTOs keep null score unless a test says otherwise.
        _scoreProviderMock
            .Setup(p => p.GetScoresAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, HistorySessionScore>());
        _liveLinksMock = new Mock<ILiveSessionLinkReader>();
        _liveLinksMock
            .Setup(r => r.GetLiveSessionIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, Guid>());
        _handler = new GetSessionHistoryQueryHandler(_sessionRepositoryMock.Object, _scoreProviderMock.Object, _liveLinksMock.Object);
    }
    [Fact]
    public async Task Handle_WithNoFilters_ReturnsAllHistoricalSessions()
    {
        // Arrange
        var gameId = Guid.NewGuid();
        var sessions = new List<GameSession>
        {
            new GameSessionBuilder()
                .WithGameId(gameId)
                .WithCompletedStatus()
                .Build(),
            new GameSessionBuilder()
                .WithGameId(gameId)
                .WithAbandonedStatus()
                .Build()
        };

        _sessionRepositoryMock
            .Setup(r => r.FindHistoryAsync(
                Owner, null, null, null, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessions);

        var query = new GetSessionHistoryQuery(Owner);

        // Act
        var result = await _handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Count.Should().Be(2);
        _sessionRepositoryMock.Verify(
            r => r.FindHistoryAsync(Owner, null, null, null, null, null, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_WithGameIdFilter_PassesFilterToRepository()
    {
        // Arrange
        var gameId = Guid.NewGuid();
        var sessions = new List<GameSession>
        {
            new GameSessionBuilder()
                .WithGameId(gameId)
                .WithCompletedStatus()
                .Build()
        };

        _sessionRepositoryMock
            .Setup(r => r.FindHistoryAsync(
                Owner, gameId, null, null, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessions);

        var query = new GetSessionHistoryQuery(Owner, GameId: gameId);

        // Act
        var result = await _handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Should().ContainSingle();
        result[0].GameId.Should().Be(gameId);
        _sessionRepositoryMock.Verify(
            r => r.FindHistoryAsync(Owner, gameId, null, null, null, null, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_WithDateRangeFilters_PassesFiltersToRepository()
    {
        // Arrange
        var startDate = new DateTime(2024, 1, 1);
        var endDate = new DateTime(2024, 12, 31);
        var sessions = new List<GameSession>
        {
            new GameSessionBuilder()
                .WithCompletedStatus()
                .Build()
        };

        _sessionRepositoryMock
            .Setup(r => r.FindHistoryAsync(
                Owner, null, startDate, endDate, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessions);

        var query = new GetSessionHistoryQuery(
            Owner,
            StartDate: startDate,
            EndDate: endDate);

        // Act
        var result = await _handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Should().ContainSingle();
        _sessionRepositoryMock.Verify(
            r => r.FindHistoryAsync(Owner, null, startDate, endDate, null, null, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_WithPagination_PassesPaginationToRepository()
    {
        // Arrange
        var limit = 10;
        var offset = 20;
        var sessions = new List<GameSession>
        {
            new GameSessionBuilder().WithCompletedStatus().Build(),
            new GameSessionBuilder().WithCompletedStatus().Build()
        };

        _sessionRepositoryMock
            .Setup(r => r.FindHistoryAsync(
                Owner, null, null, null, limit, offset, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessions);

        var query = new GetSessionHistoryQuery(
            Owner,
            Limit: limit,
            Offset: offset);

        // Act
        var result = await _handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Count.Should().Be(2);
        _sessionRepositoryMock.Verify(
            r => r.FindHistoryAsync(Owner, null, null, null, limit, offset, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_WithAllFilters_PassesAllFiltersToRepository()
    {
        // Arrange
        var gameId = Guid.NewGuid();
        var startDate = new DateTime(2024, 6, 1);
        var endDate = new DateTime(2024, 6, 30);
        var limit = 5;
        var offset = 0;

        var sessions = new List<GameSession>
        {
            new GameSessionBuilder()
                .WithGameId(gameId)
                .WithCompletedStatus()
                .Build()
        };

        _sessionRepositoryMock
            .Setup(r => r.FindHistoryAsync(
                Owner, gameId, startDate, endDate, limit, offset, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessions);

        var query = new GetSessionHistoryQuery(
            Owner,
            GameId: gameId,
            StartDate: startDate,
            EndDate: endDate,
            Limit: limit,
            Offset: offset);

        // Act
        var result = await _handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Should().ContainSingle();
        result[0].GameId.Should().Be(gameId);
        _sessionRepositoryMock.Verify(
            r => r.FindHistoryAsync(Owner, gameId, startDate, endDate, limit, offset, It.IsAny<CancellationToken>()),
            Times.Once);
    }
    [Fact]
    public async Task Handle_WithEmptyResult_ReturnsEmptyList()
    {
        // Arrange
        _sessionRepositoryMock
            .Setup(r => r.FindHistoryAsync(
                Owner, null, null, null, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GameSession>());

        var query = new GetSessionHistoryQuery(Owner);

        // Act
        var result = await _handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Should().BeEmpty();
    }
    [Fact]
    public async Task Handle_WithNegativeLimit_ThrowsArgumentException()
    {
        // Arrange
        var query = new GetSessionHistoryQuery(Owner, Limit: -1);

        // Act & Assert
        var act =
            () => _handler.Handle(query, TestContext.Current.CancellationToken);
        var exception = (await act.Should().ThrowAsync<ArgumentException>()).Which;

        exception.Message.Should().ContainEquivalentOf("Limit must be non-negative");
    }

    [Fact]
    public async Task Handle_WithLimitExceeding1000_ThrowsArgumentException()
    {
        // Arrange
        var query = new GetSessionHistoryQuery(Owner, Limit: 1001);

        // Act & Assert
        var act =
            () => _handler.Handle(query, TestContext.Current.CancellationToken);
        var exception = (await act.Should().ThrowAsync<ArgumentException>()).Which;

        exception.Message.Should().ContainEquivalentOf("Limit cannot exceed 1000");
    }

    [Fact]
    public async Task Handle_WithNegativeOffset_ThrowsArgumentException()
    {
        // Arrange
        var query = new GetSessionHistoryQuery(Owner, Offset: -1);

        // Act & Assert
        var act =
            () => _handler.Handle(query, TestContext.Current.CancellationToken);
        var exception = (await act.Should().ThrowAsync<ArgumentException>()).Which;

        exception.Message.Should().ContainEquivalentOf("Offset must be non-negative");
    }

    [Fact]
    public async Task Handle_WithValidLimit1000_Succeeds()
    {
        // Arrange
        var sessions = new List<GameSession>
        {
            new GameSessionBuilder().WithCompletedStatus().Build()
        };

        _sessionRepositoryMock
            .Setup(r => r.FindHistoryAsync(
                Owner, null, null, null, 1000, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessions);

        var query = new GetSessionHistoryQuery(Owner, Limit: 1000);

        // Act
        var result = await _handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Should().ContainSingle();
    }

    [Fact]
    public async Task Handle_WithZeroLimitAndOffset_Succeeds()
    {
        // Arrange
        var sessions = new List<GameSession>
        {
            new GameSessionBuilder().WithCompletedStatus().Build()
        };

        _sessionRepositoryMock
            .Setup(r => r.FindHistoryAsync(
                Owner, null, null, null, 0, 0, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessions);

        var query = new GetSessionHistoryQuery(Owner, Limit: 0, Offset: 0);

        // Act
        var result = await _handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Should().ContainSingle();
    }
    [Fact]
    public async Task Handle_MapsSessionsToDtosCorrectly()
    {
        // Arrange
        var gameId = Guid.NewGuid();
        var startedAt = DateTime.UtcNow.AddHours(-2);
        var completedAt = DateTime.UtcNow;

        var session = new GameSessionBuilder()
            .WithGameId(gameId)
            .WithCompletedStatus()
            .WithWinner("Alice")
            .Build();

        _sessionRepositoryMock
            .Setup(r => r.FindHistoryAsync(
                Owner, null, null, null, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GameSession> { session });

        var query = new GetSessionHistoryQuery(Owner);

        // Act
        var result = await _handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Should().ContainSingle();

        var dto = result[0];
        dto.Id.Should().Be(session.Id);
        dto.GameId.Should().Be(gameId);
        dto.Status.Should().Be("Completed");
        dto.WinnerName.Should().Be("Alice");
        dto.PlayerCount.Should().Be(session.Players.Count);
        dto.Players.Count.Should().Be(session.Players.Count);
    }

    [Fact]
    public async Task Handle_EnrichesDtosWithPolymorphicScore_WhenProviderResolvesScore()
    {
        // Arrange
        var session = new GameSessionBuilder()
            .WithCompletedStatus()
            .WithWinner("Alice")
            .Build();

        _sessionRepositoryMock
            .Setup(r => r.FindHistoryAsync(
                Owner, null, null, null, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GameSession> { session });

        const string scoreData =
            "{\"scores\":[{\"playerId\":\"11111111-1111-1111-1111-111111111111\",\"points\":42}]}";
        _scoreProviderMock
            .Setup(p => p.GetScoresAsync(
                It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, HistorySessionScore>
            {
                [session.Id] = new HistorySessionScore("Points", scoreData)
            });

        // Act
        var result = await _handler.Handle(
            new GetSessionHistoryQuery(Owner), TestContext.Current.CancellationToken);

        // Assert
        result.Should().ContainSingle();
        result[0].ScoringType.Should().Be("Points");
        result[0].ScoreData.Should().Be(scoreData);
    }

    [Fact]
    public async Task Handle_LeavesScoreNull_WhenProviderHasNoScoreForSession()
    {
        // Arrange
        var session = new GameSessionBuilder().WithCompletedStatus().Build();
        _sessionRepositoryMock
            .Setup(r => r.FindHistoryAsync(
                Owner, null, null, null, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GameSession> { session });
        // Provider default (ctor) resolves no scores.

        // Act
        var result = await _handler.Handle(
            new GetSessionHistoryQuery(Owner), TestContext.Current.CancellationToken);

        // Assert
        result.Should().ContainSingle();
        result[0].ScoringType.Should().BeNull();
        result[0].ScoreData.Should().BeNull();
    }

    // ──────────────────────────────────────────────────────────────────────────
    // #5230 — le due cose che a questo livello SONO esprimibili.
    // ──────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "#5230: l'handler propaga OwnerUserId al repository")]
    public async Task Handle_ForwardsOwnerUserId_ToTheRepository()
    {
        // Il proprietario di questo test è distinto da `Owner`, così un handler che passasse
        // una costante o il valore sbagliato non potrebbe superare la Verify sotto.
        var owner = Guid.NewGuid();
        var gameId = Guid.NewGuid();
        var query = new GetSessionHistoryQuery(owner, GameId: gameId, Limit: 7, Offset: 3);

        _sessionRepositoryMock
            .Setup(r => r.FindHistoryAsync(owner, gameId, null, null, 7, 3, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GameSession>());

        await _handler.Handle(query, TestContext.Current.CancellationToken);

        _sessionRepositoryMock.Verify(
            r => r.FindHistoryAsync(owner, gameId, null, null, 7, 3, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "#5230: OwnerUserId vuoto viene rifiutato e il repository non viene toccato")]
    public async Task Handle_WithEmptyOwner_Throws_AndDoesNotQuery()
    {
        var query = new GetSessionHistoryQuery(Guid.Empty);

        var act = () => _handler.Handle(query, TestContext.Current.CancellationToken);
        var exception = (await act.Should().ThrowAsync<ArgumentException>()).Which;

        exception.Message.Should().Contain("OwnerUserId");

        // L'asserzione che conta: non basta che lanci, deve lanciare PRIMA di interrogare —
        // un Guid.Empty che arrivasse al repository equivarrebbe a non filtrare.
        _sessionRepositoryMock.Verify(
            r => r.FindHistoryAsync(
                It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<DateTime?>(), It.IsAny<DateTime?>(),
                It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }
}
