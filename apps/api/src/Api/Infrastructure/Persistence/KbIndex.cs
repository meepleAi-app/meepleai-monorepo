namespace Api.Infrastructure.Persistence;

/// <summary>
/// #5267, #5280: when a PDF's index is searchable — its vector_document is <c>completed</c> with at least one chunk,
/// and the PDF is active for RAG (#5289: a PDF taken out of the search keeps its vectors, and the search does not read
/// them). That is what the vector search can find. The PDF's processing state is not: a <c>Ready</c> PDF can have no index
/// (the demo seed, a share-request copy waiting for its job), and a reindex through the queued pipeline puts an indexed
/// PDF back to <c>Pending</c> while its completed index stays searchable. A reindex through
/// <c>IndexPdfCommandHandler</c> marks the index <c>processing</c> instead, and the PDF stops counting until it
/// completes.
/// </summary>
/// <remarks>
/// The criterion the library (<c>LibraryKbIndex</c>) and the catalog flag (<c>CatalogKbFlagProjection</c>) share. Who
/// may read the PDF is a separate rule (<see cref="PdfVisibility"/>): the library counts the PDFs its user may read,
/// the catalog flag the public ones.
/// </remarks>
internal static class KbIndex
{
    /// <summary><c>VectorDocumentEntity.IndexingStatus</c> once the embeddings are written (#4609).</summary>
    public const string CompletedStatus = "completed";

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

    private static IQueryable<Entities.VectorDocumentEntity> Searchable(MeepleAiDbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.VectorDocuments.Where(v =>
            v.IndexingStatus == CompletedStatus && v.ChunkCount > 0 && v.PdfDocument.IsActiveForRag);
    }
}
