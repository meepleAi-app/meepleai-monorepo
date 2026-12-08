using Api.Infrastructure;

namespace Api.BoundedContexts.UserLibrary.Infrastructure.Persistence;

/// <summary>
/// When a library game "has a KB" (#5267): at least one PDF of the shared game, not tied to a
/// private game, has a vector_document that is completed with at least one chunk. That is what the
/// vector search can find. The PDF's processing state is not: a <c>Ready</c> PDF can have no index
/// (the demo seed, a share-request copy), and a reindex puts an indexed PDF back to
/// <c>Pending</c> while its index stays searchable.
/// </summary>
/// <remarks>
/// The <c>hasKb</c> filter of <see cref="UserLibraryRepository"/> and the counts of
/// <c>GetUserLibraryQueryHandler</c> both read <see cref="IndexedPdfIds"/>, so they say the same
/// thing (#4227). It is the criterion of <c>KbsCount</c>, <c>kb-status</c> and
/// <c>RagAccessService</c> too.
/// </remarks>
internal static class LibraryKbIndex
{
    /// <summary><c>VectorDocumentEntity.IndexingStatus</c> once the embeddings are written (#4609).</summary>
    private const string CompletedStatus = "completed";

    /// <summary>The ids of the PDFs whose index is searchable, as a subquery EF inlines.</summary>
    public static IQueryable<Guid> IndexedPdfIds(MeepleAiDbContext db) =>
        db.VectorDocuments
            .Where(v => v.IndexingStatus == CompletedStatus && v.ChunkCount > 0)
            .Select(v => v.PdfDocumentId);
}
