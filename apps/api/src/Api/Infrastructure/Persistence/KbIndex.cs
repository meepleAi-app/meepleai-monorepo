using Api.Infrastructure.Entities;
using Api.SharedKernel.Domain.ValueObjects;

namespace Api.Infrastructure.Persistence;

/// <summary>
/// #5267, #5280: when a PDF's index is searchable — its vector_document is <c>completed</c> with at least one chunk,
/// and the PDF is active for RAG (#5289: a PDF taken out of the search keeps its vectors, and the search does not read
/// them). That is what the vector search can find. The PDF's processing state is not: a <c>Ready</c> PDF can have no index
/// (the demo seed, a share-request copy made before #5279, which took the source's state; since #5279 a copy starts
/// <c>Pending</c> with its processing job queued), and a reindex through the queued pipeline puts an indexed
/// PDF back to <c>Pending</c> while its completed index stays searchable. A reindex through
/// <c>IndexPdfCommandHandler</c> marks the index <c>processing</c> instead, and the PDF stops counting until it
/// completes.
/// </summary>
/// <remarks>
/// The criterion the library (<c>LibraryKbIndex</c>), the catalog flag (<c>CatalogKbFlagProjection</c>) and, since
/// #5288, every number of KBs the catalog shows (<see cref="PublicCatalogPdfs"/>), the Discover feed and the views for
/// a user share: the session gate and the KB badge (<c>GameKbForViewer</c>), the KB cards of <c>RagAccessService</c>,
/// the gamebook, the chat's game picker and its documents (for a user who is not an admin: an admin's are the
/// pipeline view). Who may read the PDF is a separate rule
/// (<see cref="PdfVisibility"/>): the views for a user count the PDFs that user may read, the catalog the public ones.
/// </remarks>
internal static class KbIndex
{
    /// <summary><c>VectorDocumentEntity.IndexingStatus</c> once the embeddings are written (#4609).</summary>
    public const string CompletedStatus = "completed";

    /// <summary>
    /// <c>VectorDocumentEntity.IndexingStatus</c> while the index is being written: <c>IndexPdfCommandHandler</c> and
    /// <c>PdfIndexingPipeline.BeginIndexingAsync</c> mark it so before the embeddings, and a completed write turns it
    /// into <see cref="CompletedStatus"/> (#5363).
    /// </summary>
    public const string BeingWrittenStatus = "processing";

    /// <summary>The ids of the PDFs whose index is searchable, as a subquery EF inlines.</summary>
    public static IQueryable<Guid> IndexedPdfIds(MeepleAiDbContext db) => Searchable(db).Select(v => v.PdfDocumentId);

    /// <summary>
    /// The ids of the PDFs whose index was searchable already at <paramref name="indexedBefore"/>: an index with no
    /// <c>IndexedAt</c> counts as old. For a reconciliation that must not race the inline writers of a fresh index.
    /// </summary>
    public static IQueryable<Guid> IndexedPdfIds(MeepleAiDbContext db, DateTime indexedBefore) =>
        Searchable(db)
            .Where(v => v.IndexedAt == null || v.IndexedAt <= indexedBefore)
            .Select(v => v.PdfDocumentId);

    /// <summary>
    /// #5280, #5288: the PDFs that give a catalog game a knowledge base for everyone — public (<see cref="PdfVisibility"/>),
    /// of a catalog game and not tied to a private one, with a searchable index. One rule for the catalog flag
    /// <c>has_knowledge_base</c> and for every <c>KbsCount</c> the catalog shows, which are the same for everyone.
    /// </summary>
    /// <param name="db">The context the query runs on.</param>
    /// <param name="indexedBefore">When set, only an index that was already searchable at that time counts.</param>
    public static IQueryable<PdfDocumentEntity> PublicCatalogPdfs(MeepleAiDbContext db, DateTime? indexedBefore = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        var indexed = indexedBefore is { } cutoff ? IndexedPdfIds(db, cutoff) : IndexedPdfIds(db);
        return db.PdfDocuments
            .Where(PdfVisibility.VisibleTo(PdfViewer.PublicOnly))
            .Where(p => p.SharedGameId != null && p.PrivateGameId == null && indexed.Contains(p.Id));
    }

    /// <summary>
    /// #5324: the <see cref="PublicCatalogPdfs"/> whose index was completed for the first time at or after
    /// <paramref name="since"/> — the KBs «new this week» counts, in the search (<c>NewThisWeekCount</c>, both branches
    /// of <c>IsNew</c>, the <c>New</c> order) and in the detail. It reads <c>FirstIndexedAt</c>, which a reindex, a retry,
    /// a re-embedding or a RAG import never moves; <c>IndexedAt</c> is the last completion and made an old KB new again
    /// after any of them. The Discover feed dates its rows by the same column.
    /// </summary>
    public static IQueryable<PdfDocumentEntity> PublicCatalogPdfsFirstIndexedSince(MeepleAiDbContext db, DateTime since)
    {
        ArgumentNullException.ThrowIfNull(db);
        return PublicCatalogPdfs(db)
            .Where(p => db.VectorDocuments.Any(v => v.PdfDocumentId == p.Id && v.FirstIndexedAt >= since));
    }

    private static IQueryable<Entities.VectorDocumentEntity> Searchable(MeepleAiDbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.VectorDocuments.Where(v =>
            v.IndexingStatus == CompletedStatus && v.ChunkCount > 0 && v.PdfDocument.IsActiveForRag);
    }
}
