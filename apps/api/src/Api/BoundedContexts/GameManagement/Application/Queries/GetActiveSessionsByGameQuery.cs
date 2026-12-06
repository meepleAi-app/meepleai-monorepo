using Api.BoundedContexts.GameManagement.Application.DTOs;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Queries;

/// <summary>
/// Query to retrieve the CALLER'S active sessions (Setup, InProgress, Paused) on a specific game.
///
/// <para>🔴 Issue #5230: <paramref name="OwnerUserId"/> is positional and has NO default, for the
/// reason given on <c>GetActiveSessionsQuery</c> (#4080): without it
/// <c>GET /api/v1/games/{gameId}/sessions/active</c> returned every user's active sessions on
/// that game. Ownership is <c>GameSession.CreatedByUserId</c>; NULL belongs to nobody.</para>
/// </summary>
internal record GetActiveSessionsByGameQuery(
    Guid OwnerUserId,
    Guid GameId
) : IQuery<IReadOnlyList<GameSessionDto>>;
