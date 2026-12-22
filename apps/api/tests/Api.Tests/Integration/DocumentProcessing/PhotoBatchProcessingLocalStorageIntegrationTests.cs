using Api.Services.Pdf;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Api.Tests.Integration.DocumentProcessing;

/// <summary>
/// #5543 con lo storage locale. I test stanno in <see cref="PhotoBatchProcessingIntegrationTestsBase"/>.
/// </summary>
[Collection("Integration-GroupA")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "DocumentProcessing")]
[Trait("Issue", "5543")]
public sealed class PhotoBatchProcessingLocalStorageIntegrationTests(SharedTestcontainersFixture fixture)
    : PhotoBatchProcessingIntegrationTestsBase(fixture)
{
    private readonly string _storageRoot = Path.Combine(Path.GetTempPath(), $"meepleai_5543_{Guid.NewGuid():N}");

    protected override string StorageName => "local";

    protected override Task StartStorageAsync()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["PDF_STORAGE_PATH"] = _storageRoot })
            .Build();
        Storage = new BlobStorageService(config, NullLogger<BlobStorageService>.Instance);
        return Task.CompletedTask;
    }

    protected override ValueTask DisposeStorageAsync()
    {
        try
        {
            Directory.Delete(_storageRoot, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
            // Niente da pulire.
        }

        return ValueTask.CompletedTask;
    }

    protected override void RequireStorage()
    {
        // Una cartella temporanea: non c'è un servizio che possa mancare.
    }
}
