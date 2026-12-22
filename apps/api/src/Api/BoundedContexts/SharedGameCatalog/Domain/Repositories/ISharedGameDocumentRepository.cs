using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;

namespace Api.BoundedContexts.SharedGameCatalog.Domain.Repositories;

/// <summary>
/// Repository interface for SharedGameDocument entities.
/// </summary>
public interface ISharedGameDocumentRepository
{
    /// <summary>
    /// Gets a document by its ID.
    /// </summary>
    Task<SharedGameDocument?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets all documents for a shared game.
    /// </summary>
    Task<IReadOnlyList<SharedGameDocument>> GetBySharedGameIdAsync(Guid sharedGameId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets documents for a shared game filtered by type.
    /// </summary>
    Task<IReadOnlyList<SharedGameDocument>> GetBySharedGameIdAndTypeAsync(
        Guid sharedGameId,
        SharedGameDocumentType documentType,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the active document for a shared game and type.
    /// </summary>
    Task<SharedGameDocument?> GetActiveDocumentAsync(
        Guid sharedGameId,
        SharedGameDocumentType documentType,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets all active documents for a shared game.
    /// </summary>
    Task<IReadOnlyList<SharedGameDocument>> GetActiveDocumentsAsync(
        Guid sharedGameId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Searches documents by tags (for Homerule type).
    /// </summary>
    Task<IReadOnlyList<SharedGameDocument>> SearchByTagsAsync(
        IEnumerable<string> tags,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks if a version exists for a shared game and type.
    /// </summary>
    Task<bool> VersionExistsAsync(
        Guid sharedGameId,
        SharedGameDocumentType documentType,
        string version,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds a new document.
    /// </summary>
    Task AddAsync(SharedGameDocument document, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes onto the stored row what the domain can change on a document: whether it is the active version, its
    /// tags and its approval. The reads of this repository are detached, so a change made on a document is saved
    /// only through this call (#5544). The other columns keep the values the row has. Throws a
    /// <c>NotFoundException</c> (404) when the row no longer exists.
    /// </summary>
    Task UpdateAsync(SharedGameDocument document, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes a document.
    /// </summary>
    void Remove(SharedGameDocument document);

    /// <summary>
    /// Deactivates all documents of a type for a game (except the specified one).
    /// </summary>
    Task DeactivateOtherVersionsAsync(
        Guid sharedGameId,
        SharedGameDocumentType documentType,
        Guid exceptDocumentId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts the number of documents created by a specific user.
    /// </summary>
    Task<int> CountByUserAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks whether a specific PDF is linked to a shared game, accepting EITHER linkage source:
    /// a curated <c>shared_game_documents</c> row (any document type / any version) OR the
    /// denormalized <c>pdf_documents.shared_game_id</c> FK set by the standard <c>/ingest/pdf</c>
    /// upload (#2952). Used by ISSUE-524 / M1.2 mechanic extractor handler to validate the
    /// (game, pdf) pair — consistently with the picker, which lists by <c>shared_game_id</c> —
    /// without leaking <c>SharedGameDocument</c> entity projections into the command handler.
    /// </summary>
    Task<bool> IsPdfLinkedToGameAsync(
        Guid sharedGameId,
        Guid pdfDocumentId,
        CancellationToken cancellationToken = default);
}
