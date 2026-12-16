using Api.BoundedContexts.DocumentProcessing.Domain.Entities;
using Api.BoundedContexts.DocumentProcessing.Domain.Enums;
using Api.SharedKernel.Domain.ValueObjects;
using Api.SharedKernel.Infrastructure.Persistence;

namespace Api.BoundedContexts.DocumentProcessing.Domain.Repositories;

internal interface IPdfDocumentRepository : IRepository<PdfDocument, Guid>
{
    Task<IReadOnlyList<PdfDocument>> FindByGameIdAsync(Guid gameId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PdfDocument>> FindByPrivateGameIdAsync(Guid privateGameId, CancellationToken cancellationToken = default); // Issue #3664
    Task<IReadOnlyList<PdfDocument>> FindByStateAsync(PdfProcessingState state, CancellationToken cancellationToken = default); // Issue #96
    Task<IReadOnlyList<PdfDocument>> GetByIdsAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken = default);

    /// <summary>
    /// #5398: which of <paramref name="ids"/> are PDFs that <paramref name="viewer"/> may read (<c>PdfVisibility</c>: the
    /// public ones and their own). Only the ids are read: the references of an answer need nothing else, and a whole row
    /// carries the extracted text. An id that is not a PDF is left out; an empty list asks nothing of the database.
    /// </summary>
    Task<IReadOnlySet<Guid>> FindIdsVisibleToAsync(
        IEnumerable<Guid> ids, PdfViewer viewer, CancellationToken cancellationToken = default);

    /// <summary>
    /// #5398: what the rule that refuses a question while a PDF is processed reads of the PDFs it is answered from, in
    /// one query and only those columns: the PDFs of the game, by <c>SharedGameId</c> or <c>PrivateGameId</c> (the ids
    /// of the two kinds of game do not overlap), or the PDFs <paramref name="pdfIds"/> names when the question names
    /// some, whatever their game (an empty list names none). Every PDF is there, whoever may read it: who may is the
    /// rule's to decide.
    /// <para>
    /// <b>Only for callers that have already passed the RAG access check for the game</b>: it reads the PDFs of a
    /// private game (see <c>GameDocuments</c>).
    /// </para>
    /// </summary>
    Task<IReadOnlyList<PdfReadinessRow>> GetReadinessRowsAsync(
        Guid gameId, IReadOnlyCollection<Guid>? pdfIds, CancellationToken cancellationToken = default);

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
