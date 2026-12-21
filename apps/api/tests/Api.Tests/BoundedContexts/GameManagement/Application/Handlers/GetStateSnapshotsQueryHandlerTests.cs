using System.Text.Json;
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
/// Tests for GetStateSnapshotsQueryHandler.
/// Issue #2403: GameSessionState Entity (list snapshots for history).
/// Issue #5236: addressed by the game session and scoped to its creator; <c>null</c> = not found for
/// this caller (unknown session, someone else's, ownerless, or without state).
/// </summary>
[Trait("Category", TestCategories.Unit)]
public class GetStateSnapshotsQueryHandlerTests
{
    private readonly Guid _sessionId = Guid.NewGuid();
    private readonly Mock<IGameSessionStateRepository> _stateRepositoryMock = new();

    private GetStateSnapshotsQueryHandler HandlerFor(Guid? ownerId) =>
        new(_stateRepositoryMock.Object, SessionOwnerDoubles.RepositoryWith(_sessionId, ownerId).Object);

    private GetStateSnapshotsQuery Query(Guid? requester = null, Guid? sessionId = null) =>
        new(sessionId ?? _sessionId, requester ?? SessionOwnerDoubles.Creator);

    [Fact]
    public async Task Handle_WithExistingStateAndSnapshots_ReturnsSnapshotList()
    {
        // Arrange
        var state = CreateGameSessionStateWithSnapshots();
        _stateRepositoryMock
            .Setup(r => r.GetBySessionIdAsync(_sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(state);

        // Act
        var result = await HandlerFor(SessionOwnerDoubles.Creator).Handle(Query(), TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result!.Count.Should().Be(3);
        result[0].TurnNumber.Should().Be(1);
        result[1].TurnNumber.Should().Be(2);
        result[2].TurnNumber.Should().Be(3);
    }

    [Fact]
    public async Task Handle_WithExistingStateNoSnapshots_ReturnsEmptyList()
    {
        // Arrange
        _stateRepositoryMock
            .Setup(r => r.GetBySessionIdAsync(_sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateGameSessionState());

        // Act
        var result = await HandlerFor(SessionOwnerDoubles.Creator).Handle(Query(), TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_WithNonExistentState_ReturnsNull()
    {
        // #5236: the endpoint answers 404 for null, as it did when it looked the state up first.
        _stateRepositoryMock
            .Setup(r => r.GetBySessionIdAsync(_sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((GameSessionState?)null);

        var result = await HandlerFor(SessionOwnerDoubles.Creator).Handle(Query(), TestContext.Current.CancellationToken);

        result.Should().BeNull();
    }

    [Theory]
    [MemberData(nameof(NotTheCreator))]
    public async Task Handle_WhenTheCallerIsNotTheCreator_ReturnsNullWithoutReadingTheState(Guid? ownerId)
    {
        _stateRepositoryMock
            .Setup(r => r.GetBySessionIdAsync(_sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateGameSessionStateWithSnapshots());

        var result = await HandlerFor(ownerId).Handle(Query(), TestContext.Current.CancellationToken);

        result.Should().BeNull();
        _stateRepositoryMock.Verify(r => r.GetBySessionIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenTheSessionDoesNotExist_ReturnsNull()
    {
        var result = await HandlerFor(SessionOwnerDoubles.Creator)
            .Handle(Query(sessionId: Guid.NewGuid()), TestContext.Current.CancellationToken);

        result.Should().BeNull();
    }

    [Fact]
    public async Task Handle_WithAnEmptyRequester_IsRejectedBeforeReading()
    {
        var act = () => HandlerFor(ownerId: null).Handle(Query(requester: Guid.Empty), TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<ArgumentException>();
        _stateRepositoryMock.Verify(r => r.GetBySessionIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WithCancellationToken_PassesToRepository()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        var token = cts.Token;

        _stateRepositoryMock
            .Setup(r => r.GetBySessionIdAsync(_sessionId, token))
            .ReturnsAsync(CreateGameSessionState());

        // Act
        await HandlerFor(SessionOwnerDoubles.Creator).Handle(Query(), token);

        // Assert
        _stateRepositoryMock.Verify(r => r.GetBySessionIdAsync(_sessionId, token), Times.Once);
    }

    [Fact]
    public async Task Handle_WithNullQuery_ThrowsArgumentNullException()
    {
        var act = () => HandlerFor(SessionOwnerDoubles.Creator).Handle(null!, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task Handle_MapsSnapshotDtoCorrectly()
    {
        // Arrange
        _stateRepositoryMock
            .Setup(r => r.GetBySessionIdAsync(_sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateGameSessionStateWithSnapshots());

        // Act
        var result = await HandlerFor(SessionOwnerDoubles.Creator).Handle(Query(), TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        var firstSnapshot = result!.First();
        firstSnapshot.Id.Should().NotBe(Guid.Empty);
        firstSnapshot.TurnNumber.Should().Be(1);
        firstSnapshot.Description.Should().Be("Turn 1 snapshot");
        firstSnapshot.CreatedAt.Should().NotBe(default(DateTime));
    }

    public static TheoryData<Guid?> NotTheCreator() => new() { SessionOwnerDoubles.Stranger, null };

    private GameSessionState CreateGameSessionState()
    {
        return GameSessionState.Create(
            id: Guid.NewGuid(),
            gameSessionId: _sessionId,
            templateId: Guid.NewGuid(),
            initialState: JsonDocument.Parse("{\"turn\": 1}"),
            createdBy: "system"
        );
    }

    private GameSessionState CreateGameSessionStateWithSnapshots()
    {
        var state = CreateGameSessionState();

        // Create multiple snapshots for testing
        state.CreateSnapshot(turnNumber: 1, description: "Turn 1 snapshot", createdBy: "system");
        state.CreateSnapshot(turnNumber: 2, description: "Turn 2 snapshot", createdBy: "system");
        state.CreateSnapshot(turnNumber: 3, description: "Turn 3 snapshot", createdBy: "system");

        return state;
    }
}
