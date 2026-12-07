using System.Text.Json;
using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Application.Commands;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.BoundedContexts.GameManagement.TestHelpers;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Handlers;

/// <summary>
/// Unit tests for ConfirmStateChangeCommandHandler.
/// Issue #2468 - Ledger Mode Test Suite
/// </summary>
[Trait("Category", TestCategories.Unit)]
public class ConfirmStateChangeCommandHandlerTests
{
    private readonly Mock<IGameSessionStateRepository> _mockSessionStateRepo;
    // #5236: every session here is created by SessionOwnerDoubles.Creator, the caller of the tests.
    private readonly Mock<IGameSessionRepository> _mockSessionRepo = new();
    private readonly Mock<IUnitOfWork> _mockUnitOfWork;
    private readonly Mock<ILogger<ConfirmStateChangeCommandHandler>> _mockLogger;
    private readonly ConfirmStateChangeCommandHandler _handler;
    private static CancellationToken TestCancellationToken => TestContext.Current.CancellationToken;

    public ConfirmStateChangeCommandHandlerTests()
    {
        _mockSessionStateRepo = new Mock<IGameSessionStateRepository>();
        _mockUnitOfWork = new Mock<IUnitOfWork>();
        _mockLogger = new Mock<ILogger<ConfirmStateChangeCommandHandler>>();

        _mockSessionRepo
            .Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => new GameSessionBuilder().WithId(id).Build());

        _handler = new ConfirmStateChangeCommandHandler(
            _mockSessionStateRepo.Object,
            _mockSessionRepo.Object,
            _mockUnitOfWork.Object,
            _mockLogger.Object);
    }

    #region Basic Validation Tests

    [Fact]
    public async Task Handle_WithNullCommand_ThrowsArgumentNullException()
    {
        // Act & Assert
        Func<Task> act = async () => await _handler.Handle(null!, TestCancellationToken);
        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task Handle_WithNonExistentState_ThrowsNotFoundException()
    {
        // Arrange
        var sessionId = Guid.NewGuid();
        _mockSessionStateRepo.Setup(r => r.GetBySessionIdAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((GameSessionState?)null);

        var command = new ConfirmStateChangeCommand(
            sessionId,
            new Dictionary<string, object> { { "score", 5 } },
            SessionOwnerDoubles.Creator);

        // Act & Assert
        Func<Task> act = async () => await _handler.Handle(command, TestCancellationToken);
        // #5254: NotFoundException (#2568), not an InvalidOperationException that only the text of its
        // message kept away from a 500.
        var exception = (await act.Should().ThrowAsync<NotFoundException>()).Which;

        exception.Message.Should().Contain(sessionId.ToString());
    }

    [Theory]
    [MemberData(nameof(NotTheCreator))]
    public async Task Handle_WhenTheCallerIsNotTheCreator_IsForbiddenAndTouchesNothing(Guid? ownerId)
    {
        // #5236: confirming writes the state, so someone else's session (or an ownerless one) is 403.
        var sessionId = Guid.NewGuid();
        var handler = new ConfirmStateChangeCommandHandler(
            _mockSessionStateRepo.Object,
            SessionOwnerDoubles.RepositoryWith(sessionId, ownerId).Object,
            _mockUnitOfWork.Object,
            _mockLogger.Object);
        var command = new ConfirmStateChangeCommand(
            sessionId, new Dictionary<string, object> { { "score", 5 } }, SessionOwnerDoubles.Creator);

        Func<Task> act = async () => await handler.Handle(command, TestCancellationToken);

        await act.Should().ThrowAsync<ForbiddenException>();
        _mockSessionStateRepo.Verify(r => r.GetBySessionIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockUnitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenTheGameSessionDoesNotExist_IsNotFoundWithoutReadingTheState()
    {
        var handler = new ConfirmStateChangeCommandHandler(
            _mockSessionStateRepo.Object,
            new Mock<IGameSessionRepository>().Object,
            _mockUnitOfWork.Object,
            _mockLogger.Object);
        var command = new ConfirmStateChangeCommand(
            Guid.NewGuid(), new Dictionary<string, object> { { "score", 5 } }, SessionOwnerDoubles.Creator);

        Func<Task> act = async () => await handler.Handle(command, TestCancellationToken);

        await act.Should().ThrowAsync<NotFoundException>();
        _mockSessionStateRepo.Verify(r => r.GetBySessionIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    public static TheoryData<Guid?> NotTheCreator() => new() { SessionOwnerDoubles.Stranger, null };

    #endregion

    #region State Change Application Tests

    [Fact]
    public async Task Handle_WithValidCommand_AppliesStateChanges()
    {
        // Arrange
        var sessionId = Guid.NewGuid();
        var userId = SessionOwnerDoubles.Creator;
        var sessionState = CreateTestSessionState(sessionId, """{"score": 0, "roads": 2}""");

        _mockSessionStateRepo.Setup(r => r.GetBySessionIdAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessionState);
        _mockUnitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var stateChanges = new Dictionary<string, object>
        {
            { "score", 5 },
            { "roads", 3 }
        };
        var command = new ConfirmStateChangeCommand(sessionId, stateChanges, userId);

        // Act
        var result = await _handler.Handle(command, TestCancellationToken);

        // Assert
        result.Should().Be(MediatR.Unit.Value);
        _mockUnitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_WithNewProperty_AddsPropertyToState()
    {
        // Arrange
        var sessionId = Guid.NewGuid();
        var userId = SessionOwnerDoubles.Creator;
        var sessionState = CreateTestSessionState(sessionId, """{"score": 5}""");

        _mockSessionStateRepo.Setup(r => r.GetBySessionIdAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessionState);
        _mockUnitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var stateChanges = new Dictionary<string, object>
        {
            { "resources.wood", 3 }
        };
        var command = new ConfirmStateChangeCommand(sessionId, stateChanges, userId);

        // Act
        var result = await _handler.Handle(command, TestCancellationToken);

        // Assert
        result.Should().Be(MediatR.Unit.Value);
    }

    [Fact]
    public async Task Handle_WithMultipleChanges_AppliesAllChanges()
    {
        // Arrange
        var sessionId = Guid.NewGuid();
        var userId = SessionOwnerDoubles.Creator;
        var sessionState = CreateTestSessionState(sessionId, """{"score": 0}""");

        _mockSessionStateRepo.Setup(r => r.GetBySessionIdAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessionState);
        _mockUnitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var stateChanges = new Dictionary<string, object>
        {
            { "score", 10 },
            { "roads", 3 },
            { "cities", 1 },
            { "currentPlayer", "Marco" }
        };
        var command = new ConfirmStateChangeCommand(sessionId, stateChanges, userId);

        // Act
        var result = await _handler.Handle(command, TestCancellationToken);

        // Assert
        result.Should().Be(MediatR.Unit.Value);
    }

    [Fact]
    public async Task Handle_WithEmptyStateChanges_CompletesSuccessfully()
    {
        // Arrange
        var sessionId = Guid.NewGuid();
        var userId = SessionOwnerDoubles.Creator;
        var sessionState = CreateTestSessionState(sessionId, """{"score": 5}""");

        _mockSessionStateRepo.Setup(r => r.GetBySessionIdAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessionState);
        _mockUnitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var stateChanges = new Dictionary<string, object>();
        var command = new ConfirmStateChangeCommand(sessionId, stateChanges, userId);

        // Act
        var result = await _handler.Handle(command, TestCancellationToken);

        // Assert
        result.Should().Be(MediatR.Unit.Value);
    }

    #endregion

    #region Snapshot Creation Tests

    [Fact]
    public async Task Handle_WithDescription_CreatesSnapshot()
    {
        // Arrange
        var sessionId = Guid.NewGuid();
        var userId = SessionOwnerDoubles.Creator;
        var sessionState = CreateTestSessionState(sessionId, """{"score": 5, "turn": 3}""");

        _mockSessionStateRepo.Setup(r => r.GetBySessionIdAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessionState);
        _mockUnitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var stateChanges = new Dictionary<string, object> { { "score", 10 } };
        var command = new ConfirmStateChangeCommand(
            sessionId,
            stateChanges,
            userId,
            Description: "Player scored 5 points");

        // Act
        var result = await _handler.Handle(command, TestCancellationToken);

        // Assert
        result.Should().Be(MediatR.Unit.Value);
        // Snapshot is created internally - verify via side effect
        sessionState.Snapshots.Should().HaveCountGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task Handle_WithoutDescription_DoesNotCreateSnapshot()
    {
        // Arrange
        var sessionId = Guid.NewGuid();
        var userId = SessionOwnerDoubles.Creator;
        var sessionState = CreateTestSessionState(sessionId, """{"score": 5}""");
        var initialSnapshotCount = sessionState.Snapshots.Count;

        _mockSessionStateRepo.Setup(r => r.GetBySessionIdAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessionState);
        _mockUnitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var stateChanges = new Dictionary<string, object> { { "score", 10 } };
        var command = new ConfirmStateChangeCommand(sessionId, stateChanges, userId);

        // Act
        await _handler.Handle(command, TestCancellationToken);

        // Assert - no new snapshot created
        sessionState.Snapshots.Count.Should().Be(initialSnapshotCount);
    }

    [Fact]
    public async Task Handle_WithWhitespaceDescription_DoesNotCreateSnapshot()
    {
        // Arrange
        var sessionId = Guid.NewGuid();
        var userId = SessionOwnerDoubles.Creator;
        var sessionState = CreateTestSessionState(sessionId, """{"score": 5}""");
        var initialSnapshotCount = sessionState.Snapshots.Count;

        _mockSessionStateRepo.Setup(r => r.GetBySessionIdAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessionState);
        _mockUnitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var stateChanges = new Dictionary<string, object> { { "score", 10 } };
        var command = new ConfirmStateChangeCommand(
            sessionId,
            stateChanges,
            userId,
            Description: "   ");

        // Act
        await _handler.Handle(command, TestCancellationToken);

        // Assert - no new snapshot created
        sessionState.Snapshots.Count.Should().Be(initialSnapshotCount);
    }

    #endregion

    #region Concurrency Tests

    [Fact]
    public async Task Handle_WithConcurrencyConflict_PropagatesDbUpdateConcurrencyException()
    {
        // Arrange
        var sessionId = Guid.NewGuid();
        var userId = SessionOwnerDoubles.Creator;
        var sessionState = CreateTestSessionState(sessionId, """{"score": 5}""");

        _mockSessionStateRepo.Setup(r => r.GetBySessionIdAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessionState);
        _mockUnitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DbUpdateConcurrencyException("Concurrency conflict"));

        var stateChanges = new Dictionary<string, object> { { "score", 10 } };
        var command = new ConfirmStateChangeCommand(sessionId, stateChanges, userId);

        // Act & Assert — #3159: the handler must PROPAGATE DbUpdateConcurrencyException so the
        // middleware (ApiExceptionHandlerMiddleware.HandleConcurrencyConflictAsync) maps it to
        // HTTP 409 with header X-Warning-Code: concurrent-edit. Wrapping it as
        // InvalidOperationException made the middleware return 500, hiding the "reload & retry" prompt.
        Func<Task> act = async () => await _handler.Handle(command, TestCancellationToken);
        await act.Should().ThrowAsync<DbUpdateConcurrencyException>();
    }

    #endregion

    #region Repository Verification Tests

    [Fact]
    public async Task Handle_VerifiesSessionStateRepositoryCalled()
    {
        // Arrange
        var sessionId = Guid.NewGuid();
        var userId = SessionOwnerDoubles.Creator;
        var sessionState = CreateTestSessionState(sessionId, """{"score": 5}""");

        _mockSessionStateRepo.Setup(r => r.GetBySessionIdAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessionState);
        _mockUnitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var stateChanges = new Dictionary<string, object> { { "score", 10 } };
        var command = new ConfirmStateChangeCommand(sessionId, stateChanges, userId);

        // Act
        await _handler.Handle(command, TestCancellationToken);

        // Assert
        _mockSessionStateRepo.Verify(
            r => r.GetBySessionIdAsync(sessionId, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_VerifiesUnitOfWorkSaveChangesCalled()
    {
        // Arrange
        var sessionId = Guid.NewGuid();
        var userId = SessionOwnerDoubles.Creator;
        var sessionState = CreateTestSessionState(sessionId, """{"score": 5}""");

        _mockSessionStateRepo.Setup(r => r.GetBySessionIdAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessionState);
        _mockUnitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var stateChanges = new Dictionary<string, object> { { "score", 10 } };
        var command = new ConfirmStateChangeCommand(sessionId, stateChanges, userId);

        // Act
        await _handler.Handle(command, TestCancellationToken);

        // Assert
        _mockUnitOfWork.Verify(
            u => u.SaveChangesAsync(It.IsAny<CancellationToken>()),
            Times.Once);
    }

    #endregion

    #region Turn Number Extraction Tests

    [Fact]
    public async Task Handle_WithTurnInState_SnapshotIsCreated()
    {
        // Arrange
        var sessionId = Guid.NewGuid();
        var userId = SessionOwnerDoubles.Creator;
        var sessionState = CreateTestSessionState(sessionId, """{"score": 5, "turn": 7}""");
        var initialSnapshotCount = sessionState.Snapshots.Count;

        _mockSessionStateRepo.Setup(r => r.GetBySessionIdAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessionState);
        _mockUnitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var stateChanges = new Dictionary<string, object> { { "score", 10 } };
        var command = new ConfirmStateChangeCommand(
            sessionId,
            stateChanges,
            userId,
            Description: "Score update");

        // Act
        await _handler.Handle(command, TestCancellationToken);

        // Assert — #5254: the snapshot is on the turn the state is at. «Turn number is implementation
        // detail» said this test, and every snapshot was landing on turn 1: the number came back from
        // the JSON boxed as a double, so GetCurrentTurn never recognised it and fell back to 1.
        sessionState.Snapshots.Should().HaveCount(initialSnapshotCount + 1);
        sessionState.Snapshots.Should().ContainSingle(s => s.Description == "Score update")
            .Which.TurnNumber.Should().Be(7);
    }

    [Fact]
    public async Task Handle_PersistsTheStateThroughTheRepository_BeforeSaving()
    {
        // #5254: the state is read AsNoTracking; without UpdateAsync, SaveChanges had nothing to write
        // and the route answered 204 for a change that was never saved.
        var sessionId = Guid.NewGuid();
        var sessionState = CreateTestSessionState(sessionId, """{"score": 5, "turn": 2}""");
        var calls = new List<string>();

        _mockSessionStateRepo.Setup(r => r.GetBySessionIdAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessionState);
        _mockSessionStateRepo.Setup(r => r.UpdateAsync(sessionState, It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("update"))
            .Returns(Task.CompletedTask);
        _mockUnitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("save"))
            .ReturnsAsync(1);

        await _handler.Handle(
            new ConfirmStateChangeCommand(sessionId, new Dictionary<string, object> { { "score", 10 } }, SessionOwnerDoubles.Creator),
            TestCancellationToken);

        calls.Should().Equal("update", "save");
    }

    [Fact]
    public async Task Handle_WithoutTurnInState_SnapshotIsCreated()
    {
        // Arrange
        var sessionId = Guid.NewGuid();
        var userId = SessionOwnerDoubles.Creator;
        var sessionState = CreateTestSessionState(sessionId, """{"score": 5}""");
        var initialSnapshotCount = sessionState.Snapshots.Count;

        _mockSessionStateRepo.Setup(r => r.GetBySessionIdAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessionState);
        _mockUnitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var stateChanges = new Dictionary<string, object> { { "score", 10 } };
        var command = new ConfirmStateChangeCommand(
            sessionId,
            stateChanges,
            userId,
            Description: "Score update");

        // Act
        await _handler.Handle(command, TestCancellationToken);

        // Assert - snapshot should be created with default turn
        sessionState.Snapshots.Should().HaveCount(initialSnapshotCount + 1);
        sessionState.Snapshots.Should().ContainSingle(s => s.Description == "Score update")
            .Which.TurnNumber.Should().Be(1);
    }

    #endregion

    #region Data Type Tests

    [Fact]
    public async Task Handle_WithStringValue_AppliesCorrectly()
    {
        // Arrange
        var sessionId = Guid.NewGuid();
        var userId = SessionOwnerDoubles.Creator;
        var sessionState = CreateTestSessionState(sessionId, """{"currentPlayer": "Marco"}""");

        _mockSessionStateRepo.Setup(r => r.GetBySessionIdAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessionState);
        _mockUnitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var stateChanges = new Dictionary<string, object> { { "currentPlayer", "Luca" } };
        var command = new ConfirmStateChangeCommand(sessionId, stateChanges, userId);

        // Act
        var result = await _handler.Handle(command, TestCancellationToken);

        // Assert
        result.Should().Be(MediatR.Unit.Value);
    }

    [Fact]
    public async Task Handle_WithBooleanValue_AppliesCorrectly()
    {
        // Arrange
        var sessionId = Guid.NewGuid();
        var userId = SessionOwnerDoubles.Creator;
        var sessionState = CreateTestSessionState(sessionId, """{"gameEnded": false}""");

        _mockSessionStateRepo.Setup(r => r.GetBySessionIdAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessionState);
        _mockUnitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var stateChanges = new Dictionary<string, object> { { "gameEnded", true } };
        var command = new ConfirmStateChangeCommand(sessionId, stateChanges, userId);

        // Act
        var result = await _handler.Handle(command, TestCancellationToken);

        // Assert
        result.Should().Be(MediatR.Unit.Value);
    }

    [Fact]
    public async Task Handle_WithDoubleValue_AppliesCorrectly()
    {
        // Arrange
        var sessionId = Guid.NewGuid();
        var userId = SessionOwnerDoubles.Creator;
        var sessionState = CreateTestSessionState(sessionId, """{"rating": 0.0}""");

        _mockSessionStateRepo.Setup(r => r.GetBySessionIdAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessionState);
        _mockUnitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var stateChanges = new Dictionary<string, object> { { "rating", 4.5 } };
        var command = new ConfirmStateChangeCommand(sessionId, stateChanges, userId);

        // Act
        var result = await _handler.Handle(command, TestCancellationToken);

        // Assert
        result.Should().Be(MediatR.Unit.Value);
    }

    #endregion

    #region Helper Methods

    private static GameSessionState CreateTestSessionState(Guid sessionId, string stateJson)
    {
        var initialState = JsonDocument.Parse(stateJson);
        return GameSessionState.Create(
            id: Guid.NewGuid(),
            gameSessionId: sessionId,
            templateId: Guid.NewGuid(),
            initialState: initialState,
            createdBy: "test-user");
    }

    #endregion
}
