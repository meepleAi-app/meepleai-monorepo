using MediatR;

namespace Api.BoundedContexts.GameManagement.Application.Queries.Session;

/// <summary>
/// Gets all participants (active and left) for a session.
/// E3-1: Session Invite Flow.
/// <para>
/// #5338: the list names who joined and links each to their account, so it answers only who is part of the game —
/// its creator, an account seated at it and still at the table, or someone who joined it — and is a 404 for anyone
/// else, as for a game that does not exist.
/// </para>
/// </summary>
public sealed record GetSessionParticipantsQuery(Guid SessionId, Guid ViewerId) : IRequest<IReadOnlyList<SessionParticipantDto>>;

public sealed record SessionParticipantDto(
    Guid Id,
    Guid SessionId,
    Guid? UserId,
    string? GuestName,
    string DisplayName,
    string Role,
    bool AgentAccessEnabled,
    DateTime JoinedAt,
    DateTime? LeftAt);
