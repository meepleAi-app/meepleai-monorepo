using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Persistence;

namespace Api.BoundedContexts.UserLibrary.Infrastructure.Persistence;

/// <summary>
/// When a library game "has a KB" for the library's user (#5267, #5281): at least one PDF of the shared game, not
/// tied to a private game, that the user may read, has a vector_document that is completed with at least one chunk.
/// That is what the vector search can find for them. The PDF's processing state is not: a <c>Ready</c> PDF can have
/// no index (the demo seed, a share-request copy), and a reindex through the queued pipeline puts an indexed PDF back
/// to <c>Pending</c> while its completed index stays searchable. A reindex through <c>IndexPdfCommandHandler</c> marks
/// the index <c>processing</c> instead, and the game leaves the list until it completes.
/// </summary>
/// <remarks>
/// <para>
/// The <c>hasKb</c> filter of <see cref="UserLibraryRepository"/> and the counts of
/// <c>GetUserLibraryQueryHandler</c> both read <see cref="CatalogPdfsVisibleTo"/> and <see cref="IndexedPdfIds"/>,
/// so they say the same thing (#4227). <c>KbsCount</c>, <c>kb-status</c> and <c>RagAccessService</c> look at the
/// completed vector_document too, but by the index's game id and without the chunk check: aligning the other
/// criteria is #5280.
/// </para>
/// <para>
/// #5281: the PDFs counted are those <c>PdfVisibility</c> lets the user read — the public ones and their own, with no
/// admin override (ADR-101). Another user's private PDF on a catalog game, indexed, processing or failed, neither gives
/// the game a KB in my library nor appears in my counts: the answers would never read it for me. My own private
/// indexed PDF does.
/// </para>
/// </remarks>
internal static class LibraryKbIndex
{
    /// <summary><c>VectorDocumentEntity.IndexingStatus</c> once the embeddings are written (#4609).</summary>
    private const string CompletedStatus = "completed";

    /// <summary>
    /// The PDFs that count in <paramref name="userId"/>'s library: those of a catalog game (not tied to a private
    /// game) that the user may read (#5281), as a query EF inlines.
    /// </summary>
    public static IQueryable<PdfDocumentEntity> CatalogPdfsVisibleTo(MeepleAiDbContext db, Guid userId) =>
        db.PdfDocuments
            .Where(p => p.SharedGameId != null && p.PrivateGameId == null)
            .Where(PdfVisibility.VisibleToUser(userId));

    /// <summary>The ids of the PDFs whose index is searchable, as a subquery EF inlines.</summary>
    public static IQueryable<Guid> IndexedPdfIds(MeepleAiDbContext db) =>
        db.VectorDocuments
            .Where(v => v.IndexingStatus == CompletedStatus && v.ChunkCount > 0)
            .Select(v => v.PdfDocumentId);
}
