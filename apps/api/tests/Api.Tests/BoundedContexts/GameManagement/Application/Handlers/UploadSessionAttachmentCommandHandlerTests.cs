using Api.BoundedContexts.GameManagement.Application.Commands;
using Api.BoundedContexts.GameManagement.Application.Queries;
using Api.BoundedContexts.GameManagement.Application.Services;
using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Entities.SessionAttachment;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.Tests.Constants;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using FluentAssertions;

namespace Api.Tests.BoundedContexts.GameManagement.Application.Handlers;

/// <summary>
/// The seats these sessions start with are guest seats (no user), so the cases outside «Authorization» upload as the
/// session creator, which #5485 (E2) allows for a guest seat.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
public sealed class UploadSessionAttachmentCommandHandlerTests : IDisposable
{
    private readonly Mock<ILiveSessionRepository> _sessionRepoMock;
    private readonly Mock<ISessionAttachmentRepository> _attachmentRepoMock;
    private readonly Mock<ISessionAttachmentService> _attachmentServiceMock;
    private readonly Mock<ILogger<UploadSessionAttachmentCommandHandler>> _loggerMock;
    private readonly UploadSessionAttachmentCommandHandler _sut;
    private readonly MemoryStream _dummyStream;

    public UploadSessionAttachmentCommandHandlerTests()
    {
        _sessionRepoMock = new Mock<ILiveSessionRepository>();
        _attachmentRepoMock = new Mock<ISessionAttachmentRepository>();
        _attachmentServiceMock = new Mock<ISessionAttachmentService>();
        _loggerMock = new Mock<ILogger<UploadSessionAttachmentCommandHandler>>();

        _sut = new UploadSessionAttachmentCommandHandler(
            _sessionRepoMock.Object,
            _attachmentRepoMock.Object,
            _attachmentServiceMock.Object,
            _loggerMock.Object);

        _dummyStream = new MemoryStream(new byte[2048]);
    }

    public void Dispose()
    {
        _dummyStream.Dispose();
    }

    #region Happy Path

    [Fact]
    public async Task Handle_WithValidCommand_ReturnsAttachmentDto()
    {
        var sessionId = Guid.NewGuid();
        var session = CreateSessionInProgress(sessionId);
        var playerId = session.Players[0].Id;

        SetupSessionRepo(sessionId, session);
        SetupAttachmentCount(0);
        SetupUploadSuccess();

        var command = CreateCommand(sessionId, playerId, session.CreatedByUserId!.Value);
        var result = await _sut.Handle(command, CancellationToken.None);

        result.SessionId.Should().Be(sessionId);
        result.PlayerId.Should().Be(playerId);
        result.AttachmentType.Should().Be(AttachmentType.BoardState);
        result.ContentType.Should().Be("image/jpeg");
    }

    [Fact]
    public async Task Handle_WithValidCommand_PersistsAttachment()
    {
        var sessionId = Guid.NewGuid();
        var session = CreateSessionInProgress(sessionId);
        var playerId = session.Players[0].Id;

        SetupSessionRepo(sessionId, session);
        SetupAttachmentCount(0);
        SetupUploadSuccess();

        var command = CreateCommand(sessionId, playerId, session.CreatedByUserId!.Value);
        await _sut.Handle(command, CancellationToken.None);

        _attachmentRepoMock.Verify(
            x => x.AddAsync(It.IsAny<SessionAttachment>(), It.IsAny<CancellationToken>()), Times.Once);
        _attachmentRepoMock.Verify(
            x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(LiveSessionStatus.Setup)]
    [InlineData(LiveSessionStatus.InProgress)]
    [InlineData(LiveSessionStatus.Paused)]
    public async Task Handle_WithAllowedSessionStatus_Succeeds(LiveSessionStatus status)
    {
        var sessionId = Guid.NewGuid();
        var session = CreateSessionInStatus(sessionId, status);
        var playerId = session.Players[0].Id;

        SetupSessionRepo(sessionId, session);
        SetupAttachmentCount(0);
        SetupUploadSuccess();

        var command = CreateCommand(sessionId, playerId, session.CreatedByUserId!.Value);
        var result = await _sut.Handle(command, CancellationToken.None);

        result.Should().NotBeNull();
    }

    #endregion

    #region Session Validation

    [Fact]
    public async Task Handle_WhenSessionNotFound_ThrowsNotFoundException()
    {
        _sessionRepoMock
            .Setup(x => x.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((LiveGameSession?)null);

        var command = CreateCommand(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        var act =
            () => _sut.Handle(command, CancellationToken.None);
        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task Handle_WhenSessionCompleted_ThrowsConflictException()
    {
        var sessionId = Guid.NewGuid();
        var session = CreateCompletedSession(sessionId);

        SetupSessionRepo(sessionId, session);

        var command = CreateCommand(sessionId, session.Players[0].Id, session.CreatedByUserId!.Value);

        var act =
            () => _sut.Handle(command, CancellationToken.None);
        await act.Should().ThrowAsync<ConflictException>();
    }

    [Fact]
    public async Task Handle_WhenSessionCreated_ThrowsConflictException()
    {
        var sessionId = Guid.NewGuid();
        var session = LiveGameSession.Create(sessionId, Guid.NewGuid(), "Test", TimeProvider.System);
        // Status is Created (no players added yet)

        SetupSessionRepo(sessionId, session);

        var command = CreateCommand(sessionId, Guid.NewGuid(), session.CreatedByUserId!.Value);

        var act =
            () => _sut.Handle(command, CancellationToken.None);
        await act.Should().ThrowAsync<ConflictException>();
    }

    #endregion

    #region Player Validation

    [Fact]
    public async Task Handle_WhenPlayerNotInSession_ThrowsNotFoundException()
    {
        var sessionId = Guid.NewGuid();
        var session = CreateSessionInProgress(sessionId);
        var unknownPlayerId = Guid.NewGuid();

        SetupSessionRepo(sessionId, session);

        var command = CreateCommand(sessionId, unknownPlayerId, session.CreatedByUserId!.Value);

        var act =
            () => _sut.Handle(command, CancellationToken.None);
        await act.Should().ThrowAsync<NotFoundException>();
    }

    #endregion

    #region Authorization (#5485, E2)

    [Fact]
    public async Task Handle_APlayerForTheirOwnSeat_Succeeds()
    {
        var sessionId = Guid.NewGuid();
        var session = CreateSessionInProgress(sessionId);
        var user = Guid.NewGuid();
        var seat = session.AddPlayer(user, "B", PlayerColor.Blue, TimeProvider.System);

        SetupSessionRepo(sessionId, session);
        SetupAttachmentCount(0);
        SetupUploadSuccess();

        var result = await _sut.Handle(CreateCommand(sessionId, seat.Id, user), CancellationToken.None);

        result.PlayerId.Should().Be(seat.Id);
    }

    [Fact]
    public async Task Handle_APlayerForAnotherRegisteredSeat_ThrowsAccessDenied_AndStoresNothing()
    {
        var sessionId = Guid.NewGuid();
        var session = CreateSessionInProgress(sessionId);
        var otherSeat = session.AddPlayer(Guid.NewGuid(), "A", PlayerColor.Blue, TimeProvider.System);
        var caller = Guid.NewGuid();
        session.AddPlayer(caller, "B", PlayerColor.Green, TimeProvider.System);

        SetupSessionRepo(sessionId, session);
        SetupAttachmentCount(0);
        SetupUploadSuccess();

        var act = () => _sut.Handle(CreateCommand(sessionId, otherSeat.Id, caller), CancellationToken.None);

        await act.Should().ThrowAsync<AccessDeniedException>();
        VerifyNothingStored();
    }

    [Fact]
    public async Task Handle_TheCreatorForARegisteredPlayersSeat_ThrowsAccessDenied()
    {
        var sessionId = Guid.NewGuid();
        var session = CreateSessionInProgress(sessionId);
        var otherSeat = session.AddPlayer(Guid.NewGuid(), "B", PlayerColor.Blue, TimeProvider.System);

        SetupSessionRepo(sessionId, session);
        SetupAttachmentCount(0);
        SetupUploadSuccess();

        var act = () => _sut.Handle(
            CreateCommand(sessionId, otherSeat.Id, session.CreatedByUserId!.Value), CancellationToken.None);

        await act.Should().ThrowAsync<AccessDeniedException>("the seat belongs to its player, creator or not");
        VerifyNothingStored();
    }

    [Fact]
    public async Task Handle_SomeoneOtherThanTheCreatorForAGuestSeat_ThrowsAccessDenied()
    {
        var sessionId = Guid.NewGuid();
        var session = CreateSessionInProgress(sessionId);
        var caller = Guid.NewGuid();
        session.AddPlayer(caller, "B", PlayerColor.Blue, TimeProvider.System);

        SetupSessionRepo(sessionId, session);
        SetupAttachmentCount(0);
        SetupUploadSuccess();

        var act = () => _sut.Handle(CreateCommand(sessionId, session.Players[0].Id, caller), CancellationToken.None);

        await act.Should().ThrowAsync<AccessDeniedException>("guest seats are uploaded for by the creator");
        VerifyNothingStored();
    }

    [Fact]
    public async Task Handle_AnEmptyCallerForASeatWhoseUserIsEmpty_ThrowsAccessDenied()
    {
        // The domain lets a seat carry Guid.Empty as its user: an empty caller must not match it.
        var sessionId = Guid.NewGuid();
        var session = CreateSessionInProgress(sessionId);
        var emptySeat = session.AddPlayer(Guid.Empty, "Vuoto", PlayerColor.Blue, TimeProvider.System);

        SetupSessionRepo(sessionId, session);
        SetupAttachmentCount(0);
        SetupUploadSuccess();

        var act = () => _sut.Handle(CreateCommand(sessionId, emptySeat.Id, Guid.Empty), CancellationToken.None);

        await act.Should().ThrowAsync<AccessDeniedException>();
        VerifyNothingStored();
    }

    #endregion

    #region Attachment Count Limit

    [Fact]
    public async Task Handle_WhenAtMaxAttachments_ThrowsConflictException()
    {
        var sessionId = Guid.NewGuid();
        var session = CreateSessionInProgress(sessionId);
        var playerId = session.Players[0].Id;

        SetupSessionRepo(sessionId, session);
        SetupAttachmentCount(5); // Max is 5

        var command = CreateCommand(sessionId, playerId, session.CreatedByUserId!.Value);

        var act =
            () => _sut.Handle(command, CancellationToken.None);
        await act.Should().ThrowAsync<ConflictException>();
    }

    [Fact]
    public async Task Handle_WhenBelowMaxAttachments_Succeeds()
    {
        var sessionId = Guid.NewGuid();
        var session = CreateSessionInProgress(sessionId);
        var playerId = session.Players[0].Id;

        SetupSessionRepo(sessionId, session);
        SetupAttachmentCount(4); // Below max of 5
        SetupUploadSuccess();

        var command = CreateCommand(sessionId, playerId, session.CreatedByUserId!.Value);
        var result = await _sut.Handle(command, CancellationToken.None);

        result.Should().NotBeNull();
    }

    #endregion

    #region Upload Failure

    [Fact]
    public async Task Handle_WhenUploadFails_ThrowsInvalidOperationException()
    {
        var sessionId = Guid.NewGuid();
        var session = CreateSessionInProgress(sessionId);
        var playerId = session.Players[0].Id;

        SetupSessionRepo(sessionId, session);
        SetupAttachmentCount(0);
        _attachmentServiceMock
            .Setup(x => x.UploadAsync(
                It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Stream>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<long>(),
                It.IsAny<AttachmentType>(), It.IsAny<string?>(), It.IsAny<int?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SessionAttachmentUploadResult(false, null, null, 0, "S3 down"));

        var command = CreateCommand(sessionId, playerId, session.CreatedByUserId!.Value);

        var act =
            () => _sut.Handle(command, CancellationToken.None);
        var ex = (await act.Should().ThrowAsync<InvalidOperationException>()).Which;
        ex.Message.Should().Contain("S3 down");
    }

    #endregion

    #region Constructor Tests

    [Fact]
    public void Constructor_WithNullSessionRepo_ThrowsArgumentNullException()
    {
        var act = () =>
            new UploadSessionAttachmentCommandHandler(
                null!, _attachmentRepoMock.Object, _attachmentServiceMock.Object, _loggerMock.Object);
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Constructor_WithNullAttachmentRepo_ThrowsArgumentNullException()
    {
        var act = () =>
            new UploadSessionAttachmentCommandHandler(
                _sessionRepoMock.Object, null!, _attachmentServiceMock.Object, _loggerMock.Object);
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Constructor_WithNullAttachmentService_ThrowsArgumentNullException()
    {
        var act = () =>
            new UploadSessionAttachmentCommandHandler(
                _sessionRepoMock.Object, _attachmentRepoMock.Object, null!, _loggerMock.Object);
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Constructor_WithNullLogger_ThrowsArgumentNullException()
    {
        var act = () =>
            new UploadSessionAttachmentCommandHandler(
                _sessionRepoMock.Object, _attachmentRepoMock.Object, _attachmentServiceMock.Object, null!);
        act.Should().Throw<ArgumentNullException>();
    }

    #endregion

    #region Helpers

    private UploadSessionAttachmentCommand CreateCommand(Guid sessionId, Guid playerId, Guid requestedBy)
    {
        return new UploadSessionAttachmentCommand(
            sessionId, playerId, _dummyStream,
            "photo.jpg", "image/jpeg", 2048,
            AttachmentType.BoardState, null, null,
            RequestedBy: requestedBy);
    }

    private void VerifyNothingStored()
    {
        _attachmentRepoMock.Verify(
            x => x.CountByPlayerAndSnapshotAsync(
                It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()),
            Times.Never, "a refusal is decided before the quota is read");
        _attachmentServiceMock.Verify(
            x => x.UploadAsync(
                It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Stream>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<long>(),
                It.IsAny<AttachmentType>(), It.IsAny<string?>(), It.IsAny<int?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        _attachmentRepoMock.Verify(
            x => x.AddAsync(It.IsAny<SessionAttachment>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private void SetupSessionRepo(Guid sessionId, LiveGameSession? session)
    {
        _sessionRepoMock
            .Setup(x => x.GetByIdAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(session);
    }

    private void SetupAttachmentCount(int count)
    {
        _attachmentRepoMock
            .Setup(x => x.CountByPlayerAndSnapshotAsync(
                It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(count);
    }

    private void SetupUploadSuccess()
    {
        _attachmentServiceMock
            .Setup(x => x.UploadAsync(
                It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Stream>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<long>(),
                It.IsAny<AttachmentType>(), It.IsAny<string?>(), It.IsAny<int?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SessionAttachmentUploadResult(
                true, "path/to/photo.jpg", "path/to/thumb.jpg", 2048));
    }

    private static LiveGameSession CreateSessionInProgress(Guid? sessionId = null)
    {
        var session = LiveGameSession.Create(
            sessionId ?? Guid.NewGuid(), Guid.NewGuid(), "Test Game", TimeProvider.System);
        session.AddPlayer(null, "Player One", PlayerColor.Red, TimeProvider.System);
        session.Start(TimeProvider.System);
        return session;
    }

    private static LiveGameSession CreateSessionInStatus(Guid sessionId, LiveSessionStatus status)
    {
        var session = LiveGameSession.Create(sessionId, Guid.NewGuid(), "Test Game", TimeProvider.System);
        session.AddPlayer(null, "Player One", PlayerColor.Red, TimeProvider.System);

        if (status is LiveSessionStatus.Setup or LiveSessionStatus.InProgress or LiveSessionStatus.Paused)
        {
            session.MoveToSetup(TimeProvider.System);
        }

        if (status is LiveSessionStatus.InProgress or LiveSessionStatus.Paused)
        {
            session.Start(TimeProvider.System);
        }

        if (status == LiveSessionStatus.Paused)
        {
            session.Pause(TimeProvider.System);
        }

        return session;
    }

    private static LiveGameSession CreateCompletedSession(Guid sessionId)
    {
        var session = CreateSessionInProgress(sessionId);
        session.Complete(TimeProvider.System);
        return session;
    }

    #endregion
}
