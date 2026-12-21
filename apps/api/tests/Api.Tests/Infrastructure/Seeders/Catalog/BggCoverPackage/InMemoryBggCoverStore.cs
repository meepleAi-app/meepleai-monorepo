using System.Collections.Concurrent;
using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.SharedKernel.Domain.Covers;

namespace Api.Tests.Infrastructure.Seeders.Catalog.BggCoverPackage;

/// <summary>
/// #5452: un bucket in memoria al posto di <see cref="IBggCoverUploadPipeline"/>. Usa
/// <see cref="CoverKeyBuilder"/> come la pipeline vera, quindi chiave scritta e chiave letta coincidono.
/// Con <see cref="FailExistenceChecks"/> simula uno storage che non risponde.
/// </summary>
internal sealed class InMemoryBggCoverStore : IBggCoverUploadPipeline
{
    private readonly ConcurrentDictionary<string, byte[]> _objects = new(StringComparer.Ordinal);
    private int _uploads;

    public int Uploads => Volatile.Read(ref _uploads);

    public bool FailExistenceChecks { get; set; }

    public IReadOnlyDictionary<string, byte[]> Objects => _objects;

    public void Clear() => _objects.Clear();

    public Task<bool> ExistsAsync(int bggId, string extension, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (FailExistenceChecks)
            throw new IOException("storage did not answer");
        return Task.FromResult(_objects.ContainsKey(CoverKeyBuilder.ForBgg(bggId, extension).PhysicalKey));
    }

    public Task<string> UploadAsync(int bggId, byte[] imageBytes, string extension, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var key = CoverKeyBuilder.ForBgg(bggId, extension);
        _objects[key.PhysicalKey] = imageBytes.ToArray();
        Interlocked.Increment(ref _uploads);
        return Task.FromResult(key.DbKey);
    }
}
