using Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Services.Answering;

/// <summary>
/// #5367: il registro di domanda e risposta per i test della pipeline. Tiene ciò che gli si chiede di salvare,
/// nell'ordine, e non tocca nessun thread.
/// </summary>
/// <remarks>
/// Una risposta si salva solo se <see cref="NextAnswerId"/> ha un valore: per default il doppio si comporta come un
/// registro che non salva (thread altrui, chiuso, sparito, guasto), e restituisce null. Una continuazione si salva
/// sempre, nel messaggio che nomina, e restituisce i riferimenti che le si danno.
/// </remarks>
internal sealed class RecordingChatAnswerRecorder : IChatAnswerRecorder
{
    /// <summary>Le domande con risposta che la pipeline ha chiesto di salvare, nell'ordine.</summary>
    public List<ChatAnswerToRecord> Answers { get; } = [];

    /// <summary>Le continuazioni che la pipeline ha chiesto di salvare, nell'ordine.</summary>
    public List<ContinuationToRecord> Continuations { get; } = [];

    /// <summary>L'id che riceve la prossima risposta salvata; null (il default) se il registro non la salva.</summary>
    public Guid? NextAnswerId { get; set; }

    public Task<RecordedAnswer?> RecordAnswerAsync(ChatAnswerToRecord answer, CancellationToken cancellationToken)
    {
        Answers.Add(answer);
        return Task.FromResult<RecordedAnswer?>(
            NextAnswerId is { } answerId ? new RecordedAnswer(answerId, answer.References) : null);
    }

    public Task<RecordedAnswer?> RecordContinuationAsync(ContinuationToRecord continuation, CancellationToken cancellationToken)
    {
        Continuations.Add(continuation);
        return Task.FromResult<RecordedAnswer?>(
            new RecordedAnswer(continuation.AnswerMessageId, continuation.References));
    }
}
