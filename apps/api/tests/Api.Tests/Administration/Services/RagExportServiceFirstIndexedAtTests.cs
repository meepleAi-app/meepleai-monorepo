using System.Text.Json;
using Api.BoundedContexts.Administration.Application.DTOs;
using Api.BoundedContexts.Administration.Application.Services;
using Api.Infrastructure.Entities;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.Administration.Services;

/// <summary>
/// #5324: the export carries the first completion of the index in each document's metadata.json, so that an import
/// keeps it and a restored KB is not new. An index without one exports no date, and the import falls back.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Administration")]
[Trait("Issue", "5324")]
public sealed class RagExportServiceFirstIndexedAtTests
{
    private readonly Dictionary<string, byte[]> _written = new(StringComparer.Ordinal);

    private RagExportService CreateSut()
    {
        var storage = new Mock<IRagBackupStorageService>();
        storage.Setup(s => s.WriteFileAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .Callback((string path, byte[] bytes, CancellationToken _) => _written[path] = bytes)
            .Returns(Task.CompletedTask);
        return new RagExportService(storage.Object, NullLogger<RagExportService>.Instance);
    }

    private async Task<RagExportDocumentMetadata> ExportAsync(DateTime? firstIndexedAt)
    {
        var pdf = new PdfDocumentEntity
        {
            Id = Guid.NewGuid(), FileName = "rules.pdf", FilePath = "rules.pdf", ContentType = "application/pdf", Language = "en",
        };
        var vectorDoc = new VectorDocumentEntity
        {
            Id = Guid.NewGuid(), PdfDocumentId = pdf.Id, ChunkCount = 1, IndexingStatus = "completed",
            IndexedAt = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc), FirstIndexedAt = firstIndexedAt,
        };

        await CreateSut().ExportDocumentBundleAsync("snap", vectorDoc, pdf, "Test Game", [], [], TestContext.Current.CancellationToken);

        var metadata = _written.Single(w => w.Key.EndsWith("/metadata.json", StringComparison.Ordinal)).Value;
        // Read back as the import reads it.
        return JsonSerializer.Deserialize<RagExportDocumentMetadata>(metadata, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    [Fact]
    public async Task TheFirstIndexDate_TravelsInTheDocumentMetadata_AsUtc()
    {
        // A value read back without a Kind is still the UTC the column holds, not a local time.
        var metadata = await ExportAsync(new DateTime(2025, 3, 4, 5, 6, 7, DateTimeKind.Unspecified));

        metadata.Document.FirstIndexedAt.Should().Be(new DateTimeOffset(2025, 3, 4, 5, 6, 7, TimeSpan.Zero));
        metadata.Document.FirstIndexedAt!.Value.Offset.Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public async Task AnIndexWithoutAFirstDate_ExportsNone()
    {
        var metadata = await ExportAsync(firstIndexedAt: null);

        metadata.Document.FirstIndexedAt.Should().BeNull("the import then falls back to the document's exportedAt");
    }
}
