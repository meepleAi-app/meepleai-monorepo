using Api.BoundedContexts.DocumentProcessing.Domain.Entities;
using Api.BoundedContexts.DocumentProcessing.Domain.Enums;
using Api.SharedKernel.Infrastructure.Persistence;

namespace Api.BoundedContexts.DocumentProcessing.Domain.Repositories;

internal interface IPdfDocumentRepository : IRepository<PdfDocument, Guid>
{
    Task<IReadOnlyList<PdfDocument>> FindByGameIdAsync(Guid gameId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PdfDocument>> FindByPrivateGameIdAsync(Guid privateGameId, CancellationToken cancellationToken = default); // Issue #3664
    Task<IReadOnlyList<PdfDocument>> FindByStateAsync(PdfProcessingState state, CancellationToken cancellationToken = default); // Issue #96
    Task<IReadOnlyList<PdfDocument>> GetByIdsAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken = default);

    /// <summary>
    /// #5288: which of <paramref name="pdfIds"/> have a searchable index (<c>KbIndex</c>: a completed vector_document
    /// with at least one chunk, of a PDF active for RAG) — what the search reads, whatever the PDF's processing state.
    /// </summary>
    Task<IReadOnlySet<Guid>> FindIdsWithSearchableIndexAsync(IEnumerable<Guid> pdfIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// #5363: which of <paramref name="pdfIds"/> have an index being written (a vector_document in
    /// <c>KbIndex.BeingWrittenStatus</c>) — the ones on their way to a searchable index. An empty list asks nothing of
    /// the database.
    /// </summary>
    Task<IReadOnlySet<Guid>> FindIdsWithIndexBeingWrittenAsync(IEnumerable<Guid> pdfIds, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PdfDocument>> FindByUserIdAsync(Guid userId, CancellationToken cancellationToken = default); // Issue #2732: Quota queries
    Task<bool> ExistsByContentHashAsync(string contentHash, Guid? gameId, Guid? privateGameId, CancellationToken cancellationToken = default);

    /// <summary>
    /// #5281: whether <paramref name="userId"/> has PDFs of their own on <paramref name="gameId"/> that are not public.
    /// Their answers may come from them, so those answers do not go into, nor come out of, a cache shared by the game.
    /// </summary>
    Task<bool> HasOwnNonPublicPdfsAsync(Guid gameId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds a PDF that was uploaded against ONE catalog game (<c>SharedGameId</c> equal to it) by content hash, across
    /// users. The catalog deduplication looks only here (#4326): a private PDF is not a catalog document, and neither is
    /// the PDF of another catalog game: retrieval reads a game's documents by <c>SharedGameId</c>, so a link to a PDF
    /// of a different game left the game without one. Only the PDFs <paramref name="viewerUserId"/> may read: the public
    /// ones and their own (#5281) — another user's private PDF is theirs, and handing it over gave the uploader a
    /// document that never answers them.
    /// </summary>
    Task<PdfDocument?> FindByContentHashForCatalogGameAsync(
        string contentHash, Guid sharedGameId, Guid viewerUserId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds the PDF that a user already uploaded to ONE private game, by content hash. Private deduplication reuses
    /// nothing else (#4317, "strada 1"): a private game has its own PDF and its own index, even for the same content.
    /// </summary>
    Task<PdfDocument?> FindByContentHashForPrivateGameAsync(
        string contentHash, Guid userId, Guid privateGameId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds a PDF by content hash scoped to a single user, whatever game it was uploaded to. Used when the upload
    /// names no game at all; an upload for a catalog game or a private game has its own lookup.
    /// </summary>
    Task<PdfDocument?> FindByContentHashForUserAsync(string contentHash, Guid userId, CancellationToken cancellationToken = default);
}
