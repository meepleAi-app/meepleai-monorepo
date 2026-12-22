using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.GameManagement.Domain.Events;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Domain.Exceptions;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Api.Tests.BoundedContexts.GameManagement.Domain.Entities;

/// <summary>
/// #5368: un posto proposto a un account è un ospite finché l'account non accetta. La proposta vive in
/// <see cref="LiveSessionPlayer.ProposedUserId"/>, fuori dalla colonna che dà diritti (<see cref="LiveSessionPlayer.UserId"/>).
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5368")]
public sealed class LiveGameSession_SeatProposalTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 21, 18, 0, 0, TimeSpan.Zero));
    private readonly Guid _creator = Guid.NewGuid();
    private readonly Guid _stranger = Guid.NewGuid();

    private LiveGameSession NewSession()
    {
        var session = LiveGameSession.Create(Guid.NewGuid(), _creator, "Catan", _time);
        session.AddPlayer(_creator, "Anna", PlayerColor.Red, _time);
        session.ClearDomainEvents();
        return session;
    }

    [Fact]
    public void AddProposedPlayer_SeatsAGuest_AndKeepsTheAccountOutOfTheRights()
    {
        var session = NewSession();

        var seat = session.AddProposedPlayer(_stranger, "Luca", PlayerColor.Blue, _time);

        seat.UserId.Should().BeNull("a proposal grants nothing until it is accepted");
        seat.ProposedUserId.Should().Be(_stranger);
        seat.ProposedAt.Should().Be(_time.GetUtcNow().UtcDateTime);
        seat.AwaitsConfirmation.Should().BeTrue();
        seat.DisplayName.Should().Be("Luca");
        session.IsAuthorizedParticipant(_stranger).Should().BeFalse("the proposed account has no access to the game");
    }

    [Fact]
    public void AddProposedPlayer_RaisesTheProposalEvent_AndAGuestJoin()
    {
        var session = NewSession();

        var seat = session.AddProposedPlayer(_stranger, "Luca", PlayerColor.Blue, _time);

        var proposed = session.DomainEvents.OfType<LiveSessionSeatProposedEvent>().Should().ContainSingle().Subject;
        proposed.SessionId.Should().Be(session.Id);
        proposed.PlayerId.Should().Be(seat.Id);
        proposed.ProposedUserId.Should().Be(_stranger);
        proposed.ProposedByUserId.Should().Be(_creator);
        proposed.GameName.Should().Be("Catan");
        session.DomainEvents.OfType<LiveSessionPlayerAddedEvent>().Should().ContainSingle()
            .Which.UserId.Should().BeNull("the table hears of a guest, not of the account");
    }

    [Fact]
    public void AddProposedPlayer_RefusesTheCreator_AndASecondProposalToTheSameAccount()
    {
        var session = NewSession();
        session.AddProposedPlayer(_stranger, "Luca", PlayerColor.Blue, _time);

        FluentActions.Invoking(() => session.AddProposedPlayer(_creator, "Io", PlayerColor.Green, _time))
            .Should().Throw<DomainException>();
        FluentActions.Invoking(() => session.AddProposedPlayer(_stranger, "Luca di nuovo", PlayerColor.Green, _time))
            .Should().Throw<DomainException>();
        FluentActions.Invoking(() => session.AddPlayer(_stranger, "Luca linked", PlayerColor.Green, _time))
            .Should().Throw<DomainException>("an account with a pending proposal is not linked by another path");
    }

    [Fact]
    public void AcceptSeatProposal_LinksTheSeat_WithTheNameGiven()
    {
        var session = NewSession();
        var seat = session.AddProposedPlayer(_stranger, "Luca", PlayerColor.Blue, _time);
        session.ClearDomainEvents();

        var accepted = session.AcceptSeatProposal(_stranger, "Luca Bianchi", _time);

        accepted.Id.Should().Be(seat.Id);
        accepted.UserId.Should().Be(_stranger);
        accepted.ProposedUserId.Should().BeNull();
        accepted.ProposedAt.Should().BeNull();
        accepted.AwaitsConfirmation.Should().BeFalse();
        accepted.DisplayName.Should().Be("Luca Bianchi");
        session.IsAuthorizedParticipant(_stranger).Should().BeTrue();
        session.DomainEvents.OfType<LiveSessionSeatLinkedEvent>().Should().ContainSingle()
            .Which.UserId.Should().Be(_stranger);
    }

    [Fact]
    public void AcceptSeatProposal_WithoutAProposal_Is404()
    {
        var session = NewSession();

        FluentActions.Invoking(() => session.AcceptSeatProposal(_stranger, "Luca", _time))
            .Should().Throw<NotFoundException>();
    }

    [Fact]
    public void AcceptSeatProposal_WithANameTakenAtTheTable_IsRefused()
    {
        var session = NewSession();
        session.AddProposedPlayer(_stranger, "Luca", PlayerColor.Blue, _time);

        FluentActions.Invoking(() => session.AcceptSeatProposal(_stranger, "anna", _time))
            .Should().Throw<DomainException>("the handler makes the name unique before it reaches the domain");
    }

    [Fact]
    public void DeclineSeatProposal_LeavesAGuest()
    {
        var session = NewSession();
        var seat = session.AddProposedPlayer(_stranger, "Luca", PlayerColor.Blue, _time);

        var declined = session.DeclineSeatProposal(_stranger, _time);

        declined.Id.Should().Be(seat.Id);
        declined.UserId.Should().BeNull();
        declined.ProposedUserId.Should().BeNull();
        declined.IsActive.Should().BeTrue("the seat stays at the table, as a guest");
        declined.DisplayName.Should().Be("Luca");
        FluentActions.Invoking(() => session.AcceptSeatProposal(_stranger, "Luca", _time))
            .Should().Throw<NotFoundException>("a declined proposal cannot be accepted afterwards");
        FluentActions.Invoking(() => session.DeclineSeatProposal(_stranger, _time))
            .Should().Throw<NotFoundException>();
    }

    [Fact]
    public void Complete_DropsAPendingProposal_SoTheCloseRecordsAGuest()
    {
        var session = NewSession();
        var seat = session.AddProposedPlayer(_stranger, "Luca", PlayerColor.Blue, _time);
        session.Start(_time);
        session.ClearDomainEvents();

        session.Complete(_time);

        seat.ProposedUserId.Should().BeNull("a game closed before the answer leaves the seat a guest");
        var completed = session.DomainEvents.OfType<LiveSessionCompletedEvent>().Should().ContainSingle().Subject;
        completed.Players.Should().Contain(p => p.PlayerId == seat.Id)
            .Which.UserId.Should().BeNull("no PlayRecord row with the account of someone who never accepted");
        completed.Players.Select(p => p.UserId).Should().NotContain(_stranger);
    }

    [Fact]
    public void AcceptSeatProposal_OnACompletedGame_Is409()
    {
        var session = NewSession();
        session.AddProposedPlayer(_stranger, "Luca", PlayerColor.Blue, _time);
        session.Start(_time);
        session.Complete(_time);

        FluentActions.Invoking(() => session.AcceptSeatProposal(_stranger, "Luca", _time))
            .Should().Throw<ConflictException>();
    }

    [Fact]
    public void RemovePlayer_DropsTheProposal()
    {
        var session = NewSession();
        var seat = session.AddProposedPlayer(_stranger, "Luca", PlayerColor.Blue, _time);

        session.RemovePlayer(seat.Id, _time);

        seat.ProposedUserId.Should().BeNull();
        session.SeatProposedTo(_stranger).Should().BeNull();
        FluentActions.Invoking(() => session.AcceptSeatProposal(_stranger, "Luca", _time))
            .Should().Throw<NotFoundException>("a removed seat is not there to accept");
    }

    [Fact]
    public void AProposalAgain_AfterADecline_Is409SeatProposalDeclined_EvenWithTheDeclinedSeatGone()
    {
        var session = NewSession();
        var seat = session.AddProposedPlayer(_stranger, "Luca", PlayerColor.Blue, _time);
        session.DeclineSeatProposal(_stranger, _time);
        seat.DeclinedByUserId.Should().Be(_stranger);

        var again = () => session.AddProposedPlayer(_stranger, "Luca bis", PlayerColor.Green, _time);
        again.Should().Throw<ConflictException>()
            .Which.ErrorCode.Should().Be(LiveGameSession.SeatProposalDeclinedErrorCode);

        session.RemovePlayer(seat.Id, _time);
        seat.DeclinedByUserId.Should().Be(_stranger, "taking the declined seat away does not forget the decline");
        again.Should().Throw<ConflictException>()
            .Which.ErrorCode.Should().Be(LiveGameSession.SeatProposalDeclinedErrorCode);
        session.Players.Where(p => p.IsActive).Select(p => p.DisplayName).Should().Equal("Anna");
    }

    [Fact]
    public void AProposalAgain_AfterTheSeatWasRemovedUnanswered_IsAllowed_ForThatIsNoDecline()
    {
        var session = NewSession();
        var seat = session.AddProposedPlayer(_stranger, "Luca", PlayerColor.Blue, _time);
        session.RemovePlayer(seat.Id, _time);

        seat.DeclinedByUserId.Should().BeNull();
        session.AddProposedPlayer(_stranger, "Luca", PlayerColor.Green, _time).ProposedUserId.Should().Be(_stranger);
    }

    [Fact]
    public void ADecline_IsRememberedForThatAccountOnly()
    {
        var session = NewSession();
        var other = Guid.NewGuid();
        session.AddProposedPlayer(_stranger, "Luca", PlayerColor.Blue, _time);
        session.DeclineSeatProposal(_stranger, _time);

        session.AddProposedPlayer(other, "Paolo", PlayerColor.Green, _time).ProposedUserId.Should().Be(other);
    }

    // ── #5447: the account's consent to the seat ──────────────────────────────────────

    [Fact]
    [Trait("Issue", "5447")]
    public void AcceptSeatProposal_WritesTheConsent_AtTheTimeOfTheAnswer()
    {
        var session = NewSession();
        var seat = session.AddProposedPlayer(_stranger, "Luca", PlayerColor.Blue, _time);
        seat.ConsentedAt.Should().BeNull("a proposal is the creator's word alone");

        _time.Advance(TimeSpan.FromMinutes(5));
        var accepted = session.AcceptSeatProposal(_stranger, "Luca Bianchi", _time);

        accepted.ConsentedAt.Should().Be(_time.GetUtcNow().UtcDateTime,
            "after the answer the proposal is gone, and this is what tells an acceptance from a direct link");
    }

    [Fact]
    [Trait("Issue", "5447")]
    public void DeclineSeatProposal_WritesNoConsent()
    {
        var session = NewSession();
        session.AddProposedPlayer(_stranger, "Luca", PlayerColor.Blue, _time);

        session.DeclineSeatProposal(_stranger, _time).ConsentedAt.Should().BeNull();
    }

    [Fact]
    [Trait("Issue", "5447")]
    public void AddPlayer_LinkedByTheAccountItself_CarriesTheConsent()
    {
        var session = LiveGameSession.Create(Guid.NewGuid(), _creator, "Catan", _time);

        var own = session.AddPlayer(_creator, "Anna", PlayerColor.Red, _time, linkedByTheAccount: true);

        own.ConsentedAt.Should().Be(_time.GetUtcNow().UtcDateTime);
    }

    [Fact]
    [Trait("Issue", "5447")]
    public void AddPlayer_LinkedBySomebodyElse_CarriesNoConsent()
    {
        var session = NewSession();

        // The internal path that seats others on their behalf (a night that starts), and every link older than #5368.
        var linked = session.AddPlayer(_stranger, "Luca", PlayerColor.Blue, _time);

        linked.UserId.Should().Be(_stranger);
        linked.ConsentedAt.Should().BeNull();
    }

    [Fact]
    [Trait("Issue", "5447")]
    public void AddPlayer_AGuestCannotConsent()
    {
        var session = NewSession();

        FluentActions.Invoking(() => session.AddPlayer(null, "Ospite", PlayerColor.Blue, _time, linkedByTheAccount: true))
            .Should().Throw<ValidationException>();
    }
}
