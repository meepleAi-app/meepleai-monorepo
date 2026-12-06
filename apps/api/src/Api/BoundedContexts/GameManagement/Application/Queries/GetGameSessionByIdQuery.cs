using Api.BoundedContexts.GameManagement.Application.DTOs;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Queries;

/// <summary>
/// Query to retrieve one of the CALLER'S game sessions by ID.
///
/// <para>🔴 Issue #5230: <paramref name="RequesterId"/> is positional and has NO default, for the
/// reason given on <c>GetActiveSessionsQuery</c> (#4080). Before this fix the query carried no
/// caller identity, so <c>GET /api/v1/sessions/{id}</c> returned any session — with its
/// <c>notes</c>, players, winner and score data — to anyone authenticated who knew or guessed
/// the id. Ownership is <c>GameSession.CreatedByUserId</c>, the only user link this aggregate has;
/// NULL belongs to nobody. A session the caller does not own reads as not found.</para>
/// </summary>
/// <param name="SessionId">Session to read.</param>
/// <param name="RequesterId">Authenticated caller — must match the session creator.</param>
internal record GetGameSessionByIdQuery(
    Guid SessionId,
    Guid RequesterId
) : IQuery<GameSessionDto?>;
