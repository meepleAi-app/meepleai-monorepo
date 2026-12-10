using Api.BoundedContexts.GameManagement.Application.DTOs.LiveSessions;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;

/// <summary>
/// #5315: le persone con cui <see cref="UserId"/> ha giocato di recente, per il foglio «Chi gioca?»: gli altri
/// giocatori delle partite live degli ultimi 90 giorni in cui l'utente era il creatore o un giocatore seduto col
/// suo account. Globali, non per gioco; dall'ultima partita, al massimo otto.
/// </summary>
internal record GetRecentCompanionsQuery(Guid UserId) : IQuery<IReadOnlyList<RecentCompanionDto>>;
