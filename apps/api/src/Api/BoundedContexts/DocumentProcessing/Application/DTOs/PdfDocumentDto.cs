using System.Text.Json.Serialization;
using Api.BoundedContexts.DocumentProcessing.Domain.Enums;

namespace Api.BoundedContexts.DocumentProcessing.Application.DTOs;

/// <summary>
/// Data transfer object for a PDF document.
/// Issue #5186: Added ProcessingState, ProgressPercentage, RetryCount, MaxRetries, CanRetry, ErrorCategory, ProcessingError for frontend status display.
/// #5315: <c>ViewerAnswers</c>, whether the answers of whoever asked for the list read this PDF, will read it once it has
/// a searchable index, will not because no text was got out of it (#5363), or never (<see cref="PdfViewerAnswers"/>) —
/// set only by <c>GET /api/v1/games/{id}/pdfs</c>, for
/// the caller. Null, and left out of the JSON, everywhere else: the other routes that return a PDF keep their shape, and so
/// does the admin sandbox, which lists the PDFs for nobody in particular.
/// </summary>
internal record PdfDocumentDto(
    Guid Id,
    Guid? GameId,
    string FileName,
    string FilePath,
    long FileSizeBytes,
    DateTime UploadedAt,
    DateTime? ProcessedAt,
    int? PageCount,
    string DocumentType = "base", // Issue #2051: base, expansion, errata, homerule
    bool IsPublic = false, // Admin Wizard: Public library visibility
    string ProcessingState = nameof(PdfProcessingState.Pending), // Issue #5186: granular 7-state pipeline (PdfProcessingState enum value)
    int ProgressPercentage = 0, // Issue #5186: 0-100 based on current state
    int RetryCount = 0, // Issue #5186: number of retries attempted
    int MaxRetries = 3, // Issue #5186: always 3 per domain model
    bool CanRetry = false,           // Issue #5186: true if state=Failed && retryCount < maxRetries
    string? ErrorCategory = null,    // Issue #5186: "Network"|"Parsing"|"Quota"|"Service"|"PayloadTooLarge"|"StorageObjectMissing"|"Cancelled"|"Unknown"
    string? ProcessingError = null,  // Issue #5186: human-readable error message
    string DocumentCategory = "Rulebook", // Issue #5443: pipeline routing category
    Guid? BaseDocumentId = null, // Issue #5444: linked base rulebook for expansion/errata
    bool IsActiveForRag = true, // Issue #5446: whether document is included in RAG search
    bool HasAcceptedDisclaimer = false, // Issue #5446: whether copyright disclaimer was accepted
    string? VersionLabel = null, // Issue #5447: user-editable version label
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PdfViewerAnswers? ViewerAnswers = null
);
