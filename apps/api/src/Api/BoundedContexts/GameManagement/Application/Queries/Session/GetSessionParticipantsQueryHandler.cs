using Api.BoundedContexts.GameManagement.Application.Queries.Session;
using Api.Infrastructure;
using Api.Middleware.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Api.SharedKernel.Domain.Validation;

namespace Api.BoundedContexts.GameManagement.Application.Queries.Session;

/// <summary>
/// Handles querying session participants ordered by join time.
/// E3-1: Session Invite Flow.
/// </summary>
internal sealed class GetSessionParticipantsQueryHandler : IRequestHandler<GetSessionParticipantsQuery, IReadOnlyList<SessionParticipantDto>>
{
    private readonly MeepleAiDbContext _dbContext;

    public GetSessionParticipantsQueryHandler(MeepleAiDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<IReadOnlyList<SessionParticipantDto>> Handle(GetSessionParticipantsQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // #5338: only who is part of the game reads who joined it; anyone else gets the answer of a game that does not exist.
        var viewer = request.ViewerId;
        var isPartOfTheGame = await _dbContext.LiveGameSessions
            .AnyAsync(s => s.Id == request.SessionId
                    && (s.CreatedByUserId == viewer
                        || _dbContext.SessionPlayers.Any(p => p.LiveGameSessionId == s.Id && p.UserId == viewer && p.IsActive)
                        || _dbContext.SessionParticipants.Any(p => p.SessionId == s.Id && p.UserId == viewer)),
                cancellationToken)
            .ConfigureAwait(false);
        if (!isPartOfTheGame)
        {
            throw new NotFoundException("LiveGameSession", request.SessionId.ToString());
        }

        var participants = await _dbContext.SessionParticipants
            .Where(p => p.SessionId == request.SessionId)
            .OrderBy(p => p.JoinedAt)
            .Select(p => new
            {
                p.Id,
                p.SessionId,
                p.UserId,
                p.GuestName,
                UserDisplayName = p.User != null ? p.User.DisplayName : null,
                UserEmail = p.User != null ? p.User.Email : null,
                p.Role,
                p.AgentAccessEnabled,
                p.JoinedAt,
                p.LeftAt,
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // #4780: the name every participant sees — a guest's own, or the user's, never the user's address. The
        // rule cannot run in SQL, so the projection brings the parts and the name is made here.
        return participants.Select(p => new SessionParticipantDto(
                p.Id,
                p.SessionId,
                p.UserId,
                p.GuestName,
                p.GuestName ?? PlayerDisplayNames.ForOthers(p.UserDisplayName, p.UserEmail, PlayerDisplayNames.Player),
                p.Role,
                p.AgentAccessEnabled,
                p.JoinedAt,
                p.LeftAt))
            .ToList();
    }
}
