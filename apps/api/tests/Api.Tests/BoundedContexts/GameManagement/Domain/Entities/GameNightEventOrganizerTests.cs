using Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.GameManagement.Domain.Entities;

/// <summary>
/// #5515: a night's organizer is a user, and the key to <c>users</c> sets it to null when that user deletes the account.
/// A new night always has one; a saved night may come back without one, and the empty guid is no organizer in either.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
public sealed class GameNightEventOrganizerTests
{
    private static readonly DateTimeOffset Later = DateTimeOffset.UtcNow.AddDays(7);

    [Fact]
    public void Create_WithTheEmptyGuidAsOrganizer_Throws()
    {
        var act = () => GameNightEvent.Create(Guid.Empty, "Friday Night Catan", Later);

        act.Should().Throw<ArgumentException>().WithParameterName("organizerId");
    }

    [Fact]
    public void CreateAdHoc_WithTheEmptyGuidAsOrganizer_Throws()
    {
        var act = () => GameNightEvent.CreateAdHoc(Guid.Empty, "Serata improvvisata", Guid.NewGuid());

        act.Should().Throw<ArgumentException>().WithParameterName("organizerId");
    }

    [Fact]
    public void Reconstitute_WithoutAnOrganizer_RebuildsTheNight()
    {
        var id = Guid.NewGuid();

        var night = GameNightEvent.Reconstitute(
            id, organizerId: null, "Serata finita", Later, description: null, location: null, maxPlayers: null,
            gameIds: null, timeZoneId: null);

        night.Id.Should().Be(id);
        night.OrganizerId.Should().BeNull();
        night.Title.Should().Be("Serata finita");
    }

    [Fact]
    public void Reconstitute_WithAnOrganizer_KeepsIt()
    {
        var organizerId = Guid.NewGuid();

        var night = GameNightEvent.Reconstitute(
            Guid.NewGuid(), organizerId, "Serata", Later, description: null, location: null, maxPlayers: null,
            gameIds: null, timeZoneId: null);

        night.OrganizerId.Should().Be(organizerId);
    }

    [Fact]
    public void Reconstitute_WithTheEmptyGuidAsOrganizer_Throws()
    {
        var act = () => GameNightEvent.Reconstitute(
            Guid.NewGuid(), Guid.Empty, "Serata", Later, description: null, location: null, maxPlayers: null,
            gameIds: null, timeZoneId: null);

        act.Should().Throw<ArgumentException>().WithParameterName("organizerId");
    }

    /// <summary>
    /// The domain events of a night without an organizer carry null, and say so: whoever reads them (the
    /// notifications) has nobody to notify on the organizer's side.
    /// </summary>
    [Fact]
    public void Cancel_OfANightWithoutAnOrganizer_RaisesAnEventWithANullOrganizer()
    {
        var invitee = Guid.NewGuid();
        var night = GameNightEvent.Reconstitute(
            Guid.NewGuid(), organizerId: null, "Serata", Later, description: null, location: null, maxPlayers: null,
            gameIds: null, timeZoneId: null);
        night.PreInvite(new List<Guid> { invitee });

        night.Cancel();

        night.Status.Should().Be(GameNightStatus.Cancelled);
        var cancelled = night.DomainEvents.OfType<Api.BoundedContexts.GameManagement.Domain.Events.GameNightCancelledEvent>()
            .Should().ContainSingle().Subject;
        cancelled.OrganizerId.Should().BeNull();
        cancelled.InvitedUserIds.Should().Equal(invitee);
    }
}
