using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Commands;

/// <summary>
/// Command to restore the game state of a game session from one of its snapshots.
/// Issue #2403: GameSessionState Entity (restore for undo)
///
/// <para>🔴 Issue #5236: addressed by the game session and allowed only to its creator (403
/// otherwise). <paramref name="RequesterId"/> is positional with no default.</para>
/// </summary>
/// <param name="GameSessionId">ID of the game session</param>
/// <param name="RequesterId">Authenticated caller — must be the session creator.</param>
/// <param name="SnapshotId">ID of the snapshot to restore from</param>
public sealed record RestoreStateSnapshotCommand(
    Guid GameSessionId,
    Guid RequesterId,
    Guid SnapshotId) : ICommand<GameSessionStateDto>;
