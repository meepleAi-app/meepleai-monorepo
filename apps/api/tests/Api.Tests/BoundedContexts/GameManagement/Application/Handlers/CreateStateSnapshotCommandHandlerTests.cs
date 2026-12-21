using System.Text.Json;
using Api.BoundedContexts.GameManagement.Application.Commands;
using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.BoundedContexts.GameManagement.TestHelpers;
using Moq;
using Xunit;
using FluentAssertions;
using Api.Tests.Constants;

namespace Api.Tests.BoundedContexts.GameManagement.Application.Handlers;

/// <summary>
/// Tests for CreateStateSnapshotCommandHandler.
/// Issue #2403: GameSessionState Entity (snapshots for undo/history).
/// Issue #5236: only the session creator snapshots the state.
/// </summary>
[Trait("Category", TestCategories.Unit)]
public class CreateStateSnapshotCommandHandlerTests
{
    private readonly Guid _sessionId = Guid.NewGuid();
    private readonly Mock<IGameSessionStateRepository> _stateRepositoryMock = new();
    private readonly Mock<IUnitOfWork> _unitOfWorkMock = new();

    private CreateStateSnapshotCommandHandler HandlerFor(Guid? ownerId) =>
        new(_stateRepositoryMock.Object,
            SessionOwnerDoubles.RepositoryWith(_sessionId, ownerId).Object,
            _unitOfWorkMock.Object);

    private CreateStateSnapshotCommand Command(int turn = 1, string description = "Test", Guid? requester = null, Guid? sessionId = null) =>
        new(GameSessionId: sessionId ?? _sessionId,
            RequesterId: requester ?? SessionOwnerDoubles.Creator,
            TurnNumber: turn,
            Description: description);

    [Fact]
    public async Task Handle_WithExistingState_CreatesSnapshotAndReturnsDto()
    {
        // Arrange
        var state = CreateGameSessionState();
        _stateRepositoryMock
            .Setup(r => r.GetBySessionIdAsync(_sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(state);

        // Act
        var result = await HandlerFor(SessionOwnerDoubles.Creator)
            .Handle(Command(turn: 5, description: "After turn 5"), TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.TurnNumber.Should().Be(5);
        result.Description.Should().Be("After turn 5");
        result.CreatedBy.Should().Be(SessionOwnerDoubles.Creator.ToString());

        _stateRepositoryMock.Verify(r => r.UpdateAsync(state, It.IsAny<CancellationToken>()), Times.Once);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_WithNonExistentState_ThrowsNotFoundException()
    {
        // Arrange
        _stateRepositoryMock
            .Setup(r => r.GetBySessionIdAsync(_sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((GameSessionState?)null);

        // Act & Assert
        var act = () => HandlerFor(SessionOwnerDoubles.Creator).Handle(Command(), TestContext.Current.CancellationToken);
        var exception = (await act.Should().ThrowAsync<NotFoundException>()).Which;

        exception.Message.Should().Contain("GameSessionState");
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [MemberData(nameof(NotTheCreator))]
    public async Task Handle_WhenTheCallerIsNotTheCreator_IsForbiddenAndTouchesNothing(Guid? ownerId)
    {
        var act = () => HandlerFor(ownerId).Handle(Command(), TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<ForbiddenException>();
        _stateRepositoryMock.Verify(r => r.GetBySessionIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenTheSessionDoesNotExist_IsNotFound()
    {
        var act = () => HandlerFor(SessionOwnerDoubles.Creator)
            .Handle(Command(sessionId: Guid.NewGuid()), TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<NotFoundException>()).Which.Message.Should().Contain("GameSession");
        _stateRepositoryMock.Verify(r => r.GetBySessionIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WithAnEmptyRequester_IsRejectedBeforeReading()
    {
        var act = () => HandlerFor(ownerId: null).Handle(Command(requester: Guid.Empty), TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<ArgumentException>();
        _stateRepositoryMock.Verify(r => r.GetBySessionIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WithCancellationToken_PassesToRepository()
    {
        // Arrange
        var state = CreateGameSessionState();
        using var cts = new CancellationTokenSource();
        var token = cts.Token;

        _stateRepositoryMock
            .Setup(r => r.GetBySessionIdAsync(_sessionId, token))
            .ReturnsAsync(state);

        // Act
        await HandlerFor(SessionOwnerDoubles.Creator).Handle(Command(), token);

        // Assert
        _stateRepositoryMock.Verify(r => r.GetBySessionIdAsync(_sessionId, token), Times.Once);
        _stateRepositoryMock.Verify(r => r.UpdateAsync(state, token), Times.Once);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(token), Times.Once);
    }

    [Fact]
    public async Task Handle_WithNullCommand_ThrowsArgumentNullException()
    {
        var act = () => HandlerFor(SessionOwnerDoubles.Creator).Handle(null!, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task Handle_WithEmptyDescription_ThrowsArgumentException()
    {
        // Arrange
        var state = CreateGameSessionState();
        _stateRepositoryMock
            .Setup(r => r.GetBySessionIdAsync(_sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(state);

        // Act & Assert — domain validation rejects empty descriptions
        var act = () => HandlerFor(SessionOwnerDoubles.Creator)
            .Handle(Command(turn: 3, description: string.Empty), TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<ArgumentException>();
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
}
