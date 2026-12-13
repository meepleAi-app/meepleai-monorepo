namespace Api.BoundedContexts.DocumentProcessing.Application.DTOs;

/// <summary>
/// #5315 (decisione dell'utente del 2026-12-13, «tre valori»): whether the answers of whoever asked for a game's PDFs
/// read one of them — now, once its processing gets there, or never as things stand. Serialized as its name, like every
/// enum of the API (the global <c>JsonStringEnumConverter</c>).
/// </summary>
internal enum PdfViewerAnswers
{
    /// <summary>
    /// The answers read it now: the asker may ask about the game, the PDF is visible to them and active for the answers,
    /// and its index is searchable, whatever its processing state (a queued or failed reindex leaves the old index).
    /// </summary>
    Read,

    /// <summary>
    /// The answers will read it once its processing or indexing gets there, with nobody doing anything else: everything
    /// but a searchable index is in place (processing, failed, <c>Ready</c> with no index or an empty one, an index being
    /// written).
    /// </summary>
    NotYet,

    /// <summary>
    /// No progress of the processing makes the answers read it, as things stand: the PDF is not visible to the asker
    /// (another user's private upload, ADR-101), it was taken out of the answers, or the asker may not ask about the game
    /// (ownership not declared where the game's rules require it, <c>RagAccessService</c>). In every processing state.
    /// </summary>
    Never,
}
