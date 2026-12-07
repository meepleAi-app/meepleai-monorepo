using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Queries;

/// <summary>
/// Query to get the game state of one of the CALLER'S game sessions.
/// Issue #2403: GameSessionState Entity
///
/// <para>🔴 Issue #5236: <paramref name="RequesterId"/> is positional and has NO default (the reason
/// is on <c>GetActiveSessionsQuery</c>, #4080). Before this fix any authenticated user who knew the
/// session id read its state and every snapshot. Ownership is <c>GameSession.CreatedByUserId</c>;
/// someone else's session reads as not found, exactly like an unknown id.</para>
/// </summary>
/// <param name="GameSessionId">ID of the game session</param>
/// <param name="RequesterId">Authenticated caller — must be the session creator.</param>
public sealed record GetGameStateQuery(Guid GameSessionId, Guid RequesterId) : IQuery<GameSessionStateDto?>;
