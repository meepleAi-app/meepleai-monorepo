using Api.BoundedContexts.Authentication.Domain.Entities;
using Api.BoundedContexts.Authentication.Domain.Events;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.Authentication.Domain.Entities;

/// <summary>
/// #5449: the states of a request to move an account to another address.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Authentication")]
[Trait("Issue", "5449")]
public sealed class EmailChangeRequestTests
{
    private static readonly DateTime Now = new(2031, 5, 17, 9, 0, 0, DateTimeKind.Utc);

    private static EmailChangeRequest NewRequest() =>
        EmailChangeRequest.Create(Guid.NewGuid(), "old@example.com", "new@example.com", "confirm-hash", "cancel-hash", Now);

    /// <summary>A confirmation from an account verified on the old address a month before.</summary>
    private static void Confirm(EmailChangeRequest request, DateTime at) =>
        request.Confirm(at, previousEmailVerified: true, previousEmailVerifiedAt: Now.AddDays(-30), previousVerificationGracePeriodEndsAt: null);

    [Fact]
    public void ANewRequest_IsOpen_AndWorksForADay()
    {
        var request = NewRequest();

        request.IsOpen.Should().BeTrue();
        request.ExpiresAt.Should().Be(Now.AddHours(24));
        request.CanBeConfirmed(Now.AddHours(23)).Should().BeTrue();
        request.CanBeConfirmed(Now.AddHours(24)).Should().BeFalse("the link expires at the end of the day");
    }

    [Fact]
    public void TheTwoLinks_MustNotCarryTheSameToken()
    {
        var act = () => EmailChangeRequest.Create(Guid.NewGuid(), "old@example.com", "new@example.com", "same", "same", Now);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ASupersededRequest_CannotBeConfirmed()
    {
        var request = NewRequest();

        request.Supersede(Now.AddMinutes(1));

        request.IsOpen.Should().BeFalse();
        request.CanBeConfirmed(Now.AddMinutes(2)).Should().BeFalse();
        var act = () => Confirm(request, Now.AddMinutes(2));
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void ACancelledRequest_CannotBeConfirmed_AndCancellingAgainChangesNothing()
    {
        var request = NewRequest();

        request.Cancel(Now.AddMinutes(1));
        request.Cancel(Now.AddMinutes(5));

        request.CancelledAt.Should().Be(Now.AddMinutes(1));
        request.CanBeConfirmed(Now.AddMinutes(2)).Should().BeFalse();
    }

    [Fact]
    public void AConfirmedRequest_CannotBeCancelled_NorSuperseded()
    {
        var request = NewRequest();

        Confirm(request, Now.AddMinutes(1));
        request.Supersede(Now.AddMinutes(2));

        request.IsConfirmed.Should().BeTrue();
        request.SupersededAt.Should().BeNull("a later request voids only the ones still open");
        var act = () => request.Cancel(Now.AddMinutes(3));
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void AnExpiredRequest_CannotBeConfirmed()
    {
        var request = NewRequest();

        var act = () => Confirm(request, Now.AddDays(2));

        act.Should().Throw<InvalidOperationException>();
        request.IsConfirmed.Should().BeFalse();
    }

    // ── The security log (the events) ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public void ANewRequest_RaisesItsRequest_ForTheSecurityLog()
    {
        var request = NewRequest();

        var requested = request.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<EmailChangeRequestedEvent>().Which;
        requested.RequestId.Should().Be(request.Id);
        requested.UserId.Should().Be(request.UserId);
        requested.CurrentEmail.Should().Be("old@example.com");
        requested.NewEmail.Should().Be("new@example.com");
    }

    [Fact]
    public void TheCancellation_IsRaisedOnce_ASupersedingIsNot()
    {
        var cancelled = NewRequest();
        cancelled.ClearDomainEvents();
        cancelled.Cancel(Now.AddMinutes(1));
        cancelled.Cancel(Now.AddMinutes(2));

        cancelled.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<EmailChangeCancelledEvent>()
            .Which.RequestId.Should().Be(cancelled.Id);

        var superseded = NewRequest();
        superseded.ClearDomainEvents();
        superseded.Supersede(Now.AddMinutes(1));
        superseded.DomainEvents.Should().BeEmpty("a later request of the same user is not the owner of the address saying no");
    }

    // ── The revert ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheConfirmation_KeepsTheVerificationTheAccountGivesUp()
    {
        var request = NewRequest();
        var graceEnd = Now.AddDays(5);

        request.Confirm(Now.AddMinutes(1), previousEmailVerified: false, previousEmailVerifiedAt: null, previousVerificationGracePeriodEndsAt: graceEnd);

        request.PreviousEmailVerified.Should().BeFalse();
        request.PreviousEmailVerifiedAt.Should().BeNull();
        request.PreviousVerificationGracePeriodEndsAt.Should().Be(graceEnd);
    }

    [Fact]
    public void AConfirmedRequest_CanBeRevertedForSevenDays_ThenNoLonger()
    {
        var request = NewRequest();
        var confirmedAt = Now.AddMinutes(1);
        Confirm(request, confirmedAt);

        EmailChangeRequest.RevertWindow.Should().Be(TimeSpan.FromDays(7), "the user's decision of 2026-12-21");
        request.CanBeReverted(confirmedAt.AddDays(7).AddSeconds(-1)).Should().BeTrue();
        request.CanBeReverted(confirmedAt.AddDays(7)).Should().BeFalse("the window closes seven days after the confirmation");

        var late = () => request.Revert(confirmedAt.AddDays(7));
        late.Should().Throw<InvalidOperationException>();
        request.IsReverted.Should().BeFalse();
    }

    [Fact]
    public void TheRevert_IsRaisedForTheSecurityLog_AndHappensOnce()
    {
        var request = NewRequest();
        Confirm(request, Now.AddMinutes(1));
        request.ClearDomainEvents();

        request.Revert(Now.AddDays(1));

        request.RevertedAt.Should().Be(Now.AddDays(1));
        var reverted = request.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<EmailChangeRevertedEvent>().Which;
        reverted.RestoredEmail.Should().Be("old@example.com");
        reverted.AbandonedEmail.Should().Be("new@example.com");

        request.CanBeReverted(Now.AddDays(2)).Should().BeFalse();
        var again = () => request.Revert(Now.AddDays(2));
        again.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void ARequestNotConfirmed_CannotBeReverted()
    {
        var request = NewRequest();

        request.CanBeReverted(Now.AddMinutes(1)).Should().BeFalse();
        var act = () => request.Revert(Now.AddMinutes(1));
        act.Should().Throw<InvalidOperationException>();
    }
}
