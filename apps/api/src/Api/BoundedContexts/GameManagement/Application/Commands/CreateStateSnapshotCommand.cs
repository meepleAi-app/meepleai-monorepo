using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Commands;

/// <summary>
/// Command to create a snapshot of the current game state of a game session.
/// Issue #2403: GameSessionState Entity (snapshots for undo/history)
///
/// <para>🔴 Issue #5236: addressed by the game session and allowed only to its creator (403
/// otherwise). <paramref name="RequesterId"/> is positional with no default.</para>
/// </summary>
/// <param name="GameSessionId">ID of the game session</param>
/// <param name="RequesterId">Authenticated caller — must be the session creator.</param>
/// <param name="TurnNumber">Turn number for this snapshot</param>
/// <param name="Description">Description of the snapshot</param>
public sealed record CreateStateSnapshotCommand(
    Guid GameSessionId,
    Guid RequesterId,
    int TurnNumber,
    string Description) : ICommand<GameStateSnapshotDto>;
