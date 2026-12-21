using Api.BoundedContexts.GameManagement.Application.DTOs.LiveSessions;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;

/// <summary>
/// #5315: la partita in corso e l'ultima completata di un gioco, per la pagina del gioco. Il gioco è uno del
/// catalogo (<see cref="GameId"/>) o un gioco privato dell'utente (<see cref="PrivateGameId"/>), esattamente uno
/// dei due (<c>GetGamePlaySummaryQueryValidator</c>). Contano solo le partite create da <see cref="UserId"/>
/// (decisione del 2026-12-13: non quelle create da altri, anche con l'utente seduto); il gioco privato di un altro
/// utente risponde 404.
/// </summary>
internal record GetGamePlaySummaryQuery(
    Guid UserId,
    Guid? GameId,
    Guid? PrivateGameId
) : IQuery<GamePlaySummaryDto>;
