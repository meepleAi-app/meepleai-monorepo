using Api.BoundedContexts.GameManagement.Application.DTOs;
using MediatR;

namespace Api.BoundedContexts.GameManagement.Application.Commands;

/// <summary>
/// Command to apply a move suggestion to the game state.
/// Updates GameSessionState with the suggested move's state changes.
/// Issue #2404 - Player Mode apply suggestion
///
/// <para>🔴 Issue #5236: <paramref name="UserId"/> was used only to stamp <c>updatedBy</c>; it is now
/// also the authorization — only the session creator may apply a suggestion (403 otherwise).</para>
/// </summary>
/// <param name="SessionId">Game session ID to apply suggestion to</param>
/// <param name="SuggestionId">ID of the suggestion to apply</param>
/// <param name="StateChanges">State changes from the suggestion</param>
/// <param name="UserId">Authenticated caller applying the suggestion — must be the session creator.</param>
internal sealed record ApplySuggestionCommand(
    Guid SessionId,
    Guid SuggestionId,
    IReadOnlyDictionary<string, object> StateChanges,
    Guid UserId
) : IRequest<GameSessionStateDto>;
