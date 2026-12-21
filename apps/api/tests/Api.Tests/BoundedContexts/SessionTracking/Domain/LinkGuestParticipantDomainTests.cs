using Api.BoundedContexts.SessionTracking.Domain.Entities;
using Api.BoundedContexts.SessionTracking.Domain.Enums;
using Api.BoundedContexts.SessionTracking.Domain.ValueObjects;
using Api.Middleware.Exceptions;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.SessionTracking.Domain;

/// <summary>
/// #5368: a seat proposed at the live table joins the tracking session as a guest; when its account accepts, that
/// guest participant becomes the account's, under the seat's new name, so the close still matches the two.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SessionTracking")]
[Trait("Issue", "5368")]
public sealed class LinkGuestParticipantDomainTests
{
    private readonly Guid _owner = Guid.NewGuid();
    private readonly Guid _account = Guid.NewGuid();

    private Session SessionWithAGuest(string guestName = "Il Capitano")
    {
        var session = Session.Create(_owner, Guid.NewGuid(), SessionType.GameSpecific);
        session.AddParticipant(ParticipantInfo.Create(guestName, isOwner: false, joinOrder: 2));
        return session;
    }

    [Fact]
    public void LinksTheGuest_ByItsExactName_AndRenamesIt()
    {
        var session = SessionWithAGuest();

        session.LinkGuestParticipant("Il Capitano", _account, "Luca").Should().BeTrue();

        session.Participants.Should().ContainSingle(p => p.UserId == _account).Which.DisplayName.Should().Be("Luca");
        session.Participants.Should().NotContain(p => p.DisplayName == "Il Capitano");
    }

    [Theory]
    [InlineData("il capitano")] // the close matches a guest by the exact name, so must this
    [InlineData("Altro")]
    public void ChangesNothing_WithoutAGuestOfThatName(string guestName)
    {
        var session = SessionWithAGuest();

        session.LinkGuestParticipant(guestName, _account, "Luca").Should().BeFalse();

        session.Participants.Should().NotContain(p => p.UserId == _account);
    }

    [Fact]
    public void ChangesNothing_WhenTheAccountIsAlreadyAParticipant()
    {
        var session = SessionWithAGuest();
        session.AddParticipant(ParticipantInfo.Create("Luca", isOwner: false, joinOrder: 3), _account);

        session.LinkGuestParticipant("Il Capitano", _account, "Luca").Should().BeFalse();

        session.Participants.Should().ContainSingle(p => p.UserId == _account);
        session.Participants.Should().Contain(p => p.UserId == null && p.DisplayName == "Il Capitano");
    }

    [Fact]
    public void IsRefused_OnAFinalizedSession()
    {
        var session = SessionWithAGuest();
        session.Finalize();

        FluentActions.Invoking(() => session.LinkGuestParticipant("Il Capitano", _account, "Luca"))
            .Should().Throw<ConflictException>();
    }
}
