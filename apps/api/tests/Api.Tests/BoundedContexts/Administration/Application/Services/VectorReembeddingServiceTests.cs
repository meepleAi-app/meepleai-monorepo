using Api.BoundedContexts.Administration.Application.Services;
using Api.BoundedContexts.Administration.Domain.Entities;
using Api.BoundedContexts.Administration.Domain.Enums;
using Api.BoundedContexts.Administration.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Persistence;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Services;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.Administration.Application.Services;

/// <summary>
/// #4660 — <c>VectorReembeddingService</c> sostituiva gli embedding di un documento cancellandoli PRIMA di
/// generare i nuovi (un <c>DELETE</c> in autocommit, poi gli embedding a lotti in rete, poi l'inserimento): un guasto
/// del servizio di embedding a metà lasciava il documento <c>completed</c> senza un solo embedding. Ora genera tutti
/// i nuovi embedding per primi e poi li scambia con i vecchi in un'unica operazione atomica
/// (<c>ReplaceByVectorDocumentIdAsync</c>): finché non è pronto il nuovo insieme, il vecchio resta intatto.
/// #5331: rielabora solo gli indici <c>completed</c>, e non ne cambia lo stato; un indice che smette di esserlo mentre
/// il batch ne calcola gli embedding resta fuori.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Administration")]
[Trait("Issue", "4660")]
public sealed class VectorReembeddingServiceTests : IDisposable
{
    private const string OldModel = "old-model";
    private const string NewModel = "new-model";

    private readonly string _dbName = Guid.NewGuid().ToString();
    private readonly MeepleAiDbContext _db;
    private readonly Mock<IEmbeddingService> _embeddings = new();
    private readonly Mock<IVectorStoreAdapter> _store = new();
    private readonly Mock<IBatchJobRepository> _jobs = new();
    private readonly RecordingLogger<VectorReembeddingService> _log = new();
    private readonly Guid _gameId = Guid.NewGuid();
    private readonly Guid _pdfId = Guid.NewGuid();
    private readonly Guid _vectorDocumentId = Guid.NewGuid();
    private List<Embedding>? _replacedWith;

    public VectorReembeddingServiceTests()
    {
        _db = TestDbContextFactory.CreateInMemoryDbContext(_dbName);
        _embeddings.Setup(e => e.GetModelName()).Returns(NewModel);
        _embeddings.Setup(e => e.GetEmbeddingDimensions()).Returns(4);
        _store.Setup(s => s.EnsureCollectionExistsAsync(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _store.Setup(s => s.ReplaceByVectorDocumentIdAsync(It.IsAny<Guid>(), It.IsAny<List<Embedding>>(), It.IsAny<CancellationToken>()))
            .Callback((Guid _, List<Embedding> e, CancellationToken _) => _replacedWith = e)
            .Returns(Task.CompletedTask);
        // In production the job repository shares the service's context (one scope, BatchJobProcessorJob) and saves it
        // after every document: whatever the service left changed on a document it skipped would be written then.
        _jobs.Setup(r => r.UpdateAsync(It.IsAny<BatchJob>(), It.IsAny<CancellationToken>()))
            .Returns(async (BatchJob _, CancellationToken ct) => await _db.SaveChangesAsync(ct));
    }

    public void Dispose() => _db.Dispose();

    private VectorReembeddingService CreateSut() =>
        new(_db, _embeddings.Object, _store.Object, _jobs.Object, _log);

    private static BatchJob NewJob() => BatchJob.Create(JobType.VectorReembedding, "{}", Guid.NewGuid());

    private List<Guid> Seed(
        int chunks, string status = "completed", string? error = null, DateTime? firstIndexedAt = null, Guid? vectorDocumentId = null,
        Guid? gameId = null)
    {
        var pdfId = vectorDocumentId is null ? _pdfId : Guid.NewGuid();
        _db.Set<VectorDocumentEntity>().Add(new VectorDocumentEntity
        {
            Id = vectorDocumentId ?? _vectorDocumentId,
            GameId = gameId ?? _gameId,
            PdfDocumentId = pdfId,
            ChunkCount = chunks,
            IndexingStatus = status,
            IndexingError = error,
            IndexedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            FirstIndexedAt = firstIndexedAt,
            EmbeddingModel = OldModel,
            EmbeddingDimensions = 2,
        });
        var ids = new List<Guid>();
        for (var i = 0; i < chunks; i++)
        {
            var id = Guid.NewGuid();
            ids.Add(id);
            _db.TextChunks.Add(new TextChunkEntity
            {
                Id = id,
                GameId = _gameId,
                PdfDocumentId = pdfId,
                Content = $"chunk {i}",
                ChunkIndex = i,
                PageNumber = i + 1,
                CharacterCount = 7,
            });
        }

        _db.SaveChanges();
        return ids;
    }

    private void EmbeddingsSucceed(Action? meanwhile = null) =>
        _embeddings.Setup(e => e.GenerateEmbeddingsAsync(It.IsAny<List<string>>(), It.IsAny<CancellationToken>()))
            .Callback(() => meanwhile?.Invoke())
            .ReturnsAsync((List<string> texts, CancellationToken _) =>
                EmbeddingResult.CreateSuccess(texts.Select(_ => new[] { 0.1f, 0.2f, 0.3f, 0.4f }).ToList()));

    /// <summary>Another writer (a reindex, a delete) changes the row in the database while the batch is working.</summary>
    private void ElsewhereOnTheRow(Action<MeepleAiDbContext, VectorDocumentEntity> change, Guid? vectorDocumentId = null)
    {
        using var other = TestDbContextFactory.CreateInMemoryDbContext(_dbName);
        var id = vectorDocumentId ?? _vectorDocumentId;
        var row = other.Set<VectorDocumentEntity>().AsTracking().Single(v => v.Id == id);
        change(other, row);
        other.SaveChanges();
    }

    private void VerifyNothingSwapped() =>
        _store.Verify(s => s.ReplaceByVectorDocumentIdAsync(It.IsAny<Guid>(), It.IsAny<List<Embedding>>(), It.IsAny<CancellationToken>()), Times.Never);

    private void VerifyNothingSwappedBut(Guid vectorDocumentId) =>
        _store.Verify(s => s.ReplaceByVectorDocumentIdAsync(It.Is<Guid>(id => id != vectorDocumentId), It.IsAny<List<Embedding>>(), It.IsAny<CancellationToken>()), Times.Never);

    private async Task<VectorDocumentEntity> ReloadDocAsync() =>
        await _db.Set<VectorDocumentEntity>().AsNoTracking().SingleAsync(v => v.Id == _vectorDocumentId, TestContext.Current.CancellationToken);

    private void VerifyOldEmbeddingsUntouched()
    {
        _store.Verify(s => s.DeleteByVectorDocumentIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never,
            "the old embeddings must not be deleted outside the atomic swap");
        _store.Verify(s => s.IndexBatchAsync(It.IsAny<List<Embedding>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task OnSuccess_SwapsAllTheNewEmbeddingsInOneAtomicReplace_AndUpdatesTheDocument()
    {
        // tre lotti da dieci: l'insieme si scambia una volta sola, non per lotto.
        var chunkIds = Seed(chunks: 25);
        EmbeddingsSucceed();

        await CreateSut().ExecuteAsync(NewJob(), TestContext.Current.CancellationToken);

        _store.Verify(s => s.ReplaceByVectorDocumentIdAsync(_vectorDocumentId, It.IsAny<List<Embedding>>(), It.IsAny<CancellationToken>()), Times.Once);
        VerifyOldEmbeddingsUntouched();
        _replacedWith.Should().NotBeNull();
        _replacedWith!.Should().HaveCount(25);
        _replacedWith.Select(e => e.ChunkIndex).Should().Equal(Enumerable.Range(0, 25), "in chunk order");
        _replacedWith.Select(e => e.SourceChunkId).Should().Equal(chunkIds.Cast<Guid?>(), "each embedding points at its chunk");
        _replacedWith.Should().OnlyContain(e => e.VectorDocumentId == _vectorDocumentId && e.Model == NewModel);

        var doc = await ReloadDocAsync();
        doc.EmbeddingModel.Should().Be(NewModel);
        doc.EmbeddingDimensions.Should().Be(4);
        doc.IndexingStatus.Should().Be("completed");
        doc.IndexingError.Should().BeNull();
        doc.IndexedAt.Should().BeAfter(new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        _log.Entries.Should().NotContain(l => l.Contains("leaves out", StringComparison.Ordinal), "nothing was left out");
    }

    [Fact]
    [Trait("Issue", "5331")]
    public async Task TheLog_CountsTheIndexesLeftToThePipeline_NotTheOthers()
    {
        Seed(chunks: 3);
        Seed(chunks: 2, status: "failed", error: "old failure", vectorDocumentId: Guid.NewGuid());
        Seed(chunks: 2, status: "processing", vectorDocumentId: Guid.NewGuid());
        EmbeddingsSucceed();

        await CreateSut().ExecuteAsync(NewJob(), TestContext.Current.CancellationToken);

        _log.Entries.Should().Contain(l => l.Contains("leaves out 2 vector documents", StringComparison.Ordinal));
        _store.Verify(s => s.ReplaceByVectorDocumentIdAsync(_vectorDocumentId, It.IsAny<List<Embedding>>(), It.IsAny<CancellationToken>()), Times.Once);
        VerifyNothingSwappedBut(_vectorDocumentId);
    }

    [Fact]
    [Trait("Issue", "5324")]
    public async Task OnSuccess_AnIndexCompletedBefore_KeepsItsFirstIndexDate()
    {
        // #5324: a re-embedding writes IndexedAt again, and «new this week» reads FirstIndexedAt: it must not move.
        var firstIndex = new DateTime(2025, 6, 1, 8, 0, 0, DateTimeKind.Utc);
        Seed(chunks: 3, firstIndexedAt: firstIndex);
        EmbeddingsSucceed();

        await CreateSut().ExecuteAsync(NewJob(), TestContext.Current.CancellationToken);

        var doc = await ReloadDocAsync();
        doc.IndexedAt.Should().BeAfter(new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc), "the re-embedding did run");
        doc.FirstIndexedAt.Should().Be(firstIndex, "a re-embedding is not a new KB");
    }

    [Fact]
    [Trait("Issue", "5331")]
    public async Task OnSuccess_ACompletedIndexWithoutAFirstDate_DoesNotBecomeNew()
    {
        // A row older than the #5324 backfill can be completed with no first date. The re-embedding is no new KB, so
        // it does not give it one: dated now, an old KB would count as «new this week».
        Seed(chunks: 3, firstIndexedAt: null);
        EmbeddingsSucceed();

        await CreateSut().ExecuteAsync(NewJob(), TestContext.Current.CancellationToken);

        var doc = await ReloadDocAsync();
        doc.EmbeddingModel.Should().Be(NewModel, "the re-embedding did run");
        doc.FirstIndexedAt.Should().BeNull();
    }

    [Theory]
    [Trait("Issue", "5331")]
    [InlineData("failed", "old failure", false)] // its first indexing failed after the chunks were written
    [InlineData("failed", "old failure", true)]  // a reindex that failed: out of the search until it is retried
    [InlineData("processing", null, true)]       // IndexPdfCommandHandler sets a completed row back to processing
    [InlineData("processing", null, false)]      // a first indexing in flight
    [InlineData("pending", null, false)]         // a status no writer uses any more (#4725), still in old rows
    public async Task AnIndexThatIsNotCompleted_IsLeftAsItWas(string status, string? error, bool completedBefore)
    {
        // The search reads only a completed index, and the pipeline writes the embeddings of the others with the current
        // model when it resumes or finishes them. Completed here, a failed index would be searchable without the
        // pipeline: no indexed event, so no catalog KB flag, and its PDF still Failed.
        DateTime? firstIndex = completedBefore ? new DateTime(2025, 6, 1, 8, 0, 0, DateTimeKind.Utc) : null;
        Seed(chunks: 3, status: status, error: error, firstIndexedAt: firstIndex);
        EmbeddingsSucceed();

        await CreateSut().ExecuteAsync(NewJob(), TestContext.Current.CancellationToken);

        _embeddings.Verify(e => e.GenerateEmbeddingsAsync(It.IsAny<List<string>>(), It.IsAny<CancellationToken>()), Times.Never,
            "no embedding is paid for an index the batch leaves alone");
        VerifyNothingSwapped();
        VerifyOldEmbeddingsUntouched();
        var doc = await ReloadDocAsync();
        doc.IndexingStatus.Should().Be(status);
        doc.IndexingError.Should().Be(error);
        doc.EmbeddingModel.Should().Be(OldModel);
        doc.EmbeddingDimensions.Should().Be(2);
        doc.IndexedAt.Should().Be(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        doc.FirstIndexedAt.Should().Be(firstIndex);
        _log.Entries.Should().Contain(l => l.Contains("leaves out 1 vector documents", StringComparison.Ordinal),
            "the log says how many the batch left to the pipeline");
        _log.Entries.Should().NotContain(l => l.Contains("left to their pipeline:", StringComparison.Ordinal),
            "it is not among the documents that changed during the run: the batch never took it");
    }

    [Theory]
    [Trait("Issue", "5331")]
    [InlineData("processing")] // a reindex started meanwhile
    [InlineData("failed")]     // a reindex that started and failed meanwhile
    [InlineData("pending")]
    public async Task AnIndexThatStopsBeingCompletedWhileItsEmbeddingsAreComputed_IsNotSwapped(string status)
    {
        // The batch can run for hours, and the status it read at the start gets old: a reindex started meanwhile owns
        // the row, and its pipeline writes the embeddings. The job repository saves the context after the document:
        // nothing the batch did to the row may reach the database.
        Seed(chunks: 3);
        EmbeddingsSucceed(meanwhile: () => ElsewhereOnTheRow((_, row) => row.IndexingStatus = status));

        await CreateSut().ExecuteAsync(NewJob(), TestContext.Current.CancellationToken);

        VerifyNothingSwapped();
        var doc = await ReloadDocAsync();
        doc.IndexingStatus.Should().Be(status, "the reindex owns the row");
        doc.EmbeddingModel.Should().Be(OldModel);
        doc.EmbeddingDimensions.Should().Be(2);
        doc.IndexedAt.Should().Be(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        _log.Entries.Should().Contain(l => l.Contains("Re-embedded 0/1 documents", StringComparison.Ordinal)
            && l.Contains("1 left to their pipeline", StringComparison.Ordinal), "the summary tells it apart from a re-embedding");
    }

    /// <summary>The batch orders the documents by game: the first is the default one, the second gets its own id.</summary>
    private Guid SeedTwoInOrder()
    {
        var second = Guid.NewGuid();
        Seed(chunks: 3, gameId: new Guid("00000000-0000-0000-0000-000000000001"));
        Seed(chunks: 2, gameId: new Guid("00000000-0000-0000-0000-000000000002"), vectorDocumentId: second);
        return second;
    }

    [Fact]
    [Trait("Issue", "5331")]
    public async Task AnIndexThatStopsBeingCompletedBeforeItsTurn_IsNotPaidFor()
    {
        // A reindex takes the second document while the first one's embeddings are computed.
        var second = SeedTwoInOrder();
        var taken = false;
        EmbeddingsSucceed(meanwhile: () =>
        {
            if (taken) return;
            taken = true;
            ElsewhereOnTheRow((_, row) => row.IndexingStatus = "processing", second);
        });

        await CreateSut().ExecuteAsync(NewJob(), TestContext.Current.CancellationToken);

        _embeddings.Verify(e => e.GenerateEmbeddingsAsync(It.IsAny<List<string>>(), It.IsAny<CancellationToken>()), Times.Once,
            "the second document's embeddings would be thrown away: they are not computed");
        VerifyNothingSwappedBut(_vectorDocumentId);
        _log.Entries.Should().Contain(l => l.Contains("Re-embedded 1/2 documents", StringComparison.Ordinal)
            && l.Contains("1 left to their pipeline", StringComparison.Ordinal));
    }

    [Theory]
    [Trait("Issue", "5331")]
    [InlineData(true)]  // the chunks are replaced: the old ids are gone
    [InlineData(false)] // one chunk more beside the ones the batch read
    public async Task AnIndexWhoseChunksChangeWhileItsEmbeddingsAreComputed_IsNotSwapped(bool replaced)
    {
        // The queued pipeline leaves a completed row completed while it redoes it, and swaps its chunks and their
        // embeddings in one transaction: the status says nothing. Swapped, the batch's embeddings would come from chunks
        // that are no longer the index's, over the pipeline's.
        var oldChunks = Seed(chunks: 3);
        EmbeddingsSucceed(meanwhile: () => ElsewhereOnTheRow((other, _) =>
        {
            if (replaced)
            {
                other.TextChunks.RemoveRange(other.TextChunks.AsTracking().Where(tc => oldChunks.Contains(tc.Id)).ToList());
            }

            other.TextChunks.Add(new TextChunkEntity
            {
                Id = Guid.NewGuid(), GameId = _gameId, PdfDocumentId = _pdfId, Content = "new chunk", ChunkIndex = 3,
                PageNumber = 1, CharacterCount = 9,
            });
        }));

        await CreateSut().ExecuteAsync(NewJob(), TestContext.Current.CancellationToken);

        VerifyNothingSwapped();
        var doc = await ReloadDocAsync();
        doc.IndexingStatus.Should().Be("completed");
        doc.EmbeddingModel.Should().Be(OldModel);
        _log.Entries.Should().Contain(l => l.Contains("1 left to their pipeline", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Issue", "5331")]
    public async Task AnIndexDeletedBetweenItsSwapAndItsSave_FailsAlone_AndTheBatchGoesOn()
    {
        // The update finds no row. The job repository saves the same context after every document: the failed update
        // must not go with it, or the progress save throws outside the per-document catch and the batch stops.
        var second = SeedTwoInOrder();
        EmbeddingsSucceed();
        var deleted = false;
        _store.Setup(s => s.ReplaceByVectorDocumentIdAsync(It.IsAny<Guid>(), It.IsAny<List<Embedding>>(), It.IsAny<CancellationToken>()))
            .Callback(() =>
            {
                if (deleted) return;
                deleted = true;
                ElsewhereOnTheRow((other, row) => other.Remove(row));
            })
            .Returns(Task.CompletedTask);
        var job = NewJob();

        await CreateSut().ExecuteAsync(job, TestContext.Current.CancellationToken);

        _log.Entries.Should().Contain(l => l.StartsWith("Error:", StringComparison.Ordinal) && l.Contains(_vectorDocumentId.ToString(), StringComparison.Ordinal));
        var secondDoc = await _db.Set<VectorDocumentEntity>().AsNoTracking().SingleAsync(v => v.Id == second, TestContext.Current.CancellationToken);
        secondDoc.EmbeddingModel.Should().Be(NewModel, "the batch went on to the next document");
        job.Progress.Should().Be(100);
    }

    [Fact]
    [Trait("Issue", "5331")]
    public async Task AnIndexDeletedWhileItsEmbeddingsAreComputed_IsNotSwapped()
    {
        Seed(chunks: 3);
        EmbeddingsSucceed(meanwhile: () => ElsewhereOnTheRow((other, row) => other.Remove(row)));

        await CreateSut().ExecuteAsync(NewJob(), TestContext.Current.CancellationToken);

        VerifyNothingSwapped();
        _log.Entries.Should().NotContain(l => l.StartsWith("Error:", StringComparison.Ordinal), "a deleted index is no failure");
    }

    [Fact]
    public async Task WhenTheEmbeddingServiceFails_NothingIsDeleted_AndTheDocumentIsLeftAsItWas()
    {
        Seed(chunks: 25);
        // il secondo lotto fallisce: il primo è già stato generato
        _embeddings.SetupSequence(e => e.GenerateEmbeddingsAsync(It.IsAny<List<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(EmbeddingResult.CreateSuccess(Enumerable.Range(0, 10).Select(_ => new[] { 0.1f }).ToList()))
            .ReturnsAsync(EmbeddingResult.CreateFailure("embedding service down at 10.0.0.7:8001"));

        await CreateSut().ExecuteAsync(NewJob(), TestContext.Current.CancellationToken);

        _store.Verify(s => s.ReplaceByVectorDocumentIdAsync(It.IsAny<Guid>(), It.IsAny<List<Embedding>>(), It.IsAny<CancellationToken>()), Times.Never);
        VerifyOldEmbeddingsUntouched();
        var doc = await ReloadDocAsync();
        doc.EmbeddingModel.Should().Be(OldModel, "the document still describes the embeddings that are still there");
        doc.EmbeddingDimensions.Should().Be(2);
        _log.Entries.Should().Contain(l => l.StartsWith("Error:", StringComparison.Ordinal) && l.Contains("10.0.0.7", StringComparison.Ordinal),
            "the failure is logged");
    }

    [Fact]
    public async Task WhenABatchComesBackWithTheWrongCount_NothingIsDeleted()
    {
        Seed(chunks: 5);
        _embeddings.Setup(e => e.GenerateEmbeddingsAsync(It.IsAny<List<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(EmbeddingResult.CreateSuccess([new[] { 0.1f }]));

        await CreateSut().ExecuteAsync(NewJob(), TestContext.Current.CancellationToken);

        _store.Verify(s => s.ReplaceByVectorDocumentIdAsync(It.IsAny<Guid>(), It.IsAny<List<Embedding>>(), It.IsAny<CancellationToken>()), Times.Never);
        VerifyOldEmbeddingsUntouched();
        (await ReloadDocAsync()).EmbeddingModel.Should().Be(OldModel);
    }

    [Fact]
    public async Task WhenTheSwapFails_TheDocumentStillDescribesTheOldEmbeddings()
    {
        Seed(chunks: 3);
        EmbeddingsSucceed();
        _store.Setup(s => s.ReplaceByVectorDocumentIdAsync(It.IsAny<Guid>(), It.IsAny<List<Embedding>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("copy failed"));

        await CreateSut().ExecuteAsync(NewJob(), TestContext.Current.CancellationToken);

        VerifyOldEmbeddingsUntouched();
        var doc = await ReloadDocAsync();
        doc.EmbeddingModel.Should().Be(OldModel, "the swap rolled back: the old embeddings are still there, and so is their description");
        doc.IndexedAt.Should().Be(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public async Task WhenTheDocumentHasNoTextChunks_NothingIsTouched()
    {
        Seed(chunks: 0);
        EmbeddingsSucceed();

        await CreateSut().ExecuteAsync(NewJob(), TestContext.Current.CancellationToken);

        _store.Verify(s => s.ReplaceByVectorDocumentIdAsync(It.IsAny<Guid>(), It.IsAny<List<Embedding>>(), It.IsAny<CancellationToken>()), Times.Never);
        VerifyOldEmbeddingsUntouched();
        (await ReloadDocAsync()).EmbeddingModel.Should().Be(OldModel);
    }
}
