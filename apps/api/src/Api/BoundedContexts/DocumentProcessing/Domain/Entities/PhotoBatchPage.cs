using Api.BoundedContexts.DocumentProcessing.Domain.ValueObjects;
using Api.SharedKernel.Domain.Entities;

namespace Api.BoundedContexts.DocumentProcessing.Domain.Entities;

/// <summary>
/// Represents a single scanned page within a <see cref="PhotoBatchUpload"/>.
/// Stores per-page OCR results, confidence, orientation, and extracted text.
/// Libro Game AI Assistant MVP Phase 1.
/// </summary>
public sealed class PhotoBatchPage : Entity<Guid>
{
    /// <summary>Gets the ID of the owning <see cref="PhotoBatchUpload"/>.</summary>
    public Guid PhotoBatchUploadId { get; private set; }

    /// <summary>Gets the 1-based page number within the batch.</summary>
    public int PageNumber { get; private set; }

    /// <summary>
    /// Gets the file name the source image was stored under (<c>photo-batch-{batchId}-page-{i:D3}.jpg</c>).
    /// </summary>
    /// <remarks>
    /// #5543: not a key the storage can read with. The storage saves the file as <c>{fileId}_{name}</c> and finds it
    /// by <see cref="StorageFileId"/>; this name is what #5515 matches when it deletes a departing user's files.
    /// </remarks>
    public string BlobKey { get; private set; } = null!;

    /// <summary>
    /// #5543: the file id <c>IBlobStorageService.StoreAsync</c> returned for the source image, the one the processor
    /// reads it back with. <c>null</c> only on a page written before the upload saved it.
    /// </summary>
    public string? StorageFileId { get; private set; }

    /// <summary>Gets the raw OCR confidence score (0.0–1.0).</summary>
    public double Confidence { get; private set; }

    /// <summary>Gets the categorical confidence level derived from <see cref="Confidence"/>.</summary>
    public ConfidenceLevel ConfidenceLevel { get; private set; }

    /// <summary>Gets the detected physical orientation of the page.</summary>
    public PageOrientation Orientation { get; private set; }

    /// <summary>Gets whether the page was detected as blank.</summary>
    public bool IsBlank { get; private set; }

    /// <summary>Gets OCR processing warnings for this page.</summary>
    public string[] Warnings { get; private set; } = [];

    /// <summary>Gets the raw text extracted from this page, if available.</summary>
    public string? ExtractedText { get; private set; }

    /// <summary>
    /// Gets the narrative paragraph numbers detected on this page.
    /// Issue #747: enables paragraph-number lookup distinct from physical page index.
    /// Empty array when the OCR pipeline hasn't extracted paragraph IDs yet — preserves
    /// legacy upload behavior and makes the field non-breaking for existing rows.
    /// </summary>
    public int[] ParagraphNumbers { get; private set; } = [];

    /// <summary>
    /// Gets the UTC timestamp when the OCR result was recorded on this page; <c>null</c> while the page is stored
    /// but not read yet (#5543: the upload writes the page, the processor fills it).
    /// </summary>
    public DateTime? IndexedAt { get; private set; }

#pragma warning disable CS8618
    private PhotoBatchPage() : base() { } // EF Core
#pragma warning restore CS8618

    /// <summary>
    /// Creates a new <see cref="PhotoBatchPage"/> after OCR processing.
    /// Issue #747: <paramref name="paragraphNumbers"/> is optional to preserve callers
    /// that don't (yet) extract narrative paragraph IDs.
    /// </summary>
    public static PhotoBatchPage Create(
        Guid batchId,
        int pageNumber,
        string blobKey,
        double confidence,
        PageOrientation orientation,
        bool isBlank,
        string[] warnings,
        string? extractedText,
        int[]? paragraphNumbers = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blobKey);

        return new PhotoBatchPage
        {
            Id = Guid.NewGuid(),
            PhotoBatchUploadId = batchId,
            PageNumber = pageNumber,
            BlobKey = blobKey,
            Confidence = confidence,
            ConfidenceLevel = ConfidenceLevelExtensions.FromScore(confidence),
            Orientation = orientation,
            IsBlank = isBlank,
            Warnings = warnings ?? [],
            ExtractedText = extractedText,
            ParagraphNumbers = paragraphNumbers ?? [],
            IndexedAt = DateTime.UtcNow
        };
    }

    /// <summary>
    /// #5543: the page as the upload stores it, before the OCR: its number, the name of its file and the file id the
    /// storage returned. <see cref="RecordOcrResult"/> fills the rest.
    /// </summary>
    public static PhotoBatchPage CreateStored(Guid batchId, int pageNumber, string blobKey, string storageFileId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageNumber);
        ArgumentException.ThrowIfNullOrWhiteSpace(blobKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(storageFileId);

        return new PhotoBatchPage
        {
            Id = Guid.NewGuid(),
            PhotoBatchUploadId = batchId,
            PageNumber = pageNumber,
            BlobKey = blobKey,
            StorageFileId = storageFileId,
            Confidence = 0,
            ConfidenceLevel = ConfidenceLevelExtensions.FromScore(0),
            Orientation = PageOrientation.Unknown,
            IsBlank = false,
            Warnings = [],
            ExtractedText = null,
            ParagraphNumbers = [],
            IndexedAt = null
        };
    }

    /// <summary>
    /// #5543: records the OCR result on a stored page. A page is read once: a second result would overwrite the text
    /// the paragraph lookup already serves.
    /// </summary>
    /// <exception cref="InvalidOperationException">The page already has an OCR result.</exception>
    public void RecordOcrResult(
        double confidence,
        PageOrientation orientation,
        bool isBlank,
        string[] warnings,
        string? extractedText,
        int[]? paragraphNumbers = null)
    {
        if (IndexedAt is not null)
            throw new InvalidOperationException($"Page {PageNumber} of batch {PhotoBatchUploadId} already has an OCR result");

        Confidence = confidence;
        ConfidenceLevel = ConfidenceLevelExtensions.FromScore(confidence);
        Orientation = orientation;
        IsBlank = isBlank;
        Warnings = warnings ?? [];
        ExtractedText = extractedText;
        ParagraphNumbers = paragraphNumbers ?? [];
        IndexedAt = DateTime.UtcNow;
    }
}
