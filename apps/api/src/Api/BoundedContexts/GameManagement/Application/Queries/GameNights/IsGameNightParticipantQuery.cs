using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Queries.GameNights;

/// <summary>
/// #5315: whether <paramref name="UserId"/> sits at the table of a game night — the organizer, a member with
/// an RSVP row, or whoever accepted an email invitation with their own account — by the rule every read of a
/// night applies, written once in <c>GameNightParticipation</c> (#4759). It is how another bounded context
/// asks before it writes on a night (SessionTracking, attaching a draft): through MediatR, because a
/// repository does not cross a boundary (ADR-047 §2), and never with a copy of the rule.
/// </summary>
/// <remarks>
/// A night that does not exist is a <c>NotFoundException</c>, as for every read of one; an empty
/// <paramref name="UserId"/> is nobody.
/// </remarks>
internal sealed record IsGameNightParticipantQuery(Guid GameNightId, Guid UserId) : IQuery<bool>;
