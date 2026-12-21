using Api.BoundedContexts.SessionTracking.Application.Commands;
using Api.BoundedContexts.SessionTracking.Domain.Entities;
using Api.BoundedContexts.SessionTracking.Domain.Enums;
using Api.BoundedContexts.SessionTracking.Domain.Repositories;
using Api.BoundedContexts.SessionTracking.Domain.ValueObjects;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using FluentAssertions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.SessionTracking.Application.Handlers;

/// <summary>
/// #5368: when an account accepts a seat proposed at the live table, its guest participant in the tracking session
/// becomes the account's. Only the session's owner, or a participant, may ask for it, as for adding a participant.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SessionTracking")]
[Trait("Issue", "5368")]
public sealed class LinkGuestParticipantCommandHandlerTests
{
    private readonly Guid _owner = Guid.NewGuid();
    private readonly Guid _account = Guid.NewGuid();
    private readonly Mock<ISessionRepository> _sessions = new();
    private readonly Mock<IUnitOfWork> _unitOfWork = new();
    private readonly Session _session;

    public LinkGuestParticipantCommandHandlerTests()
    {
        _session = Session.Create(_owner, Guid.NewGuid(), SessionType.GameSpecific);
        _session.AddParticipant(ParticipantInfo.Create("Ospite M", isOwner: false, joinOrder: 2));
        _sessions.Setup(r => r.GetByIdAsync(_session.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_session);
    }

    private LinkGuestParticipantCommandHandler Handler() => new(_sessions.Object, _unitOfWork.Object);

    private LinkGuestParticipantCommand Command(Guid requestedBy, string guest = "Ospite M") =>
        new(_session.Id, guest, _account, "Marta Rossi", requestedBy);

    [Fact]
    public async Task TheOwner_LinksTheGuest_AndSaves()
    {
        var linked = await Handler().Handle(Command(_owner), TestContext.Current.CancellationToken);

        linked.Should().BeTrue();
        _session.Participants.Should().ContainSingle(p => p.UserId == _account).Which.DisplayName.Should().Be("Marta Rossi");
        _sessions.Verify(r => r.UpdateAsync(_session, It.IsAny<CancellationToken>()), Times.Once);
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task NoGuestOfThatName_ChangesAndSavesNothing()
    {
        var linked = await Handler().Handle(Command(_owner, guest: "Nessuno"), TestContext.Current.CancellationToken);

        linked.Should().BeFalse();
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AStranger_IsRefused_AndNothingChanges()
    {
        var act = () => Handler().Handle(Command(Guid.NewGuid()), TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<ForbiddenException>();
        _session.Participants.Should().NotContain(p => p.UserId == _account);
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AMissingSession_IsNotFound()
    {
        var act = () => Handler().Handle(
            new LinkGuestParticipantCommand(Guid.NewGuid(), "Ospite M", _account, "Marta Rossi", _owner),
            TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<NotFoundException>();
    }
}
