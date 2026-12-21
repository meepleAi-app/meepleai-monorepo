using Api.Models;

namespace Api.Routing;

/// <summary>
/// #5367 (D5): ciò che <c>/agents/qa/stream</c> manda al client. Un evento Citations dice dove nel manuale sta ogni
/// passaggio (fonte, pagina, riga, punteggio, e per il tier Full le regioni), mai cosa c'è scritto: il testo del
/// manuale non si manda a chi chiede, che lo legge aprendo la pagina del PDF.
/// </summary>
/// <remarks>
/// Il testo si toglie qui, all'ultimo passo, e non nella pipeline: la pipeline lo dà al prompt, al matcher in linea, ai
/// follow-up e al registro admin, che lo conserva fra i passaggi recuperati. Ha un solo posto di serializzazione, il
/// ciclo di <c>ExecuteQaStreamingAsync</c>, e passa tutto da <see cref="ForClient"/>. Non vale per le altre rotte
/// (il KB globale, il playground e il live test admin hanno la loro).
/// </remarks>
internal static class QaStreamWire
{
    /// <summary>
    /// L'evento com'è sul filo. Per un evento Citations è una copia con le citazioni senza testo; ogni altro evento è lo
    /// stesso oggetto, e l'evento ricevuto non cambia mai: chi lo legge dopo ha ancora il testo.
    /// </summary>
    internal static RagStreamingEvent ForClient(RagStreamingEvent evt) =>
        evt.Data is StreamingCitations citations
            ? evt with { Data = new StreamingClientCitations([.. citations.citations.Select(ToClient)]) }
            : evt;

    private static ClientCitation ToClient(Snippet snippet) =>
        new(snippet.source, snippet.page, snippet.line, snippet.score)
        {
            regions = snippet.regions,
            charStart = snippet.charStart,
            charEnd = snippet.charEnd,
        };
}
