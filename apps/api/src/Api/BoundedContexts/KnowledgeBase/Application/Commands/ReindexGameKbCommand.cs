using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.KnowledgeBase.Application.Commands;

/// <summary>
/// Command to re-chunk and re-embed the PDFs of a game's Knowledge Base (<c>KbReindexScope.Pdfs</c>): queued, and run by
/// <c>KbReindexProcessorService</c> (Issue #941 / ADR-057).
///
/// #5332: only its owner rebuilds a private game's KB, only the staff (editor or above) a catalog game's
/// (<c>KbReindexScope.MayReindexAsync</c>), one reindex of a game at a time.
///
/// Issue #903: SG2 — KB lifecycle con re-index smoke test.
/// </summary>
/// <param name="GameId">The ID of the game whose KB should be re-indexed.</param>
/// <param name="UserId">The ID of the user triggering the re-index: the owner a private game asks for.</param>
/// <param name="UserRole">The role of who acts (the session's effective actor): the staff a catalog game asks for.</param>
internal record ReindexGameKbCommand(Guid GameId, Guid UserId, string? UserRole = null)
    : ICommand<KbJobResponse>;

/// <summary>
/// Response DTO for async KB job operations (reindex, RAPTOR rebuild).
/// </summary>
/// <param name="JobId">A stable identifier for this job invocation (for future polling).</param>
/// <param name="Status">
/// Current status of the job.
/// "completed" = nothing to do (no indexable PDF), finished at once.
/// "queued" = accepted into the background queue; poll <c>GET /games/{id}/kb/reindex/{jobId}/status</c>.
/// </param>
/// <param name="PdfCount">Number of PDF documents found for the game (reindex only).</param>
public record KbJobResponse(Guid JobId, string Status, int? PdfCount = null);
