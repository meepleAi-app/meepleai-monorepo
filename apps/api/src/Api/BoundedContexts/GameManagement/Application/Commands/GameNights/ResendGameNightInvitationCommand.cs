using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Commands.GameNights;

/// <summary>
/// The organizer sends a pending invitation by email again (#4706): the same invitation, with the same link, for a
/// guest who did not see the first email or let it expire.
/// </summary>
/// <param name="GameNightId">The night the invitation belongs to (must be owned by <paramref name="OrganizerUserId"/>).</param>
/// <param name="InvitationId">The invitation to send again; it must belong to <paramref name="GameNightId"/>.</param>
/// <param name="OrganizerUserId">Authenticated caller, validated against the night's organizer.</param>
internal sealed record ResendGameNightInvitationCommand(
    Guid GameNightId,
    Guid InvitationId,
    Guid OrganizerUserId) : ICommand;
