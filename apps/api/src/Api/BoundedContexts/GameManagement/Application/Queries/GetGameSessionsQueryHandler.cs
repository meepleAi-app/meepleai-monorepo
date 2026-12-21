using Api.BoundedContexts.GameManagement.Application.DTOs;
using Api.BoundedContexts.GameManagement.Application.Queries;
using Api.BoundedContexts.GameManagement.Application.Mappers;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Queries;

/// <summary>
/// Handles query to get the caller's sessions on a specific game with optional pagination (#5230).
/// </summary>
internal class GetGameSessionsQueryHandler : IQueryHandler<GetGameSessionsQuery, List<GameSessionDto>>
{
    private readonly IGameSessionRepository _sessionRepository;
    private readonly ILiveSessionLinkReader _liveLinks;

    public GetGameSessionsQueryHandler(IGameSessionRepository sessionRepository, ILiveSessionLinkReader liveLinks)
    {
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _liveLinks = liveLinks ?? throw new ArgumentNullException(nameof(liveLinks));
    }

    public async Task<List<GameSessionDto>> Handle(GetGameSessionsQuery query, CancellationToken cancellationToken)
    {
        // Validate pagination parameters
        if (query.PageSize.HasValue && query.PageSize.Value < 1)
            throw new ArgumentException("Page size must be positive", nameof(query));
        if (query.PageSize.HasValue && query.PageSize.Value > 1000)
            throw new ArgumentException("Page size cannot exceed 1000", nameof(query));
        if (query.PageNumber.HasValue && query.PageNumber.Value < 1)
            throw new ArgumentException("Page number must be positive (1-based)", nameof(query));

        // #5230: an empty owner would mean "no filter" downstream, which is exactly the
        // fail-open the issue is about. Reject it here rather than querying unscoped.
        if (query.OwnerUserId == Guid.Empty)
            throw new ArgumentException("OwnerUserId is required", nameof(query));

        // The caller's sessions on the game. #5230: the owner filter runs in SQL, so the
        // in-memory pagination below pages over the caller's rows only.
        var sessions = await _sessionRepository.FindByOwnerAndGameIdAsync(
            ownerUserId: query.OwnerUserId,
            gameId: query.GameId,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        // Apply pagination if requested (in-memory for MVP)
        var sessionsList = sessions.AsEnumerable();

        if (query.PageNumber.HasValue && query.PageSize.HasValue)
        {
            var skip = (query.PageNumber.Value - 1) * query.PageSize.Value;
            sessionsList = sessionsList.Skip(skip).Take(query.PageSize.Value);
        }

        // #4156: the session pages address the live session, so each row carries its id.
        return await sessionsList.Select(s => s.ToDto()).ToList()
            .WithLiveSessionIdsAsync(_liveLinks, cancellationToken).ConfigureAwait(false);
    }
}
