using Api.BoundedContexts.DocumentProcessing.Application.Services;
using Api.BoundedContexts.DocumentProcessing.Domain.Entities;
using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.Services.Pdf;
using Api.SharedKernel.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.DocumentProcessing.Infrastructure.Services;

/// <summary>
/// Parallel batch processor for photo uploads in the Libro Game AI Assistant pipeline.
/// Retrieves each stored page by the file id the upload saved, reads it via OCR and extracts its
/// paragraph numbers, then records the result on the page row.
/// Libro Game AI Assistant MVP Phase 1 — Task 1.6.
/// </summary>
/// <remarks>
/// <para>
/// #5543: the text of a batch stays in <c>photo_batch_pages</c>, where the paragraph lookup reads it. It is not
/// indexed into the knowledge base: <c>vector_documents</c> refers to a PDF document, and every vector search joins
/// <c>pdf_documents</c>, so a batch had no place there — the write was refused and left the shared context dirty.
/// </para>
/// <para>
/// Thread-safety: blob retrieve, OCR and paragraph extraction run in parallel, up to
/// <c>PhotoBatch:MaxParallelism</c> pages. Each page task records its OCR result on its own page
/// (<see cref="PhotoBatchPage.RecordOcrResult"/>); the batch counters it shares with the others
/// (<see cref="PhotoBatchUpload.RecordPageIndexed"/>) are updated under <see cref="_aggregateLock"/>. The database is
/// written only before and after the parallel part, from one thread.
/// </para>
/// </remarks>
internal sealed class PhotoBatchProcessor : IPhotoBatchProcessor
{
    /// <summary>
    /// #5543: why a batch whose pages cannot be read back ends <see cref="PhotoBatchStatus.Failed"/>. Such a batch was
    /// uploaded before the upload saved the storage file id of each page: its files are on the storage, but nothing
    /// says which file is which page.
    /// </summary>
    internal const string PagesWithoutStorageFileIdReason = "The pages of this batch cannot be read back: upload the photos again";

    private readonly IPhotoBatchUploadRepository _repo;
    private readonly IBlobStorageService _blob;
    private readonly IPhotoPreprocessor _preprocessor;
    private readonly IParagraphNumberExtractor _paragraphExtractor;
    private readonly IUnitOfWork _uow;
    private readonly int _maxParallelism;
    private readonly ILogger<PhotoBatchProcessor> _logger;

    // RecordPageIndexed mutates the batch shared by the parallel page tasks.
    private readonly Lock _aggregateLock = new();

    public PhotoBatchProcessor(
        IPhotoBatchUploadRepository repo,
        IBlobStorageService blob,
        IPhotoPreprocessor preprocessor,
        IParagraphNumberExtractor paragraphExtractor,
        IUnitOfWork uow,
        IConfiguration config,
        ILogger<PhotoBatchProcessor> logger)
    {
        _repo = repo;
        _blob = blob;
        _preprocessor = preprocessor;
        _paragraphExtractor = paragraphExtractor;
        _uow = uow;
        _maxParallelism = config.GetValue<int?>("PhotoBatch:MaxParallelism") ?? 4;
        _logger = logger;
    }

    /// <inheritdoc/>
    public async Task ProcessAsync(Guid batchId, CancellationToken ct = default)
    {
        var batch = await _repo.FindByIdWithPagesAsync(batchId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Batch {batchId} not found");

        // #5543: the batch arrives AsNoTracking, and nothing attached it again: the two SaveChangesAsync of this
        // method wrote nothing, neither the status nor the pages. UpdateAsync attaches it (root Modified with its
        // xmin, pages Modified) and collects its domain events, as every write of this aggregate does.

        // #5543: a batch uploaded before the upload saved the storage file id has no page rows at all — the processor
        // used to create them, and never wrote them. Neither it nor a page still to read without a file id can be read
        // back, and the batch could never complete: it ends Failed instead of staying Processing for ever.
        if (batch.Status is PhotoBatchStatus.Pending or PhotoBatchStatus.Processing
            && (batch.Pages.Count < batch.TotalPages
                || batch.Pages.Any(p => p.IndexedAt is null && string.IsNullOrWhiteSpace(p.StorageFileId))))
        {
            _logger.LogWarning(
                "Batch {BatchId} has {PageRows} page rows for {TotalPages} pages, or a page to read without a storage file id — failing it",
                batchId, batch.Pages.Count, batch.TotalPages);
            batch.Fail(PagesWithoutStorageFileIdReason);
            await _repo.UpdateAsync(batch, ct).ConfigureAwait(false);
            await _uow.SaveChangesAsync(ct).ConfigureAwait(false);
            return;
        }

        // Transition to Processing if still Pending (idempotent: skip if already Processing).
        if (batch.Status == PhotoBatchStatus.Pending)
        {
            batch.StartProcessing();
            await _repo.UpdateAsync(batch, ct).ConfigureAwait(false);
            await _uow.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        var gameIdString = batch.GameId.ToString();

        // #5543: the pages are the rows the upload wrote, each with the file id the storage returned for its image.
        // The processor used to rebuild a key from the file name, which the storage cannot find: it reads by file id.
        // A page that already has its OCR result (a retry after an interruption) is not read again.
        var pendingPages = batch.Pages
            .Where(p => p.IndexedAt is null)
            .OrderBy(p => p.PageNumber)
            .ToList();

        var ioSemaphore = new SemaphoreSlim(_maxParallelism);
        try
        {
            var tasks = pendingPages.Select(async page =>
            {
                await ioSemaphore.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    await ProcessSinglePageAsync(batch, page, gameIdString, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw; // propagate cancellation
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex,
                        "Unhandled error processing page {PageNumber} (fileId={StorageFileId}) of batch {BatchId}",
                        page.PageNumber, page.StorageFileId, batchId);
                }
                finally
                {
                    ioSemaphore.Release();
                }
            });

            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        finally
        {
            ioSemaphore.Dispose();
        }

        await _repo.UpdateAsync(batch, ct).ConfigureAwait(false);
        await _uow.SaveChangesAsync(ct).ConfigureAwait(false);

        _logger.LogInformation(
            "Batch {BatchId} processing complete: {Indexed}/{Total} pages read",
            batchId, batch.IndexedPages, batch.TotalPages);
    }

    private async Task ProcessSinglePageAsync(
        PhotoBatchUpload batch,
        PhotoBatchPage page,
        string gameIdString,
        CancellationToken ct)
    {
        // 1. Retrieve blob from storage, by the file id the upload saved (#5543). ProcessAsync has failed every batch
        //    with a page to read without one.
        var stream = await _blob.RetrieveAsync(page.StorageFileId!, BlobCategory.PhotoBatch, gameIdString, ct).ConfigureAwait(false);
        if (stream is null)
        {
            _logger.LogWarning(
                "Blob {StorageFileId} ({BlobKey}) not found for batch {BatchId} — skipping page {PageNumber}",
                page.StorageFileId, page.BlobKey, batch.Id, page.PageNumber);
            return;
        }

        // 2. Read blob bytes (using-dispose per IBlobStorageService contract).
        byte[] imageData;
        using (stream)
        {
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms, ct).ConfigureAwait(false);
            imageData = ms.ToArray();
        }

        // 3. Preprocess image via OCR service (IO-parallel).
        var preprocessed = await _preprocessor.PreprocessAsync(imageData, ct).ConfigureAwait(false);

        // 4. Extract narrative paragraph numbers from OCR text (issue #747 PR-C).
        //    Blank pages return [] without invoking the regex pipeline. Failure here
        //    is silent (logged warning) so a noisy OCR page cannot abort the batch —
        //    the page is still stored without paragraph metadata, and queries fall
        //    back to either the page-number lookup or semantic search.
        var paragraphNumbers = Array.Empty<int>();
        if (!preprocessed.IsBlankPage && !string.IsNullOrWhiteSpace(preprocessed.ExtractedText))
        {
            try
            {
                paragraphNumbers = _paragraphExtractor.Extract(preprocessed.ExtractedText);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex,
                    "[PhotoBatchProcessor] Paragraph extraction failed for page {PageNumber} of batch {BatchId} — storing page without paragraph metadata",
                    page.PageNumber, batch.Id);
            }
        }

        // 5. Record the OCR result on the page row the upload wrote (#5543). The page is this task's own; the batch
        //    counters are shared by every page task.
        page.RecordOcrResult(
            confidence: preprocessed.ConfidenceScore,
            orientation: preprocessed.DetectedOrientation,
            isBlank: preprocessed.IsBlankPage,
            warnings: preprocessed.Warnings,
            extractedText: preprocessed.ExtractedText,
            paragraphNumbers: paragraphNumbers);
        lock (_aggregateLock)
        {
            batch.RecordPageIndexed(page.PageNumber, preprocessed.ConfidenceScore, preprocessed.Warnings);
        }

        _logger.LogDebug(
            "Page {PageNumber} of batch {BatchId} read (confidence={Confidence:F2}, isBlank={IsBlank})",
            page.PageNumber, batch.Id, preprocessed.ConfidenceScore, preprocessed.IsBlankPage);
    }
}
