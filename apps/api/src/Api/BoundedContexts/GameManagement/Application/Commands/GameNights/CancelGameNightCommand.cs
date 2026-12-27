using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Commands.GameNights;

/// <summary>
/// Command to cancel a game night event.
/// Issue #46: GameNight API endpoints.
/// </summary>
internal record CancelGameNightCommand(
    Guid GameNightId,
    Guid UserId
) : ICommand;

/// <summary>
/// #5515 (D1c): the same cancellation, done by the system for a night whose organizer is deleting their account: a draft,
/// or a published night that never went live, whatever its date. The invitees are told as by
/// <see cref="CancelGameNightCommand"/>, from the cancellation event. No organizer check; the rest is the same, the 409
/// of a game being played included.
/// </summary>
/// <remarks>
/// Internal, and no route sends it (<c>SystemPathCommandsAreNotRoutedArchitectureTests</c>): only
/// <c>CloseDepartingOrganizerGameNightsCommand</c>, from the two account deletions.
/// </remarks>
internal sealed record CancelGameNightBySystemCommand(Guid GameNightId) : ICommand;
