using Api.BoundedContexts.GameManagement.Application.DTOs;
using Api.BoundedContexts.GameManagement.Application.Queries;
using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Queries;

/// <summary>
/// Handles get the caller's active sessions on a game (#5230).
/// </summary>
internal class GetActiveSessionsByGameQueryHandler : IQueryHandler<GetActiveSessionsByGameQuery, IReadOnlyList<GameSessionDto>>
{
    private readonly IGameSessionRepository _sessionRepository;

    public GetActiveSessionsByGameQueryHandler(IGameSessionRepository sessionRepository)
    {
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
    }

    public async Task<IReadOnlyList<GameSessionDto>> Handle(GetActiveSessionsByGameQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        // #5230: an empty owner would mean "no filter" downstream, which is exactly the
        // fail-open the issue is about. Reject it here rather than querying unscoped.
        if (query.OwnerUserId == Guid.Empty)
            throw new ArgumentException("OwnerUserId is required", nameof(query));

        var sessions = await _sessionRepository.FindActiveByGameIdAsync(
            ownerUserId: query.OwnerUserId,
            gameId: query.GameId,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return sessions.Select(MapToDto).ToList();
    }

    private static GameSessionDto MapToDto(GameSession session)
    {
        var playerDtos = session.Players.Select(p => new SessionPlayerDto(
            PlayerName: p.PlayerName,
            PlayerOrder: p.PlayerOrder,
            Color: p.Color
        )).ToList();

        return new GameSessionDto(
            Id: session.Id,
            GameId: session.GameId,
            Status: session.Status.Value,
            StartedAt: session.StartedAt,
            CompletedAt: session.CompletedAt,
            PlayerCount: session.PlayerCount,
            Players: playerDtos,
            WinnerName: session.WinnerName,
            Notes: session.Notes,
            DurationMinutes: (int)session.Duration.TotalMinutes
        );
    }
}
