using Api.BoundedContexts.GameManagement.Application.Queries;
using Api.BoundedContexts.UserLibrary.Application.Queries.PrivateGames;
using Api.Middleware.Exceptions;
using MediatR;

namespace Api.Routing;

/// <summary>
/// #5367 (D10, A-13): le domande di follow-up che <c>/agents/qa/stream</c> manda dopo la risposta, uguali per i giochi
/// del catalogo e per i privati di chi chiede.
/// </summary>
internal static class QaFollowUps
{
    /// <summary>Quante domande al più dopo una risposta. Il gestore le chiede al modello e ne tiene al più così.</summary>
    internal const int MaxQuestions = 3;

    /// <summary>
    /// Il titolo del gioco da dare al modello: prima il gioco del catalogo, poi, se il catalogo non lo trova, il gioco
    /// privato di <paramref name="userId"/>. Null se nessuno dei due c'è, o se il gioco privato è di un altro: senza un
    /// gioco di chi chiede non c'è niente da suggerire, e il titolo di un altro non arriva al modello.
    /// </summary>
    /// <remarks>
    /// <c>GetGameByIdQuery</c> vede solo il catalogo (<c>GetGameByIdQueryHandler</c>), e <c>GetPrivateGameQuery</c> dice
    /// «non c'è» e «non è tuo» con due eccezioni, non con un valore: qui diventano entrambe null.
    /// </remarks>
    internal static async Task<string?> GameTitleAsync(IMediator mediator, Guid gameId, Guid userId, CancellationToken ct)
    {
        var game = await mediator.Send(new GetGameByIdQuery(gameId), ct).ConfigureAwait(false);
        if (game is not null)
        {
            return NonEmpty(game.Title);
        }

        try
        {
            var privateGame = await mediator.Send(new GetPrivateGameQuery(gameId, userId), ct).ConfigureAwait(false);
            return NonEmpty(privateGame.Title);
        }
        catch (NotFoundException)
        {
            return null;
        }
        catch (ForbiddenException)
        {
            return null;
        }
    }

    private static string? NonEmpty(string title) => string.IsNullOrEmpty(title) ? null : title;
}
