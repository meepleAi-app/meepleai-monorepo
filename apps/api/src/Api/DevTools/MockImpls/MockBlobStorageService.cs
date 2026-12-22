using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Api.Services.Pdf;

namespace Api.DevTools.MockImpls;

/// <summary>
/// In-memory mock of IBlobStorageService. Stores blobs in a ConcurrentDictionary
/// keyed by "resourceKey/fileId". For unknown keys (e.g. stale Quartz jobs persisted
/// in Postgres that reference blobs uploaded in a previous dev session) returns
/// a minimal valid PDF placeholder instead of null — this prevents the PDF
/// processing pipeline from crashing on orphaned jobs and is consistent with
/// the "everything is fake by default" philosophy of dev mocks.
/// Pre-signed URLs return a synthetic localhost URL.
/// No external S3/filesystem calls are made.
/// </summary>
/// <remarks>
/// Issue #1314 PR 1: signature refactor — <c>gameId</c> replaced by
/// <see cref="BlobCategory"/> + <c>resourceKey</c>. Internal key remains
/// <c>{resourceKey}/{fileId}</c> to preserve behavior (PR 1 is behavior-preserving).
/// </remarks>
internal sealed class MockBlobStorageService : IBlobStorageService
{
    // Minimal valid PDF header — enough to pass file type sniffing and stream reads.
    // The real PDF content does not matter because the PDF extractors are also mocked
    // and ignore the stream bytes entirely.
    private static readonly byte[] PlaceholderPdfBytes =
        Encoding.ASCII.GetBytes("%PDF-1.4\n%âãÏÓ\n1 0 obj<</Type/Catalog>>endobj\ntrailer<</Root 1 0 R>>\n%%EOF\n");

    private readonly ConcurrentDictionary<string, byte[]> _store = new(StringComparer.Ordinal);

    private static string KeyOf(string resourceKey, string fileId) => $"{resourceKey}/{fileId}";

    /// <inheritdoc />
    public async Task<BlobStorageResult> StoreAsync(Stream stream, string fileName, BlobCategory category, string resourceKey, CancellationToken ct = default)
    {
        _ = category; // PR 1 behavior preservation
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, ct).ConfigureAwait(false);
        var bytes = ms.ToArray();
        var fileId = $"MOCK-{Guid.NewGuid():N}";
        _store[KeyOf(resourceKey, fileId)] = bytes;
        return new BlobStorageResult(
            Success: true,
            FileId: fileId,
            FilePath: $"mock://{resourceKey}/{fileId}/{fileName}",
            FileSizeBytes: bytes.LongLength);
    }

    /// <inheritdoc />
    public Task<Stream?> RetrieveAsync(string fileId, BlobCategory category, string resourceKey, CancellationToken ct = default)
    {
        _ = category; // PR 1 behavior preservation
        if (_store.TryGetValue(KeyOf(resourceKey, fileId), out var bytes))
        {
            Stream s = new MemoryStream(bytes, writable: false);
            return Task.FromResult<Stream?>(s);
        }

        // Unknown key: return a minimal PDF placeholder so stale jobs don't crash
        // the pipeline. See class-level remarks.
        Stream placeholder = new MemoryStream(PlaceholderPdfBytes, writable: false);
        return Task.FromResult<Stream?>(placeholder);
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(string fileId, BlobCategory category, string resourceKey, CancellationToken ct = default)
    {
        _ = category; // PR 1 behavior preservation
        // Return true even for unknown keys — the mock semantics are "everything
        // is present", so "delete unknown" is a no-op success.
        _store.TryRemove(KeyOf(resourceKey, fileId), out _);
        return Task.FromResult(true);
    }

    /// <inheritdoc />
    /// <remarks>The in-memory store keys files by id only, so there is no name to find: nothing is deleted.</remarks>
    public Task<int> DeleteByNamePrefixAsync(
        BlobCategory category, string resourceKey, string namePrefix, CancellationToken ct = default)
    {
        _ = (category, resourceKey, namePrefix, ct);
        return Task.FromResult(0);
    }

    /// <inheritdoc />
    public string GetStoragePath(string fileId, BlobCategory category, string resourceKey, string fileName)
    {
        _ = category; // PR 1 behavior preservation
        return $"mock://{resourceKey}/{fileId}/{fileName}";
    }

    /// <inheritdoc />
    public Task<bool> ExistsAsync(string fileId, BlobCategory category, string resourceKey, CancellationToken cancellationToken = default)
    {
        _ = (fileId, category, resourceKey, cancellationToken);
        // Everything "exists" in mock mode.
        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public Task<string?> GetPresignedDownloadUrlAsync(string fileId, BlobCategory category, string resourceKey, int? expirySeconds = null)
    {
        _ = category; // PR 1 behavior preservation
        // Always return a synthetic URL — the mock assumes every blob exists.
        return Task.FromResult<string?>(
            $"http://localhost/mock-s3/{resourceKey}/{fileId}?expiry={expirySeconds ?? 3600}");
    }

    /// <inheritdoc />
    public Task<string?> GetPresignedUrlForRawKeyAsync(string rawKey, int? expirySeconds = null)
    {
        // Always return a synthetic URL — the mock assumes every blob exists.
        return Task.FromResult<string?>(
            $"http://localhost/mock-s3/raw?key={Uri.EscapeDataString(rawKey)}&expiry={expirySeconds ?? 3600}");
    }

    /// <inheritdoc />
    public Task<bool> DeleteRawKeyAsync(string rawKey, CancellationToken ct = default)
    {
        _ = (rawKey, ct);
        // Return true for the same "everything is present" mock semantics as DeleteAsync.
        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public async Task<bool> StoreRawKeyAsync(string rawKey, Stream stream, string contentType, CancellationToken ct = default)
    {
        _ = (contentType);
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, ct).ConfigureAwait(false);
        _store[rawKey] = ms.ToArray();
        // "Everything succeeds" mock semantics (mirrors StoreAsync).
        return true;
    }

    /// <inheritdoc />
    public Task<Stream?> RetrieveRawKeyAsync(string rawKey, CancellationToken ct = default)
    {
        _ = ct;
        // Honors this mock's own in-memory _store (mirrors RetrieveAsync above), so a raw
        // key written via StoreRawKeyAsync (e.g. a rendered cover crop) can be read back
        // in DevTools/mock mode without R2. Unknown keys return null — unlike RetrieveAsync,
        // there is no placeholder fallback here: callers of raw-key reads (cover resolution)
        // treat null as "fall through to the next source", which is the behavior under test.
        Stream? result = _store.TryGetValue(rawKey, out var bytes) ? new MemoryStream(bytes) : null;
        return Task.FromResult(result);
    }

    /// <inheritdoc />
    /// <remarks>The in-memory store never fails: a missing key is the only <c>null</c>, as in the strict contract.</remarks>
    public Task<Stream?> RetrieveRawKeyStrictAsync(string rawKey, CancellationToken ct = default) =>
        RetrieveRawKeyAsync(rawKey, ct);
}
