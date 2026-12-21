using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Persistence;

namespace Api.BoundedContexts.UserLibrary.Infrastructure.Persistence;

/// <summary>
/// When a library game "has a KB" for the library's user (#5267, #5281): at least one PDF of the shared game, not
/// tied to a private game, that the user may read, has a vector_document that is completed with at least one chunk.
/// That is what the vector search can find for them. The PDF's processing state is not: a <c>Ready</c> PDF can have
/// no index (the demo seed, a share-request copy made before #5279), and a reindex through the queued pipeline puts
/// an indexed PDF back to <c>Pending</c> while its completed index stays searchable. A reindex through
/// <c>IndexPdfCommandHandler</c> marks the index <c>processing</c> instead, and the game leaves the list until it
/// completes.
/// </summary>
/// <remarks>
/// <para>
/// The <c>hasKb</c> filter of <see cref="UserLibraryRepository"/> and the counts of
/// <c>GetUserLibraryQueryHandler</c> both read <see cref="CatalogPdfsVisibleTo"/> and <see cref="IndexedPdfIds"/>,
/// so they say the same thing (#4227). The catalog flag <c>has_knowledge_base</c>, every catalog <c>KbsCount</c> and
/// <c>kb-status</c> read the same index criterion on the public PDFs (<c>KbIndex.PublicCatalogPdfs</c>, #5280, #5288).
/// The other views for a user read it on the PDFs that user may read (#5288): the session gate and the KB badge
/// (<c>GameKbForViewer</c>), the KB cards of <c>RagAccessService</c>, the gamebook, and the chat's game picker and
/// documents. They differ on a legacy PDF that names both a catalog game and a private game (no current upload creates
/// one). This library leaves it out (<see cref="CatalogPdfsVisibleTo"/>). The gate, the badge, the cards and the
/// gamebook count it on the catalog game, and the cards and the gamebook on the private game too. The chat's documents
/// select by the index's <c>GameId</c>, which the queued pipeline leaves null for it: indexed there, it is listed on
/// neither game.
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
    /// <summary>
    /// The PDFs that count in <paramref name="userId"/>'s library: those of a catalog game (not tied to a private
    /// game) that the user may read (#5281), as a query EF inlines.
    /// </summary>
    public static IQueryable<PdfDocumentEntity> CatalogPdfsVisibleTo(MeepleAiDbContext db, Guid userId) =>
        db.PdfDocuments
            .Where(p => p.SharedGameId != null && p.PrivateGameId == null)
            .Where(PdfVisibility.VisibleToUser(userId));

    /// <summary>
    /// The ids of the PDFs whose index is searchable, as a subquery EF inlines: the criterion the catalog flag shares
    /// (<see cref="KbIndex"/>, #5280).
    /// </summary>
    public static IQueryable<Guid> IndexedPdfIds(MeepleAiDbContext db) => KbIndex.IndexedPdfIds(db);
}
