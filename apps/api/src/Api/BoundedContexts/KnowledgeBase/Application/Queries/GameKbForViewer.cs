using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Persistence;
using Api.SharedKernel.Domain.ValueObjects;

namespace Api.BoundedContexts.KnowledgeBase.Application.Queries;

/// <summary>
/// #5288: the KB of a catalog game for a viewer, in one place. The session gate (<see cref="GetKbReadinessQueryHandler"/>,
/// 422 <c>kb_not_ready</c>) and the KB badge (<c>GetUserGameKbStatusQueryHandler</c>, <c>GET /games/{id}/knowledge-base</c>)
/// both read it, so they cannot disagree: the badge counted every vector_document of the game, and said "KB available"
/// for a game whose session then refused to start.
/// </summary>
/// <remarks>
/// The PDFs are those of the catalog game that the viewer may read (#5281, ADR-101: public, or their own upload, with no
/// admin override) and active for RAG (#5289). A game that is not in the catalog — a private game, a removed one — has
/// none: the badge's route checks no ownership, and must say nothing about a private game (#4244).
/// </remarks>
internal static class GameKbForViewer
{
    /// <summary>
    /// The PDFs of the catalog game <paramref name="gameId"/> that make its KB for <paramref name="viewer"/>, whatever
    /// their index: the gate describes their processing too.
    /// </summary>
    public static IQueryable<PdfDocumentEntity> Pdfs(MeepleAiDbContext db, Guid gameId, PdfViewer viewer)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(viewer);
        return db.PdfDocuments
            .Where(PdfVisibility.VisibleTo(viewer))
            .Where(p => p.IsActiveForRag)
            // The catalog game must exist (the soft-delete filter applies): a removed game has no KB.
            .Where(p => p.SharedGameId == gameId && db.SharedGames.Any(g => g.Id == gameId));
    }

    /// <summary>
    /// The ids of <see cref="Pdfs"/> whose index is searchable (<see cref="KbIndex"/>: completed, at least one chunk),
    /// whatever their processing state: a queued reindex leaves an indexed PDF <c>Pending</c> and a failed one
    /// <c>Failed</c>, and the old index still answers. A subquery EF inlines; empty means the KB is not ready.
    /// </summary>
    public static IQueryable<Guid> SearchablePdfIds(MeepleAiDbContext db, Guid gameId, PdfViewer viewer)
    {
        var pdfIds = Pdfs(db, gameId, viewer).Select(p => p.Id);
        return KbIndex.IndexedPdfIds(db).Where(id => pdfIds.Contains(id));
    }
}
