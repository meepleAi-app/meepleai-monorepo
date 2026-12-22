using Api.Helpers;
using Api.Infrastructure.Security;

namespace Api.Services.Pdf;

/// <summary>
/// Generic file storage service for managing blob storage operations
/// Reusable for any file type beyond PDFs
/// </summary>
internal class BlobStorageService : IBlobStorageService
{
    private readonly string _storageBasePath;
    private readonly ILogger<BlobStorageService> _logger;

    public BlobStorageService(
        IConfiguration config,
        ILogger<BlobStorageService> logger)
    {
        _logger = logger;
        _storageBasePath = config["PDF_STORAGE_PATH"] ?? Path.Combine(Directory.GetCurrentDirectory(), "pdf_uploads");

        // Ensure storage directory exists
        if (!Directory.Exists(_storageBasePath))
        {
            Directory.CreateDirectory(_storageBasePath);
            _logger.LogInformation("Created blob storage directory at {Path}", _storageBasePath);
        }
    }

    /// <summary>
    /// Resolves the on-disk subdirectory for a blob using the categorized "v2"
    /// layout: <c>{_storageBasePath}/{category.ToS3Folder()}/{resourceKey}/</c>.
    /// Issue #1399: legacy resourceKey-only layout removed after Phase 4 cleanup.
    /// </summary>
    private string ResolveResourceDir(BlobCategory category, string resourceKey)
    {
        var categoryFolder = category.ToS3Folder();
        var categoryDir = PathSecurity.ValidatePathIsInDirectory(_storageBasePath, categoryFolder);
        return PathSecurity.ValidatePathIsInDirectory(categoryDir, resourceKey);
    }

    public async Task<BlobStorageResult> StoreAsync(Stream stream, string fileName, BlobCategory category, string resourceKey, CancellationToken ct = default)
    {
        try
        {
            // SECURITY: Validate resourceKey to prevent path traversal
            PathSecurity.ValidateIdentifier(resourceKey, nameof(resourceKey));

            var fileId = Guid.NewGuid().ToString("N");
            var resourceDir = ResolveResourceDir(category, resourceKey);
            Directory.CreateDirectory(resourceDir);

            var sanitizedFileName = SanitizeFileName(fileName);
            var filePath = Path.Combine(resourceDir, $"{fileId}_{sanitizedFileName}");

            // Save file to disk
            using (var fileStream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await stream.CopyToAsync(fileStream, ct).ConfigureAwait(false);
            }

            var fileSize = new FileInfo(filePath).Length;

            _logger.LogInformation("Saved file to {FilePath} (size: {Size} bytes)", filePath, fileSize);

            return new BlobStorageResult(true, fileId, filePath, fileSize);
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "I/O error storing file in {ResourceKey}", resourceKey);
            // #4660: the exception (with the path) is logged above; what reaches the uploader is the fixed text.
            return new BlobStorageResult(false, null, null, 0, BlobStorageFailureText.IO);
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogError(ex, "Access denied storing file in {ResourceKey}", resourceKey);
            return new BlobStorageResult(false, null, null, 0, "Access denied to storage location");
        }
#pragma warning disable CA1031 // Do not catch general exception types
        catch (Exception ex)
        {
            // SERVICE BOUNDARY PATTERN: Blob storage service boundary - must handle all file system errors gracefully
            // Rationale: This is a service entry point that interacts with the file system. File operations can
            // throw various runtime exceptions (disk full, permissions, antivirus locks, path too long). We must
            // catch all exceptions to return error results instead of crashing the service.
            // Context: File system operations can fail in unpredictable ways across different OS environments
            _logger.LogError(ex, "Unexpected error storing file in {ResourceKey}", resourceKey);
            return new BlobStorageResult(false, null, null, 0, BlobStorageFailureText.Generic);
        }
#pragma warning restore CA1031 // Do not catch general exception types
    }

    public Task<Stream?> RetrieveAsync(string fileId, BlobCategory category, string resourceKey, CancellationToken ct = default)
    {
        FileStream? fileStream = null;
        try
        {
            // SECURITY: Validate parameters to prevent path traversal (SEC-738, CWE-22, CWE-73)
            PathSecurity.ValidateIdentifier(fileId, nameof(fileId));
            PathSecurity.ValidateIdentifier(resourceKey, nameof(resourceKey));

            var resourceDir = ResolveResourceDir(category, resourceKey);
            if (!Directory.Exists(resourceDir))
            {
                _logger.LogWarning("File not found for {FileId} in {ResourceKey}", fileId, resourceKey);
                return Task.FromResult<Stream?>(null);
            }

            var files = Directory.GetFiles(resourceDir, $"{fileId}_*");
            if (files.Length == 0)
            {
                _logger.LogWarning("File not found for {FileId} in {ResourceKey}", fileId, resourceKey);
                return Task.FromResult<Stream?>(null);
            }

            fileStream = new FileStream(files[0], FileMode.Open, FileAccess.Read, FileShare.Read);
            return Task.FromResult<Stream?>(fileStream);
        }
#pragma warning disable CA1031 // Do not catch general exception types
        catch (Exception ex)
        {
            // SERVICE BOUNDARY PATTERN: Blob storage service boundary - must handle all file system errors gracefully
            // Rationale: This is a service entry point that retrieves files from the file system. File operations
            // can throw various runtime exceptions (file locked, permissions, disk errors, path issues). We must
            // catch all exceptions to return null instead of crashing the service.
            // Context: File system operations can fail in unpredictable ways across different OS environments

            // RESOURCE LEAK FIX: Dispose FileStream if created but exception occurred before returning
            fileStream?.Dispose();

            _logger.LogError(ex, "Error retrieving file {FileId} for {ResourceKey}", fileId, resourceKey);
            return Task.FromResult<Stream?>(null);
        }
#pragma warning restore CA1031 // Do not catch general exception types
    }

    public async Task<bool> DeleteAsync(string fileId, BlobCategory category, string resourceKey, CancellationToken ct = default)
    {
        try
        {
            // SECURITY: Validate parameters to prevent path traversal (SEC-738, CWE-22, CWE-73)
            PathSecurity.ValidateIdentifier(fileId, nameof(fileId));
            PathSecurity.ValidateIdentifier(resourceKey, nameof(resourceKey));

            var resourceDir = ResolveResourceDir(category, resourceKey);
            if (!Directory.Exists(resourceDir))
            {
                _logger.LogWarning("File not found for deletion: {FileId} in {ResourceKey}", fileId, resourceKey);
                return false;
            }

            var deletedAny = false;
            foreach (var file in Directory.GetFiles(resourceDir, $"{fileId}_*"))
            {
                File.Delete(file);
                _logger.LogInformation("Deleted file at {FilePath}", file);
                deletedAny = true;
            }

            if (!deletedAny)
            {
                _logger.LogWarning("File not found for deletion: {FileId} in {ResourceKey}", fileId, resourceKey);
                return false;
            }

            return await Task.FromResult(true).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "I/O error deleting file {FileId} for {ResourceKey}", fileId, resourceKey);
            return false;
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "Access denied deleting file {FileId} for {ResourceKey}", fileId, resourceKey);
            return false;
        }
#pragma warning disable CA1031 // Do not catch general exception types
        catch (Exception ex)
        {
            // SERVICE BOUNDARY PATTERN: Blob storage service boundary - must handle all file system errors gracefully
            // Rationale: This is a service entry point that deletes files from the file system. File operations
            // can throw various runtime exceptions (file locked, permissions, antivirus blocks, disk errors). We
            // must catch all exceptions to return false instead of crashing the service.
            // Context: File system operations can fail in unpredictable ways across different OS environments
            _logger.LogWarning(ex, "Unexpected error deleting file {FileId} for {ResourceKey}", fileId, resourceKey);
            return false;
        }
#pragma warning restore CA1031 // Do not catch general exception types
    }

    /// <inheritdoc />
    public Task<int> DeleteByNamePrefixAsync(
        BlobCategory category, string resourceKey, string namePrefix, CancellationToken ct = default)
    {
        // SECURITY: both end up in a path (SEC-738, CWE-22, CWE-73).
        PathSecurity.ValidateIdentifier(resourceKey, nameof(resourceKey));
        PathSecurity.ValidateIdentifier(namePrefix, nameof(namePrefix));

        var resourceDir = ResolveResourceDir(category, resourceKey);
        if (!Directory.Exists(resourceDir))
        {
            return Task.FromResult(0);
        }

        // The pattern narrows the listing; the check on the name is what decides.
        var files = Directory.EnumerateFiles(resourceDir, $"*_{namePrefix}*")
            .Where(file => BlobStoredName.HasNamePrefix(Path.GetFileName(file), namePrefix))
            .ToList();

        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            File.Delete(file);
            _logger.LogInformation("Deleted file at {FilePath}", file);
        }

        return Task.FromResult(files.Count);
    }

    public string GetStoragePath(string fileId, BlobCategory category, string resourceKey, string fileName)
    {
        // SECURITY: Validate resourceKey to prevent path traversal
        PathSecurity.ValidateIdentifier(resourceKey, nameof(resourceKey));

        var resourceDir = ResolveResourceDir(category, resourceKey);
        var sanitizedFileName = SanitizeFileName(fileName);
        return Path.Combine(resourceDir, $"{fileId}_{sanitizedFileName}");
    }

    public Task<bool> ExistsAsync(string fileId, BlobCategory category, string resourceKey, CancellationToken cancellationToken = default)
    {
        try
        {
            // SECURITY: Validate parameters to prevent path traversal (SEC-738, CWE-22, CWE-73)
            PathSecurity.ValidateIdentifier(fileId, nameof(fileId));
            PathSecurity.ValidateIdentifier(resourceKey, nameof(resourceKey));

            var resourceDir = ResolveResourceDir(category, resourceKey);
            if (!Directory.Exists(resourceDir))
            {
                return Task.FromResult(false);
            }

            return Task.FromResult(Directory.GetFiles(resourceDir, $"{fileId}_*").Length > 0);
        }
        catch (ArgumentException)
        {
            // Invalid resourceKey - path traversal attempt
            return Task.FromResult(false);
        }
        catch (System.Security.SecurityException)
        {
            // Path traversal attempt detected
            return Task.FromResult(false);
        }
    }

    /// <summary>
    /// Local storage does not support pre-signed URLs.
    /// Consumers should fall back to the API download endpoint when this returns null.
    /// </summary>
    public Task<string?> GetPresignedDownloadUrlAsync(string fileId, BlobCategory category, string resourceKey, int? expirySeconds = null)
    {
        _ = (fileId, category, resourceKey, expirySeconds); // Local storage: no presigned URL
        return Task.FromResult<string?>(null);
    }

    /// <summary>
    /// Local storage does not support pre-signed URLs.
    /// Consumers should fall back to the API download endpoint when this returns null.
    /// </summary>
    public Task<string?> GetPresignedUrlForRawKeyAsync(string rawKey, int? expirySeconds = null)
    {
        _ = (rawKey, expirySeconds); // Local storage: no presigned URL
        return Task.FromResult<string?>(null);
    }

    /// <summary>
    /// Local storage does not host objects under raw R2-style keys (those are
    /// only ever written directly to S3-compatible storage by the raw-key
    /// upload paths). No-op returning false so callers treat it as "nothing to
    /// delete here" rather than throwing.
    /// </summary>
    public Task<bool> DeleteRawKeyAsync(string rawKey, CancellationToken ct = default)
    {
        _ = (rawKey, ct); // Local storage: raw keys are not supported
        return Task.FromResult(false);
    }

    /// <summary>
    /// Local storage does not host objects under raw R2-style keys (mirrors
    /// <see cref="DeleteRawKeyAsync"/>/<see cref="GetPresignedUrlForRawKeyAsync"/>).
    /// No-op returning false so cover-write callers (#3384) surface a clear failure in
    /// local mode rather than persisting an unresolvable deterministic key.
    /// </summary>
    public Task<bool> StoreRawKeyAsync(string rawKey, Stream stream, string contentType, CancellationToken ct = default)
    {
        _ = (rawKey, stream, contentType, ct); // Local storage: raw keys are not supported
        return Task.FromResult(false);
    }

    /// <summary>
    /// Local storage does not host objects under raw R2-style keys (mirrors
    /// <see cref="StoreRawKeyAsync"/>/<see cref="DeleteRawKeyAsync"/>). No-op
    /// returning null so callers treat it as "not found" rather than throwing.
    /// </summary>
    public Task<Stream?> RetrieveRawKeyAsync(string rawKey, CancellationToken ct = default)
    {
        _ = (rawKey, ct); // Local storage: raw keys are not supported
        return Task.FromResult<Stream?>(null);
    }

    private static string SanitizeFileName(string fileName)
    {
        return StringHelper.SanitizeFilename(fileName, maxLength: 200, fallbackName: "file");
    }
}
