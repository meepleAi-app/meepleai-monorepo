namespace Api.BoundedContexts.KnowledgeBase.Application.DTOs;

/// <summary>
/// Knowledge Base embedding status response.
/// Returned by GET /api/v1/knowledge-base/{gameId}/status.
/// Maps PDF processing state to embedding pipeline stages expected by the frontend.
/// Status values: Pending, Extracting, Chunking, Embedding, Completed, Failed.
/// Issue #4065: RAG readiness polling.
/// </summary>
/// <remarks>
/// #5280: <c>Status</c> and <c>Progress</c> describe the most recent PDF of the game, which the upload indicators
/// follow. Whether the game can be asked is the other two fields, with the rules the answers use.
/// </remarks>
/// <param name="Status">The most recent PDF's stage: Pending, Extracting, Chunking, Embedding, Completed, Failed.</param>
/// <param name="Progress">The most recent PDF's progress, 0-100.</param>
/// <param name="TotalChunks">The most recent PDF's chunks to process, or indexed once Completed.</param>
/// <param name="ProcessedChunks">The most recent PDF's chunks processed so far.</param>
/// <param name="ErrorMessage">Why the most recent PDF failed, when it did.</param>
/// <param name="GameName">The game's title, for the notifications.</param>
/// <param name="IndexedDocumentCount">
/// The PDFs of the game with a searchable index (<c>KbIndex</c>) that the caller's answers read (ADR-101): the
/// criterion of the library and of the catalog flag.
/// </param>
/// <param name="ReadinessErrorCode">
/// <c>DOCUMENT_PROCESSING</c> or <c>DOCUMENTS_FAILED</c> when a question would be refused or flagged
/// (<c>DocumentReadiness</c>, the rule the answers apply); null when nothing blocks it. A client that polls stops when
/// it is not <c>DOCUMENT_PROCESSING</c>: nothing it waits for is in progress.
/// </param>
internal record KnowledgeBaseStatusDto(
    string Status,
    int Progress,
    int TotalChunks,
    int ProcessedChunks,
    string? ErrorMessage,
    string? GameName,
    int IndexedDocumentCount = 0,
    string? ReadinessErrorCode = null
);
