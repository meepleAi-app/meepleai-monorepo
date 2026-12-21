using Api.Middleware.Exceptions;

namespace Api.Routing;

/// <summary>
/// #5338: chi scrive un posto lo collega solo al proprio account.
/// <para>
/// Le rotte che lo usano prendono uno <c>UserId</c> dal corpo della richiesta e lo scrivono su un posto o su un
/// partecipante. Prima nessuna controllava chi fosse quell'utente, e gli id degli altri si leggono da
/// <c>GET /users/search</c>: chi scriveva poteva sedere chiunque, col nome che voleva, e le pagine pubbliche
/// confrontavano quel nome con l'indirizzo dell'account (l'oracolo chiuso in lettura dalla prima PR).
/// </para>
/// <para>
/// Il frontend non manda mai uno <c>UserId</c> a queste rotte, quindi il vincolo non costa nulla. Il controllo sta
/// nell'endpoint e non nei gestori, perché i comandi li riusano mittenti interni che siedono altri utenti per conto
/// loro (live → tracciamento, avvio della serata, campagna attaccata). Un id che non è il chiamante dà lo stesso 422,
/// che appartenga a un altro account o a nessuno: la risposta non dice quali id esistono.
/// </para>
/// <para>
/// Le due rotte live (<c>POST /live-sessions</c> con <c>initialPlayers</c> e
/// <c>POST /live-sessions/{sessionId}/players</c>) non passano di qui: le usano il foglio «Chi gioca?» e la ricerca dei
/// registrati, che fanno sedere altri account. Da #5368 un account diverso dal chiamante, lì, è una <b>proposta</b>: il
/// posto resta un ospite col solo nome finché l'account non accetta dalla notifica
/// (<c>Application.Commands.LiveSessions.SeatProposals</c>). Chi si può proporre lo restringerà #5447, nello stesso
/// punto (<c>CanProposeSeatsQuery</c>).
/// </para>
/// </summary>
internal static class SeatLinkGuard
{
    internal const string ErrorCode = "seat_link_not_allowed";

    /// <summary>Lancia un 422 se uno degli id non è assente e non è il chiamante.</summary>
    public static void EnsureOnlyTheCaller(Guid callerId, IEnumerable<Guid?> linkedUserIds)
    {
        ArgumentNullException.ThrowIfNull(linkedUserIds);

        if (linkedUserIds.Any(id => id is { } linked && linked != callerId))
        {
            throw new UnprocessableEntityException(ErrorCode, "A seat can be linked only to your own account.");
        }
    }

    /// <inheritdoc cref="EnsureOnlyTheCaller(Guid, IEnumerable{Guid?})"/>
    public static void EnsureOnlyTheCaller(Guid callerId, Guid? linkedUserId) =>
        EnsureOnlyTheCaller(callerId, [linkedUserId]);
}
