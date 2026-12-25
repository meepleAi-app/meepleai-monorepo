using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.BoundedContexts.GameManagement.Application.Commands.GameNights;
using Api.BoundedContexts.GameManagement.Application.Validators.GameNights;
using Api.Tests.Constants;
using FluentAssertions;
using FluentValidation.TestHelper;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.GameManagement.Application.Validators.GameNights;

/// <summary>
/// #5515: an invitee chosen by id must be a user, because each id becomes a row of <c>game_night_rsvps</c> and its
/// <c>user_id</c> has a key to <c>users</c>. <see cref="CreateGameNightCommandValidator"/> and
/// <see cref="InviteToGameNightCommandValidator"/> ask the repository which ids are no user and refuse each, on
/// <c>InvitedUserIds</c>. The repository's own answer (duplicates, ids that were users) is proved on Postgres by
/// <c>GameNightInviteesAreUsersEndpointTests</c>.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5515")]
public sealed class GameNightInviteeValidatorsTests
{
    private readonly Mock<IUserRepository> _users = new(MockBehavior.Strict);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private void NoUserFor(params Guid[] ids) =>
        _users.Setup(u => u.GetIdsWithoutUserAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ids);

    private void ShouldHaveAskedFor(params Guid[] ids) =>
        _users.Verify(u => u.GetIdsWithoutUserAsync(
            It.Is<IReadOnlyCollection<Guid>>(asked => asked.SequenceEqual(ids)),
            It.IsAny<CancellationToken>()), Times.Once);

    private static CreateGameNightCommand Create(List<Guid>? invitedUserIds) => new(
        UserId: Guid.NewGuid(),
        Title: "Test Night",
        ScheduledAt: DateTimeOffset.UtcNow.AddHours(24),
        InvitedUserIds: invitedUserIds);

    private static InviteToGameNightCommand Invite(List<Guid> invitedUserIds) =>
        new(Guid.NewGuid(), Guid.NewGuid(), invitedUserIds);

    private static List<Guid> NewIds(int count) => Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToList();

    // ── CreateGameNight ─────────────────────────────────────────────────────

    [Fact]
    public async Task Create_WithAnInviteeWhoIsNotAUser_FailsOnInvitedUserIds_NamingTheId()
    {
        var user = Guid.NewGuid();
        var notAUser = Guid.NewGuid();
        NoUserFor(notAUser);

        var result = await new CreateGameNightCommandValidator(_users.Object)
            .TestValidateAsync(Create([user, notAUser]), cancellationToken: Ct);

        result.Errors.Select(e => (e.PropertyName, e.ErrorMessage)).Should().Equal(
            [("InvitedUserIds", $"Invited user {notAUser} does not exist")],
            "the user among the invitees is not refused, and the failure is reported once");
        ShouldHaveAskedFor(user, notAUser);
    }

    [Fact]
    public async Task Create_WithInviteesWhoAreAllUsers_Passes()
    {
        var invitees = NewIds(2);
        NoUserFor();

        var result = await new CreateGameNightCommandValidator(_users.Object)
            .TestValidateAsync(Create(invitees), cancellationToken: Ct);

        result.ShouldNotHaveAnyValidationErrors();
        ShouldHaveAskedFor([.. invitees]);
    }

    [Fact]
    public async Task Create_WithoutInvitees_DoesNotAskTheDatabase()
    {
        var withNone = await new CreateGameNightCommandValidator(_users.Object)
            .TestValidateAsync(Create(null), cancellationToken: Ct);
        var withEmpty = await new CreateGameNightCommandValidator(_users.Object)
            .TestValidateAsync(Create([]), cancellationToken: Ct);

        withNone.ShouldNotHaveAnyValidationErrors();
        withEmpty.ShouldNotHaveAnyValidationErrors();
        _users.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Create_OverTheCap_IsRefusedByTheShapeRule_AndNotLookedUp()
    {
        var result = await new CreateGameNightCommandValidator(_users.Object).TestValidateAsync(
            Create(NewIds(CreateGameNightCommandValidator.MaxCombinedInvitees + 1)), cancellationToken: Ct);

        result.ShouldHaveValidationErrorFor(x => x.InvitedUserIds)
            .WithErrorMessage($"Cannot invite more than {CreateGameNightCommandValidator.MaxCombinedInvitees} users");
        _users.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Create_AtTheCap_IsLookedUp()
    {
        // The other direction of the cap: 49 invitees are a valid shape, so they are looked up.
        var invitees = NewIds(CreateGameNightCommandValidator.MaxCombinedInvitees);
        NoUserFor();

        var result = await new CreateGameNightCommandValidator(_users.Object)
            .TestValidateAsync(Create(invitees), cancellationToken: Ct);

        result.ShouldNotHaveAnyValidationErrors();
        ShouldHaveAskedFor([.. invitees]);
    }

    [Fact]
    public async Task Create_WithTheEmptyId_IsRefusedByTheShapeRule_AndOnlyTheOthersAreLookedUp()
    {
        // Before #5515 the empty id reached GameNightRsvp.Create, whose ArgumentException was a 400 without a field.
        var user = Guid.NewGuid();
        NoUserFor();

        var result = await new CreateGameNightCommandValidator(_users.Object)
            .TestValidateAsync(Create([user, Guid.Empty]), cancellationToken: Ct);

        result.Errors.Select(e => (e.PropertyName, e.ErrorMessage)).Should().Equal(
            ("InvitedUserIds[1]", "Invited user ID must not be empty"));
        ShouldHaveAskedFor(user);
    }

    // ── InviteToGameNight ───────────────────────────────────────────────────

    [Fact]
    public async Task Invite_WithInviteesWhoAreNotUsers_FailsOnInvitedUserIds_NamingEachId()
    {
        var user = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        NoUserFor(first, second);

        var result = await new InviteToGameNightCommandValidator(_users.Object)
            .TestValidateAsync(Invite([first, user, second]), cancellationToken: Ct);

        result.Errors.Select(e => (e.PropertyName, e.ErrorMessage)).Should().Equal(
            ("InvitedUserIds", $"Invited user {first} does not exist"),
            ("InvitedUserIds", $"Invited user {second} does not exist"));
        ShouldHaveAskedFor(first, user, second);
    }

    [Fact]
    public async Task Invite_WithInviteesWhoAreAllUsers_Passes()
    {
        var invitee = Guid.NewGuid();
        NoUserFor();

        var result = await new InviteToGameNightCommandValidator(_users.Object)
            .TestValidateAsync(Invite([invitee]), cancellationToken: Ct);

        result.ShouldNotHaveAnyValidationErrors();
        ShouldHaveAskedFor(invitee);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Invite_WithoutInvitees_IsRefusedByTheShapeRule_AndNotLookedUp(bool missing)
    {
        // A missing list is what the body binds to when it does not carry userIds.
        var result = await new InviteToGameNightCommandValidator(_users.Object)
            .TestValidateAsync(Invite(missing ? null! : []), cancellationToken: Ct);

        result.ShouldHaveValidationErrorFor(x => x.InvitedUserIds);
        _users.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Invite_WithTheEmptyId_IsRefusedByTheShapeRule_AndNotLookedUp()
    {
        var result = await new InviteToGameNightCommandValidator(_users.Object)
            .TestValidateAsync(Invite([Guid.Empty]), cancellationToken: Ct);

        result.Errors.Select(e => (e.PropertyName, e.ErrorMessage)).Should().Equal(
            ("InvitedUserIds[0]", "Invited user ID must not be empty"));
        _users.VerifyNoOtherCalls();
    }
}
