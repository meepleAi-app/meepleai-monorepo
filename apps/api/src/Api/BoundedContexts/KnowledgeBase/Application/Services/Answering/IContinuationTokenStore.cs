#pragma warning disable MA0048 // File name must match type name - the store and the records it keeps
namespace Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;

/// <summary>
/// #4389: il gettone di «Continua». Una risposta tagliata per lunghezza riceve un id casuale e opaco;
/// dietro l'id, in Redis, c'è ciò che serve a proseguirla — chi l'ha chiesta, su quale gioco, la
/// domanda originale e il testo già consegnato, e il messaggio del thread in cui si è salvata (#5367).
/// Il client non ha niente da alterare: ha solo l'id.
/// </summary>
/// <remarks>
/// Il gettone si usa una volta. <see cref="RedeemAsync"/> lo legge e lo cancella in un colpo solo
/// (<c>GETDEL</c>), così due richieste con lo stesso gettone non possono passare entrambe. Si
/// rimette al suo posto solo con <see cref="ReturnAsync"/>, che la rotta chiama quando il gateway
/// rifiuta la continuazione prima del primo token: un guasto nostro non costa la continuazione.
/// </remarks>
internal interface IContinuationTokenStore
{
    /// <summary>
    /// Salva la continuazione e ne restituisce il gettone, o <c>null</c> se Redis non risponde: in
    /// quel caso la risposta esce senza «Continua» (decisione 2 di #4389), con un warning e la
    /// metrica <c>meepleai.answer.continuation.not_issued</c>. Non lancia, salvo per l'annullamento.
    /// </summary>
    Task<string?> IssueAsync(ContinuationGrant grant, CancellationToken cancellationToken);

    /// <summary>
    /// Consuma il gettone e restituisce la continuazione, se è di <paramref name="userId"/> e del
    /// gioco <paramref name="gameId"/>. <c>null</c> per un gettone falso, scaduto, già usato, di un
    /// altro utente o di un altro gioco, e quando Redis non risponde: senza Redis il gettone non è
    /// verificabile. Un gettone presentato da chi non ne è il titolare resta consumato.
    /// </summary>
    Task<RedeemedContinuation?> RedeemAsync(string token, Guid userId, Guid gameId, CancellationToken cancellationToken);

    /// <summary>
    /// Rimette la continuazione riscattata sotto lo stesso gettone, con la scadenza che aveva. Se
    /// Redis non risponde il gettone resta consumato: si registra un warning, non si lancia.
    /// </summary>
    Task ReturnAsync(RedeemedContinuation continuation, CancellationToken cancellationToken);
}

/// <summary>
/// Ciò che il gettone permette di proseguire.
/// </summary>
/// <param name="UserId">Chi ha ricevuto la risposta tagliata: l'unico che può riscattarla.</param>
/// <param name="GameId">Il gioco della risposta: il gettone non vale per un altro.</param>
/// <param name="ThreadId">La chat della risposta, se c'era.</param>
/// <param name="OriginalQuery">La domanda della risposta tagliata: decide lingua, recupero e prompt della continuazione.</param>
/// <param name="PartialAnswer">Il testo che il client ha ricevuto, da proseguire.</param>
/// <param name="AnswerMessageId">
/// #5367: il messaggio del thread in cui la risposta tagliata si è salvata, che la continuazione prolunga. Null se non
/// si è salvata: fuori da un thread, in un thread che non la riceve, o per un guasto del salvataggio. Un gettone emesso
/// prima che esistesse non lo porta, e vale null.
/// </param>
internal sealed record ContinuationGrant(
    Guid UserId,
    Guid GameId,
    Guid? ThreadId,
    string OriginalQuery,
    string PartialAnswer,
    Guid? AnswerMessageId = null);

/// <summary>Una continuazione riscattata: il gettone, ciò che permette e quando sarebbe scaduto.</summary>
internal sealed record RedeemedContinuation(string Token, ContinuationGrant Grant, DateTimeOffset ExpiresAt);
