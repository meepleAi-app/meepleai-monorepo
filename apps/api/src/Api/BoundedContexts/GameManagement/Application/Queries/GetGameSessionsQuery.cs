using Api.BoundedContexts.GameManagement.Application.DTOs;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Queries;

/// <summary>
/// Query to get the CALLER'S sessions on a specific game, with optional pagination.
/// Returns sessions in all statuses (Setup, InProgress, Paused, Completed, Abandoned).
///
/// <para>🔴 Issue #5230: <paramref name="OwnerUserId"/> is positional and has NO default, for the
/// reason given on <c>GetActiveSessionsQuery</c> (#4080). Found while checking the other reads of
/// the «Sessions» group: <c>GET /api/v1/games/{id}/sessions</c> returned every user's sessions on
/// that game, finished ones included. Ownership is <c>GameSession.CreatedByUserId</c>; NULL
/// belongs to nobody.</para>
/// </summary>
internal record GetGameSessionsQuery(
    Guid OwnerUserId,
    Guid GameId,
    int? PageNumber = null,
    int? PageSize = null
) : IQuery<List<GameSessionDto>>;
