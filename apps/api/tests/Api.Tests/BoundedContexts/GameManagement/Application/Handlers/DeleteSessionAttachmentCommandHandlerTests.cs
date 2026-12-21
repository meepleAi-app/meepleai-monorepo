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
/// #5485 (E3): a photo is deleted by its author, the player whose seat it belongs to, or by the session creator. Both
/// are read from the caller's user id. The Host role no longer counts, and neither does a seat id the client passes:
/// that id was in the open attachment list, and with it anyone could delete anything.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
public sealed class DeleteSessionAttachmentCommandHandlerTests
{
    private readonly Mock<ILiveSessionRepository> _sessionRepoMock = new();
    private readonly Mock<ISessionAttachmentRepository> _attachmentRepoMock = new();
    private readonly Mock<ISessionAttachmentService> _attachmentServiceMock = new();
    private readonly Mock<ILogger<DeleteSessionAttachmentCommandHandler>> _loggerMock = new();
    private readonly DeleteSessionAttachmentCommandHandler _sut;

    public DeleteSessionAttachmentCommandHandlerTests()
    {
        _sut = new DeleteSessionAttachmentCommandHandler(
            _sessionRepoMock.Object,
            _attachmentRepoMock.Object,
            _attachmentServiceMock.Object,
            _loggerMock.Object);
    }

    #region Happy Path

    [Fact]
    public async Task Handle_AuthorDeletes_SoftDeletesAndSaves()
    {
        var sessionId = Guid.NewGuid();
        var session = CreateSession(sessionId);
        var authorUser = Guid.NewGuid();
        var authorSeat = session.AddPlayer(authorUser, "Autore", PlayerColor.Blue, TimeProvider.System);
        var attachment = CreateAttachment(sessionId, authorSeat.Id);

        SetupMocks(sessionId, session, attachment);

        await _sut.Handle(new DeleteSessionAttachmentCommand(sessionId, attachment.Id, authorUser), CancellationToken.None);

        _attachmentRepoMock.Verify(
            x => x.SoftDeleteAsync(attachment.Id, It.IsAny<CancellationToken>()), Times.Once);
        _attachmentRepoMock.Verify(
            x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_CreatorDeletesARegisteredPlayersAttachment_SoftDeletes()
    {
        var sessionId = Guid.NewGuid();
        var session = CreateSession(sessionId);
        var otherSeat = session.AddPlayer(Guid.NewGuid(), "Altro", PlayerColor.Blue, TimeProvider.System);
        var attachment = CreateAttachment(sessionId, otherSeat.Id);

        SetupMocks(sessionId, session, attachment);

        await _sut.Handle(
            new DeleteSessionAttachmentCommand(sessionId, attachment.Id, session.CreatedByUserId!.Value), CancellationToken.None);

        _attachmentRepoMock.Verify(
            x => x.SoftDeleteAsync(attachment.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_CreatorDeletesAGuestSeatsAttachment_SoftDeletes()
    {
        var sessionId = Guid.NewGuid();
        var session = CreateSession(sessionId);
        var attachment = CreateAttachment(sessionId, session.Players[0].Id);

        SetupMocks(sessionId, session, attachment);

        await _sut.Handle(
            new DeleteSessionAttachmentCommand(sessionId, attachment.Id, session.CreatedByUserId!.Value), CancellationToken.None);

        _attachmentRepoMock.Verify(
            x => x.SoftDeleteAsync(attachment.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    #endregion

    #region Session Not Found

    [Fact]
    public async Task Handle_SessionNotFound_ThrowsNotFoundException()
    {
        _sessionRepoMock.Setup(x => x.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((LiveGameSession?)null);

        var command = new DeleteSessionAttachmentCommand(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        var act =
            () => _sut.Handle(command, CancellationToken.None);
        await act.Should().ThrowAsync<NotFoundException>();
    }

    #endregion

    #region Attachment Not Found

    [Fact]
    public async Task Handle_AttachmentNotFound_ThrowsNotFoundException()
    {
        var sessionId = Guid.NewGuid();
        var session = CreateSession(sessionId);

        _sessionRepoMock.Setup(x => x.GetByIdAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(session);
        _attachmentRepoMock.Setup(x => x.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((SessionAttachment?)null);

        var command = new DeleteSessionAttachmentCommand(sessionId, Guid.NewGuid(), session.Players[0].Id);

        var act =
            () => _sut.Handle(command, CancellationToken.None);
        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task Handle_AttachmentBelongsToDifferentSession_ThrowsNotFoundException()
    {
        var sessionId = Guid.NewGuid();
        var session = CreateSession(sessionId);
        var attachment = CreateAttachment(Guid.NewGuid(), session.Players[0].Id); // Different session

        _sessionRepoMock.Setup(x => x.GetByIdAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(session);
        _attachmentRepoMock.Setup(x => x.GetByIdAsync(attachment.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(attachment);

        var command = new DeleteSessionAttachmentCommand(sessionId, attachment.Id, session.Players[0].Id);

        var act =
            () => _sut.Handle(command, CancellationToken.None);
        await act.Should().ThrowAsync<NotFoundException>();
    }

    #endregion

    #region Authorization

    [Fact]
    public async Task Handle_AnotherLinkedPlayer_ThrowsAccessDenied_AndDeletesNothing()
    {
        var sessionId = Guid.NewGuid();
        var session = CreateSession(sessionId);
        var authorSeat = session.AddPlayer(Guid.NewGuid(), "Autore", PlayerColor.Blue, TimeProvider.System);
        var otherUser = Guid.NewGuid();
        session.AddPlayer(otherUser, "Altro", PlayerColor.Green, TimeProvider.System);
        var attachment = CreateAttachment(sessionId, authorSeat.Id);

        SetupMocks(sessionId, session, attachment);

        var act = () => _sut.Handle(
            new DeleteSessionAttachmentCommand(sessionId, attachment.Id, otherUser), CancellationToken.None);

        await act.Should().ThrowAsync<AccessDeniedException>();
        VerifyNothingDeleted();
    }

    [Fact]
    public async Task Handle_HostRoleWhoIsNotTheCreator_ThrowsAccessDenied()
    {
        var sessionId = Guid.NewGuid();
        var session = CreateSession(sessionId);
        var hostUser = Guid.NewGuid();
        session.AddPlayer(hostUser, "Co-host", PlayerColor.Blue, TimeProvider.System, PlayerRole.Host);
        var authorSeat = session.AddPlayer(Guid.NewGuid(), "Autore", PlayerColor.Green, TimeProvider.System);
        var attachment = CreateAttachment(sessionId, authorSeat.Id);

        SetupMocks(sessionId, session, attachment);

        var act = () => _sut.Handle(
            new DeleteSessionAttachmentCommand(sessionId, attachment.Id, hostUser), CancellationToken.None);

        await act.Should().ThrowAsync<AccessDeniedException>("the Host role is not the session creator");
        VerifyNothingDeleted();
    }

    [Fact]
    public async Task Handle_TheAuthorsSeatIdInPlaceOfAUser_ThrowsAccessDenied()
    {
        // The value the old ?playerId= carried, and the attachment list handed out.
        var sessionId = Guid.NewGuid();
        var session = CreateSession(sessionId);
        var authorSeat = session.AddPlayer(Guid.NewGuid(), "Autore", PlayerColor.Blue, TimeProvider.System);
        var attachment = CreateAttachment(sessionId, authorSeat.Id);

        SetupMocks(sessionId, session, attachment);

        var act = () => _sut.Handle(
            new DeleteSessionAttachmentCommand(sessionId, attachment.Id, authorSeat.Id), CancellationToken.None);

        await act.Should().ThrowAsync<AccessDeniedException>();
        VerifyNothingDeleted();
    }

    [Fact]
    public async Task Handle_ALinkedPlayerOnAGuestSeatsAttachment_ThrowsAccessDenied()
    {
        var sessionId = Guid.NewGuid();
        var session = CreateSession(sessionId);
        var otherUser = Guid.NewGuid();
        session.AddPlayer(otherUser, "Altro", PlayerColor.Blue, TimeProvider.System);
        var attachment = CreateAttachment(sessionId, session.Players[0].Id);

        SetupMocks(sessionId, session, attachment);

        var act = () => _sut.Handle(
            new DeleteSessionAttachmentCommand(sessionId, attachment.Id, otherUser), CancellationToken.None);

        await act.Should().ThrowAsync<AccessDeniedException>("a guest seat has no author but the creator");
        VerifyNothingDeleted();
    }

    [Fact]
    public async Task Handle_AnEmptyCallerOnASeatWhoseUserIsEmpty_ThrowsAccessDenied()
    {
        // The domain lets a seat carry Guid.Empty as its user: an empty caller must not match it.
        var sessionId = Guid.NewGuid();
        var session = CreateSession(sessionId);
        var emptySeat = session.AddPlayer(Guid.Empty, "Vuoto", PlayerColor.Blue, TimeProvider.System);
        var attachment = CreateAttachment(sessionId, emptySeat.Id);

        SetupMocks(sessionId, session, attachment);

        var act = () => _sut.Handle(
            new DeleteSessionAttachmentCommand(sessionId, attachment.Id, Guid.Empty), CancellationToken.None);

        await act.Should().ThrowAsync<AccessDeniedException>();
        VerifyNothingDeleted();
    }

    #endregion

    #region Constructor Null Checks

    [Fact]
    public void Constructor_NullSessionRepo_Throws()
    {
        var act = () =>
            new DeleteSessionAttachmentCommandHandler(
                null!, _attachmentRepoMock.Object, _attachmentServiceMock.Object, _loggerMock.Object);
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Constructor_NullAttachmentRepo_Throws()
    {
        var act = () =>
            new DeleteSessionAttachmentCommandHandler(
                _sessionRepoMock.Object, null!, _attachmentServiceMock.Object, _loggerMock.Object);
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Constructor_NullAttachmentService_Throws()
    {
        var act = () =>
            new DeleteSessionAttachmentCommandHandler(
                _sessionRepoMock.Object, _attachmentRepoMock.Object, null!, _loggerMock.Object);
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Constructor_NullLogger_Throws()
    {
        var act = () =>
            new DeleteSessionAttachmentCommandHandler(
                _sessionRepoMock.Object, _attachmentRepoMock.Object, _attachmentServiceMock.Object, null!);
        act.Should().Throw<ArgumentNullException>();
    }

    #endregion

    #region Null Command

    [Fact]
    public async Task Handle_NullCommand_ThrowsArgumentNullException()
    {
        var act =
            () => _sut.Handle(null!, CancellationToken.None);
        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    #endregion

    #region Helpers

    private static LiveGameSession CreateSession(Guid sessionId)
    {
        var session = LiveGameSession.Create(sessionId, Guid.NewGuid(), "Test Game", TimeProvider.System);
        session.AddPlayer(null, "Host Player", PlayerColor.Red, TimeProvider.System);
        return session;
    }

    private static SessionAttachment CreateAttachment(Guid sessionId, Guid playerId)
    {
        return SessionAttachment.Create(
            sessionId,
            playerId,
            AttachmentType.BoardState,
            "https://storage.example.com/photo.jpg",
            "image/jpeg",
            5000,
            "https://storage.example.com/thumb.jpg",
            "Test caption");
    }

    private void VerifyNothingDeleted()
    {
        _attachmentRepoMock.Verify(
            x => x.SoftDeleteAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _attachmentRepoMock.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    private void SetupMocks(Guid sessionId, LiveGameSession session, SessionAttachment attachment)
    {
        _sessionRepoMock.Setup(x => x.GetByIdAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(session);
        _attachmentRepoMock.Setup(x => x.GetByIdAsync(attachment.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(attachment);
        _attachmentRepoMock.Setup(x => x.SoftDeleteAsync(attachment.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
    }

    #endregion
}
