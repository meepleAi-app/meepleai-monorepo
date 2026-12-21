using Api.BoundedContexts.Authentication.Application.DTOs;
using Api.BoundedContexts.Authentication.Application.Queries;
using Api.BoundedContexts.GameManagement.Application.Commands.LiveSessions;
using Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;
using Api.BoundedContexts.GameManagement.Application.Services;
using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.BoundedContexts.SessionTracking.Application.Commands;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.GameManagement.Application.Commands.LiveSessions;

/// <summary>
/// #5368: le due rotte live che fanno sedere qualcuno propongono il posto a un account che non è il chiamante, e le due
/// risposte dell'account (accetta, rifiuta) sono sue soltanto.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5368")]
public sealed class SeatProposalCommandHandlerTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 21, 18, 0, 0, TimeSpan.Zero));
    private readonly Mock<ILiveSessionRepository> _repo = new();
    private readonly Mock<IUnitOfWork> _uow = new();
    private readonly Mock<IMediator> _mediator = new();
    private readonly Guid _creator = Guid.NewGuid();
    private readonly Guid _stranger = Guid.NewGuid();

    public SeatProposalCommandHandlerTests()
    {
        _uow.Setup(u => u.ExecuteInTransactionAsync(It.IsAny<Func<CancellationToken, Task<Guid>>>(), It.IsAny<CancellationToken>()))
            .Returns((Func<CancellationToken, Task<Guid>> work, CancellationToken ct) => work(ct));
        Proposable(true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private void Proposable(bool allowed) =>
        _mediator.Setup(m => m.Send(It.IsAny<CanProposeSeatsQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync(allowed);

    private LiveGameSession Session(Guid? trackingSessionId = null)
    {
        var session = LiveGameSession.Create(
            Guid.NewGuid(), _creator, "Catan", _time, gameId: trackingSessionId is null ? null : Guid.NewGuid(),
            trackingSessionId: trackingSessionId);
        session.AddPlayer(_creator, "Anna", PlayerColor.Red, _time);
        _repo.Setup(r => r.GetByIdAsync(session.Id, It.IsAny<CancellationToken>())).ReturnsAsync(session);
        return session;
    }

    private AddPlayerToLiveSessionCommandHandler AddHandler() =>
        new(_repo.Object, _time, _uow.Object, _mediator.Object);

    private CreateLiveSessionCommandHandler CreateHandler(Action<LiveGameSession> onAdd)
    {
        var repo = new Mock<ILiveSessionRepository>();
        repo.Setup(r => r.AddAsync(It.IsAny<LiveGameSession>(), It.IsAny<CancellationToken>()))
            .Callback<LiveGameSession, CancellationToken>((s, _) => onAdd(s))
            .Returns(Task.CompletedTask);
        return new CreateLiveSessionCommandHandler(repo.Object, _time, _uow.Object, Mock.Of<ICompanionSessionService>(),
            Mock.Of<IGameNightEventRepository>(), _mediator.Object, NullLogger<CreateLiveSessionCommandHandler>.Instance);
    }

    private void Profile(Guid userId, string displayName, string email) =>
        _mediator.Setup(m => m.Send(It.Is<GetUserByIdQuery>(q => q.UserId == userId), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserDto(userId, email, displayName, "user", "free", _time.GetUtcNow().UtcDateTime, false, null, 1, 0));

    // ── POST /live-sessions/{id}/players ────────────────────────────────────────────

    [Fact]
    public async Task AddPlayer_ByTheCreator_ForAnotherAccount_SeatsAGuestWithAProposal()
    {
        var session = Session();

        var id = await AddHandler().Handle(new AddPlayerToLiveSessionCommand(
            session.Id, "Luca", PlayerColor.Blue, UserId: _stranger, RequestedByUserId: _creator), Ct);

        var seat = session.Players.Single(p => p.Id == id);
        seat.UserId.Should().BeNull("the account gets nothing until it accepts");
        seat.ProposedUserId.Should().Be(_stranger);
        _mediator.Verify(m => m.Send(
            It.Is<CanProposeSeatsQuery>(q => q.ProposerId == _creator && q.UserIds.SequenceEqual(new[] { _stranger })),
            It.IsAny<CancellationToken>()), Times.Once);
        _uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AddPlayer_ByTheCreator_ForThemselves_LinksAtOnce()
    {
        var session = LiveGameSession.Create(Guid.NewGuid(), _creator, "Catan", _time);
        _repo.Setup(r => r.GetByIdAsync(session.Id, It.IsAny<CancellationToken>())).ReturnsAsync(session);

        var id = await AddHandler().Handle(new AddPlayerToLiveSessionCommand(
            session.Id, "Anna", PlayerColor.Red, UserId: _creator, RequestedByUserId: _creator), Ct);

        session.Players.Single(p => p.Id == id).UserId.Should().Be(_creator);
        _mediator.Verify(m => m.Send(It.IsAny<CanProposeSeatsQuery>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AddPlayer_ForAnAccountThatCannotBeProposed_Is422_AndSeatsNobody()
    {
        var session = Session();
        Proposable(false);

        var act = () => AddHandler().Handle(new AddPlayerToLiveSessionCommand(
            session.Id, "Luca", PlayerColor.Blue, UserId: _stranger, RequestedByUserId: _creator), Ct);

        (await act.Should().ThrowAsync<UnprocessableEntityException>()).Which.ErrorCode.Should().Be("player_not_found");
        session.Players.Should().ContainSingle("only the creator's seat");
        _uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AddPlayer_ByAParticipantWhoIsNotTheCreator_Is403_BeforeTheIdIsLookedAt()
    {
        var session = Session();

        var act = () => AddHandler().Handle(new AddPlayerToLiveSessionCommand(
            session.Id, "Luca", PlayerColor.Blue, UserId: _stranger, RequestedByUserId: Guid.NewGuid()), Ct);

        await act.Should().ThrowAsync<ForbiddenException>();
        _mediator.Verify(m => m.Send(It.IsAny<CanProposeSeatsQuery>(), It.IsAny<CancellationToken>()), Times.Never,
            "a 422 for a missing id would tell a non-creator which ids exist");
    }

    [Fact]
    public async Task AddPlayer_WithATrackingSession_JoinsItAsAGuest()
    {
        var trackingId = Guid.NewGuid();
        var session = Session(trackingId);

        await AddHandler().Handle(new AddPlayerToLiveSessionCommand(
            session.Id, "Luca", PlayerColor.Blue, UserId: _stranger, RequestedByUserId: _creator), Ct);

        _mediator.Verify(m => m.Send(
            It.Is<AddParticipantCommand>(c => c.SessionId == trackingId && c.UserId == null && c.DisplayName == "Luca"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    // ── POST /live-sessions with initialPlayers ─────────────────────────────────────

    [Fact]
    public async Task Create_WithAnotherAccountInTheRoster_ProposesItsSeat()
    {
        LiveGameSession? added = null;
        await CreateHandler(s => added = s).Handle(new CreateLiveSessionCommand(
            UserId: _creator, GameName: "Catan", GameId: null,
            InitialPlayers: [new(_creator, "Anna"), new(_stranger, "Luca"), new(null, "Ospite")]), Ct);

        added.Should().NotBeNull();
        added!.Players.Select(p => (p.UserId, p.ProposedUserId, p.DisplayName)).Should().BeEquivalentTo(new[]
        {
            ((Guid?)_creator, (Guid?)null, "Anna"),
            ((Guid?)null, (Guid?)_stranger, "Luca"),
            ((Guid?)null, (Guid?)null, "Ospite"),
        });
    }

    [Fact]
    public async Task Create_WithAnAccountThatCannotBeProposed_Is422_AndWritesNothing()
    {
        Proposable(false);
        LiveGameSession? added = null;

        var act = () => CreateHandler(s => added = s).Handle(new CreateLiveSessionCommand(
            UserId: _creator, GameName: "Catan", GameId: null, InitialPlayers: [new(_stranger, "Luca")]), Ct);

        (await act.Should().ThrowAsync<UnprocessableEntityException>()).Which.ErrorCode.Should().Be("player_not_found");
        added.Should().BeNull();
        _uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Create_ForAGameNight_SeatsTheNightRosterAsItIs()
    {
        // A game night is the only caller that adopts a tracking session; who may sit at a night is #5497's rule.
        var companion = new Mock<ICompanionSessionService>();
        companion.Setup(c => c.IsOwnedByAsync(It.IsAny<Guid>(), _creator, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        LiveGameSession? added = null;
        var repo = new Mock<ILiveSessionRepository>();
        repo.Setup(r => r.AddAsync(It.IsAny<LiveGameSession>(), It.IsAny<CancellationToken>()))
            .Callback<LiveGameSession, CancellationToken>((s, _) => added = s).Returns(Task.CompletedTask);
        var sut = new CreateLiveSessionCommandHandler(repo.Object, _time, _uow.Object, companion.Object,
            Mock.Of<IGameNightEventRepository>(), _mediator.Object, NullLogger<CreateLiveSessionCommandHandler>.Instance);

        await sut.Handle(new CreateLiveSessionCommand(
            UserId: _creator, GameName: "Catan", GameId: Guid.NewGuid(), ExistingTrackingSessionId: Guid.NewGuid(),
            InitialPlayers: [new(_creator, "Anna"), new(_stranger, "Luca")]), Ct);

        added!.Players.Should().Contain(p => p.UserId == _stranger && p.ProposedUserId == null);
        _mediator.Verify(m => m.Send(It.IsAny<CanProposeSeatsQuery>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── accept / decline ────────────────────────────────────────────────────────────

    private AcceptLiveSeatProposalCommandHandler AcceptHandler() => new(_repo.Object, _time, _uow.Object, _mediator.Object);

    [Fact]
    public async Task Accept_LinksTheSeat_WithTheProfileName_MadeUniqueAtTheTable()
    {
        var session = Session();
        session.AddPlayer(null, "Luca", PlayerColor.Green, _time);
        var seat = session.AddProposedPlayer(_stranger, "Il Capitano", PlayerColor.Blue, _time);
        Profile(_stranger, "Luca", "luca.bianchi@example.test");

        var id = await AcceptHandler().Handle(new AcceptLiveSeatProposalCommand(session.Id, _stranger), Ct);

        id.Should().Be(seat.Id);
        seat.UserId.Should().Be(_stranger);
        seat.DisplayName.Should().Be("Luca (2)", "the profile name, written by the server, and «Luca» is taken");
        _uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Accept_WithAProfileNameThatIsTheAddress_TakesTheNeutralName_NotTheProposersLabel()
    {
        var session = Session();
        var seat = session.AddProposedPlayer(_stranger, "Il Capitano", PlayerColor.Blue, _time);
        Profile(_stranger, "luca.bianchi", "luca.bianchi@example.test");

        await AcceptHandler().Handle(new AcceptLiveSeatProposalCommand(session.Id, _stranger), Ct);

        seat.DisplayName.Should().Be("Giocatore");
    }

    [Fact]
    public async Task Accept_WithATrackingSession_LinksTheGuestParticipant_ByItsOldName()
    {
        var trackingId = Guid.NewGuid();
        var session = Session(trackingId);
        session.AddProposedPlayer(_stranger, "Il Capitano", PlayerColor.Blue, _time);
        Profile(_stranger, "Luca", "luca.bianchi@example.test");

        await AcceptHandler().Handle(new AcceptLiveSeatProposalCommand(session.Id, _stranger), Ct);

        _mediator.Verify(m => m.Send(
            It.Is<LinkGuestParticipantCommand>(c => c.SessionId == trackingId && c.GuestDisplayName == "Il Capitano"
                && c.UserId == _stranger && c.DisplayName == "Luca" && c.RequestedBy == _creator),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Accept_WithoutAProposalForTheCaller_Is404()
    {
        var session = Session();
        session.AddProposedPlayer(_stranger, "Luca", PlayerColor.Blue, _time);
        var someoneElse = Guid.NewGuid();

        var act = () => AcceptHandler().Handle(new AcceptLiveSeatProposalCommand(session.Id, someoneElse), Ct);

        await act.Should().ThrowAsync<NotFoundException>();
        session.Players.Should().NotContain(p => p.UserId == someoneElse);
    }

    [Fact]
    public async Task Accept_OnACompletedGame_Is409()
    {
        var session = Session();
        session.AddProposedPlayer(_stranger, "Luca", PlayerColor.Blue, _time);
        session.Start(_time);
        session.Complete(_time);

        var act = () => AcceptHandler().Handle(new AcceptLiveSeatProposalCommand(session.Id, _stranger), Ct);

        await act.Should().ThrowAsync<ConflictException>();
    }

    [Fact]
    public async Task Decline_LeavesTheSeatAGuest()
    {
        var session = Session();
        var seat = session.AddProposedPlayer(_stranger, "Luca", PlayerColor.Blue, _time);

        var id = await new DeclineLiveSeatProposalCommandHandler(_repo.Object, _time, _uow.Object)
            .Handle(new DeclineLiveSeatProposalCommand(session.Id, _stranger), Ct);

        id.Should().Be(seat.Id);
        seat.UserId.Should().BeNull();
        seat.ProposedUserId.Should().BeNull();
        seat.DisplayName.Should().Be("Luca");
        _uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }
}
