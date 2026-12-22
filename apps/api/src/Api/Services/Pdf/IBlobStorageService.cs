

#pragma warning disable MA0048 // File name must match type name - Contains Service with Configuration classes
namespace Api.Services.Pdf;

/// <summary>
/// Logical category for blob storage objects. Each category maps to a distinct
/// S3 prefix via <see cref="BlobCategoryExtensions.ToS3Folder"/> so PDF, session photos,
/// game images, vision snapshots and gamebook photos no longer share the legacy
/// PDF-specific prefix.
/// </summary>
/// <remarks>
/// Issue #1314 PR 1: this enum is added to the public surface of IBlobStorageService
/// but the S3 key layout is INTENTIONALLY unchanged in PR 1 (behavior-preserving
/// refactor). PR 2 of issue #1314 wires <see cref="BlobCategoryExtensions.ToS3Folder"/>
/// into <see cref="S3BlobStorageService"/> behind feature flag for the 5-phase rollout.
/// </remarks>
public enum BlobCategory
{
    /// <summary>PDF documents (rulebooks, manuals). Legacy prefix <c>pdf_uploads/</c>, target <c>pdfs/</c>.</summary>
    Pdf,

    /// <summary>Session photos uploaded during a game night. Legacy prefix <c>pdf_uploads/session-photos-{sessionId}/</c>, target <c>session-photos/{sessionId}/</c>.</summary>
    SessionPhoto,

    /// <summary>Game catalog images (cover, thumbnail, hero). Legacy prefix <c>pdf_uploads/{gameId}/</c>, target <c>game-images/{gameId}/</c>.</summary>
    GameImage,

    /// <summary>Vision snapshot captures (in-session board states). Target prefix <c>vision-snapshots/{snapshotId}/</c>.</summary>
    VisionSnapshot,

    /// <summary>Gamebook scanned photos. Target prefix <c>gamebook-photos/{gamebookId}/</c>.</summary>
    GamebookPhoto,

    /// <summary>
    /// JPEG photo batches uploaded for OCR + text extraction (Libro Game AI Assistant camera pipeline).
    /// Each batch is N per-page captures of a physical rulebook/gamebook. Distinct from
    /// <see cref="GamebookPhoto"/> (which is per-photo session storage) and <see cref="Pdf"/>
    /// (which is the binary PDF document itself). Target prefix <c>photo-batches/{gameId}/</c>.
    /// </summary>
    PhotoBatch,

    /// <summary>Photos attached to a PlayRecord (scoreboard captures, party shots).
    /// Target prefix <c>play-record-photos/{playRecordId}/</c>.</summary>
    PlayRecordPhoto,

    /// <summary>Photos attached to a GameNight (recap gallery: scoreboard captures, party shots).
    /// Target prefix <c>game-night-photos/{gameNightId}/</c>. Issue #2724.</summary>
    GameNightPhoto,
}

internal static class BlobCategoryExtensions
{
    /// <summary>
    /// Returns the canonical S3 folder prefix for the given category. Used by PR 2
    /// of issue #1314 when feature flag <c>STORAGE_WRITE_MODE=new</c>. PR 1 does not
    /// consume this value — keys are still rendered via the legacy <c>pdf_uploads/</c>
    /// prefix to preserve behavior.
    /// </summary>
    public static string ToS3Folder(this BlobCategory category) => category switch
    {
        BlobCategory.Pdf => "pdfs",
        BlobCategory.SessionPhoto => "session-photos",
        BlobCategory.GameImage => "game-images",
        BlobCategory.VisionSnapshot => "vision-snapshots",
        BlobCategory.GamebookPhoto => "gamebook-photos",
        BlobCategory.PhotoBatch => "photo-batches",
        BlobCategory.PlayRecordPhoto => "play-record-photos",
        BlobCategory.GameNightPhoto => "game-night-photos",
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, null),
    };
}

/// <summary>
/// Generic file storage service for managing blob storage operations
/// Reusable for any file type beyond PDFs
/// </summary>
internal interface IBlobStorageService
{
    /// <summary>
    /// Stores a file from a stream.
    /// </summary>
    /// <param name="stream">File stream to store.</param>
    /// <param name="fileName">Original file name.</param>
    /// <param name="category">Blob category for folder organization (PR 2 wiring).</param>
    /// <param name="resourceKey">Opaque resource identifier (e.g. pdfId, sessionId, gameId) used as folder key.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Storage result with file ID and path.</returns>
    Task<BlobStorageResult> StoreAsync(Stream stream, string fileName, BlobCategory category, string resourceKey, CancellationToken ct = default);

    /// <summary>
    /// Retrieves a file stream by file ID.
    /// </summary>
    /// <param name="fileId">File ID to retrieve.</param>
    /// <param name="category">Blob category for folder organization (PR 2 wiring).</param>
    /// <param name="resourceKey">Opaque resource identifier used as folder key.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>File stream or null if not found.</returns>
    /// <remarks>
    /// IMPORTANT: Caller MUST dispose the returned stream to prevent resource leaks.
    /// For S3 storage, this also disposes the underlying GetObjectResponse connection.
    /// </remarks>
    Task<Stream?> RetrieveAsync(string fileId, BlobCategory category, string resourceKey, CancellationToken ct = default);

    /// <summary>
    /// Deletes a file by file ID.
    /// </summary>
    /// <param name="fileId">File ID to delete.</param>
    /// <param name="category">Blob category for folder organization (PR 2 wiring).</param>
    /// <param name="resourceKey">Opaque resource identifier used as folder key.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>True if deleted successfully.</returns>
    Task<bool> DeleteAsync(string fileId, BlobCategory category, string resourceKey, CancellationToken ct = default);

    /// <summary>
    /// #5515: deletes every file of the folder of <paramref name="resourceKey"/> whose stored name, the part after
    /// <c>{fileId}_</c>, starts with <paramref name="namePrefix"/>. For files whose id was not saved: the photo batches
    /// uploaded before #5543 have no page rows, and are found again only by the name chosen at upload.
    /// </summary>
    /// <param name="category">Blob category of the folder.</param>
    /// <param name="resourceKey">Opaque resource identifier used as folder key.</param>
    /// <param name="namePrefix">The start of the stored names to delete; validated like an identifier.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The number of files deleted.</returns>
    /// <remarks>
    /// Unlike <see cref="DeleteAsync"/>, a storage failure is thrown: the caller decides how to report it. Files deleted
    /// before the failure stay deleted. The default implementation throws <see cref="NotSupportedException"/>, so a
    /// test double that does not implement it is not taken for a folder with nothing to delete.
    /// </remarks>
    Task<int> DeleteByNamePrefixAsync(
        BlobCategory category, string resourceKey, string namePrefix, CancellationToken ct = default) =>
        throw new NotSupportedException($"{GetType().Name} does not delete files by name.");

    /// <summary>
    /// Gets the storage path for a file.
    /// </summary>
    /// <param name="fileId">File ID.</param>
    /// <param name="category">Blob category for folder organization (PR 2 wiring).</param>
    /// <param name="resourceKey">Opaque resource identifier used as folder key.</param>
    /// <param name="fileName">Original file name.</param>
    /// <returns>Full storage path.</returns>
    string GetStoragePath(string fileId, BlobCategory category, string resourceKey, string fileName);

    /// <summary>
    /// Checks if a file exists asynchronously.
    /// </summary>
    /// <param name="fileId">File ID to check.</param>
    /// <param name="category">Blob category for folder organization (PR 2 wiring).</param>
    /// <param name="resourceKey">Opaque resource identifier used as folder key.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True if file exists.</returns>
    Task<bool> ExistsAsync(string fileId, BlobCategory category, string resourceKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Generates a pre-signed URL for secure, temporary file downloads.
    /// Returns null for local storage (use API download endpoint instead).
    /// </summary>
    /// <param name="fileId">File ID to generate URL for.</param>
    /// <param name="category">Blob category for folder organization (PR 2 wiring).</param>
    /// <param name="resourceKey">Opaque resource identifier used as folder key.</param>
    /// <param name="expirySeconds">URL expiration time (optional, defaults to configured value).</param>
    /// <returns>Pre-signed download URL, or null if not supported or file not found.</returns>
    Task<string?> GetPresignedDownloadUrlAsync(string fileId, BlobCategory category, string resourceKey, int? expirySeconds = null);

    /// <summary>
    /// Generates a pre-signed GET URL for an EXACT physical storage object key.
    /// Unlike <see cref="GetPresignedDownloadUrlAsync"/>, this does NOT run
    /// <c>PathSecurity.ValidateIdentifier</c> on the key and does NOT perform
    /// prefix-based discovery — the caller is expected to have already validated
    /// or otherwise trusted the key (e.g. a deterministic key composed by
    /// business logic before being persisted to the DB). Slashes and dots are
    /// allowed in <paramref name="rawKey"/>.
    /// </summary>
    /// <param name="rawKey">The exact physical storage object key.</param>
    /// <param name="expirySeconds">URL expiration time (optional, defaults to configured value).</param>
    /// <returns>Pre-signed GET URL, or null if the object does not exist or the operation is not supported.</returns>
    Task<string?> GetPresignedUrlForRawKeyAsync(string rawKey, int? expirySeconds = null);

    /// <summary>
    /// Deletes an object at an EXACT physical storage key. Unlike
    /// <see cref="DeleteAsync"/>, this does NOT run <c>PathSecurity.ValidateIdentifier</c>
    /// and does NOT perform categorized prefix discovery — the caller is expected
    /// to have already validated or otherwise trusted the key (e.g. a deterministic
    /// key composed by business logic before being persisted to the DB). Slashes
    /// and dots are allowed in <paramref name="rawKey"/>.
    /// </summary>
    /// <param name="rawKey">The exact physical storage object key to delete.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>True if the delete request was issued successfully (best-effort; local storage returns false as it does not host raw keys).</returns>
    Task<bool> DeleteRawKeyAsync(string rawKey, CancellationToken ct = default);

    /// <summary>
    /// Stores an object at an EXACT physical storage key — the write-side counterpart
    /// of <see cref="GetPresignedUrlForRawKeyAsync"/> / <see cref="DeleteRawKeyAsync"/>.
    /// Unlike <see cref="StoreAsync"/>, this does NOT run
    /// <c>PathSecurity.ValidateIdentifier</c> and does NOT prepend a category folder
    /// or a random file-id segment — the object is written verbatim to
    /// <paramref name="rawKey"/> (slashes and dots allowed). Required by the
    /// deterministic cover keys (#3384) so the write key and the resolver's raw-key
    /// read coincide by construction; the categorized <see cref="StoreAsync"/> would
    /// reject the slash-containing cover key AND generate a random-id key the resolver
    /// cannot reconstruct.
    /// </summary>
    /// <param name="rawKey">The exact physical storage object key to write.</param>
    /// <param name="stream">The content to store.</param>
    /// <param name="contentType">MIME content type of the stored object.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>True if the object was written successfully; false on failure or when the backend does not host raw keys (local storage).</returns>
    Task<bool> StoreRawKeyAsync(string rawKey, Stream stream, string contentType, CancellationToken ct = default);

    /// <summary>
    /// Reads an object by its EXACT physical storage key — the read-side counterpart
    /// of <see cref="StoreRawKeyAsync"/>. Unlike <see cref="RetrieveAsync"/>, this does NOT
    /// run <c>PathSecurity.ValidateIdentifier</c> (which rejects <c>/</c> and <c>.</c>) and
    /// does NOT perform categorized prefix discovery — the caller is expected to have
    /// already validated or otherwise trusted the key (e.g. a deterministic key composed
    /// by business logic before being persisted to the DB). Slashes and dots are allowed
    /// in <paramref name="rawKey"/> (#3611).
    /// </summary>
    /// <param name="rawKey">The exact physical storage object key to read.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The object's stream, or null if not found or if the backend does not host raw keys.</returns>
    /// <remarks>IMPORTANT: the caller MUST dispose the returned stream.</remarks>
    Task<Stream?> RetrieveRawKeyAsync(string rawKey, CancellationToken ct = default);

    /// <summary>
    /// #5305: like <see cref="RetrieveRawKeyAsync"/>, but <c>null</c> means only "the object does not
    /// exist". Any other failure (network, timeout, 403, 5xx) is thrown, so a caller that records what it
    /// read — the game tint sweep — can tell an absent cover from a storage that did not answer.
    /// </summary>
    /// <remarks>
    /// The default implementation throws <see cref="NotSupportedException"/>: a backend that does not host
    /// raw keys (the local file storage, test doubles) must not pass for one where the object is missing.
    /// IMPORTANT: the caller MUST dispose the returned stream.
    /// </remarks>
    Task<Stream?> RetrieveRawKeyStrictAsync(string rawKey, CancellationToken ct = default) =>
        throw new NotSupportedException($"{GetType().Name} does not read objects by raw key.");
}

/// <summary>
/// #5515: the stored name of a file, <c>{fileId}_{sanitizedFileName}</c>, as the blob storages write it.
/// </summary>
internal static class BlobStoredName
{
    /// <summary>
    /// Whether <paramref name="storedName"/>, a file name with no folder, has a name after its file id that starts with
    /// <paramref name="namePrefix"/>. The file id is a GUID without dashes, so the first underscore ends it.
    /// </summary>
    public static bool HasNamePrefix(string storedName, string namePrefix)
    {
        var separator = storedName.IndexOf('_', StringComparison.Ordinal);
        return separator > 0
               && storedName.IndexOf('/', StringComparison.Ordinal) < 0
               && storedName.AsSpan(separator + 1).StartsWith(namePrefix, StringComparison.Ordinal);
    }
}

/// <summary>
/// Result of blob storage operation
/// </summary>
internal record BlobStorageResult(
    bool Success,
    string? FileId,
    string? FilePath,
    long FileSizeBytes,
    string? ErrorMessage = null);
