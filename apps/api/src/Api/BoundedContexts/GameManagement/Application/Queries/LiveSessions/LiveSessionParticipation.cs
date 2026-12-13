using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.Infrastructure.Entities.GameManagement;

namespace Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;

/// <summary>
/// #5315: di chi è una partita live, e come si chiama chi ci siede, per le letture che la proiettano dal database
/// (il riepilogo del gioco e i compagni recenti) invece di caricare l'aggregato.
/// </summary>
internal static class LiveSessionParticipation
{
    /// <summary>
    /// Il ruolo di chi guarda, come lo salva la colonna <c>session_players.role</c>: non gioca, quindi non è fra
    /// i nomi di una partita né fra i compagni.
    /// </summary>
    public const string SpectatorRole = nameof(PlayerRole.Spectator);

    /// <summary>
    /// Le partite create da <paramref name="userId"/>, le sole che contano come sue (decisione dell'utente del
    /// 2026-12-13). I posti di una partita li scrive chi la crea: contare anche quelle in cui l'utente siede col suo
    /// account lasciava a chiunque ne conoscesse l'id, con una sola partita creata e mai avviata (niente quota),
    /// riempire i suoi compagni di nomi scelti da altri e prendersi il suo «Riprendi». Restano fuori, per ora, anche
    /// le partite ospitate da altri in cui l'utente ha giocato davvero (per esempio quelle delle serate): entreranno
    /// con gli inviti della tappa 5 di #5297.
    /// </summary>
    public static IQueryable<LiveGameSessionEntity> CreatedBy(
        this IQueryable<LiveGameSessionEntity> sessions, Guid userId) =>
        sessions.Where(s => s.CreatedByUserId == userId);

    /// <summary>
    /// Il nome di chi siede: per un account quello del suo profilo (<paramref name="profileName"/>, null per un
    /// ospite), non l'etichetta del posto, che sceglie chi lo scrive e può imitare il nome di un altro account. Un
    /// profilo senza nome ripiega sull'etichetta (<paramref name="seatLabel"/>): nelle partite dell'utente l'ha
    /// scritta lui, o chi lui ha fatto sedere.
    /// </summary>
    public static string SeatName(string? profileName, string seatLabel) =>
        string.IsNullOrWhiteSpace(profileName) ? seatLabel : profileName;
}
