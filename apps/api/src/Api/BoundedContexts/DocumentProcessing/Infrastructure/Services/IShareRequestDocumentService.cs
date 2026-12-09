namespace Api.BoundedContexts.DocumentProcessing.Infrastructure.Services;

/// <summary>
/// Service interface for managing documents attached to share requests.
/// Issue #2732: Document Attachment Handling for Share Requests.
/// </summary>
public interface IShareRequestDocumentService
{
    /// <summary>
    /// Validates that a user owns the specified document.
    /// </summary>
    /// <param name="userId">The ID of the user.</param>
    /// <param name="documentId">The ID of the document to validate.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True if the user owns the document; otherwise false.</returns>
    Task<bool> ValidateDocumentOwnership(
        Guid userId,
        Guid documentId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Validates that all specified documents exist in the system.
    /// </summary>
    /// <param name="documentIds">List of document IDs to validate.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True if all documents exist; otherwise false.</returns>
    Task<bool> ValidateDocumentsExist(
        List<Guid> documentIds,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Attaches documents to a share request.
    /// </summary>
    /// <param name="shareRequestId">The ID of the share request.</param>
    /// <param name="documentIds">List of document IDs to attach.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task AttachDocumentsToRequest(
        Guid shareRequestId,
        List<Guid> documentIds,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates the documents attached to a share request (replaces existing attachments).
    /// </summary>
    /// <param name="shareRequestId">The ID of the share request.</param>
    /// <param name="documentIds">List of new document IDs to attach.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task UpdateAttachedDocuments(
        Guid shareRequestId,
        List<Guid> documentIds,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Copies documents from user library to shared game storage.
    /// Called during share request approval.
    /// </summary>
    /// <remarks>
    /// #5279: each copy starts <c>Pending</c> and gets a queued <c>ProcessingJob</c>. Both join the caller's unit of
    /// work and are saved with the approval: approval, copies and jobs are saved together or not at all. The files are
    /// written to storage now.
    /// </remarks>
    /// <param name="sourceDocumentIds">Source document IDs from user library.</param>
    /// <param name="sharedGameId">Target shared game ID.</param>
    /// <param name="contributorId">User ID of the contributor.</param>
    /// <param name="queuedBy">Who approves: the copies' first processing jobs are queued in their name, and those
    /// jobs' notifications (which link to the admin queue) go to them, not to the contributor. A later retry or
    /// reindex queues in the name of the document's uploader, as for any document.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of newly created document IDs in shared game storage.</returns>
    Task<List<Guid>> CopyDocumentsToSharedGame(
        List<Guid> sourceDocumentIds,
        Guid sharedGameId,
        Guid contributorId,
        Guid queuedBy,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Cleans up orphaned document associations when a share request is rejected or withdrawn.
    /// </summary>
    /// <param name="shareRequestId">The share request ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task CleanupOrphanedDocuments(
        Guid shareRequestId,
        CancellationToken cancellationToken = default);
}
