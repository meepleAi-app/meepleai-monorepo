// Queries for session export (Issue #3347).

using MediatR;

namespace Api.BoundedContexts.SessionTracking.Application.Queries;

// ============================================================================
// Export Session PDF Query
// ============================================================================

/// <summary>
/// Query to export a session as PDF.
/// </summary>
public sealed record ExportSessionPdfQuery(
    Guid SessionId,
    Guid RequestedBy,
    bool IncludeScoreChart = true,
    bool IncludeDiceHistory = false,
    bool IncludeCardHistory = false
) : IRequest<ExportSessionPdfResponse>;

/// <summary>
/// Response containing PDF bytes.
/// </summary>
public sealed record ExportSessionPdfResponse(
    byte[] PdfContent,
    string FileName,
    string ContentType
);
