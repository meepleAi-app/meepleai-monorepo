using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Services;

/// <summary>
/// #5324: «new this week» reads <c>FirstIndexedAt</c>, the first completion of an index. The pipeline writes it once,
/// at the first completion, and every later completion (a reindex, a retry) moves only <c>IndexedAt</c>.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5324")]
public sealed class PdfIndexingPipelineFirstIndexedAtTests
{
    private static readonly DateTimeOffset Monday = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
    private readonly FakeTimeProvider _clock = new(Monday);

    private PdfIndexingPipeline CreatePipeline(MeepleAiDbContext db) =>
        new(db, Mock.Of<IMediator>(), _clock, Mock.Of<ISemanticResponseCache>(), NullLogger<PdfIndexingPipeline>.Instance);

    [Fact]
    public async Task IndexAsync_WithoutARow_CreatesItWithItsFirstIndexDate()
    {
        var pdfId = Guid.NewGuid();
        await using var db = TestDbContextFactory.CreateInMemoryDbContext();

        await CreatePipeline(db).IndexAsync(pdfId, gameId: null, sharedGameId: null, chunkCount: 3, totalCharacters: 30, language: "en");

        var row = await db.VectorDocuments.AsNoTracking().SingleAsync(v => v.PdfDocumentId == pdfId);
        row.FirstIndexedAt.Should().Be(Monday.UtcDateTime, "a row created completed is a first index");
        row.IndexedAt.Should().Be(Monday.UtcDateTime);
    }

    [Fact]
    public async Task IndexingTwiceInARow_KeepsTheFirstDate_AndMovesOnlyTheLastOne()
    {
        var pdfId = Guid.NewGuid();
        var sharedGameId = Guid.NewGuid();
        await using var db = TestDbContextFactory.CreateInMemoryDbContext();
        var pipeline = CreatePipeline(db);

        await pipeline.BeginIndexingAsync(pdfId, sharedGameId, sharedGameId, chunkCount: 4, totalCharacters: 40, language: "en");
        await pipeline.IndexAsync(pdfId, sharedGameId, sharedGameId, chunkCount: 4, totalCharacters: 40, language: "en");
        _clock.Advance(TimeSpan.FromDays(30));
        // The queue path reindexes on a completed row: BeginIndexingAsync leaves it completed.
        await pipeline.BeginIndexingAsync(pdfId, sharedGameId, sharedGameId, chunkCount: 5, totalCharacters: 50, language: "en");
        await pipeline.IndexAsync(pdfId, sharedGameId, sharedGameId, chunkCount: 5, totalCharacters: 50, language: "en");

        var row = await db.VectorDocuments.AsNoTracking().SingleAsync(v => v.PdfDocumentId == pdfId);
        row.FirstIndexedAt.Should().Be(Monday.UtcDateTime, "a reindex is not a new KB");
        row.IndexedAt.Should().Be(Monday.AddDays(30).UtcDateTime, "IndexedAt is the last completion");
    }

    [Theory]
    [InlineData("processing")] // IndexPdfCommandHandler sets a completed row back to processing before a reindex
    [InlineData("failed")]     // a reindex that failed leaves the row failed, with its old dates
    public async Task CompletingAReindex_FromARowThatWasCompletedBefore_KeepsTheFirstDate(string status)
    {
        var pdfId = Guid.NewGuid();
        var firstIndex = Monday.AddMonths(-3).UtcDateTime;
        await using var db = TestDbContextFactory.CreateInMemoryDbContext();
        db.VectorDocuments.Add(new VectorDocumentEntity
        {
            Id = Guid.NewGuid(), PdfDocumentId = pdfId, ChunkCount = 5, TotalCharacters = 50,
            IndexingStatus = status, IndexedAt = Monday.AddDays(-10).UtcDateTime, FirstIndexedAt = firstIndex,
        });
        await db.SaveChangesAsync();

        await CreatePipeline(db).IndexAsync(pdfId, gameId: null, sharedGameId: null, chunkCount: 6, totalCharacters: 60, language: "en");

        var row = await db.VectorDocuments.AsNoTracking().SingleAsync(v => v.PdfDocumentId == pdfId);
        row.IndexingStatus.Should().Be("completed");
        row.FirstIndexedAt.Should().Be(firstIndex,
            "the row comes back to completed as a transition, and still it is no new KB: the date keys on the column");
        row.IndexedAt.Should().Be(Monday.UtcDateTime);
    }

    [Fact]
    public async Task CompletingARowThatNeverCompleted_GivesItItsFirstDate()
    {
        var pdfId = Guid.NewGuid();
        await using var db = TestDbContextFactory.CreateInMemoryDbContext();
        db.VectorDocuments.Add(new VectorDocumentEntity
        {
            Id = Guid.NewGuid(), PdfDocumentId = pdfId, ChunkCount = 5, TotalCharacters = 50,
            IndexingStatus = "failed", IndexingError = "embedding service down",
        });
        await db.SaveChangesAsync();

        await CreatePipeline(db).IndexAsync(pdfId, gameId: null, sharedGameId: null, chunkCount: 5, totalCharacters: 50, language: "en");

        var row = await db.VectorDocuments.AsNoTracking().SingleAsync(v => v.PdfDocumentId == pdfId);
        row.FirstIndexedAt.Should().Be(Monday.UtcDateTime, "its first indexing failed: this completion is its first");
    }

    [Fact]
    public async Task BeginIndexingAsync_CreatesTheRowWithoutAFirstDate()
    {
        var pdfId = Guid.NewGuid();
        await using var db = TestDbContextFactory.CreateInMemoryDbContext();

        await CreatePipeline(db).BeginIndexingAsync(pdfId, gameId: null, sharedGameId: null, chunkCount: 2, totalCharacters: 20, language: "en");

        var row = await db.VectorDocuments.AsNoTracking().SingleAsync(v => v.PdfDocumentId == pdfId);
        row.FirstIndexedAt.Should().BeNull("a row in processing is no index yet");
    }
}
