using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Queries;

/// <summary>
/// Query to get all snapshots of the game state of one of the CALLER'S game sessions.
/// Issue #2403: GameSessionState Entity (list snapshots for history)
///
/// <para>🔴 Issue #5236: addressed by the game session (the route parameter), not by the state id,
/// and scoped to the caller. <c>null</c> means «not found for this caller»: an unknown session,
/// someone else's, one with no owner and one without state all answer the same.</para>
/// </summary>
/// <param name="GameSessionId">ID of the game session</param>
/// <param name="RequesterId">Authenticated caller — must be the session creator.</param>
public sealed record GetStateSnapshotsQuery(Guid GameSessionId, Guid RequesterId) : IQuery<List<GameStateSnapshotDto>?>;
