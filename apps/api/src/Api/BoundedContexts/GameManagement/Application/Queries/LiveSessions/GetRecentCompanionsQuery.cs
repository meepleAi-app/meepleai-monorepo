using Api.BoundedContexts.GameManagement.Application.DTOs.LiveSessions;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;

/// <summary>
/// #5315: le persone con cui <see cref="UserId"/> ha giocato di recente, per il foglio «Chi gioca?»: gli altri
/// giocatori delle partite live degli ultimi 90 giorni create dall'utente (decisione del 2026-12-13: non quelle
/// create da altri, anche con l'utente seduto). Globali, non per gioco; dall'ultima partita, al massimo otto.
/// </summary>
internal record GetRecentCompanionsQuery(Guid UserId) : IQuery<IReadOnlyList<RecentCompanionDto>>;
