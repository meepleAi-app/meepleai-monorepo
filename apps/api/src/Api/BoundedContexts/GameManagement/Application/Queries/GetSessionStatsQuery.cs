using Api.BoundedContexts.GameManagement.Application.DTOs;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Queries;

/// <summary>
/// Query to get aggregated statistics over the CALLER'S finished sessions, with optional filters.
///
/// <para>🔴 Issue #5230: <paramref name="OwnerUserId"/> is positional and has NO default, for the
/// reason given on <c>GetSessionHistoryQuery</c>. Before this fix the statistics — totals,
/// average duration and the «top players» with their winner names — were computed over every
/// user's sessions. They now cover only the sessions the caller created, so the top players are
/// the winners at the caller's own tables.</para>
/// </summary>
internal record GetSessionStatsQuery(
    Guid OwnerUserId,
    Guid? GameId = null,
    DateTime? StartDate = null,
    DateTime? EndDate = null,
    int TopPlayersLimit = 5
) : IQuery<SessionStatsDto>;
