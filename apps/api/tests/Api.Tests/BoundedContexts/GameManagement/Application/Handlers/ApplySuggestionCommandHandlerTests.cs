using System.Text.Json;
using Api.BoundedContexts.GameManagement.Application.Commands;
using Api.BoundedContexts.GameManagement.Application.Queries;
using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.BoundedContexts.GameManagement.TestHelpers;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using FluentAssertions;
using Api.Tests.Constants;

namespace Api.Tests.BoundedContexts.GameManagement.Application.Handlers;

/// <summary>
/// Tests for ApplySuggestionCommandHandler.
/// Issue #2404 - Player Mode apply suggestion.
/// Issue #5236: only the session creator applies a suggestion. Here every session id is a session
/// created by <see cref="SessionOwnerDoubles.Creator"/>, unless a test says otherwise.
/// </summary>
[Trait("Category", TestCategories.Unit)]
public class ApplySuggestionCommandHandlerTests
{
    private readonly Mock<IGameSessionStateRepository> _sessionStateRepositoryMock;
    private readonly Mock<IGameSessionRepository> _sessionRepositoryMock = new();
    private readonly Mock<IUnitOfWork> _unitOfWorkMock;
    private readonly Mock<ILogger<ApplySuggestionCommandHandler>> _loggerMock;
    private readonly ApplySuggestionCommandHandler _handler;

    public ApplySuggestionCommandHandlerTests()
    {
        _sessionStateRepositoryMock = new Mock<IGameSessionStateRepository>();
        _unitOfWorkMock = new Mock<IUnitOfWork>();
        _loggerMock = new Mock<ILogger<ApplySuggestionCommandHandler>>();
        _sessionRepositoryMock
            .Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => new GameSessionBuilder().WithId(id).Build());
        _handler = new ApplySuggestionCommandHandler(
            _sessionStateRepositoryMock.Object,
            _sessionRepositoryMock.Object,
            _unitOfWorkMock.Object,
            _loggerMock.Object);
    }

    [Fact]
    public async Task Handle_WithValidSuggestion_AppliesStateChangesAndReturnsUpdatedState()
    {
        // Arrange
        var sessionState = CreateGameSessionState();
        var suggestionId = Guid.NewGuid();
        var stateChanges = new Dictionary<string, object>
        {
            { "turn", 2 },
            { "currentPlayer", "Bob" }
        };
        var command = new ApplySuggestionCommand(
            SessionId: sessionState.GameSessionId,
            SuggestionId: suggestionId,
            StateChanges: stateChanges,
            UserId: SessionOwnerDoubles.Creator);

        _sessionStateRepositoryMock
            .Setup(r => r.GetBySessionIdAsync(sessionState.GameSessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessionState);

        // Act
        var result = await _handler.Handle(command, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Id.Should().Be(sessionState.Id);

        _sessionStateRepositoryMock.Verify(
            r => r.UpdateAsync(sessionState, It.IsAny<CancellationToken>()),
            Times.Once);
        _unitOfWorkMock.Verify(
            u => u.SaveChangesAsync(It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_WithNonExistentSession_ThrowsNotFoundException()
    {
        // Arrange
        var sessionId = Guid.NewGuid();
        var command = new ApplySuggestionCommand(
            SessionId: sessionId,
            SuggestionId: Guid.NewGuid(),
            StateChanges: new Dictionary<string, object> { { "test", "value" } },
            UserId: SessionOwnerDoubles.Creator);

        _sessionStateRepositoryMock
            .Setup(r => r.GetBySessionIdAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((GameSessionState?)null);

        // Act & Assert
        var act =
            () => _handler.Handle(command, TestContext.Current.CancellationToken);
        var exception = (await act.Should().ThrowAsync<NotFoundException>()).Which;

        exception.Message.Should().Contain(sessionId.ToString());
        _unitOfWorkMock.Verify(
            u => u.SaveChangesAsync(It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_WithCancellationToken_PassesToRepository()
    {
        // Arrange
        var sessionState = CreateGameSessionState();
        var command = new ApplySuggestionCommand(
            SessionId: sessionState.GameSessionId,
            SuggestionId: Guid.NewGuid(),
            StateChanges: new Dictionary<string, object> { { "test", "value" } },
            UserId: SessionOwnerDoubles.Creator);

        using var cts = new CancellationTokenSource();
        var token = cts.Token;

        _sessionStateRepositoryMock
            .Setup(r => r.GetBySessionIdAsync(sessionState.GameSessionId, token))
            .ReturnsAsync(sessionState);

        // Act
        await _handler.Handle(command, token);

        // Assert
        _sessionStateRepositoryMock.Verify(
            r => r.GetBySessionIdAsync(sessionState.GameSessionId, token),
            Times.Once);
        _sessionStateRepositoryMock.Verify(
            r => r.UpdateAsync(sessionState, token),
            Times.Once);
        _unitOfWorkMock.Verify(
            u => u.SaveChangesAsync(token),
            Times.Once);
    }

    [Fact]
    public async Task Handle_CreatesSnapshotAfterApplyingChanges()
    {
        // Arrange
        var sessionState = CreateGameSessionState();
        var initialSnapshotCount = sessionState.Snapshots.Count;
        var command = new ApplySuggestionCommand(
            SessionId: sessionState.GameSessionId,
            SuggestionId: Guid.NewGuid(),
            StateChanges: new Dictionary<string, object> { { "action", "move" } },
            UserId: SessionOwnerDoubles.Creator);

        _sessionStateRepositoryMock
            .Setup(r => r.GetBySessionIdAsync(sessionState.GameSessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessionState);

        // Act
        await _handler.Handle(command, TestContext.Current.CancellationToken);

        // Assert - snapshot should be created
        sessionState.Snapshots.Count.Should().Be(initialSnapshotCount + 1);
    }

    [Fact]
    public async Task Handle_PutsTheSnapshotOnTheTurnOfTheState_NotOnTheSnapshotCount()
    {
        // #5258: the turn was Snapshots.Count + 1. With snapshots at turns {1, 3} that is 3 again,
        // a duplicate. The turn is now the one the state holds after the change, as in ledger/confirm.
        var sessionState = CreateGameSessionState();
        sessionState.CreateSnapshot(1, "turno 1", "system");
        sessionState.CreateSnapshot(3, "turno 3", "system");
        var command = new ApplySuggestionCommand(
            SessionId: sessionState.GameSessionId,
            SuggestionId: Guid.NewGuid(),
            StateChanges: new Dictionary<string, object> { { "turn", 4 } },
            UserId: SessionOwnerDoubles.Creator);

        _sessionStateRepositoryMock
            .Setup(r => r.GetBySessionIdAsync(sessionState.GameSessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessionState);

        await _handler.Handle(command, TestContext.Current.CancellationToken);

        sessionState.Snapshots.Select(s => s.TurnNumber).Should().Equal([1, 3, 4]);
    }

    [Fact]
    public async Task Handle_WhenTheTurnOfTheStateAlreadyHasASnapshot_AppliesTheChangeWithoutASecondOne()
    {
        // #5258: two suggestions in the same turn. A duplicate snapshot would be a 409 that throws away
        // the change too; the change applies and the turn keeps its first snapshot.
        var sessionState = CreateGameSessionState();
        sessionState.CreateSnapshot(1, "turno 1", "system");
        sessionState.CreateSnapshot(3, "turno 3", "system");
        sessionState.UpdateState(JsonDocument.Parse("{\"turn\": 3}"), "system");
        var command = new ApplySuggestionCommand(
            SessionId: sessionState.GameSessionId,
            SuggestionId: Guid.NewGuid(),
            StateChanges: new Dictionary<string, object> { { "mossa", "costruisci strada" } },
            UserId: SessionOwnerDoubles.Creator);

        _sessionStateRepositoryMock
            .Setup(r => r.GetBySessionIdAsync(sessionState.GameSessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessionState);

        await _handler.Handle(command, TestContext.Current.CancellationToken);

        sessionState.Snapshots.Select(s => (s.TurnNumber, s.Description)).Should().Equal([(1, "turno 1"), (3, "turno 3")]);
        sessionState.CurrentState.RootElement.GetProperty("mossa").GetString().Should().Be("costruisci strada");
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_IncrementsVersionAfterUpdate()
    {
        // Arrange
        var sessionState = CreateGameSessionState();
        var initialVersion = sessionState.Version;
        var command = new ApplySuggestionCommand(
            SessionId: sessionState.GameSessionId,
            SuggestionId: Guid.NewGuid(),
            StateChanges: new Dictionary<string, object> { { "update", true } },
            UserId: SessionOwnerDoubles.Creator);

        _sessionStateRepositoryMock
            .Setup(r => r.GetBySessionIdAsync(sessionState.GameSessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sessionState);

        // Act
        var result = await _handler.Handle(command, TestContext.Current.CancellationToken);

        // Assert - version should be incremented (state update + snapshot both increment)
        (sessionState.Version > initialVersion).Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(NotTheCreator))]
    public async Task Handle_WhenTheCallerIsNotTheCreator_IsForbiddenAndTouchesNothing(Guid? ownerId)
    {
        // #5236: UserId used to stamp updatedBy only — anyone could rewrite anyone's state.
        var sessionState = CreateGameSessionState();
        var handler = new ApplySuggestionCommandHandler(
            _sessionStateRepositoryMock.Object,
            SessionOwnerDoubles.RepositoryWith(sessionState.GameSessionId, ownerId).Object,
            _unitOfWorkMock.Object,
            _loggerMock.Object);
        var command = new ApplySuggestionCommand(
            SessionId: sessionState.GameSessionId,
            SuggestionId: Guid.NewGuid(),
            StateChanges: new Dictionary<string, object> { { "turn", 99 } },
            UserId: SessionOwnerDoubles.Creator);

        var act = () => handler.Handle(command, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<ForbiddenException>();
        _sessionStateRepositoryMock.Verify(
            r => r.GetBySessionIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenTheSessionDoesNotExist_IsNotFoundWithoutReadingTheState()
    {
        var handler = new ApplySuggestionCommandHandler(
            _sessionStateRepositoryMock.Object,
            new Mock<IGameSessionRepository>().Object,
            _unitOfWorkMock.Object,
            _loggerMock.Object);
        var command = new ApplySuggestionCommand(
            SessionId: Guid.NewGuid(),
            SuggestionId: Guid.NewGuid(),
            StateChanges: new Dictionary<string, object> { { "turn", 99 } },
            UserId: SessionOwnerDoubles.Creator);

        var act = () => handler.Handle(command, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<NotFoundException>();
        _sessionStateRepositoryMock.Verify(
            r => r.GetBySessionIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    public static TheoryData<Guid?> NotTheCreator() => new() { SessionOwnerDoubles.Stranger, null };

    private static GameSessionState CreateGameSessionState()
    {
        return GameSessionState.Create(
            id: Guid.NewGuid(),
            gameSessionId: Guid.NewGuid(),
            templateId: Guid.NewGuid(),
            initialState: JsonDocument.Parse("{\"turn\": 1, \"currentPlayer\": \"Alice\"}"),
            createdBy: "system"
        );
    }
}
