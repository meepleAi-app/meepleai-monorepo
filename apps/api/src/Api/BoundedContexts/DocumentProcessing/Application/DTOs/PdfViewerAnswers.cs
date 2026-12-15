namespace Api.BoundedContexts.DocumentProcessing.Application.DTOs;

/// <summary>
/// #5315 (decisione dell'utente del 2026-12-13, «tre valori»): whether the answers of whoever asked for a game's PDFs
/// read one of them — now, once it has a searchable index, not as things stand because no text was got out of it
/// (#5363, decisione del 2026-12-14), or never as things stand. Serialized as its name, like every enum of the API (the
/// global <c>JsonStringEnumConverter</c>).
/// </summary>
internal enum PdfViewerAnswers
{
    /// <summary>
    /// The answers read it now: the asker may ask about the game, the PDF is visible to them and active for the answers,
    /// and its index is searchable, whatever its processing state (a queued or failed reindex leaves the old index).
    /// </summary>
    Read,

    /// <summary>
    /// Everything but a searchable index is in place, and the PDF is on its way to one: processing, failed, or
    /// <c>Ready</c> with an index being written. Not every case gets there on its own: a PDF being processed or indexed
    /// does, but a failed one waits for a retry.
    /// </summary>
    NotYet,

    /// <summary>
    /// #5363: everything but a searchable index is in place, the PDF is <c>Ready</c>, and its index is not being written:
    /// it was never built, it is empty, it was left <c>pending</c> (#4725) or it is <c>failed</c>. No text was got out of
    /// the PDF, and no job reprocesses it by itself: only a reindex or a new upload gives it an index. A scan without text
    /// uploaded again as it is gets an empty index again.
    /// </summary>
    NoText,

    /// <summary>
    /// No progress of the processing makes the answers read it, as things stand: the PDF is not visible to the asker
    /// (another user's private upload, ADR-101), it was taken out of the answers, or the asker may not ask about the game
    /// (ownership not declared where the game's rules require it, <c>RagAccessService</c>). In every processing state.
    /// </summary>
    Never,
}
