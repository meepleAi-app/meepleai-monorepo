using Api.BoundedContexts.GameManagement.Application.DTOs;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Queries;

/// <summary>
/// Query to get the CALLER'S session history (Completed and Abandoned sessions) with filters.
///
/// <para>🔴 Issue #5230: <paramref name="OwnerUserId"/> is positional and has NO default ON
/// PURPOSE — the rule of <c>GetActiveSessionsQuery</c> (#4080). Before this fix the query carried
/// no caller identity, so <c>GET /api/v1/sessions/history</c> handed every user's finished
/// sessions, with their <c>playerName</c>, <c>notes</c> and <c>scoreData</c>, to anyone
/// authenticated. A default (or a nullable owner) would bring that back, silently, for any
/// caller that forgets it. Ownership is <c>GameSession.CreatedByUserId</c>; sessions where it
/// is NULL belong to nobody. Admins have the cross-user view in <c>GET /api/v1/admin/sessions</c>.</para>
/// </summary>
internal record GetSessionHistoryQuery(
    Guid OwnerUserId,
    Guid? GameId = null,
    DateTime? StartDate = null,
    DateTime? EndDate = null,
    int? Limit = null,
    int? Offset = null
) : IQuery<List<GameSessionDto>>;
