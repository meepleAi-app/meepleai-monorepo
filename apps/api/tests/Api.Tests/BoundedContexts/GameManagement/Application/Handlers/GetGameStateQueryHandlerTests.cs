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
/// Tests for GetGameStateQueryHandler.
/// Issue #2403: GameSessionState Entity. Issue #5236: only the session creator reads the state;
/// for anyone else the answer is the one of an unknown session (null).
/// </summary>
[Trait("Category", TestCategories.Unit)]
public class GetGameStateQueryHandlerTests
{
    private readonly Guid _sessionId = Guid.NewGuid();
    private readonly Mock<IGameSessionStateRepository> _stateRepositoryMock = new();

    private GetGameStateQueryHandler HandlerFor(Guid? ownerId) =>
        new(_stateRepositoryMock.Object, SessionOwnerDoubles.RepositoryWith(_sessionId, ownerId).Object);

    [Fact]
    public async Task Handle_WithExistingState_ReturnsStateDto()
    {
        // Arrange
        var state = CreateGameSessionState();
        _stateRepositoryMock
            .Setup(r => r.GetBySessionIdAsync(_sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(state);

        // Act
        var result = await HandlerFor(SessionOwnerDoubles.Creator)
            .Handle(new GetGameStateQuery(_sessionId, SessionOwnerDoubles.Creator), TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result!.Id.Should().Be(state.Id);
        result.GameSessionId.Should().Be(state.GameSessionId);
        result.TemplateId.Should().Be(state.TemplateId);
        result.Version.Should().Be(state.Version);
    }

    [Fact]
    public async Task Handle_WithNonExistentState_ReturnsNull()
    {
        // Arrange
        _stateRepositoryMock
            .Setup(r => r.GetBySessionIdAsync(_sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((GameSessionState?)null);

        // Act
        var result = await HandlerFor(SessionOwnerDoubles.Creator)
            .Handle(new GetGameStateQuery(_sessionId, SessionOwnerDoubles.Creator), TestContext.Current.CancellationToken);

        // Assert
        result.Should().BeNull();
    }

    [Theory]
    [MemberData(nameof(NotTheCreator))]
    public async Task Handle_WhenTheCallerIsNotTheCreator_ReturnsNullWithoutReadingTheState(Guid? ownerId)
    {
        // #5236: someone else's session, or one with no owner, reads exactly like an unknown one.
        _stateRepositoryMock
            .Setup(r => r.GetBySessionIdAsync(_sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateGameSessionState());

        var result = await HandlerFor(ownerId)
            .Handle(new GetGameStateQuery(_sessionId, SessionOwnerDoubles.Creator), TestContext.Current.CancellationToken);

        result.Should().BeNull();
        _stateRepositoryMock.Verify(r => r.GetBySessionIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenTheSessionDoesNotExist_ReturnsNull()
    {
        var result = await HandlerFor(SessionOwnerDoubles.Creator)
            .Handle(new GetGameStateQuery(Guid.NewGuid(), SessionOwnerDoubles.Creator), TestContext.Current.CancellationToken);

        result.Should().BeNull();
    }

    [Fact]
    public async Task Handle_WithAnEmptyRequester_IsRejectedBeforeReading()
    {
        var act = () => HandlerFor(ownerId: null)
            .Handle(new GetGameStateQuery(_sessionId, Guid.Empty), TestContext.Current.CancellationToken);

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
            .ReturnsAsync((GameSessionState?)null);

        // Act
        await HandlerFor(SessionOwnerDoubles.Creator).Handle(new GetGameStateQuery(_sessionId, SessionOwnerDoubles.Creator), token);

        // Assert
        _stateRepositoryMock.Verify(r => r.GetBySessionIdAsync(_sessionId, token), Times.Once);
    }

    [Fact]
    public async Task Handle_WithNullQuery_ThrowsArgumentNullException()
    {
        var act = () => HandlerFor(SessionOwnerDoubles.Creator).Handle(null!, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    public static TheoryData<Guid?> NotTheCreator() => new() { SessionOwnerDoubles.Stranger, null };

    private GameSessionState CreateGameSessionState()
    {
        return GameSessionState.Create(
            id: Guid.NewGuid(),
            gameSessionId: _sessionId,
            templateId: Guid.NewGuid(),
            initialState: JsonDocument.Parse("{\"turn\": 1, \"players\": []}"),
            createdBy: "system"
        );
    }
}
