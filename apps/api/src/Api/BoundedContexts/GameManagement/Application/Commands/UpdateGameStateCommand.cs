using System.Text.Json;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Commands;

/// <summary>
/// Command to update the game state of a game session.
/// Issue #2403: GameSessionState Entity
///
/// <para>🔴 Issue #5236: addressed by the game session and allowed only to its creator (403
/// otherwise, as <c>pause</c>/<c>resume</c>/<c>end</c>). <paramref name="RequesterId"/> is positional
/// with no default and comes from the authenticated session.</para>
/// </summary>
/// <param name="GameSessionId">ID of the game session</param>
/// <param name="RequesterId">Authenticated caller — must be the session creator.</param>
/// <param name="NewState">New state JSON</param>
public sealed record UpdateGameStateCommand(
    Guid GameSessionId,
    Guid RequesterId,
    JsonDocument NewState) : ICommand<GameSessionStateDto>;
