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
/// Tests for UpdateGameStateCommandHandler.
/// Issue #2403: GameSessionState Entity. Issue #5236: only the session creator updates the state.
/// </summary>
[Trait("Category", TestCategories.Unit)]
public class UpdateGameStateCommandHandlerTests
{
    private readonly Guid _sessionId = Guid.NewGuid();
    private readonly Mock<IGameSessionStateRepository> _stateRepositoryMock = new();
    private readonly Mock<IUnitOfWork> _unitOfWorkMock = new();

    private UpdateGameStateCommandHandler HandlerFor(Guid? ownerId) =>
        new(_stateRepositoryMock.Object,
            SessionOwnerDoubles.RepositoryWith(_sessionId, ownerId).Object,
            _unitOfWorkMock.Object);

    [Fact]
    public async Task Handle_WithExistingState_UpdatesAndReturnsDto()
    {
        // Arrange
        var state = CreateGameSessionState();
        var newState = JsonDocument.Parse("{\"turn\": 2, \"players\": [\"Alice\", \"Bob\"]}");
        var command = new UpdateGameStateCommand(_sessionId, SessionOwnerDoubles.Creator, newState);

        _stateRepositoryMock
            .Setup(r => r.GetBySessionIdAsync(_sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(state);

        // Act
        var result = await HandlerFor(SessionOwnerDoubles.Creator).Handle(command, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Id.Should().Be(state.Id);
        result.Version.Should().Be(2); // Version incremented
        result.LastUpdatedBy.Should().Be(SessionOwnerDoubles.Creator.ToString(),
            because: "#5236: the author of the change is the authenticated caller, no longer \"system\"");

        _stateRepositoryMock.Verify(r => r.UpdateAsync(state, It.IsAny<CancellationToken>()), Times.Once);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_WithNonExistentState_ThrowsNotFoundException()
    {
        // Arrange
        var command = new UpdateGameStateCommand(_sessionId, SessionOwnerDoubles.Creator, JsonDocument.Parse("{\"turn\": 1}"));

        _stateRepositoryMock
            .Setup(r => r.GetBySessionIdAsync(_sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((GameSessionState?)null);

        // Act & Assert
        var act = () => HandlerFor(SessionOwnerDoubles.Creator).Handle(command, TestContext.Current.CancellationToken);
        var exception = (await act.Should().ThrowAsync<NotFoundException>()).Which;

        exception.Message.Should().Contain("GameSessionState");
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [MemberData(nameof(NotTheCreator))]
    public async Task Handle_WhenTheCallerIsNotTheCreator_IsForbiddenAndTouchesNothing(Guid? ownerId)
    {
        // #5236: someone else's session, or one with no owner (NULL belongs to nobody).
        var command = new UpdateGameStateCommand(_sessionId, SessionOwnerDoubles.Creator, JsonDocument.Parse("{\"x\": 1}"));

        var act = () => HandlerFor(ownerId).Handle(command, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<ForbiddenException>();
        _stateRepositoryMock.Verify(r => r.GetBySessionIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenTheSessionDoesNotExist_IsNotFound()
    {
        var command = new UpdateGameStateCommand(Guid.NewGuid(), SessionOwnerDoubles.Creator, JsonDocument.Parse("{}"));

        var act = () => HandlerFor(SessionOwnerDoubles.Creator).Handle(command, TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<NotFoundException>()).Which.Message.Should().Contain("GameSession");
        _stateRepositoryMock.Verify(r => r.GetBySessionIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WithAnEmptyRequester_IsRejectedBeforeReading()
    {
        var command = new UpdateGameStateCommand(_sessionId, Guid.Empty, JsonDocument.Parse("{}"));

        var act = () => HandlerFor(ownerId: null).Handle(command, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<ArgumentException>();
        _stateRepositoryMock.Verify(r => r.GetBySessionIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WithCancellationToken_PassesToRepository()
    {
        // Arrange
        var state = CreateGameSessionState();
        var command = new UpdateGameStateCommand(_sessionId, SessionOwnerDoubles.Creator, JsonDocument.Parse("{\"data\": \"test\"}"));

        using var cts = new CancellationTokenSource();
        var token = cts.Token;

        _stateRepositoryMock
            .Setup(r => r.GetBySessionIdAsync(_sessionId, token))
            .ReturnsAsync(state);

        // Act
        await HandlerFor(SessionOwnerDoubles.Creator).Handle(command, token);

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
    public async Task Handle_IncrementsVersionCorrectly()
    {
        // Arrange
        var state = CreateGameSessionState();
        var initialVersion = state.Version;
        var command = new UpdateGameStateCommand(_sessionId, SessionOwnerDoubles.Creator, JsonDocument.Parse("{\"updated\": true}"));

        _stateRepositoryMock
            .Setup(r => r.GetBySessionIdAsync(_sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(state);

        // Act
        var result = await HandlerFor(SessionOwnerDoubles.Creator).Handle(command, TestContext.Current.CancellationToken);

        // Assert
        result.Version.Should().Be(initialVersion + 1);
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
