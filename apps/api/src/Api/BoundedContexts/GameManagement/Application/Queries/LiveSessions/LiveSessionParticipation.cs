using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.Infrastructure.Entities.GameManagement;
using Api.SharedKernel.Domain.Validation;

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
    /// <para>
    /// Un'eccezione: la partita nata dal go-live di una bozza (<c>GoLiveSessionCommandHandler</c>) ha per creatore
    /// l'organizzatore della serata, ma i posti vengono dai partecipanti della sessione di tracciamento, che li scrive
    /// chi ha pianificato la bozza (anche un altro utente, su una serata altrui) e chi vi entra col codice. Lì i posti
    /// non li ha scelti il creatore. Oggi l'app web non chiama il go-live; cosa farne prima che la tappa 5 lo esponga
    /// è una decisione aperta (rilievo della revisione di F1).
    /// </para>
    /// </summary>
    public static IQueryable<LiveGameSessionEntity> CreatedBy(
        this IQueryable<LiveGameSessionEntity> sessions, Guid userId) =>
        sessions.Where(s => s.CreatedByUserId == userId);

    /// <summary>
    /// Il nome di chi siede: per un account quello del suo profilo (<paramref name="profileName"/>, null per un
    /// ospite) come lo vede chiunque (<see cref="PlayerDisplayNames.ForPublic"/>): mai l'indirizzo
    /// <paramref name="email"/> dell'account, né un nome con la forma di un indirizzo, né la parte dell'indirizzo prima
    /// della «@», e al più <see cref="PlayerNameLimit.MaxLength"/> caratteri, perché il foglio «Chi gioca?» fa sedere un
    /// compagno col nome che riceve. Un profilo senza un nome usabile, e un ospite, ripiegano sull'etichetta del posto
    /// (<paramref name="seatLabel"/>), che ha scritto chi legge.
    /// <para>
    /// #5338: non la regola dei giocatori di una serata (<see cref="PlayerDisplayNames.ForTheTable"/>), che tiene la
    /// parte prima della «@». I posti di queste partite li scrive chi le crea, collegando qualunque account (nessuno
    /// controlla chi sia), quindi chi legge è di fatto chiunque: con quella regola bastava far sedere un id per leggere
    /// la parte dell'indirizzo prima della «@» del suo padrone, se l'aveva come nome.
    /// </para>
    /// <para>
    /// Il nome del profilo lo sceglie il padrone dell'account e non è unico: due compagni possono chiamarsi uguale, e
    /// un compagno può prendere il nome di un altro rinominandosi. Non lo rende più sicuro dell'etichetta, che sceglie
    /// chi scrive il posto (anche chi entra col codice); lo rende quello che l'account dice di sé, aggiornato. Come
    /// distinguere nel foglio due compagni con lo stesso nome è una decisione aperta (rilievo della revisione di F1).
    /// </para>
    /// </summary>
    public static string SeatName(string? profileName, string? email, string seatLabel) =>
        PlayerNameLimit.Clamp(PlayerDisplayNames.ForPublic(profileName, email, seatLabel));
}
