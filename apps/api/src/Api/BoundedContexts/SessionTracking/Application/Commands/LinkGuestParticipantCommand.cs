using MediatR;

namespace Api.BoundedContexts.SessionTracking.Application.Commands;

/// <summary>
/// #5368: links the guest participant <see cref="GuestDisplayName"/> to <see cref="UserId"/> and renames it
/// <see cref="DisplayName"/>, when the account a seat of the live game was proposed to accepts it. Internal: no route
/// sends it, only <c>AcceptLiveSeatProposalCommandHandler</c>, in the transaction of the acceptance. True when a
/// participant was linked.
/// </summary>
public record LinkGuestParticipantCommand(
    Guid SessionId,
    string GuestDisplayName,
    Guid UserId,
    string DisplayName,
    Guid RequestedBy // IDOR guard, as AddParticipantCommand: the session owner or a registered participant.
) : IRequest<bool>;
