using Api.Services.Pdf;

namespace Api.Tests.TestHelpers;

/// <summary>
/// Uno storage che accetta ogni scrittura e non conserva niente: i test leggono le righe, non i file. Si registra nel
/// <c>ConfigureHost</c> di una fixture al posto di <see cref="IBlobStorageService"/>, così un caricamento non dipende dal
/// disco della macchina. È senza stato apposta: un doppio registrato nella fixture vive quanto la classe di test (#4050).
/// </summary>
internal sealed class StatelessBlobStorage : IBlobStorageService
{
    public Task<BlobStorageResult> StoreAsync(
        Stream stream, string fileName, BlobCategory category, string resourceKey, CancellationToken ct = default)
    {
        var fileId = Guid.NewGuid().ToString("N");
        // La dimensione vera: SessionAttachment.Create rifiuta un file sotto 1 KB.
        var size = stream.CanSeek ? stream.Length : 0;
        return Task.FromResult(new BlobStorageResult(true, fileId, $"{category.ToS3Folder()}/{resourceKey}/{fileId}_{fileName}", size));
    }

    public Task<Stream?> RetrieveAsync(string fileId, BlobCategory category, string resourceKey, CancellationToken ct = default)
        => Task.FromResult<Stream?>(null);

    public Task<bool> DeleteAsync(string fileId, BlobCategory category, string resourceKey, CancellationToken ct = default)
        => Task.FromResult(true);

    public string GetStoragePath(string fileId, BlobCategory category, string resourceKey, string fileName)
        => $"{category.ToS3Folder()}/{resourceKey}/{fileId}_{fileName}";

    public Task<bool> ExistsAsync(string fileId, BlobCategory category, string resourceKey, CancellationToken cancellationToken = default)
        => Task.FromResult(false);

    public Task<string?> GetPresignedDownloadUrlAsync(string fileId, BlobCategory category, string resourceKey, int? expirySeconds = null)
        => Task.FromResult<string?>(null);

    public Task<string?> GetPresignedUrlForRawKeyAsync(string rawKey, int? expirySeconds = null)
        => Task.FromResult<string?>(null);

    public Task<bool> DeleteRawKeyAsync(string rawKey, CancellationToken ct = default)
        => Task.FromResult(true);

    public Task<bool> StoreRawKeyAsync(string rawKey, Stream stream, string contentType, CancellationToken ct = default)
        => Task.FromResult(true);

    public Task<Stream?> RetrieveRawKeyAsync(string rawKey, CancellationToken ct = default)
        => Task.FromResult<Stream?>(null);
}
