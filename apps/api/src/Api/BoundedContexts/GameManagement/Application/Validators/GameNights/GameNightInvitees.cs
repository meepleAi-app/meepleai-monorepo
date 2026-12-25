using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using FluentValidation;

namespace Api.BoundedContexts.GameManagement.Application.Validators.GameNights;

/// <summary>
/// #5515: an invitee chosen by id must be a user. Each id in <c>InvitedUserIds</c> becomes a row of
/// <c>game_night_rsvps</c>, whose <c>user_id</c> has a <c>CASCADE</c> foreign key to <c>users</c>: an id that is no
/// user (never was, or deleted the account since the organizer picked it) would fail the save with 23503, that is a
/// 500. <see cref="CreateGameNightCommandValidator"/> and <see cref="InviteToGameNightCommandValidator"/> refuse it
/// first, with 422 on <c>InvitedUserIds</c>, naming each id once.
/// </summary>
/// <remarks>
/// <para>
/// The rule lives in those two validators, not in a validator of its own: the validation behavior runs every validator
/// of a request on one <see cref="ValidationContext{T}"/>, and FluentValidation puts every failure of that context in
/// the result of each, so with two validators each message would reach the 422 twice.
/// </para>
/// <para>
/// The empty id is left to the shape rule, which names it. The other writers of <c>game_night_rsvps</c> take no id from
/// the client: publishing reuses the RSVPs already saved, an answer is the authenticated user's own, and the repository
/// saves the aggregate.
/// </para>
/// </remarks>
internal static class GameNightInvitees
{
    /// <summary>The property both commands name the invitees by.</summary>
    internal const string InvitedUserIds = "InvitedUserIds";

    internal static async Task RefuseIdsWithoutUserAsync<T>(
        IUserRepository users,
        IReadOnlyCollection<Guid> invitedUserIds,
        ValidationContext<T> context,
        CancellationToken cancellationToken)
    {
        var lookedUp = invitedUserIds.Where(id => id != Guid.Empty).ToList();
        if (lookedUp.Count == 0)
        {
            return;
        }

        var withoutUser = await users.GetIdsWithoutUserAsync(lookedUp, cancellationToken).ConfigureAwait(false);
        foreach (var id in withoutUser)
        {
            context.AddFailure(InvitedUserIds, $"Invited user {id} does not exist");
        }
    }
}
