using Api.BoundedContexts.DocumentProcessing.Application.Services;
using Api.BoundedContexts.DocumentProcessing.Domain.Entities;
using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.Services.Pdf;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Infrastructure.Persistence;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.DocumentProcessing.Application.Commands;

/// <summary>
/// Creates a <see cref="PhotoBatchUpload"/> aggregate, stores each photo in blob storage,
/// persists the batch entity, and enqueues it for background OCR processing.
/// Libro Game AI Assistant MVP Phase 1 — Task 1.5.
/// </summary>
internal sealed class UploadPhotoBatchCommandHandler
    : ICommandHandler<UploadPhotoBatchCommand, UploadPhotoBatchResult>
{
    /// <summary>#5543: what the uploader reads when the storage refuses a page; the storage's own error is in the log.</summary>
    internal const string StorageFailedMessage = "The photos could not be stored. Please try again later.";

    /// <summary>#5543: the error code of <see cref="StorageFailedMessage"/> (HTTP 503).</summary>
    internal const string StorageFailedErrorCode = "photo_batch_storage_failed";

    private readonly IPhotoBatchUploadRepository _repo;
    private readonly IBlobStorageService _blob;
    private readonly IUnitOfWork _uow;
    private readonly IMediator _mediator;
    private readonly ILogger<UploadPhotoBatchCommandHandler> _logger;

    public UploadPhotoBatchCommandHandler(
        IPhotoBatchUploadRepository repo,
        IBlobStorageService blob,
        IUnitOfWork uow,
        IMediator mediator,
        ILogger<UploadPhotoBatchCommandHandler> logger)
    {
        _repo = repo ?? throw new ArgumentNullException(nameof(repo));
        _blob = blob ?? throw new ArgumentNullException(nameof(blob));
        _uow = uow ?? throw new ArgumentNullException(nameof(uow));
        _mediator = mediator ?? throw new ArgumentNullException(nameof(mediator));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<UploadPhotoBatchResult> Handle(UploadPhotoBatchCommand cmd, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cmd);

        // 1. Create and persist the batch aggregate first. #5543: the row is saved BEFORE any file, so every file on
        //    the storage has a batch row that names it (#5515 finds a departing user's files from those rows).
        var batch = PhotoBatchUpload.Create(cmd.UserId, cmd.GameId, cmd.SourceLanguage, cmd.Photos.Length);
        await _repo.AddAsync(batch, cancellationToken).ConfigureAwait(false);
        await _uow.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Photo batch {BatchId} created for game {GameId} ({PhotoCount} photos)",
            batch.Id, cmd.GameId, cmd.Photos.Length);

        // 2. Store each photo and keep the file id the storage returns. #5543: the storage saves the file as
        //    {fileId}_{fileName} and reads it back only by that id; the result used to be ignored, and the processor
        //    looked the file up by its name, which never matched. The name stays the same: #5515 deletes by it.
        var resourceKey = cmd.GameId.ToString();
        var stored = new List<(string FileName, string FileId)>(cmd.Photos.Length);
        for (var i = 0; i < cmd.Photos.Length; i++)
        {
            var photo = cmd.Photos[i];
            var photoBytes = Convert.FromBase64String(photo.Base64Content);
            // #5515: the account deletion finds the pages again by this name.
            var fileName = PhotoBatchFileName.Page(batch.Id, i);

            BlobStorageResult result;
            using (var stream = new MemoryStream(photoBytes))
            {
                result = await _blob.StoreAsync(stream, fileName, BlobCategory.PhotoBatch, resourceKey, cancellationToken).ConfigureAwait(false);
            }

            if (!result.Success || string.IsNullOrWhiteSpace(result.FileId))
            {
                await AbandonAsync(batch, stored, resourceKey, pageNumber: i + 1, result.ErrorMessage).ConfigureAwait(false);
                throw new ExternalServiceException(StorageFailedMessage, StorageFailedErrorCode);
            }

            stored.Add((fileName, result.FileId));
        }

        // 3. Only a batch whose every page is stored gets its pages, and only then is it queued. The pages are added
        //    as new rows; the batch row itself does not change.
        var pages = new List<PhotoBatchPage>(stored.Count);
        for (var i = 0; i < stored.Count; i++)
        {
            var page = PhotoBatchPage.CreateStored(batch.Id, pageNumber: i + 1, stored[i].FileName, stored[i].FileId);
            batch.AttachPage(page);
            pages.Add(page);
        }

        await _repo.AddPagesAsync(pages, cancellationToken).ConfigureAwait(false);
        await _uow.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // 4. Enqueue background processing (fire-and-forget via IBackgroundTaskService)
        await _mediator.Send(new EnqueuePhotoBatchProcessingCommand(batch.Id), cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Photo batch {BatchId} stored and enqueued for OCR processing",
            batch.Id);

        return new UploadPhotoBatchResult(batch.Id, cmd.Photos.Length);
    }

    /// <summary>
    /// #5543: the storage refused a page. The pages already stored are deleted, since no page row will ever point at
    /// them, and the batch ends <see cref="PhotoBatchStatus.Failed"/> instead of being queued without its pages.
    /// </summary>
    /// <remarks>
    /// <see cref="CancellationToken.None"/> on purpose: the clean-up must run even when the request is going away.
    /// A file whose deletion fails stays under the batch's name, where #5515 can still find it.
    /// </remarks>
    private async Task AbandonAsync(
        PhotoBatchUpload batch,
        IReadOnlyList<(string FileName, string FileId)> stored,
        string resourceKey,
        int pageNumber,
        string? storageError)
    {
        _logger.LogError(
            "Photo batch {BatchId}: the storage did not accept page {PageNumber} ({StorageError}); deleting the {StoredCount} pages already stored",
            batch.Id, pageNumber, storageError, stored.Count);

        foreach (var (fileName, fileId) in stored)
        {
            var deleted = await _blob.DeleteAsync(fileId, BlobCategory.PhotoBatch, resourceKey, CancellationToken.None).ConfigureAwait(false);
            if (!deleted)
            {
                _logger.LogWarning(
                    "Photo batch {BatchId}: could not delete {FileName} after the failed upload",
                    batch.Id, fileName);
            }
        }

        batch.Fail($"The storage did not accept page {pageNumber}");
        await _repo.UpdateAsync(batch, CancellationToken.None).ConfigureAwait(false);
        await _uow.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
    }
}
