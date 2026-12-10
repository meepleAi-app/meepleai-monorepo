using Api.BoundedContexts.GameManagement.Application.DTOs.LiveSessions;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;

/// <summary>
/// #5315: la partita in corso e l'ultima completata di un gioco, per la pagina del gioco. Il gioco è uno del
/// catalogo (<see cref="GameId"/>) o un gioco privato dell'utente (<see cref="PrivateGameId"/>), esattamente uno
/// dei due (<c>GetGamePlaySummaryQueryValidator</c>). Contano le partite dove <see cref="UserId"/> è il creatore o
/// un giocatore seduto col suo account; il gioco privato di un altro utente risponde 404.
/// </summary>
internal record GetGamePlaySummaryQuery(
    Guid UserId,
    Guid? GameId,
    Guid? PrivateGameId
) : IQuery<GamePlaySummaryDto>;
