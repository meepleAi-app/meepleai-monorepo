#pragma warning disable MA0048 // File name must match type name - the recorder and the records it takes and gives
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.SharedKernel.Infrastructure.Persistence;

namespace Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;

/// <summary>
/// #5367 (D1): salva nel thread della chat del gioco la domanda e la sua risposta, a risposta completa, e dopo
/// «Continua» la risposta intera nello stesso messaggio. Lo chiama la pipeline dello stream, subito prima del
/// Complete, che porta ciò che restituisce: l'id del messaggio e i riferimenti salvati.
/// </summary>
/// <remarks>
/// <para>
/// Il thread si rilegge al momento del salvataggio, e riceve lo scambio solo se è di chi chiede, sullo stesso gioco,
/// non è il thread dell'assistente in partita ed è aperto. Altrimenti il risultato è null, con un log informativo: è
/// un caso previsto, non un guasto. Un thread cancellato durante lo stream non si ricrea.
/// </para>
/// <para>
/// Non lancia, salvo per l'annullamento: la risposta è già stata letta, e un errore dopo i token la farebbe sparire.
/// Ogni altro guasto si registra come errore e dà null, cioè un Complete senza l'id del messaggio.
/// </para>
/// <para>
/// Rilegge e salva in uno scope suo, con un contesto e un raccoglitore di eventi suoi. Dopo di lui la richiesta salva
/// ancora sul proprio contesto: la riga di <c>ai_request_logs</c>, anche dopo un «Ferma», con
/// <see cref="CancellationToken.None"/>. Un salvataggio che lancia lascia il thread <c>Modified</c> nel tracker, e
/// gli eventi dei messaggi nel raccoglitore, che si svuota solo dopo un salvataggio riuscito. Sul contesto della
/// richiesta il log li riscriverebbe: una risposta fermata finirebbe salvata, oppure il log fallirebbe sullo stesso
/// guasto e la sua riga si perderebbe. Nello scope del registro, il tentativo finisce con lo scope.
/// </para>
/// </remarks>
internal interface IChatAnswerRecorder
{
    /// <summary>
    /// Salva domanda e risposta in fondo al thread. Null se il thread non le riceve o il salvataggio fallisce.
    /// </summary>
    Task<RecordedAnswer?> RecordAnswerAsync(ChatAnswerToRecord answer, CancellationToken cancellationToken);

    /// <summary>
    /// Sostituisce il testo della risposta continuata con quello intero e le aggiunge i riferimenti nuovi. Null se il
    /// thread non la riceve, se il messaggio non è una risposta viva del thread o se il salvataggio fallisce.
    /// </summary>
    Task<RecordedAnswer?> RecordContinuationAsync(ContinuationToRecord continuation, CancellationToken cancellationToken);
}

/// <summary>Una domanda con la sua risposta completa, da salvare nel thread della chat del gioco.</summary>
/// <param name="ThreadId">Il thread nominato dalla richiesta (<c>chatId</c>).</param>
/// <param name="UserId">Chi ha chiesto.</param>
/// <param name="GameId">Il gioco della domanda, del catalogo o privato.</param>
/// <param name="Question">La domanda.</param>
/// <param name="AskedAt">Quando è stata fatta: la data della domanda nel thread.</param>
/// <param name="Answer">Il testo consegnato.</param>
/// <param name="AnsweredAt">Quando la risposta è finita.</param>
/// <param name="References">Dove nel manuale (<see cref="AnswerReferences.Select"/>).</param>
/// <param name="ProfileVersionId">La versione del profilo che ha scritto la risposta.</param>
/// <param name="Language">La lingua della risposta.</param>
internal sealed record ChatAnswerToRecord(
    Guid ThreadId,
    Guid UserId,
    Guid GameId,
    string Question,
    DateTime AskedAt,
    string Answer,
    DateTime AnsweredAt,
    IReadOnlyList<AnswerReference> References,
    Guid? ProfileVersionId,
    string? Language);

/// <summary>La risposta intera dopo «Continua», da salvare nel messaggio che il gettone nomina.</summary>
/// <param name="ThreadId">Il thread del gettone.</param>
/// <param name="UserId">Chi ha chiesto.</param>
/// <param name="GameId">Il gioco della domanda.</param>
/// <param name="AnswerMessageId">La risposta salvata che la continuazione prolunga.</param>
/// <param name="WholeAnswer">Il testo intero, cioè quello a schermo (<see cref="ContinuationJoiner.Whole"/>).</param>
/// <param name="References">I riferimenti che la continuazione porta; quelli che la risposta aveva restano.</param>
internal sealed record ContinuationToRecord(
    Guid ThreadId,
    Guid UserId,
    Guid GameId,
    Guid AnswerMessageId,
    string WholeAnswer,
    IReadOnlyList<AnswerReference> References);

/// <summary>Ciò che il Complete porta di una risposta salvata.</summary>
/// <param name="AnswerMessageId">L'id del messaggio della risposta, quello che il feedback nomina.</param>
/// <param name="References">I riferimenti salvati sul messaggio: per una continuazione, quelli di prima e i nuovi.</param>
internal sealed record RecordedAnswer(Guid AnswerMessageId, IReadOnlyList<AnswerReference> References);

/// <inheritdoc cref="IChatAnswerRecorder"/>
internal sealed class ChatAnswerRecorder : IChatAnswerRecorder
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<ChatAnswerRecorder> _logger;

    /// <param name="scopes">
    /// Lo scope di ogni salvataggio, da cui vengono <see cref="IChatThreadRepository"/> e <see cref="IUnitOfWork"/>.
    /// </param>
    /// <param name="logger">I log del rifiuto previsto e del guasto.</param>
    public ChatAnswerRecorder(IServiceScopeFactory scopes, ILogger<ChatAnswerRecorder> logger)
    {
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public Task<RecordedAnswer?> RecordAnswerAsync(ChatAnswerToRecord answer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(answer);

        return RecordAsync(
            answer.ThreadId,
            answer.UserId,
            answer.GameId,
            continuedAnswerId: null,
            thread => thread.RecordExchange(
                answer.Question,
                answer.AskedAt,
                answer.Answer,
                answer.AnsweredAt,
                answer.References,
                answer.ProfileVersionId,
                answer.Language),
            cancellationToken);
    }

    public Task<RecordedAnswer?> RecordContinuationAsync(ContinuationToRecord continuation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(continuation);

        return RecordAsync(
            continuation.ThreadId,
            continuation.UserId,
            continuation.GameId,
            continuation.AnswerMessageId,
            thread => thread.ContinueAnswer(
                continuation.AnswerMessageId,
                continuation.WholeAnswer,
                continuation.References),
            cancellationToken);
    }

    /// <summary>
    /// Rilegge il thread, lo cambia con <paramref name="record"/> se lo può ricevere, e lo salva, in uno scope suo.
    /// <paramref name="continuedAnswerId"/> è, per una continuazione, il messaggio da prolungare; null per uno scambio nuovo.
    /// </summary>
    private async Task<RecordedAnswer?> RecordAsync(
        Guid threadId,
        Guid userId,
        Guid gameId,
        Guid? continuedAnswerId,
        Func<ChatThread, ChatMessage> record,
        CancellationToken cancellationToken)
    {
        try
        {
            // Nello scope della richiesta un salvataggio fallito o annullato resterebbe in sospeso per il suo
            // salvataggio successivo (vedi le note dell'interfaccia): qui il tentativo finisce con lo scope.
            var scope = _scopes.CreateAsyncScope();
            await using var disposal = scope.ConfigureAwait(false);
            var threads = scope.ServiceProvider.GetRequiredService<IChatThreadRepository>();

            var thread = await threads.GetByIdAsync(threadId, cancellationToken).ConfigureAwait(false);
            if (thread is null)
            {
                LogNothingSaved(threadId, userId, gameId, "the thread is gone");
                return null;
            }

            if (WhyNotRecordIn(thread, userId, gameId, continuedAnswerId) is { } reason)
            {
                LogNothingSaved(threadId, userId, gameId, reason);
                return null;
            }

            var answer = record(thread);
            await threads.UpdateAsync(thread, cancellationToken).ConfigureAwait(false);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return new RecordedAnswer(answer.Id, answer.References);
        }
#pragma warning disable CA1031 // Do not catch general exception types
        // La risposta è già stata consegnata: un guasto qui toglie solo il salvataggio, non la risposta. Rilanciarlo
        // farebbe arrivare un errore dopo i token, e il client toglierebbe una risposta già letta.
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(
                ex,
                "The answer of user {UserId} on game {GameId} could not be saved in chat thread {ThreadId}: it goes out unsaved",
                userId, gameId, threadId);
            return null;
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// Perché il thread non riceve lo scambio, o null se lo riceve. La policy della storia lascia passare un thread
    /// senza gioco, e quello dell'assistente in partita non ha gioco: la chat del gioco vuole il thread del suo gioco,
    /// e mai quello dell'assistente. Per una continuazione, <paramref name="continuedAnswerId"/> dev'essere una risposta
    /// viva del thread.
    /// </summary>
    private static string? WhyNotRecordIn(ChatThread thread, Guid userId, Guid gameId, Guid? continuedAnswerId)
    {
        if (ChatThreadHistoryPolicy.WhyNot(thread, userId, gameId) is { } refusal)
        {
            return $"the history policy refuses it ({refusal})";
        }

        if (thread.GameId != gameId)
        {
            return "the thread is not about this game";
        }

        if (thread.LiveSessionId is not null)
        {
            return "the thread belongs to the in-game assistant";
        }

        if (thread.Status.IsClosed)
        {
            return "the thread is closed";
        }

        if (continuedAnswerId is { } answerId && !IsLiveAnswer(thread, answerId))
        {
            return $"message {answerId} is not a live answer of the thread";
        }

        return null;
    }

    private void LogNothingSaved(Guid threadId, Guid userId, Guid gameId, string reason) =>
        _logger.LogInformation(
            "Nothing saved in chat thread {ThreadId} for user {UserId} on game {GameId}: {Reason}",
            threadId, userId, gameId, reason);

    /// <summary>Una risposta dell'assistente del thread, né cancellata né invalidata: la sola che si può prolungare.</summary>
    private static bool IsLiveAnswer(ChatThread thread, Guid messageId) =>
        thread.Messages.FirstOrDefault(m => m.Id == messageId)
            is { IsAssistantMessage: true, IsDeleted: false, IsInvalidated: false };
}
