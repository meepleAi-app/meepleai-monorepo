namespace Api.BoundedContexts.KnowledgeBase.Application.DTOs;

/// <summary>
/// Knowledge Base readiness status for a game (Session Flow v2.1 — T3).
/// #5288: a KB is "ready" when the search can read it: at least one PDF the viewer may read has a searchable index
/// (<c>KbIndex</c>: a completed vector_document with at least one chunk, of a PDF active for RAG), whatever its
/// processing state — a queued reindex leaves the old index in place. PDFs taken out of the search do not count at all.
/// </summary>
/// <param name="IsReady">
/// <c>true</c> when an agent can be powered by this KB (a searchable index). Note that <see cref="State"/> may still
/// carry warnings (e.g. "PartiallyReady") even when this flag is <c>true</c>.
/// </param>
/// <param name="State">
/// High-level aggregate state. Possible values:
/// <list type="bullet">
///   <item><c>None</c> — game not found, or no PDFs uploaded.</item>
///   <item><c>Ready</c> — all ready PDFs indexed successfully.</item>
///   <item><c>PartiallyReady</c> — at least one ready PDF indexed, but some PDFs failed.</item>
///   <item><c>VectorPending</c> — PDFs reached Ready but vector index not yet completed.</item>
///   <item><c>Failed</c> — every PDF is in the Failed state.</item>
///   <item>One of the intermediate <c>PdfDocumentEntity.ProcessingState</c> values (e.g. <c>Extracting</c>, <c>Embedding</c>, <c>Indexing</c>).</item>
/// </list>
/// </param>
/// <param name="ReadyPdfCount">Number of PDFs whose <c>ProcessingState == "Ready"</c>.</param>
/// <param name="FailedPdfCount">Number of PDFs whose <c>ProcessingState == "Failed"</c> and that have no searchable
/// index left (a failed reindex keeps the old one, and answers from it).</param>
/// <param name="Warnings">
/// Non-fatal advisories for the caller (e.g. "N PDF failed to index — answers may be incomplete").
/// Empty when there is nothing to warn about.
/// </param>
public record KbReadinessDto(
    bool IsReady,
    string State,
    int ReadyPdfCount,
    int FailedPdfCount,
    IReadOnlyList<string> Warnings);
