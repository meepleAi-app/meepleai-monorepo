using Api.BoundedContexts.DocumentProcessing.Application.Services;
using Api.BoundedContexts.DocumentProcessing.Domain.Services;
using Api.BoundedContexts.DocumentProcessing.Domain.ValueObjects;
using Api.BoundedContexts.DocumentProcessing.Infrastructure.External;
using Api.BoundedContexts.GameManagement.Domain.ValueObjects;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.KnowledgeBase.Application.Services.Chunking;
using Api.BoundedContexts.KnowledgeBase.Domain.Chunking;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Persistence;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Services;
using Api.Services.Pdf;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.DocumentProcessing.Application.Services;

/// <summary>
/// Regression guard for the pipeline-ordering bug (B3): <see cref="PdfProcessingPipelineService"/>
/// used to call <c>IndexInVectorStoreAsync</c> BEFORE <c>SaveTextChunksAsync</c>. The vector-store
/// indexing step denormalizes <c>role_tags</c> + <c>source_chunk_id</c> onto the pgvector rows by
/// reading the freshly-saved <c>text_chunks</c> (keyed by <c>ChunkIndex</c>) — but with the old
/// ordering those rows did not exist yet, so every pgvector row was born with
/// <c>RoleTags == 0</c> (None) and <c>SourceChunkId == null</c>. That silently disabled the
/// vector-arm role-match boost (<c>FusionSignals.ComputeRoleMatchBoost</c>) corpus-wide.
///
/// Since #4660 the rows are taken from the text chunks the run has just built (which it saves in the same unit of
/// work as the embeddings), not read back from the database, so the ordering cannot be got wrong any more; the
/// test stays as the check that what reaches the pgvector rows is what was saved.
///
/// This test captures the <see cref="Embedding"/> batch handed to
/// <see cref="IVectorStoreAdapter.ReplaceByVectorDocumentIdAsync"/> — the correct seam (NOT EF PgVectorEmbeddings) —
/// and asserts each row's <c>RoleTags</c> / <c>SourceChunkId</c> match the persisted
/// <see cref="TextChunkEntity"/> at the same <c>ChunkIndex</c>. RED before the swap (all 0 / null),
/// GREEN after.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "DocumentProcessing")]
public sealed class PdfProcessingPipelineRoleTagsTests : IDisposable
{
    private readonly FailOnDemandSaveInterceptor _failingSaves = new();
    private readonly MeepleAiDbContext _db;
    private readonly Mock<IPdfTextExtractor> _pdfTextExtractorMock = new();
    private readonly Mock<ITextChunkingService> _chunkingServiceMock = new();
    private readonly Mock<IEmbeddingService> _embeddingServiceMock = new();
    private readonly Mock<IBlobStorageService> _blobStorageServiceMock = new();
    private readonly Mock<IAdvancedChunkingService> _advancedChunkingMock = new();
    private readonly Mock<IChunkTranslationService> _chunkTranslationServiceMock = new();
    private readonly Mock<IRoleClassifierService> _roleClassifierMock = new();
    private readonly Mock<IVectorStoreAdapter> _vectorStoreMock = new();
    private readonly Mock<IPdfIndexingPipeline> _indexingPipelineMock = new();
    private readonly Mock<IUnitOfWork> _unitOfWork = new();

    private readonly Guid _pdfDocumentId = Guid.NewGuid();
    private readonly Guid _gameId = Guid.NewGuid();

    // True only while the delegate handed to the unit of work is running: what a test reads to know whether a
    // write happened inside the transaction.
    private bool _insideTheUnitOfWork;
    private bool? _beginRanInsideTheUnitOfWork;

    public PdfProcessingPipelineRoleTagsTests()
    {
        RunTheUnitOfWork();

        // Same as TestDbContextFactory.CreateInMemoryDbContext, plus an interceptor that fails a save on demand
        // (disarmed unless a test arms it).
        var options = new DbContextOptionsBuilder<MeepleAiDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(_failingSaves)
            .ConfigureWarnings(warnings =>
            {
                warnings.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning);
                warnings.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning);
            })
            .Options;
        _db = new MeepleAiDbContext(
            options, new Mock<MediatR.IMediator>().Object, TestDbContextFactory.CreateMockEventCollector().Object);
    }

    public void Dispose()
    {
        _db.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task ProcessAsync_DenormalizesRoleTagsAndSourceChunkId_OntoPgvectorRows()
    {
        // Arrange
        SeedPdfDocument();
        SetupExtractor(pageCount: 3);
        SetupBlobStorage();
        SetupHierarchicalChunking();
        SetupEmbeddings();
        SetupRoleClassifierDistinctPerChunk();
        SetupIndexingPipelineCreatesVectorDocument();

        List<Embedding>? captured = null;
        Guid? replacedVectorDocumentId = null;
        _vectorStoreMock
            .Setup(v => v.ReplaceByVectorDocumentIdAsync(It.IsAny<Guid>(), It.IsAny<List<Embedding>>(), It.IsAny<CancellationToken>()))
            .Callback((Guid vectorDocumentId, List<Embedding> batch, CancellationToken __) =>
            {
                replacedVectorDocumentId = vectorDocumentId;
                captured = batch;
            })
            .Returns(Task.CompletedTask);

        var sut = CreatePipeline();

        // Act
        await sut.ProcessAsync(_pdfDocumentId, "/fake/path.pdf", Guid.NewGuid(), CancellationToken.None);

        // Assert: pipeline ran to completion (guards against a vacuous pass on an early failure).
        var doc = await _db.PdfDocuments.FindAsync(_pdfDocumentId);
        doc!.ProcessingState.Should().Be("Ready");

        captured.Should().NotBeNull("the pipeline must hand the pgvector rows to IVectorStoreAdapter.ReplaceByVectorDocumentIdAsync");

        // The id to delete is the vector document's, not the PDF's: with the PDF's id nothing would be deleted
        // and the embeddings of every re-index would pile up.
        var vectorDocument = await _db.VectorDocuments.SingleAsync(v => v.PdfDocumentId == _pdfDocumentId);
        replacedVectorDocumentId.Should().Be(vectorDocument.Id);
        replacedVectorDocumentId.Should().NotBe(_pdfDocumentId);
        captured!.Should().OnlyContain(e => e.VectorDocumentId == vectorDocument.Id);

        var persistedByIndex = await _db.TextChunks
            .Where(tc => tc.PdfDocumentId == _pdfDocumentId)
            .ToDictionaryAsync(tc => tc.ChunkIndex);

        captured!.Should().HaveCount(persistedByIndex.Count);

        // The classifier tagged every chunk with a NON-None role. Each pgvector row must carry the
        // SAME role + reference the persisted text_chunk id, matched by ChunkIndex. Pre-fix the
        // denormalization lookup was empty (text_chunks not saved yet) so all rows were 0 / null.
        foreach (var emb in captured!)
        {
            persistedByIndex.Should().ContainKey(emb.ChunkIndex);
            var tc = persistedByIndex[emb.ChunkIndex];
            emb.RoleTags.Should().Be((int)tc.RoleTags,
                "each pgvector row must denormalize the persisted text_chunk role_tags at the same ChunkIndex");
            emb.SourceChunkId.Should().Be(tc.Id,
                "each pgvector row must reference the persisted text_chunk id at the same ChunkIndex");
        }

        // Explicit bug signal: no row may be left at the default (roleTags=0 / sourceChunkId=null).
        captured!.Should().OnlyContain(e => e.RoleTags != 0);
        captured!.Should().OnlyContain(e => e.SourceChunkId != null);
    }

    /// <summary>
    /// #4609 — the vector document is declared <c>completed</c> (and has_knowledge_base raised) LAST, after the
    /// pgvector rows are saved: <c>BeginIndexingAsync</c> first, so the row exists, then the rows, then
    /// <c>IndexAsync</c>.
    /// </summary>
    [Fact]
    public async Task ProcessAsync_CompletesTheVectorDocumentOnlyAfterTheEmbeddingsAreSaved()
    {
        SeedPdfDocument();
        SetupExtractor(pageCount: 3);
        SetupBlobStorage();
        SetupHierarchicalChunking();
        SetupEmbeddings();
        SetupRoleClassifierDistinctPerChunk();
        SetupIndexingPipelineCreatesVectorDocument();

        var calls = new List<string>();
        _indexingPipelineMock
            .Setup(p => p.BeginIndexingAsync(
                It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(),
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("begin"))
            .Returns(async (Guid docId, Guid? gid, Guid? sgid, int chunkCount, int totalChars, string lang, CancellationToken ct) =>
            {
                _db.VectorDocuments.Add(new VectorDocumentEntity
                {
                    Id = Guid.NewGuid(), PdfDocumentId = docId, GameId = gid, SharedGameId = sgid,
                    ChunkCount = chunkCount, TotalCharacters = totalChars, IndexingStatus = "processing"
                });
                await _db.SaveChangesAsync(ct);
            });
        _vectorStoreMock
            .Setup(v => v.ReplaceByVectorDocumentIdAsync(It.IsAny<Guid>(), It.IsAny<List<Embedding>>(), It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("embeddings"))
            .Returns(Task.CompletedTask);
        _indexingPipelineMock
            .Setup(p => p.IndexAsync(
                It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(),
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("complete"))
            .Returns(Task.CompletedTask);

        await CreatePipeline().ProcessAsync(_pdfDocumentId, "/fake/path.pdf", Guid.NewGuid(), CancellationToken.None);

        (await _db.PdfDocuments.FindAsync(_pdfDocumentId))!.ProcessingState.Should().Be("Ready", "a run that stopped early would make the order below vacuous");
        calls.Should().Equal(new[] { "begin", "embeddings", "complete" });
    }

    /// <summary>
    /// #4609 — if saving the pgvector rows fails, the document is never declared <c>completed</c>: no
    /// <c>IndexAsync</c>, so no <c>VectorDocumentIndexedEvent</c> and no has_knowledge_base on an index that
    /// does not exist.
    /// </summary>
    [Fact]
    public async Task ProcessAsync_WhenSavingTheEmbeddingsFails_NeverCompletesTheVectorDocument()
    {
        SeedPdfDocument();
        SetupExtractor(pageCount: 3);
        SetupBlobStorage();
        SetupHierarchicalChunking();
        SetupEmbeddings();
        SetupRoleClassifierDistinctPerChunk();
        SetupIndexingPipelineCreatesVectorDocument();
        _vectorStoreMock
            .Setup(v => v.ReplaceByVectorDocumentIdAsync(It.IsAny<Guid>(), It.IsAny<List<Embedding>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("the vector store is down"));

        await Record.ExceptionAsync(() => CreatePipeline().ProcessAsync(_pdfDocumentId, "/fake/path.pdf", Guid.NewGuid(), CancellationToken.None));

        _indexingPipelineMock.Verify(
            p => p.BeginIndexingAsync(
                It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(),
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once);
        _indexingPipelineMock.Verify(
            p => p.IndexAsync(
                It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(),
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Seguito di #4609: se il salvataggio degli embedding fallisce e il PDF finisce `Failed`, anche il suo documento
    /// vettoriale (nato `processing` da Begin) viene chiuso come fallito, invece di restare in elaborazione.
    /// </summary>
    [Fact]
    public async Task ProcessAsync_WhenSavingTheEmbeddingsFails_MarksTheVectorDocumentFailed()
    {
        SeedPdfDocument();
        SetupExtractor(pageCount: 3);
        SetupBlobStorage();
        SetupHierarchicalChunking();
        SetupEmbeddings();
        SetupRoleClassifierDistinctPerChunk();
        SetupIndexingPipelineCreatesVectorDocument();
        _vectorStoreMock
            .Setup(v => v.ReplaceByVectorDocumentIdAsync(It.IsAny<Guid>(), It.IsAny<List<Embedding>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("the vector store is down"));

        await Record.ExceptionAsync(() => CreatePipeline().ProcessAsync(_pdfDocumentId, "/fake/path.pdf", Guid.NewGuid(), CancellationToken.None));

        _vectorStoreMock.Verify(
            v => v.ReplaceByVectorDocumentIdAsync(It.IsAny<Guid>(), It.IsAny<List<Embedding>>(), It.IsAny<CancellationToken>()),
            Times.Once,
            "the failure has to come from saving the embeddings, not from a step before it");
        _indexingPipelineMock.Verify(
            p => p.MarkIndexingFailedAsync(
                _pdfDocumentId,
                It.Is<string>(m => m.StartsWith("Processing failed (", StringComparison.Ordinal)
                    && !m.Contains("the vector store is down", StringComparison.Ordinal)),
                CancellationToken.None),
            Times.Once,
            "the vector document gets the category, not the exception message: pdf-status serves that column to users");
    }

    /// <summary>
    /// Seguito di #4609, dalla revisione di #4657: `IndexAsync` scrive `completed` nell'entità tracciata PRIMA di
    /// salvare. Se il salvataggio fallisce, la riga resta `Modified` nel contesto, che questa pipeline condivide con
    /// il gestore d'errore; il salvataggio del PDF `Failed` rimanderebbe quel `completed` al database. Un PDF
    /// fallito non può lasciare un documento vettoriale `completed`.
    /// </summary>
    [Fact]
    public async Task ProcessAsync_WhenTheFailureLeavesTheVectorRowCompletedInTheTracker_TheDatabaseNeverSeesIt()
    {
        SeedPdfDocument();
        SetupExtractor(pageCount: 3);
        SetupBlobStorage();
        SetupHierarchicalChunking();
        SetupEmbeddings();
        SetupRoleClassifierDistinctPerChunk();
        SetupIndexingPipelineCreatesVectorDocument();
        _vectorStoreMock
            .Setup(v => v.ReplaceByVectorDocumentIdAsync(It.IsAny<Guid>(), It.IsAny<List<Embedding>>(), It.IsAny<CancellationToken>()))
            .Callback(() =>
            {
                var tracked = _db.VectorDocuments.Local.Single();
                tracked.IndexingStatus = "completed";
                tracked.IndexedAt = DateTime.UtcNow;
            })
            .ThrowsAsync(new InvalidOperationException("the vector store is down"));

        await Record.ExceptionAsync(() => CreatePipeline().ProcessAsync(_pdfDocumentId, "/fake/path.pdf", Guid.NewGuid(), CancellationToken.None));

        (await _db.PdfDocuments.AsNoTracking().SingleAsync(p => p.Id == _pdfDocumentId)).ProcessingState
            .Should().Be("Failed", "a run that did not fail would make the check below vacuous");
        (await _db.VectorDocuments.AsNoTracking().SingleAsync(v => v.PdfDocumentId == _pdfDocumentId)).IndexingStatus
            .Should().NotBe("completed", "the completion never reached the database before the save that failed");
    }

    /// <summary>
    /// PdfProcessingQuartzJob condivide questo contesto (la pipeline è scoped come il suo DbContext) e dopo il
    /// ritorno della pipeline salva il fallimento del job e dei suoi passi attraverso di esso. Il gestore d'errore
    /// non deve staccare quelle entità: un <c>ChangeTracker.Clear()</c> farebbe del suo salvataggio un no-op e
    /// lascerebbe il job in <c>Processing</c>, a occupare uno dei posti dei worker. Né deve scartare una modifica che il
    /// job ha in sospeso su di esse: non è un residuo del guasto della pipeline.
    /// </summary>
    [Fact]
    public async Task ProcessAsync_WhenTheFailureIsHandled_LeavesTheEntitiesOfTheSharedContextTracked()
    {
        SeedPdfDocument();
        SetupExtractor(pageCount: 3);
        SetupBlobStorage();
        SetupHierarchicalChunking();
        SetupEmbeddings();
        SetupRoleClassifierDistinctPerChunk();
        SetupIndexingPipelineCreatesVectorDocument();
        var job = new Api.Infrastructure.Entities.DocumentProcessing.ProcessingJobEntity
        {
            Id = Guid.NewGuid(),
            PdfDocumentId = _pdfDocumentId,
            UserId = Guid.NewGuid(),
            Status = "Processing",
            CreatedAt = DateTimeOffset.UtcNow,
        };
        var step = new Api.Infrastructure.Entities.DocumentProcessing.ProcessingStepEntity
        {
            Id = Guid.NewGuid(),
            ProcessingJobId = job.Id,
            StepName = "Embed",
            Status = "Pending",
        };
        _db.ProcessingJobs.Add(job);
        _db.ProcessingSteps.Add(step);
        await _db.SaveChangesAsync();
        _vectorStoreMock
            .Setup(v => v.ReplaceByVectorDocumentIdAsync(It.IsAny<Guid>(), It.IsAny<List<Embedding>>(), It.IsAny<CancellationToken>()))
            // A change the job holds on the shared context, made after the pipeline's last save: still unsaved when the
            // failure handler runs (a change made earlier would be flushed by the pipeline's own saves).
            .Callback(() =>
            {
                job.CurrentStep = "Embed";
                step.Status = "Running";
            })
            .ThrowsAsync(new InvalidOperationException("the vector store is down"));

        await Record.ExceptionAsync(() => CreatePipeline().ProcessAsync(_pdfDocumentId, "/fake/path.pdf", Guid.NewGuid(), CancellationToken.None));

        (await _db.PdfDocuments.AsNoTracking().SingleAsync(p => p.Id == _pdfDocumentId)).ProcessingState
            .Should().Be("Failed", "a run that did not fail would make the check below vacuous");
        _db.Entry(job).State.Should().NotBe(
            EntityState.Detached, "the job that shares this context saves its own failure through its tracked entity");
        job.CurrentStep.Should().Be("Embed", "the change the job holds is not a residue of the pipeline's failure");
        step.Status.Should().Be("Running", "nor is the one on its step");
    }

    /// <summary>
    /// #4660 punto 5. Il salvataggio dei chunk di testo fallisce: restano `Added` nel tracker, e il salvataggio che
    /// segna il PDF `Failed` (un SaveChanges sull'intero contesto) li rimanderebbe e fallirebbe uguale, inghiottito dal
    /// catch: il PDF non diventerebbe mai `Failed` e il suo documento vettoriale non sarebbe chiuso.
    /// </summary>
    [Fact]
    public async Task ProcessAsync_WhenSavingTheTextChunksFails_ThePdfIsStillMarkedFailed()
    {
        SeedPdfDocument();
        SetupExtractor(pageCount: 3);
        SetupBlobStorage();
        SetupHierarchicalChunking();
        SetupEmbeddings();
        SetupRoleClassifierDistinctPerChunk();
        SetupIndexingPipelineCreatesVectorDocument();
        _failingSaves.FailWhen = context => context.ChangeTracker.Entries<TextChunkEntity>().Any(e => e.State == EntityState.Added);

        await Record.ExceptionAsync(() => CreatePipeline().ProcessAsync(_pdfDocumentId, "/fake/path.pdf", Guid.NewGuid(), CancellationToken.None));

        (await _db.PdfDocuments.AsNoTracking().SingleAsync(p => p.Id == _pdfDocumentId)).ProcessingState
            .Should().Be("Failed");
        _failingSaves.Failures.Should().Be(1, "the failure has to come from the text-chunk save, and only from it");
    }

    /// <summary>
    /// #4660 punto 5, il caso del reprocess: i chunk vecchi del PDF sono segnati `Deleted` e i nuovi `Added` in un
    /// solo salvataggio, che fallisce. Il salvataggio che segna il PDF `Failed` non deve cancellare i vecchi chunk,
    /// che nel database sono ancora l'unico testo indicizzabile di quel documento.
    /// </summary>
    [Fact]
    public async Task ProcessAsync_WhenSavingTheNewTextChunksFails_TheOldChunksOfTheReprocessedPdfSurvive()
    {
        SeedPdfDocument();
        for (var index = 0; index < 2; index++)
        {
            _db.TextChunks.Add(new TextChunkEntity
            {
                Id = Guid.NewGuid(),
                PdfDocumentId = _pdfDocumentId,
                PrivateGameId = _gameId,
                Content = "old chunk",
                ChunkIndex = index,
                PageNumber = 1,
                CharacterCount = 9,
                CreatedAt = DateTime.UtcNow,
            });
        }

        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        _db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking; // PERF-06, as in production
        SetupExtractor(pageCount: 3);
        SetupBlobStorage();
        SetupHierarchicalChunking();
        SetupEmbeddings();
        SetupRoleClassifierDistinctPerChunk();
        SetupIndexingPipelineCreatesVectorDocument();
        var oldChunksDeletedAtTheFailure = false;
        _failingSaves.FailWhen = context =>
        {
            var failing = context.ChangeTracker.Entries<TextChunkEntity>().Any(e => e.State == EntityState.Added);
            oldChunksDeletedAtTheFailure |= failing
                && context.ChangeTracker.Entries<TextChunkEntity>().Any(e => e.State == EntityState.Deleted);
            return failing;
        };

        await Record.ExceptionAsync(() => CreatePipeline().ProcessAsync(_pdfDocumentId, "/fake/path.pdf", Guid.NewGuid(), CancellationToken.None));

        var reprocessed = await _db.PdfDocuments.AsNoTracking().SingleAsync(p => p.Id == _pdfDocumentId);
        reprocessed.ProcessingState.Should().Be("Failed", "a run that did not fail would make the check below vacuous");
        _failingSaves.Failures.Should().Be(1, "the failure has to come from the save of the new chunks, and only from it (the PDF failed with: " + reprocessed.ProcessingError + ")");
        oldChunksDeletedAtTheFailure.Should().BeTrue("the old chunks have to be pending deletion in the failed save, or the check below proves nothing");
        (await _db.TextChunks.AsNoTracking().CountAsync(c => c.PdfDocumentId == _pdfDocumentId && c.Content == "old chunk"))
            .Should().Be(2, "the save that deleted them is the one that failed");
    }

    /// <summary>
    /// #4660 punto 5. Il salvataggio finale (`Ready`) fallisce senza essere un conflitto di concorrenza: il PDF resta
    /// `Ready` solo in memoria, e il controllo «non sovrascrivere un PDF Ready» del gestore d'errore leggeva il
    /// tracker, quindi saltava la scrittura di `Failed`: nel database il PDF restava nell'ultimo stato salvato.
    /// </summary>
    [Fact]
    public async Task ProcessAsync_WhenTheFinalSaveFails_ThePdfIsStillMarkedFailed()
    {
        SeedPdfDocument();
        SetupExtractor(pageCount: 3);
        SetupBlobStorage();
        SetupHierarchicalChunking();
        SetupEmbeddings();
        SetupRoleClassifierDistinctPerChunk();
        SetupIndexingPipelineCreatesVectorDocument();
        _failingSaves.FailWhen = context => context.ChangeTracker.Entries<PdfDocumentEntity>()
            .Any(e => e.State == EntityState.Modified && string.Equals(e.Entity.ProcessingState, "Ready", StringComparison.Ordinal));

        await Record.ExceptionAsync(() => CreatePipeline().ProcessAsync(_pdfDocumentId, "/fake/path.pdf", Guid.NewGuid(), CancellationToken.None));

        (await _db.PdfDocuments.AsNoTracking().SingleAsync(p => p.Id == _pdfDocumentId)).ProcessingState
            .Should().Be("Failed");
        _failingSaves.Failures.Should().Be(1, "the failure has to come from the final Ready save, and only from it");
        (await _db.PdfDocuments.AsNoTracking().SingleAsync(p => p.Id == _pdfDocumentId)).FailedAtState
            .Should().Be("Indexing", "the state recorded is the last one saved, not the Ready that only reached memory");
    }

    /// <summary>
    /// Il salvataggio di `Failed` perde una gara di concorrenza (la riga è cambiata da altri): vince l'altro, ma il PDF
    /// non deve restare `Modified` nel tracker con il vecchio `xmin`. <c>PdfProcessingQuartzJob</c> condivide il
    /// contesto e salva il fallimento del suo job subito dopo: quel salvataggio ritroverebbe la stessa riga vecchia,
    /// fallirebbe uguale e il job resterebbe `Processing`.
    /// </summary>
    [Fact]
    public async Task ProcessAsync_WhenTheFailedSaveLosesAConcurrencyRace_LeavesNothingPendingForTheJobsSave()
    {
        SeedPdfDocument();
        SetupExtractor(pageCount: 3);
        SetupBlobStorage();
        SetupHierarchicalChunking();
        SetupEmbeddings();
        SetupRoleClassifierDistinctPerChunk();
        SetupIndexingPipelineCreatesVectorDocument();
        _vectorStoreMock
            .Setup(v => v.ReplaceByVectorDocumentIdAsync(It.IsAny<Guid>(), It.IsAny<List<Embedding>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("the vector store is down"));
        _failingSaves.ExceptionToThrow = () => new DbUpdateConcurrencyException("xmin conflict");
        _failingSaves.FailWhen = context => context.ChangeTracker.Entries<PdfDocumentEntity>()
            .Any(e => e.State == EntityState.Modified && string.Equals(e.Entity.ProcessingState, "Failed", StringComparison.Ordinal));

        await Record.ExceptionAsync(() => CreatePipeline().ProcessAsync(_pdfDocumentId, "/fake/path.pdf", Guid.NewGuid(), CancellationToken.None));

        _failingSaves.Failures.Should().Be(1, "the conflict has to hit the save that marks the PDF Failed, and only it");
        _db.ChangeTracker.HasChanges().Should().BeFalse("a stale write left in the tracker would fail the job's own save as well");
    }

    /// <summary>
    /// What <c>DiscardUnsavedChanges</c> relies on: a Modified entity put back to Unchanged gets the values it last had
    /// in the database (loaded or saved), with no explicit copy and no database access. If a future EF Core stopped doing it, the discarded
    /// PDF would keep its in-memory <c>Ready</c> and the failure handler would skip it.
    /// </summary>
    [Fact]
    public async Task EfCore_AModifiedEntityPutBackToUnchanged_HasItsLastSavedValues()
    {
        SeedPdfDocument();
        _db.ChangeTracker.Clear();
        var pdf = await _db.PdfDocuments.AsTracking().SingleAsync(p => p.Id == _pdfDocumentId);
        pdf.ProcessingState = "Ready";
        _db.ChangeTracker.Entries<PdfDocumentEntity>().Single().State.Should().Be(EntityState.Modified);

        _db.Entry(pdf).State = EntityState.Unchanged;

        pdf.ProcessingState.Should().Be("Pending");
    }

    /// <summary>
    /// #4660. The text chunks of the run and its embeddings are written in ONE unit of work. Written one after the
    /// other, a COPY that failed left the old embeddings — the only ones the index has — pointing at chunks the first
    /// write had already replaced. What stays outside is what must: the vector document row (a failed run marks it
    /// failed, so it has to exist) and its completion (declared only once everything is saved).
    /// </summary>
    [Fact]
    public async Task ProcessAsync_SavesTheTextChunksAndReplacesTheEmbeddingsInsideOneUnitOfWork()
    {
        SeedPdfDocument();
        SetupExtractor(pageCount: 3);
        SetupBlobStorage();
        SetupHierarchicalChunking();
        SetupEmbeddings();
        SetupRoleClassifierDistinctPerChunk();
        SetupIndexingPipelineCreatesVectorDocument();
        var chunkSavesInside = new List<bool>();
        _failingSaves.FailWhen = context =>
        {
            if (context.ChangeTracker.Entries<TextChunkEntity>().Any(e => e.State == EntityState.Added))
            {
                chunkSavesInside.Add(_insideTheUnitOfWork);
            }

            return false;
        };
        bool? replaceInside = null;
        _vectorStoreMock
            .Setup(v => v.ReplaceByVectorDocumentIdAsync(It.IsAny<Guid>(), It.IsAny<List<Embedding>>(), It.IsAny<CancellationToken>()))
            .Callback(() => replaceInside = _insideTheUnitOfWork)
            .Returns(Task.CompletedTask);
        bool? ensureInside = null;
        _vectorStoreMock
            .Setup(v => v.EnsureCollectionExistsAsync(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback(() => ensureInside = _insideTheUnitOfWork)
            .Returns(Task.CompletedTask);
        bool? completeInside = null;
        _indexingPipelineMock
            .Setup(p => p.IndexAsync(
                It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(),
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback(() => completeInside = _insideTheUnitOfWork)
            .Returns(Task.CompletedTask);

        await CreatePipeline().ProcessAsync(_pdfDocumentId, "/fake/path.pdf", Guid.NewGuid(), CancellationToken.None);

        (await _db.PdfDocuments.AsNoTracking().SingleAsync(p => p.Id == _pdfDocumentId)).ProcessingState
            .Should().Be("Ready", "a run that stopped early would make everything below vacuous");
        chunkSavesInside.Should().Equal(new[] { true }, "the text chunks are saved once, inside the unit of work");
        replaceInside.Should().BeTrue("the embeddings are replaced inside the same unit of work as the chunks");
        ensureInside.Should().BeFalse("it is DDL: inside the transaction its locks would be held until the commit");
        _beginRanInsideTheUnitOfWork.Should().BeFalse("the vector document row has to be committed whatever happens to the rest");
        completeInside.Should().BeFalse("the document is declared completed only after the unit of work has committed");
        _unitOfWork.Verify(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Never,
            "a transaction opened directly throws under the retrying execution strategy (#3636)");
    }

    /// <summary>
    /// #4660. The chunk save loses a race (a row it replaces was changed or deleted by someone else). The old code
    /// swallowed it and went on to write embeddings that pointed at chunks that were not saved. Now nothing of the
    /// run is written, and the outcome says so: the PDF is not marked failed (it did not fail, it lost) and not Ready.
    /// </summary>
    [Fact]
    public async Task ProcessAsync_WhenTheChunkSaveLosesAConcurrencyRace_AbortsWithoutWritingTheEmbeddings()
    {
        SeedPdfDocument();
        SetupExtractor(pageCount: 3);
        SetupBlobStorage();
        SetupHierarchicalChunking();
        SetupEmbeddings();
        SetupRoleClassifierDistinctPerChunk();
        SetupIndexingPipelineCreatesVectorDocument();
        _failingSaves.ExceptionToThrow = () => new DbUpdateConcurrencyException("the old chunks are already gone");
        _failingSaves.FailWhen = context => context.ChangeTracker.Entries<TextChunkEntity>().Any(e => e.State == EntityState.Added);

        var outcome = await CreatePipeline().ProcessAsync(_pdfDocumentId, "/fake/path.pdf", Guid.NewGuid(), CancellationToken.None);

        outcome.Should().Be(PdfPipelineOutcome.AbortedConcurrency);
        _failingSaves.Failures.Should().Be(1, "the conflict has to come from the chunk save, and only from it");
        _vectorStoreMock.Verify(
            v => v.ReplaceByVectorDocumentIdAsync(It.IsAny<Guid>(), It.IsAny<List<Embedding>>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _indexingPipelineMock.Verify(
            p => p.IndexAsync(
                It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(),
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        (await _db.PdfDocuments.AsNoTracking().SingleAsync(p => p.Id == _pdfDocumentId)).ProcessingState
            .Should().Be("Indexing", "the PDF neither failed nor finished");
        _db.ChangeTracker.HasChanges().Should().BeFalse(
            "PdfProcessingQuartzJob shares this context and saves the failure of its job through it right after: the "
            + "chunks the rolled-back save left Added would fail that save on the same conflict");
        _db.ChangeTracker.Entries<TextChunkEntity>().Should().BeEmpty();
    }

    /// <summary>
    /// #4660. The chunks were saved and then the embeddings failed: the transaction takes the database back, so the
    /// chunk entities the tracker holds as saved describe rows that do not exist. They are dropped with the failure.
    /// </summary>
    [Fact]
    public async Task ProcessAsync_WhenTheEmbeddingsFailAfterTheChunksWereSaved_TheTrackerDoesNotKeepTheRolledBackChunks()
    {
        SeedPdfDocument();
        SetupExtractor(pageCount: 3);
        SetupBlobStorage();
        SetupHierarchicalChunking();
        SetupEmbeddings();
        SetupRoleClassifierDistinctPerChunk();
        SetupIndexingPipelineCreatesVectorDocument();
        _vectorStoreMock
            .Setup(v => v.ReplaceByVectorDocumentIdAsync(It.IsAny<Guid>(), It.IsAny<List<Embedding>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("the vector store is down"));

        await Record.ExceptionAsync(() => CreatePipeline().ProcessAsync(_pdfDocumentId, "/fake/path.pdf", Guid.NewGuid(), CancellationToken.None));

        (await _db.PdfDocuments.AsNoTracking().SingleAsync(p => p.Id == _pdfDocumentId)).ProcessingState
            .Should().Be("Failed", "a run that did not fail would make the check below vacuous");
        _db.ChangeTracker.Entries<TextChunkEntity>().Should().BeEmpty();
    }

    /// <summary>
    /// #4660. The job is cancelled (a deploy, a restart) while the chunks are being saved. The transaction takes the
    /// database back, not the tracker; <c>PdfProcessingQuartzJob</c> then saves the cancelled state of its job through
    /// this same context with a token that is no longer cancelled — and that save would write the chunk replacement
    /// the transaction had rolled back, on its own, without the embeddings.
    /// </summary>
    [Fact]
    public async Task ProcessAsync_WhenTheChunkSaveIsCancelled_RethrowsAndLeavesNothingPendingForTheJobsSave()
    {
        SeedPdfDocument();
        SetupExtractor(pageCount: 3);
        SetupBlobStorage();
        SetupHierarchicalChunking();
        SetupEmbeddings();
        SetupRoleClassifierDistinctPerChunk();
        SetupIndexingPipelineCreatesVectorDocument();
        using var cancellation = new CancellationTokenSource();
        _failingSaves.ExceptionToThrow = () =>
        {
            cancellation.Cancel();
            return new OperationCanceledException(cancellation.Token);
        };
        _failingSaves.FailWhen = context => context.ChangeTracker.Entries<TextChunkEntity>().Any(e => e.State == EntityState.Added);

        var thrown = await Record.ExceptionAsync(
            () => CreatePipeline().ProcessAsync(_pdfDocumentId, "/fake/path.pdf", Guid.NewGuid(), cancellation.Token));

        thrown.Should().BeOfType<OperationCanceledException>("the cancellation goes to the job, which marks itself cancelled");
        _failingSaves.Failures.Should().Be(1, "the cancellation has to hit the chunk save, and only it");
        _db.ChangeTracker.HasChanges().Should().BeFalse("what the job saves next must not include the chunk replacement");
        _db.ChangeTracker.Entries<TextChunkEntity>().Should().BeEmpty();
    }

    /// <summary>
    /// #4660. The execution strategy re-runs the delegate after a transient failure. The first attempt leaves the old
    /// chunks marked deleted and the new ones added in the tracker, and the database (rolled back) has the old ones:
    /// the second attempt has to replace them, once, and the run must not fail for a failure that was already
    /// survived. Measured: with the forgetting at the head of the delegate switched off this test stays green (EF
    /// raises no identity conflict here), so it proves the outcome of the retry, not that call.
    /// </summary>
    [Fact]
    public async Task ProcessAsync_WhenTheUnitOfWorkRunsTheWorkAgainAfterATransientFailure_TheSecondAttemptSucceeds()
    {
        SeedPdfDocument();
        for (var index = 0; index < 2; index++)
        {
            _db.TextChunks.Add(new TextChunkEntity
            {
                Id = Guid.NewGuid(),
                PdfDocumentId = _pdfDocumentId,
                PrivateGameId = _gameId,
                Content = "old chunk",
                ChunkIndex = index,
                PageNumber = 1,
                CharacterCount = 9,
                CreatedAt = DateTime.UtcNow,
            });
        }

        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        _db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking; // PERF-06, as in production
        SetupExtractor(pageCount: 3);
        SetupBlobStorage();
        SetupHierarchicalChunking();
        SetupEmbeddings();
        SetupRoleClassifierDistinctPerChunk();
        SetupIndexingPipelineCreatesVectorDocument();
        var attempts = 0;
        _unitOfWork
            .Setup(u => u.ExecuteInTransactionAsync(It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns(async (Func<CancellationToken, Task> work, CancellationToken ct) =>
            {
                while (true)
                {
                    attempts++;
                    try
                    {
                        await work(ct);
                        return;
                    }
                    catch (TransientFailure)
                    {
                        // What NpgsqlRetryingExecutionStrategy does: the transaction is gone, run it again.
                    }
                }
            });
        _failingSaves.ExceptionToThrow = () => new TransientFailure();
        _failingSaves.FailWhen = context => _failingSaves.Failures == 0
            && context.ChangeTracker.Entries<TextChunkEntity>().Any(e => e.State == EntityState.Added);

        var outcome = await CreatePipeline().ProcessAsync(_pdfDocumentId, "/fake/path.pdf", Guid.NewGuid(), CancellationToken.None);

        outcome.Should().Be(PdfPipelineOutcome.Processed);
        attempts.Should().Be(2, "the first attempt has to fail at the chunk save, or the retry proves nothing");
        var chunks = await _db.TextChunks.AsNoTracking().Where(c => c.PdfDocumentId == _pdfDocumentId).ToListAsync();
        chunks.Should().HaveCount(3).And.OnlyContain(c => c.Content != "old chunk", "the old chunks are replaced, once");
    }

    /// <summary>
    /// #4660. The indexing pipeline lost a race on the vector document row, so there is no row to point embeddings
    /// at. The chunks of the run are still saved — keyword search reads them — and nothing else is written.
    /// </summary>
    [Fact]
    public async Task ProcessAsync_WhenTheVectorDocumentRowIsMissing_StillSavesTheTextChunksAndWritesNoEmbeddings()
    {
        SeedPdfDocument();
        SetupExtractor(pageCount: 3);
        SetupBlobStorage();
        SetupHierarchicalChunking();
        SetupEmbeddings();
        SetupRoleClassifierDistinctPerChunk();

        var outcome = await CreatePipeline().ProcessAsync(_pdfDocumentId, "/fake/path.pdf", Guid.NewGuid(), CancellationToken.None);

        outcome.Should().Be(PdfPipelineOutcome.Processed);
        (await _db.TextChunks.AsNoTracking().CountAsync(c => c.PdfDocumentId == _pdfDocumentId)).Should().Be(3);
        _vectorStoreMock.Verify(
            v => v.ReplaceByVectorDocumentIdAsync(It.IsAny<Guid>(), It.IsAny<List<Embedding>>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _indexingPipelineMock.Verify(
            p => p.IndexAsync(
                It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(),
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    private sealed class TransientFailure : Exception
    {
        public TransientFailure()
            : base("a transient failure the execution strategy retries")
        {
        }
    }

    private sealed class FailOnDemandSaveInterceptor : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        public Func<DbContext, bool>? FailWhen { get; set; }

        public Func<Exception>? ExceptionToThrow { get; set; }

        public int Failures { get; private set; }

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context is { } context && FailWhen?.Invoke(context) == true)
            {
                Failures++;
                throw ExceptionToThrow?.Invoke() ?? new DbUpdateException("simulated save failure");
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private PdfProcessingPipelineService CreatePipeline()
    {
        var languageDetectorMock = new Mock<ILanguageDetector>();
        languageDetectorMock
            .Setup(l => l.Detect(It.IsAny<string>()))
            .Returns(new LanguageDetectionResult("en", true, 0.95));

        return new PdfProcessingPipelineService(
            _db,
            new InMemoryPdfClaimService(_db),
            _pdfTextExtractorMock.Object,
            _chunkingServiceMock.Object,
            _embeddingServiceMock.Object,
            _blobStorageServiceMock.Object,
            TimeProvider.System,
            NullLogger<PdfProcessingPipelineService>.Instance,
            languageDetectorMock.Object,
            _chunkTranslationServiceMock.Object,
            _indexingPipelineMock.Object,
            _unitOfWork.Object,
            vectorStore: _vectorStoreMock.Object,
            roleClassifier: _roleClassifierMock.Object,
            advancedChunking: _advancedChunkingMock.Object);
    }

    private void SeedPdfDocument()
    {
        // A private game's PDF, mirroring PdfProcessingPipelineHeadingAwareTests.SeedPdfDocument.
        // #5477: made public by its owner, so its chunks go to the classifier this class mocks (RAPTOR and
        // Graph RAG still skip it: they need a catalog game).
        _db.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = _pdfDocumentId,
            PrivateGameId = _gameId,
            IsPublic = true,
            FileName = "test.pdf",
            FilePath = "/fake/path/test.pdf",
            ContentType = "application/pdf",
            FileSizeBytes = 1024,
            UploadedByUserId = Guid.NewGuid(),
            ProcessingState = "Pending",
            UploadedAt = DateTime.UtcNow
        });
        _db.SaveChanges();
    }

    private void SetupBlobStorage()
    {
        _blobStorageServiceMock
            .Setup(b => b.RetrieveAsync(It.IsAny<string>(), It.IsAny<BlobCategory>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(new byte[] { 0x25, 0x50, 0x44, 0x46 })); // %PDF header
    }

    private void SetupExtractor(int pageCount)
    {
        var pageChunks = Enumerable.Range(1, pageCount)
            .Select(p => new PageTextChunk(
                PageNumber: p,
                Text: $"chunk{p} text",
                CharStartIndex: (p - 1) * 50,
                CharEndIndex: p * 50))
            .ToList();

        var structuredElements = new List<ExtractedElement>
        {
            new("Setup", 1, "Title"),
            new("Place the tiles.", 1, "NarrativeText")
        };

        var result = PagedTextExtractionResult.CreateSuccess(
            pageChunks: pageChunks,
            totalPages: pageCount,
            totalCharacters: pageChunks.Sum(pc => pc.Text.Length),
            ocrTriggered: false,
            structuredElements: structuredElements);

        _pdfTextExtractorMock
            .Setup(e => e.ExtractPagedTextAsync(It.IsAny<Stream>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);
    }

    /// <summary>
    /// Parent (Level 0) + two children (Level 2), each with distinct body text so the resulting
    /// chunk inputs are unambiguous. Mirrors the minimal hierarchy shape
    /// <c>HeadingAwareChunker.BuildAsync</c> / <c>HierarchicalChunkMapper</c> produce.
    /// </summary>
    private void SetupHierarchicalChunking()
    {
        var parent = HierarchicalChunk.CreateParent(
            "Setup section content",
            new ChunkMetadata { Page = 1, Heading = "Setup", ElementType = "Title", DocumentId = _pdfDocumentId });
        var child1 = HierarchicalChunk.CreateChild(
            "Place the tiles on the board.",
            level: 2,
            new ChunkMetadata { Page = 1, Heading = "Setup", ElementType = "NarrativeText", DocumentId = _pdfDocumentId },
            parent.Id);
        var child2 = HierarchicalChunk.CreateChild(
            "Each player draws three cards.",
            level: 2,
            new ChunkMetadata { Page = 2, Heading = "Setup", ElementType = "NarrativeText", DocumentId = _pdfDocumentId },
            parent.Id);

        _advancedChunkingMock
            .Setup(s => s.ChunkDocumentAsync(
                It.IsAny<ExtractedDocument>(),
                It.IsAny<ChunkingConfiguration?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<HierarchicalChunk> { parent, child1, child2 });
    }

    private void SetupEmbeddings()
    {
        _embeddingServiceMock
            .Setup(e => e.GenerateEmbeddingsAsync(It.IsAny<List<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((List<string> texts, CancellationToken _) =>
                new EmbeddingResult
                {
                    Success = true,
                    Embeddings = texts.Select(_ => new float[] { 0.1f, 0.2f, 0.3f }).ToList()
                });
        _embeddingServiceMock.Setup(e => e.GetModelName()).Returns("test-embedding-model");
    }

    /// <summary>
    /// Distinct, all-NON-None role per chunk so a working denormalization produces non-zero
    /// <c>RoleTags</c> on every pgvector row (and a broken one leaves them all 0).
    /// </summary>
    private void SetupRoleClassifierDistinctPerChunk()
    {
        var cycle = new[] { GameBookRole.Setup, GameBookRole.RulesReference, GameBookRole.Lore };
        _roleClassifierMock
            .Setup(c => c.ClassifyAsync(It.IsAny<IReadOnlyList<ChunkInput>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<ChunkInput> inputs, CancellationToken _) =>
                (IReadOnlyList<GameBookRole>)inputs.Select((_, i) => cycle[i % cycle.Length]).ToList());
    }

    /// <summary>
    /// The real <c>IPdfIndexingPipeline</c> creates the <c>vector_documents</c> row the pipeline
    /// re-reads before indexing. The fake reproduces that side effect so <c>IndexInVectorStoreAsync</c>
    /// reaches the pgvector batch build (otherwise it returns early on a missing VectorDocument).
    /// </summary>
    private void SetupIndexingPipelineCreatesVectorDocument()
    {
        // #4609: the row is created by BeginIndexingAsync (in "processing"); IndexAsync, called last, only
        // completes it, so the default mock is enough for it.
        _indexingPipelineMock
            .Setup(p => p.BeginIndexingAsync(
                It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(),
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async (Guid docId, Guid? gid, Guid? sgid, int chunkCount, int totalChars, string lang, CancellationToken ct) =>
            {
                _beginRanInsideTheUnitOfWork = _insideTheUnitOfWork;
                _db.VectorDocuments.Add(new VectorDocumentEntity
                {
                    Id = Guid.NewGuid(),
                    PdfDocumentId = docId,
                    GameId = gid,
                    SharedGameId = sgid,
                    ChunkCount = chunkCount,
                    TotalCharacters = totalChars,
                    IndexingStatus = "processing"
                });
                await _db.SaveChangesAsync(ct);
            });
    }

    /// <summary>
    /// A unit of work that runs the delegate and commits, and says while it runs that it is running. Nothing is
    /// rolled back: the in-memory provider has no transactions. That a failure rolls the writes back is proved on
    /// Postgres (<c>PdfPipelineAtomicChunkIndexIntegrationTests</c>); here, which writes are inside it.
    /// </summary>
    private void RunTheUnitOfWork()
    {
        _unitOfWork
            .Setup(u => u.ExecuteInTransactionAsync(It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns(async (Func<CancellationToken, Task> work, CancellationToken ct) =>
            {
                _insideTheUnitOfWork = true;
                try
                {
                    await work(ct);
                }
                finally
                {
                    _insideTheUnitOfWork = false;
                }
            });
    }
}
