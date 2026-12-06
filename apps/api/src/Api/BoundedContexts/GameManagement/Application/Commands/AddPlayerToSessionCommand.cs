using Api.BoundedContexts.GameManagement.Application.DTOs;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Commands;

/// <summary>
/// Command to add a player to an existing game session.
/// #5230: carries the caller, like <see cref="PauseGameSessionCommand"/> and the other
/// lifecycle commands on <c>/sessions/{id}/*</c>. Without it any authenticated user could add a
/// player to someone else's session and read that session's notes and players in the response.
/// </summary>
/// <param name="SessionId">Session to add the player to.</param>
/// <param name="RequesterId">Authenticated caller — must match the session creator (#2655 IDOR guard).</param>
/// <param name="PlayerName">Name of the player to add.</param>
/// <param name="PlayerOrder">Seat order of the player.</param>
/// <param name="Color">Optional player color.</param>
internal record AddPlayerToSessionCommand(
    Guid SessionId,
    Guid RequesterId,
    string PlayerName,
    int PlayerOrder,
    string? Color = null
) : ICommand<GameSessionDto>;
