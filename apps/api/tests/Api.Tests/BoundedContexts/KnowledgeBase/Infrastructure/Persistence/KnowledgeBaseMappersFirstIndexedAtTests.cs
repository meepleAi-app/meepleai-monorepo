using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Persistence.Mappers;
using Api.Infrastructure.Entities;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Infrastructure.Persistence;

/// <summary>
/// #5324: <c>FirstIndexedAt</c> goes through the mapper in both directions. <c>VectorDocumentRepository.UpdateAsync</c>
/// writes the whole row from <c>ToEntity</c>, so a field the mapper drops comes back as null; and the photo-batch ingest
/// adds its rows through <c>ToEntity</c>, a first index like any other.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5324")]
public sealed class KnowledgeBaseMappersFirstIndexedAtTests
{
    [Fact]
    public void ANewDocument_IsItsOwnFirstIndex_AndTheRowCarriesIt()
    {
        var doc = VectorDocument.Create(pdfDocumentId: Guid.NewGuid(), gameId: Guid.NewGuid(), totalChunks: 3, language: "en");

        doc.FirstIndexedAt.Should().Be(doc.IndexedAt);
        doc.ToEntity().FirstIndexedAt.Should().Be(doc.IndexedAt, "the photo-batch ingest adds its rows through the mapper");
    }

    [Fact]
    public void ARowReadAndWrittenBack_KeepsItsFirstIndexDate()
    {
        var firstIndex = new DateTime(2025, 6, 1, 8, 0, 0, DateTimeKind.Utc);
        var row = new VectorDocumentEntity
        {
            Id = Guid.NewGuid(), GameId = Guid.NewGuid(), PdfDocumentId = Guid.NewGuid(), ChunkCount = 4,
            IndexingStatus = "completed", IndexedAt = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc),
            FirstIndexedAt = firstIndex,
        };

        var domain = row.ToDomain();

        domain.FirstIndexedAt.Should().Be(firstIndex);
        domain.ToEntity().FirstIndexedAt.Should().Be(firstIndex, "an update through the repository writes the whole row");
    }

    [Fact]
    public void ARowWithoutAFirstDate_ReadsAsNone_NotAsNow()
    {
        var row = new VectorDocumentEntity
        {
            Id = Guid.NewGuid(), GameId = Guid.NewGuid(), PdfDocumentId = Guid.NewGuid(), ChunkCount = 4,
            IndexingStatus = "failed", IndexedAt = null, FirstIndexedAt = null,
        };

        row.ToDomain().FirstIndexedAt.Should().BeNull("a fallback to now would make it new this week");
    }
}
