using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.Infrastructure.Entities.GameManagement;

namespace Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;

/// <summary>
/// #5315: chi ha giocato una partita live, per le letture che la proiettano dal database (il riepilogo del gioco e
/// i compagni recenti) invece di caricare l'aggregato.
/// </summary>
internal static class LiveSessionParticipation
{
    /// <summary>
    /// Il ruolo di chi guarda, come lo salva la colonna <c>session_players.role</c>: non gioca, quindi non è fra
    /// i nomi di una partita né fra i compagni.
    /// </summary>
    public const string SpectatorRole = nameof(PlayerRole.Spectator);

    /// <summary>
    /// Le partite di <paramref name="userId"/>: quelle che ha creato e quelle in cui siede col suo account. È la
    /// regola di <c>LiveGameSession.IsAuthorizedParticipant</c>, il cancello della pagina live, scritta come
    /// predicato SQL: un giocatore tolto dalla partita (<c>IsActive</c> falso) non ci siede più, e la pagina live
    /// non gliela aprirebbe.
    /// </summary>
    public static IQueryable<LiveGameSessionEntity> PlayedBy(
        this IQueryable<LiveGameSessionEntity> sessions, Guid userId) =>
        sessions.Where(s => s.CreatedByUserId == userId || s.Players.Any(p => p.IsActive && p.UserId == userId));
}
