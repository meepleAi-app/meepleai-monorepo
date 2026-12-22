using Api.BoundedContexts.DocumentProcessing.Application.Services.Chunking;
using Api.BoundedContexts.DocumentProcessing.Domain.Enums;
using Api.BoundedContexts.DocumentProcessing.Domain.Events;
using Api.BoundedContexts.DocumentProcessing.Domain.Services;
using Api.BoundedContexts.DocumentProcessing.Domain.ValueObjects;
using Api.BoundedContexts.DocumentProcessing.Infrastructure.External;
using Api.BoundedContexts.GameManagement.Domain.ValueObjects;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.KnowledgeBase.Application.Services.Chunking;
using Api.BoundedContexts.KnowledgeBase.Domain.Chunking;
using Api.BoundedContexts.KnowledgeBase.Domain.Services.Enhancements;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Persistence;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.KnowledgeBase;
using Api.Observability;
using Api.Services;
using Api.Services.Pdf;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Domain.Covers;
using Api.SharedKernel.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using KbEntities = Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using KbValueObjects = Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;

namespace Api.BoundedContexts.DocumentProcessing.Application.Services;

/// <summary>
/// Shared PDF processing pipeline: extract → chunk → embed → index.
/// Used by the stale PDF recovery job and can be adopted by upload handlers.
/// </summary>
internal sealed class PdfProcessingPipelineService : IPdfProcessingPipelineService
{
    private const int ChunkSize = 1024;
    private const int ChunkOverlap = 150;
    private const int EmbeddingBatchSize = 20;

    private readonly MeepleAiDbContext _db;
    private readonly IPdfClaimService _pdfClaimService;
    private readonly IPdfTextExtractor _pdfTextExtractor;
    private readonly ITextChunkingService _chunkingService;
    private readonly IEmbeddingService _embeddingService;
    private readonly IBlobStorageService _blobStorageService;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PdfProcessingPipelineService> _logger;
    private readonly IRaptorIndexer? _raptorIndexer;
    private readonly IEntityExtractor? _entityExtractor;
    private readonly IVectorStoreAdapter? _vectorStore;
    private readonly IFeatureFlagService? _featureFlagService;
    private readonly ILanguageDetector _languageDetector;
    private readonly IChunkTranslationService _chunkTranslationService;
    // Phase D4 (gamebook multi-book): optional role classifier for tagging chunks at ingest.
    // Optional so unit tests that pre-date Phase D continue to compile without updates.
    private readonly IRoleClassifierService? _roleClassifier;
    // Issue #1831 (umbrella #1821 L4): optional cover extractor — pipeline does
    // NOT fail if cover generation throws; we just mark the row as Failed and
    // continue (the L1 placeholder remains visible client-side).
    private readonly IPdfCoverExtractor? _pdfCoverExtractor;
    // Issue #1852 (Gap A): collects PdfCoverGeneratedEvent for dispatch at next
    // SaveChangesAsync so the SharedGame.PdfCoverR2Key column is populated.
    // Nullable so pre-#1852 test constructors compile without adding a new mock param.
    private readonly IDomainEventCollector? _eventCollector;

    // Issue #2947: deterministic R2 cover writes. Optional so pre-#2947 unit-test
    // constructors compile; when null, cover generation is skipped like when
    // _pdfCoverExtractor is null.
    private readonly IPdfCoverUploadPipeline? _pdfCoverUploadPipeline;

    private readonly IPdfIndexingPipeline _indexingPipeline;

    // #4660: the text chunks of a run and its embeddings are written in ONE transaction. Required, not optional:
    // a null that silently fell back to two separate writes would put the defect back without anyone noticing.
    private readonly IUnitOfWork _unitOfWork;

    // Issue #3281: optional so pre-existing test constructors compile. When null,
    // chunk production falls back to the flat ITextChunkingService path (pre-Slice-D behaviour).
    private readonly IAdvancedChunkingService? _advancedChunking;

    // DC-2 (#3419): scoped strategy selector — set per PDF before extraction so the same-scope
    // UnstructuredPdfTextExtractor routes table-heavy PDFs to hi_res. Optional/nullable so the
    // pre-#3419 test constructors compile unchanged; production DI always provides it.
    private readonly IExtractionStrategySelector? _extractionStrategySelector;

    // #4435: scoped language holder — set per PDF before extraction so the same-scope
    // UnstructuredPdfTextExtractor sends the document's language instead of a fixed one. Optional for
    // the same reason as the strategy selector; production DI always provides it.
    private readonly IExtractionLanguageSelector? _extractionLanguageSelector;

    public PdfProcessingPipelineService(
        MeepleAiDbContext db,
        IPdfClaimService pdfClaimService,
        IPdfTextExtractor pdfTextExtractor,
        ITextChunkingService chunkingService,
        IEmbeddingService embeddingService,
        IBlobStorageService blobStorageService,
        TimeProvider timeProvider,
        ILogger<PdfProcessingPipelineService> logger,
        ILanguageDetector languageDetector,
        IChunkTranslationService chunkTranslationService,
        IPdfIndexingPipeline indexingPipeline,
        IUnitOfWork unitOfWork,
        IRaptorIndexer? raptorIndexer = null,
        IEntityExtractor? entityExtractor = null,
        IVectorStoreAdapter? vectorStore = null,
        IFeatureFlagService? featureFlagService = null,
        IRoleClassifierService? roleClassifier = null,
        IPdfCoverExtractor? pdfCoverExtractor = null,
        IDomainEventCollector? eventCollector = null,
        IPdfCoverUploadPipeline? pdfCoverUploadPipeline = null,
        IAdvancedChunkingService? advancedChunking = null,
        IExtractionStrategySelector? extractionStrategySelector = null,
        IExtractionLanguageSelector? extractionLanguageSelector = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _pdfClaimService = pdfClaimService ?? throw new ArgumentNullException(nameof(pdfClaimService));
        _pdfTextExtractor = pdfTextExtractor ?? throw new ArgumentNullException(nameof(pdfTextExtractor));
        _chunkingService = chunkingService ?? throw new ArgumentNullException(nameof(chunkingService));
        _embeddingService = embeddingService ?? throw new ArgumentNullException(nameof(embeddingService));
        _blobStorageService = blobStorageService ?? throw new ArgumentNullException(nameof(blobStorageService));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _languageDetector = languageDetector ?? throw new ArgumentNullException(nameof(languageDetector));
        _chunkTranslationService = chunkTranslationService ?? throw new ArgumentNullException(nameof(chunkTranslationService));
        _indexingPipeline = indexingPipeline ?? throw new ArgumentNullException(nameof(indexingPipeline));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _raptorIndexer = raptorIndexer;
        _entityExtractor = entityExtractor;
        _vectorStore = vectorStore;
        _featureFlagService = featureFlagService;
        _roleClassifier = roleClassifier;
        _pdfCoverExtractor = pdfCoverExtractor;
        // eventCollector is optional so pre-#1852 test constructors continue
        // to compile without updating every mock site. The Collect() call
        // in ExtractCoverImageAsync is guarded with a null-check.
        _eventCollector = eventCollector;
        _pdfCoverUploadPipeline = pdfCoverUploadPipeline;
        _advancedChunking = advancedChunking;
        _extractionStrategySelector = extractionStrategySelector;
        _extractionLanguageSelector = extractionLanguageSelector;
    }

    public async Task<PdfPipelineOutcome> ProcessAsync(
        Guid pdfDocumentId,
        string filePath,
        Guid? uploadedByUserId,
        CancellationToken cancellationToken)
    {
        var pdfId = pdfDocumentId.ToString();

        _logger.LogInformation("[PdfPipeline] Starting processing for PDF {PdfId}", pdfId);

        try
        {
            // Atomic claim: transition Pending → Extracting in a single operation.
            // Issue #892: extracted to IPdfClaimService — production uses raw SQL UPDATE
            // (RelationalPdfClaimService) for atomic guarantees under contention; tests
            // inject InMemoryPdfClaimService which uses tracked Find + SaveChanges.
            // Stuck-state recovery is RetryFailedPdfsJob's responsibility, not the claim.
            var claimed = await _pdfClaimService.TryClaimPendingAsync(pdfDocumentId, cancellationToken).ConfigureAwait(false);
            if (!claimed)
            {
                _logger.LogInformation(
                    "[PdfPipeline] PDF {PdfId} not in Pending state (already claimed or terminal), skipping",
                    pdfId);
                return PdfPipelineOutcome.SkippedNotClaimed;
            }

            // Re-load with tracked entity for the rest of the pipeline.
            var pdfDoc = await _db.PdfDocuments
                .FindAsync(new object[] { pdfDocumentId }, cancellationToken)
                .ConfigureAwait(false);

            if (pdfDoc == null)
            {
                _logger.LogError("[PdfPipeline] PDF document {PdfId} disappeared after claim", pdfId);
                return PdfPipelineOutcome.DocumentMissing;
            }
            // Refresh tracked entity to reflect the UPDATE we just executed.
            await _db.Entry(pdfDoc).ReloadAsync(cancellationToken).ConfigureAwait(false);

            // Step 1: Extract text
            _logger.LogInformation("[PdfPipeline] Step 1/4: Extracting text from {PdfId}", pdfId);
            var (fullText, extractResult) = await ExtractTextAsync(pdfDoc, filePath, cancellationToken).ConfigureAwait(false);

            // Detect document language (Issue: RAG retrieval quality)
            var langResult = _languageDetector.Detect(fullText);
            pdfDoc.Language = langResult.DetectedLanguage;
            pdfDoc.LanguageConfidence = langResult.Confidence;
            _logger.LogInformation(
                "[PdfPipeline] Detected language: {Language} (confidence: {Confidence:F2}) for PDF {PdfId}",
                langResult.DetectedLanguage, langResult.Confidence, pdfDoc.Id);

            // Issue #1831 (L4): extract first-page cover image. Best-effort —
            // failures are logged on the entity and do not block the pipeline.
            await ExtractCoverImageAsync(pdfDoc, filePath, cancellationToken).ConfigureAwait(false);

            // Issue #4215: Transition to Chunking state
            pdfDoc.ProcessingState = nameof(PdfProcessingState.Chunking);
            try
            {
                await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                MeepleAiMetrics.RecordPdfConcurrencyConflict(
                    nameof(PdfProcessingPipelineService),
                    MeepleAiMetrics.PdfConcurrencyCategories.B);
                _logger.LogWarning(ex,
                    "Concurrency conflict on PdfDocument {PdfId} in {Handler} (Category B) — admin mutation wins, pipeline will re-read on next tick",
                    pdfId, nameof(PdfProcessingPipelineService));
                // CRITICAL: do not throw — Quartz must not treat this as a crash. It is NOT a
                // success either: nothing was indexed, so the outcome says so explicitly (#3592).
                return PdfPipelineOutcome.AbortedConcurrency;
            }

            // Step 2: Chunk text
            _logger.LogInformation("[PdfPipeline] Step 2/4: Chunking text for {PdfId} ({CharCount} chars)", pdfId, fullText.Length);
            var chunks = await ChunkTextAsync(
                fullText,
                extractResult,
                pdfDoc.Id,
                pdfDoc.PrivateGameId ?? pdfDoc.SharedGameId,
                cancellationToken).ConfigureAwait(false);

            if (chunks.Count == 0)
            {
                // #4437: «no chunks» has two very different causes. A scan has pages and not one of them has text:
                // the row says so, and is not retried (a scan does not grow text on the next attempt). Text that the
                // chunker turned into nothing is a different failure and keeps the generic text and no category.
                if (NearlyEmptyPages.NoTextAnywhere(extractResult))
                {
                    _logger.LogWarning(
                        "[PdfPipeline] PDF {PdfId} has no extractable text on any of its {Pages} pages (extractor {Extractor}): probably a scanned PDF, marking as failed",
                        pdfId, extractResult.PageChunks.Count, _pdfTextExtractor.GetType().Name);
                    await MarkFailedAsync(pdfDoc, PdfFailureText.NoExtractableText, ErrorCategory.Parsing).ConfigureAwait(false);
                    return PdfPipelineOutcome.Failed;
                }

                _logger.LogWarning("[PdfPipeline] No chunks produced for {PdfId}, marking as failed", pdfId);
                await MarkFailedAsync(pdfDoc, "Text extraction produced no usable chunks").ConfigureAwait(false);
                return PdfPipelineOutcome.Failed;
            }

            // Dual-language indexing: translate non-English chunks to English
            var detectedLang = pdfDoc.Language ?? "en";
            var translatedChunks = new List<(DocumentChunkInput chunk, string lang, bool isTranslation)>();

            // Add all original chunks with their detected language
            foreach (var chunk in chunks)
                translatedChunks.Add((chunk, detectedLang, false));

            // #5472 (ADR-101 §11): the translator is an external provider, so only a public PDF goes to it. A private
            // PDF keeps its original chunks only. The visibility is the one read with the claim above.
            var isEnglish = string.Equals(detectedLang, "en", StringComparison.OrdinalIgnoreCase);
            if (!isEnglish && !pdfDoc.IsPublic)
            {
                _logger.LogInformation(
                    "[PdfPipeline] Not translating PDF {PdfId} ({Lang}): it is not public",
                    pdfDoc.Id, detectedLang);
            }

            if (!isEnglish && pdfDoc.IsPublic)
            {
                _logger.LogInformation(
                    "[PdfPipeline] Translating {ChunkCount} chunks from {Lang} to EN for PDF {PdfId}",
                    chunks.Count, detectedLang, pdfDoc.Id);

                try
                {
                    var translations = await _chunkTranslationService.TranslateChunksAsync(
                        chunks.Select(c => c.Text).ToList(),
                        detectedLang, "en", cancellationToken).ConfigureAwait(false);

                    foreach (var t in translations)
                    {
                        if (!string.IsNullOrWhiteSpace(t.TranslatedText))
                        {
                            var origChunk = chunks[t.OriginalIndex];
                            translatedChunks.Add((
                                new DocumentChunkInput
                                {
                                    // Id intentionally omitted → defaults to Guid.Empty → fresh Guid at persist.
                                    // Copying origChunk.Id here duplicates a primary key and fails non-English PDFs.
                                    Text = t.TranslatedText,
                                    Page = origChunk.Page,
                                    CharStart = origChunk.CharStart,
                                    CharEnd = origChunk.CharEnd,
                                    Heading = origChunk.Heading,
                                    Level = origChunk.Level,
                                    ParentChunkId = origChunk.ParentChunkId,
                                    ElementType = origChunk.ElementType
                                },
                                "en",
                                true));
                        }
                    }

                    _logger.LogInformation(
                        "[PdfPipeline] Added {TranslatedCount} EN translations for PDF {PdfId}",
                        translations.Count, pdfDoc.Id);
                }
#pragma warning disable CA1031 // Translation is optional, must not block pipeline
                catch (Exception ex)
                {
                    _logger.LogWarning(ex,
                        "[PdfPipeline] Translation failed for PDF {PdfId}, proceeding with original chunks only",
                        pdfDoc.Id);
                }
#pragma warning restore CA1031
            }

            // #5477: the catalog game RAPTOR and Graph RAG may work on, or why they may not (see EnhancementGame).
            var (enhancementGameId, notEnhancedBecause) = EnhancementGame(pdfDoc);

            // === RAPTOR: Build hierarchical summary tree (optional, non-blocking) ===
            // Check if raptor-retrieval enhancement is globally enabled before spending LLM tokens
            var raptorEnabled = _featureFlagService != null
                && await _featureFlagService.IsEnabledAsync("rag.enhancement.raptor-retrieval").ConfigureAwait(false);

            if (raptorEnabled && _raptorIndexer != null && enhancementGameId is null)
            {
                _logger.LogInformation(
                    "[PdfPipeline] Skipping RAPTOR for PDF {PdfId}: {Reason}",
                    pdfDoc.Id, notEnhancedBecause);
            }
            else if (_raptorIndexer != null && raptorEnabled && chunks.Count > 3 && enhancementGameId is { } gid)
            {
                try
                {
                    var chunkTexts = chunks.Select(c => c.Text).ToList();
                    var raptorResult = await _raptorIndexer.BuildTreeAsync(
                        pdfDoc.Id, gid,
                        chunkTexts, maxLevels: 3, cancellationToken).ConfigureAwait(false);

                    if (raptorResult.TotalNodes > 0)
                    {
                        await SaveRaptorSummariesAsync(
                            pdfDoc.Id, gid,
                            raptorResult.Summaries, cancellationToken).ConfigureAwait(false);

                        _logger.LogInformation(
                            "[PdfPipeline] RAPTOR: built {Levels}-level tree with {Nodes} summary nodes for PDF {PdfId}",
                            raptorResult.Levels, raptorResult.TotalNodes, pdfDoc.Id);
                    }
                }
#pragma warning disable CA1031 // RAPTOR is optional enhancement, must not block pipeline
                catch (Exception ex)
                {
                    _logger.LogWarning(ex,
                        "[PdfPipeline] RAPTOR indexing failed for PDF {PdfId}, continuing without hierarchical summaries",
                        pdfDoc.Id);
                    DetachUnsavedChanges<RaptorSummaryEntity>();
                }
#pragma warning restore CA1031
            }

            // === Graph RAG: Extract entity relations (optional, non-blocking) ===
            // Check if graph-traversal enhancement is globally enabled before spending LLM tokens
            var graphRagEnabled = _featureFlagService != null
                && await _featureFlagService.IsEnabledAsync("rag.enhancement.graph-traversal").ConfigureAwait(false);

            if (graphRagEnabled && _entityExtractor is not null && enhancementGameId is null)
            {
                _logger.LogInformation(
                    "[PdfPipeline] Skipping Graph RAG for PDF {PdfId}: {Reason}",
                    pdfDoc.Id, notEnhancedBecause);
            }
            else if (_entityExtractor is not null && graphRagEnabled && fullText.Length >= 200 && enhancementGameId is { } graphGid)
            {
                try
                {
                    var gameTitle = pdfDoc.FileName ?? "Unknown";
                    var extraction = await _entityExtractor.ExtractEntitiesAsync(
                        graphGid, gameTitle,
                        fullText[..Math.Min(fullText.Length, 8000)],
                        cancellationToken).ConfigureAwait(false);

                    if (extraction.Relations.Count > 0)
                    {
                        var entities = extraction.Relations.Select(r => new GameEntityRelationEntity
                        {
                            Id = Guid.NewGuid(),
                            GameId = graphGid,
                            SourceEntity = r.SourceEntity,
                            SourceType = r.SourceType,
                            Relation = r.Relation,
                            TargetEntity = r.TargetEntity,
                            TargetType = r.TargetType,
                            Confidence = r.Confidence,
                            ExtractedAt = DateTime.UtcNow
                        }).ToList();

                        _db.GameEntityRelations.AddRange(entities);
                        try
                        {
                            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                        }
                        catch (DbUpdateConcurrencyException ex)
                        {
                            MeepleAiMetrics.RecordPdfConcurrencyConflict(
                                nameof(PdfProcessingPipelineService),
                                MeepleAiMetrics.PdfConcurrencyCategories.B);
                            _logger.LogWarning(ex,
                                "Concurrency conflict on PdfDocument {PdfId} in {Handler} (Category B) — admin mutation wins, pipeline will re-read on next tick",
                                pdfId, nameof(PdfProcessingPipelineService));
                            DetachUnsavedChanges<GameEntityRelationEntity>();
                        }

                        _logger.LogInformation(
                            "[PdfPipeline] Graph RAG: extracted {RelCount} relations for PDF {PdfId}",
                            entities.Count, pdfDoc.Id);
                    }
                }
#pragma warning disable CA1031 // Graph RAG is optional enhancement
                catch (Exception ex)
                {
                    _logger.LogWarning(ex,
                        "[PdfPipeline] Graph RAG extraction failed for PDF {PdfId}, continuing",
                        pdfDoc.Id);
                    DetachUnsavedChanges<GameEntityRelationEntity>();
                }
#pragma warning restore CA1031
            }

            // Issue #4215: Transition to Embedding state
            pdfDoc.ProcessingState = nameof(PdfProcessingState.Embedding);
            try
            {
                await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                MeepleAiMetrics.RecordPdfConcurrencyConflict(
                    nameof(PdfProcessingPipelineService),
                    MeepleAiMetrics.PdfConcurrencyCategories.B);
                _logger.LogWarning(ex,
                    "Concurrency conflict on PdfDocument {PdfId} in {Handler} (Category B) — admin mutation wins, pipeline will re-read on next tick",
                    pdfId, nameof(PdfProcessingPipelineService));
                // CRITICAL: do not throw — Quartz must not treat this as a crash. It is NOT a
                // success either: nothing was indexed, so the outcome says so explicitly (#3592).
                return PdfPipelineOutcome.AbortedConcurrency;
            }

            // Step 3: Generate embeddings (for all chunks: original + translated)
            var allChunkInputs = translatedChunks.Select(t => t.chunk).ToList();
            _logger.LogInformation("[PdfPipeline] Step 3/4: Generating embeddings for {ChunkCount} chunks for {PdfId}", allChunkInputs.Count, pdfId);
            var embeddings = await GenerateEmbeddingsAsync(pdfDoc, allChunkInputs, cancellationToken).ConfigureAwait(false);

            // Issue #4215: Transition to Indexing state
            pdfDoc.ProcessingState = nameof(PdfProcessingState.Indexing);
            try
            {
                await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                MeepleAiMetrics.RecordPdfConcurrencyConflict(
                    nameof(PdfProcessingPipelineService),
                    MeepleAiMetrics.PdfConcurrencyCategories.B);
                _logger.LogWarning(ex,
                    "Concurrency conflict on PdfDocument {PdfId} in {Handler} (Category B) — admin mutation wins, pipeline will re-read on next tick",
                    pdfId, nameof(PdfProcessingPipelineService));
                // CRITICAL: do not throw — Quartz must not treat this as a crash. It is NOT a
                // success either: nothing was indexed, so the outcome says so explicitly (#3592).
                return PdfPipelineOutcome.AbortedConcurrency;
            }

            // Step 4: Save the text chunks and index the embeddings in pgvector.
            // The pgvector rows carry role_tags + source_chunk_id, denormalized from the text chunk at the same
            // position: both lists come from `translatedChunks`/`allChunkInputs`, so they are built together and
            // the rows are taken from the chunks in memory (a row born with role_tags=0 / source_chunk_id=null
            // would silently disable the role-boost corpus-wide — see FusionSignals.ComputeRoleMatchBoost).
            // #4660: the chunks and the embeddings are WRITTEN in one transaction, so a run that fails while
            // writing the embeddings leaves the previous chunks AND the previous embeddings, which still agree.
            _logger.LogInformation("[PdfPipeline] Step 4/4: Indexing {ChunkCount} chunks for {PdfId}", allChunkInputs.Count, pdfId);
            try
            {
                await IndexInVectorStoreAsync(pdfDoc, translatedChunks, allChunkInputs, embeddings, cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                // A row the save inside the transaction replaces or updates was changed or deleted by someone else:
                // an old text chunk, or the vector document row that BeginIndexingAsync left unsaved when it swallowed
                // its own conflict (the tracker still holds it, and the first save here sends it again). The
                // transaction is rolled back, so no chunk and no embedding of this run was written; what
                // BeginIndexingAsync had already committed (the "processing" row) stays. The old code swallowed the
                // conflict and carried on to write embeddings that pointed at chunks that were not saved.
                MeepleAiMetrics.RecordPdfConcurrencyConflict(
                    nameof(PdfProcessingPipelineService),
                    MeepleAiMetrics.PdfConcurrencyCategories.B);
                _logger.LogWarning(ex,
                    "Concurrency conflict while saving the text chunks and the index of PDF {PdfId} in {Handler} (Category B) — admin mutation wins, none of this run's chunks and embeddings was written",
                    pdfId, nameof(PdfProcessingPipelineService));
                // CRITICAL: do not throw — Quartz must not treat this as a crash. It is NOT a
                // success either: nothing was indexed, so the outcome says so explicitly (#3592).
                return PdfPipelineOutcome.AbortedConcurrency;
            }

            // Issue #4215: Mark as Ready (final state)
            pdfDoc.ProcessingState = nameof(PdfProcessingState.Ready);
            pdfDoc.ProcessedAt = _timeProvider.GetUtcNow().UtcDateTime;
            // Issue #3269 (SP3): stamp the current indexer version so a completed fresh ingest is
            // the current pipeline version (v1.2 coordinate-aware after #3409/SP-E) and
            // `IndexerVersion == null` means only true pre-versioning legacy — keeps the bulk
            // re-index selector from redundantly re-processing fresh docs.
            // Null-coalescing (not overwrite): a reindex path already stamped its chosen version at
            // reset (ReindexDocumentCommandHandler), so we preserve that explicit choice here.
            pdfDoc.IndexerVersion ??= IndexerVersionRegistry.Current.Version;
            try
            {
                await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                MeepleAiMetrics.RecordPdfConcurrencyConflict(
                    nameof(PdfProcessingPipelineService),
                    MeepleAiMetrics.PdfConcurrencyCategories.B);
                _logger.LogWarning(ex,
                    "Concurrency conflict on PdfDocument {PdfId} in {Handler} (Category B) — admin mutation wins, pipeline will re-read on next tick",
                    pdfId, nameof(PdfProcessingPipelineService));
                // CRITICAL: do not throw — Quartz must not treat this as a crash. It is NOT a
                // success either: nothing was indexed, so the outcome says so explicitly (#3592).
                return PdfPipelineOutcome.AbortedConcurrency;
            }

            _logger.LogInformation("[PdfPipeline] Successfully processed PDF {PdfId}: {Pages} pages, {Chunks} chunks (incl. translations)",
                pdfId, pdfDoc.PageCount ?? 0, translatedChunks.Count);

            return PdfPipelineOutcome.Processed;
        }
#pragma warning disable CA1031 // Background pipeline must catch all to mark status
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "[PdfPipeline] Processing cancelled for PDF {PdfId}", pdfId);
            throw; // Let caller handle cancellation
        }
        catch (PdfExtractionFailedException ex)
        {
            // #3589: this is the path RetryFailedPdfsJob and manual retry drive (via
            // EnqueuePdfCommand → PdfProcessingQuartzJob → ProcessAsync). Before this fix
            // ErrorCategory was left NULL here regardless of cause, which RetryFailedPdfsJob
            // treats as retriable — a permanent 413 burned 3 full automatic retries on a file
            // that will never shrink. Only permanent failures get a non-retryable category;
            // transient ones keep the pre-existing NULL/retriable behavior.
            _logger.LogError(ex,
                "[PdfPipeline] Text extraction failed for PDF {PdfId} (permanent={IsPermanentFailure})",
                pdfId, ex.IsPermanentFailure);
            var category = ex.IsPermanentFailure ? ErrorCategory.PayloadTooLarge : (ErrorCategory?)null;
            await TryMarkFailedAsync(pdfDocumentId, PdfFailureText.For(category ?? ErrorCategory.Unknown), category).ConfigureAwait(false);
            return PdfPipelineOutcome.Failed;
        }
        catch (PdfEmbeddingFailedException ex)
        {
            // #4443: the embedding service failed or answered badly. Service, as the upload's background
            // task records it: transient, so RetryFailedPdfsJob retries it. This pipeline left the
            // category NULL, and since ADR-100 it processes every admin upload.
            _logger.LogError(ex, "[PdfPipeline] Embedding failed for PDF {PdfId}", pdfId);
            await TryMarkFailedAsync(pdfDocumentId, PdfFailureText.For(ErrorCategory.Service), ErrorCategory.Service).ConfigureAwait(false);
            return PdfPipelineOutcome.Failed;
        }
        catch (PdfStorageObjectMissingException ex)
        {
            // #3846: the object is not at the key FilePath records. Retrying cannot conjure it back,
            // so it gets a category RetryFailedPdfsJob excludes — unlike the NULL category the
            // generic catch below leaves, which is treated as retriable.
            // #4660: the key is named here, in the log at Error level, with the exception; the column and the
            // progress, which users are served, carry only the fixed text of the category.
            _logger.LogError(ex,
                "[PdfPipeline] PDF {PdfId} is not in storage at key pdf/{ResourceKey}/{FileId}",
                pdfId, ex.ResourceKey, ex.FileId);
            await TryMarkFailedAsync(pdfDocumentId, PdfFailureText.For(ErrorCategory.StorageObjectMissing), ErrorCategory.StorageObjectMissing).ConfigureAwait(false);
            return PdfPipelineOutcome.Failed;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[PdfPipeline] Processing FAILED for PDF {PdfId}", pdfId);
            await TryMarkFailedAsync(pdfDocumentId, PdfFailureText.For(ErrorCategory.Unknown)).ConfigureAwait(false);
            return PdfPipelineOutcome.Failed;
        }
#pragma warning restore CA1031
    }

    private async Task<(string fullText, PagedTextExtractionResult result)> ExtractTextAsync(
        PdfDocumentEntity pdfDoc,
        string filePath,
        CancellationToken cancellationToken)
    {
        // Issue #501: Use blob storage with correct GUID format (no hyphens) to match StoreAsync key format
        // Task 4: bucket key decoupled from gameId — uses pdf.Id (see PdfStorageKey + rebucket scripts)
        // Issue #2671 + #3846: NEITHER half of the storage key can be reconstructed from the pdfId.
        // StoreAsync generates a random fileId, and the resourceKey is whatever the upload path passed
        // in — gameId/privateGameId for /ingest/pdf, "shared-game-{id}", "wizard-temp", or the pdfId for
        // the seeded corpus. Both are recorded in FilePath ({category}/{resourceKey}/{fileId}_{name}) and
        // both blob backends resolve by exact prefix with no cross-folder search, so a rebuilt folder
        // simply finds nothing under S3 (#3846). Mirrors DownloadPdfQueryHandler (#3568). The ??
        // fallbacks preserve legacy behaviour for records with an empty/unparsable FilePath.
        var (fileId, resourceKey) = PdfStorageKey.Locate(pdfDoc.Id, pdfDoc.FilePath);
        var fileStream = await _blobStorageService.RetrieveAsync(fileId, BlobCategory.Pdf, resourceKey, cancellationToken).ConfigureAwait(false);

        if (fileStream == null)
        {
            // Fallback to local filesystem for backward compatibility (dev without S3). Under S3
            // `filePath` is an object key, not a path, so File.Exists is false and we report the KEY
            // we looked up rather than a path that never existed (#3846).
            _logger.LogWarning("[PdfPipeline] Blob storage returned null for {PdfId}, falling back to filesystem path: {FilePath}", fileId, filePath);
            if (!File.Exists(filePath))
            {
                throw new PdfStorageObjectMissingException(fileId, resourceKey, filePath);
            }
            fileStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        await using (fileStream.ConfigureAwait(false))
        {
            // DC-2 (#3419): route table-heavy PDFs to hi_res, decided from the PRIOR
            // StructuredElementsJson (overwritten ~20 lines below with the fresh result). Published
            // on the scoped selector, which the same-scope Unstructured extractor reads when building
            // the multipart. Null selector (unit tests that don't exercise strategy) → no-op; the
            // production DI graph always provides it.
            if (_extractionStrategySelector is not null)
            {
                var strategy = ExtractionStrategyDecider.FromStructuredElements(pdfDoc.StructuredElementsJson);
                _extractionStrategySelector.Current = strategy;
                if (strategy == ExtractionStrategy.HiRes)
                {
                    // The feature is dark until a table-heavy PDF is re-extracted, so log the minority
                    // hi_res case to let ops confirm activation on staging (epic #3403 grounding).
                    _logger.LogInformation(
                        "[PdfPipeline] DC-2: routing PDF {PdfId} to hi_res extraction (prior extraction detected a table)",
                        pdfDoc.Id);
                }
            }

            // #4435: publish what the row knows about its language. Detection runs AFTER this call
            // (ProcessAsync, on the extracted text), so on a first ingest the row still holds the entity
            // default Language = "en" with LanguageConfidence = null, and the resolver treats it as
            // unknown → the configured multilingual set. A re-process sees the previous detection and
            // any admin override. Cleared in the finally so it cannot leak to a later extraction that
            // shares this DI scope without setting it.
            if (_extractionLanguageSelector is not null)
            {
                _extractionLanguageSelector.Current = new DocumentLanguageHint(
                    pdfDoc.LanguageOverride, pdfDoc.Language, pdfDoc.LanguageConfidence);
            }

            PagedTextExtractionResult extractResult;
            try
            {
                extractResult = await _pdfTextExtractor
                    .ExtractPagedTextAsync(fileStream, enableOcrFallback: true, cancellationToken)
                    .ConfigureAwait(false);
            }
            finally
            {
                if (_extractionLanguageSelector is not null)
                {
                    _extractionLanguageSelector.Current = null;
                }
            }

            if (!extractResult.Success)
            {
                // #3589: PdfExtractionFailedException carries IsPermanentFailure so the
                // catch-all in ProcessAsync can set the correct ErrorCategory (see that
                // catch block for why a plain InvalidOperationException lost this signal).
                throw new PdfExtractionFailedException(
                    $"Text extraction failed: {extractResult.ErrorMessage}",
                    extractResult.IsPermanentFailure);
            }

            // #4437: Docnet reads the text layer and does not OCR. A scanned page comes back empty and the document can
            // still reach Ready with holes in it. The Warning and the counter are for the documents the rule of
            // NearlyEmptyPages.Assess flags (#4931); a lone cover is a Debug line.
            NearlyEmptyPagesReport.Record(_logger, pdfDoc.Id.ToString(), extractResult);

            var joinedText = PageTextJoiner.Join(extractResult.PageChunks);
            var fullText = joinedText.Text;

            pdfDoc.ExtractedText = fullText;
            pdfDoc.StructuredElementsJson = extractResult.StructuredElements is null
                ? null
                : JsonSerializer.Serialize(extractResult.StructuredElements);
            pdfDoc.PageSpansJson = joinedText.Spans is null ? null : PageSpans.Serialize(joinedText.Spans);
            pdfDoc.PageCount = extractResult.TotalPages;
            pdfDoc.CharacterCount = extractResult.TotalCharacters;
            try
            {
                await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                MeepleAiMetrics.RecordPdfConcurrencyConflict(
                    nameof(PdfProcessingPipelineService),
                    MeepleAiMetrics.PdfConcurrencyCategories.B);
                _logger.LogWarning(ex,
                    "Concurrency conflict on PdfDocument {PdfId} in {Handler} (Category B) — admin mutation wins, pipeline will re-read on next tick",
                    pdfDoc.Id, nameof(PdfProcessingPipelineService));
                return (fullText, extractResult);
            }

            return (fullText, extractResult);
        }
    }

    /// <summary>
    /// Issue #1831 (L4) — render the first significant PDF page as a webp
    /// cover image and persist into R2 + entity columns. Best-effort: any
    /// failure is recorded on the entity (<c>CoverGenerationStatus=Failed</c>
    /// + <c>CoverGenerationError</c>) and the pipeline continues — the L1
    /// placeholder remains visible on the client.
    /// </summary>
    private async Task ExtractCoverImageAsync(
        PdfDocumentEntity pdfDoc,
        string filePath,
        CancellationToken cancellationToken)
    {
        if (_pdfCoverExtractor is null || _pdfCoverUploadPipeline is null)
        {
            // Cover services not registered (unit-test scenarios) — leave default Pending.
            return;
        }

        try
        {
            // Issue #1831 Gap B fix (audit 2026-06-02-cover-stack-live-audit.md):
            // ExtractTextAsync (linee 437-451) usa _blobStorageService.RetrieveAsync con
            // filesystem fallback — in prod il PDF vive in R2/S3, non su disk. Il pattern
            // originale (File.ReadAllBytesAsync) faceva fallire silenziosamente l'estrazione
            // cover su staging/prod (CoverGenerationStatus="Failed" permanente).
            var pdfBytes = await LoadPdfBytesAsync(pdfDoc.Id, filePath, cancellationToken).ConfigureAwait(false);
            var result = await _pdfCoverExtractor.ExtractAsync(pdfBytes, cancellationToken).ConfigureAwait(false);

            switch (result.Outcome)
            {
                case PdfCoverExtractionOutcome.Generated:
                    {
                        // Issue #2947: deterministic DB key; the pipeline writes the
                        // physical R2 object "{dbKey}-preview.webp" that the resolver
                        // reconstructs. Only the preview size is uploaded (the
                        // resolver never reads the thumbnail size).
                        // #3384 D5-A: DB key comes from the single CoverKeyBuilder.
                        var dbKey = CoverKeyBuilder.ForPdf(pdfDoc.Id).DbKey;

                        var persistedKey = await _pdfCoverUploadPipeline
                            .UploadAsync(dbKey, result.PreviewWebp!, cancellationToken)
                            .ConfigureAwait(false);

                        pdfDoc.CoverR2Key = persistedKey;
                        pdfDoc.CoverGenerationStatus = "Generated";
                        pdfDoc.CoverPageIndex = result.SelectedPageIndex;
                        pdfDoc.CoverGenerationError = null;
                        // #3373 D1: a successful generation closes the retry cycle — reset the budget
                        // so a later orphan-reset (Generated→Pending) starts fresh, not pre-exhausted.
                        pdfDoc.CoverGenerationAttempts = 0;
                        MeepleAiMetrics.RecordPdfCoverGeneration(MeepleAiMetrics.CoverGenerationOutcomeGenerated);

                        // Issue #1852 (Gap A): raise the propagation event so
                        // PdfCoverGeneratedEventHandler can populate SharedGame.PdfCoverR2Key.
                        _eventCollector?.Collect(new PdfCoverGeneratedEvent(
                            pdfDocumentId: pdfDoc.Id,
                            sharedGameId: pdfDoc.SharedGameId,
                            coverR2Key: persistedKey,
                            coverPageIndex: result.SelectedPageIndex ?? 0));

                        _logger.LogInformation(
                            "[PdfPipeline] Cover image generated for PDF {PdfId} from page {PageIndex} (dbKey={DbKey})",
                            pdfDoc.Id, result.SelectedPageIndex, persistedKey);
                        break;
                    }
                case PdfCoverExtractionOutcome.Skipped:
                    pdfDoc.CoverGenerationStatus = "Skipped";
                    pdfDoc.CoverPageIndex = result.SelectedPageIndex;
                    MeepleAiMetrics.RecordPdfCoverGeneration(MeepleAiMetrics.CoverGenerationOutcomeSkipped);
                    _logger.LogInformation(
                        "[PdfPipeline] Cover extraction skipped for PDF {PdfId} (heuristic rejected first 3 pages)",
                        pdfDoc.Id);
                    break;
                case PdfCoverExtractionOutcome.Failed:
                    pdfDoc.CoverGenerationStatus = "Failed";
                    pdfDoc.CoverGenerationError = result.ErrorMessage;
                    MeepleAiMetrics.RecordPdfCoverGeneration(MeepleAiMetrics.CoverGenerationOutcomeFailed);
                    _logger.LogWarning(
                        "[PdfPipeline] Cover extraction failed for PDF {PdfId}: {Error}",
                        pdfDoc.Id, result.ErrorMessage);
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // #3373 D1: an exception here is an infra failure (R2 upload / DB) — TRANSIENT.
            // Return to Pending (retry-eligible via BackfillPdfCoversJob) until
            // PdfCoverRetryPolicy.MaxAttempts, then terminal Failed.
            var (retryStatus, retryAttempts) = PdfCoverRetryPolicy.NextAfterTransientFailure(pdfDoc.CoverGenerationAttempts);
            pdfDoc.CoverGenerationStatus = retryStatus.ToString();
            pdfDoc.CoverGenerationAttempts = retryAttempts;
            pdfDoc.CoverGenerationError = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
            // #3373 D1/D5-C: tag terminal vs still-retrying so the failed-ratio alert stays diagnostic.
            MeepleAiMetrics.RecordPdfCoverGeneration(retryAttempts >= PdfCoverRetryPolicy.MaxAttempts
                ? MeepleAiMetrics.CoverGenerationOutcomeFailed
                : MeepleAiMetrics.CoverGenerationOutcomeRetrying);
            _logger.LogWarning(ex,
                "[PdfPipeline] Cover extraction threw for PDF {PdfId} — continuing pipeline without cover",
                pdfDoc.Id);
        }
    }

    private async Task<List<DocumentChunkInput>> ChunkTextAsync(
        string fullText,
        PagedTextExtractionResult extractResult,
        Guid documentId,
        Guid? gameId,
        CancellationToken cancellationToken)
    {
        // Issue #3281: heading-aware production when AdvancedChunkingService is available.
        if (_advancedChunking != null)
        {
            var hierarchical = await HeadingAwareChunker.BuildAsync(
                extractResult.StructuredElements,
                fullText,
                documentId,
                gameId,
                _advancedChunking,
                cancellationToken,
                // #4782: the pages of a flat document (no structured elements) come from here.
                pageSpans: PageTextJoiner.Join(extractResult.PageChunks).Spans,
                documentPageCount: extractResult.TotalPages).ConfigureAwait(false);
            return HeadingAwareChunkAdapter.ToChunkInputs(hierarchical);
        }

        // Fallback: flat production (pre-Slice-D behaviour) when the chunker is unavailable.
        var chunks = _chunkingService.PrepareForEmbedding(fullText, ChunkSize, ChunkOverlap)
            ?.Where(c => c != null && !string.IsNullOrWhiteSpace(c.Text))
            .ToList()
            ?? [];

        // Fallback: page-by-page chunking if whole-text chunking produced nothing
        if (chunks.Count == 0)
        {
            foreach (var pageChunk in extractResult.PageChunks.Where(pc => !pc.IsEmpty))
            {
                var pageTextChunks = _chunkingService.ChunkText(pageChunk.Text, ChunkSize, ChunkOverlap);

                foreach (var textChunk in pageTextChunks.Where(t => !string.IsNullOrWhiteSpace(t.Text)))
                {
                    chunks.Add(new DocumentChunkInput
                    {
                        Text = textChunk.Text,
                        Page = pageChunk.PageNumber,
                        CharStart = textChunk.CharStart,
                        CharEnd = textChunk.CharEnd
                    });
                }
            }
        }

        return chunks.Where(c => c != null && !string.IsNullOrWhiteSpace(c.Text)).ToList();
    }

    /// <summary>
    /// #3585 — records forward progress on the active processing job for this PDF, so
    /// <c>ProcessingQueueMonitorService</c> measures INACTIVITY rather than total elapsed time.
    /// <para>
    /// Written with <c>ExecuteUpdateAsync</c> on purpose: it is a direct UPDATE that bypasses the
    /// change tracker, so a heartbeat can never flush unrelated pending pipeline state mid-ingest.
    /// Best-effort — a failed heartbeat must never abort an otherwise healthy ingest (and the
    /// InMemory provider used by some tests does not support ExecuteUpdate at all).
    /// </para>
    /// </summary>
    private async Task ReportProgressAsync(Guid pdfDocumentId, CancellationToken cancellationToken)
    {
        try
        {
            var now = _timeProvider.GetUtcNow();
            await _db.Set<Api.Infrastructure.Entities.DocumentProcessing.ProcessingJobEntity>()
                .Where(j => j.PdfDocumentId == pdfDocumentId && j.Status == "Processing")
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.LastProgressAt, now), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex,
                "[PdfPipeline] progress heartbeat failed for PDF {PdfId} (non-fatal)", pdfDocumentId);
        }
    }

    private async Task<List<float[]>> GenerateEmbeddingsAsync(
        PdfDocumentEntity pdfDoc,
        List<DocumentChunkInput> chunks,
        CancellationToken cancellationToken)
    {
        var allEmbeddings = new List<float[]>();
        var batchCount = (int)Math.Ceiling((double)chunks.Count / EmbeddingBatchSize);

        for (var batchIndex = 0; batchIndex < batchCount; batchIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var skip = batchIndex * EmbeddingBatchSize;
            var batchTexts = chunks.Skip(skip).Take(EmbeddingBatchSize)
                .Select(c => HeadingAwareChunkAdapter.CapForEmbedding(c.Text))
                .ToList();

            _logger.LogInformation("[PdfPipeline] Embedding batch {Current}/{Total} ({Count} texts)",
                batchIndex + 1, batchCount, batchTexts.Count);

            EmbeddingResult batchResult;
            try
            {
                batchResult = await _embeddingService
                    .GenerateEmbeddingsAsync(batchTexts, cancellationToken)
                    .ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Rethrown as the embedding failure it is
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // An unreachable service throws instead of returning a failed result: same failure.
                throw new PdfEmbeddingFailedException($"Embedding batch {batchIndex + 1}/{batchCount} failed: {ex.Message}", ex);
            }
#pragma warning restore CA1031

            if (!batchResult.Success)
            {
                throw new PdfEmbeddingFailedException(
                    $"Embedding batch {batchIndex + 1}/{batchCount} failed: {batchResult.ErrorMessage}");
            }

            if (batchResult.Embeddings == null || batchResult.Embeddings.Count != batchTexts.Count)
            {
                throw new PdfEmbeddingFailedException(
                    $"Embedding batch {batchIndex + 1} returned {batchResult.Embeddings?.Count ?? 0} vectors for {batchTexts.Count} texts");
            }

            // Validate vectors
            foreach (var embedding in batchResult.Embeddings)
            {
                if (embedding == null || embedding.Length == 0
                    || Array.Exists(embedding, v => float.IsNaN(v) || float.IsInfinity(v)))
                {
                    throw new PdfEmbeddingFailedException(
                        $"Invalid embedding vector detected in batch {batchIndex + 1}");
                }
            }

            allEmbeddings.AddRange(batchResult.Embeddings);

            // #3585: embedding is the long phase — a large rulebook runs >100 batches — and it is
            // where the stuck-job monitor used to kill a healthy ingest. Report progress after every
            // completed batch so "inactive" and "slow" stay distinguishable.
            await ReportProgressAsync(pdfDoc.Id, cancellationToken).ConfigureAwait(false);
        }

        if (allEmbeddings.Count != chunks.Count)
        {
            throw new PdfEmbeddingFailedException(
                $"Total embeddings {allEmbeddings.Count} != total chunks {chunks.Count}");
        }

        return allEmbeddings;
    }

    private async Task IndexInVectorStoreAsync(
        PdfDocumentEntity pdfDoc,
        List<(DocumentChunkInput chunk, string lang, bool isTranslation)> translatedChunks,
        List<DocumentChunkInput> chunkInputs,
        List<float[]> embeddings,
        CancellationToken cancellationToken)
    {
        var chunkCount = translatedChunks.Count;

        // VectorDocument create/update + domain event publication now centralised
        // in IPdfIndexingPipeline (#2244 / epic #2242). The pipeline handles the
        // DbUpdateConcurrencyException internally with the same "Quartz must see
        // success" semantics this path needs.
        //
        // #4609: two steps, not one. The row has to exist first so the pgvector rows can point at it, but
        // only as "processing"; IndexAsync, which writes "completed" and publishes
        // VectorDocumentIndexedEvent (that raises shared_games.has_knowledge_base), runs LAST, after the
        // embeddings are saved. Called first, a failure while saving them left a "completed" document with
        // no vector rows and a game claiming a knowledge base.
        var language = string.IsNullOrWhiteSpace(pdfDoc.Language) ? "en" : pdfDoc.Language;
        var totalCharacters = pdfDoc.ExtractedText?.Length ?? 0;

        // Built (and classified) here, before anything is opened: the role classifier may be a network call, and
        // neither the transaction below nor a retry of it should wait for, or repeat, one.
        var textChunks = await BuildTextChunksAsync(pdfDoc, chunkInputs, cancellationToken).ConfigureAwait(false);

        await _indexingPipeline.BeginIndexingAsync(
            pdfDocumentId: pdfDoc.Id,
            gameId: pdfDoc.SharedGameId,
            sharedGameId: pdfDoc.SharedGameId,
            chunkCount: chunkCount,
            totalCharacters: totalCharacters,
            language: language,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        // Re-read the (now persisted) entity so the pgvector block below has
        // its Id — the pipeline owns the SaveChanges, but the rest of this
        // method still needs the tracked row to delete stale embeddings.
        var vectorDoc = await _db.VectorDocuments
            .AsTracking()
            .FirstOrDefaultAsync(v => v.PdfDocumentId == pdfDoc.Id, cancellationToken)
            .ConfigureAwait(false);

        await SaveChunksAndReplaceEmbeddingsAsync(pdfDoc, textChunks, translatedChunks, embeddings, vectorDoc, cancellationToken)
            .ConfigureAwait(false);

        if (vectorDoc is null)
        {
            // Pipeline swallowed a DbUpdateConcurrencyException and the row was never
            // written — Quartz must still see job success, so we cannot rethrow. But
            // silently skipping pgvector indexing here means the PDF is "Ready" with
            // no embeddings until something forces a re-index. Surface the loss so
            // ops can detect it: increment the same Category-B counter the pipeline
            // itself uses, then log a WARN with the PDF id. The companion follow-up
            // (issue tracked in #2248 Sub #6) wires a dedicated Prometheus gauge
            // meepleai_pdf_indexed_no_kb_flag_total — this counter feeds into the
            // same dashboard.
            MeepleAiMetrics.RecordPdfConcurrencyConflict(
                nameof(PdfProcessingPipelineService),
                MeepleAiMetrics.PdfConcurrencyCategories.B);
            _logger.LogWarning(
                "PdfPipeline: VectorDocument row for PDF {PdfId} missing after BeginIndexingAsync — pipeline swallowed a concurrency conflict, pgvector embeddings skipped. PDF will need re-index.",
                pdfDoc.Id);
            return;
        }

        // #4609: LAST. Every path of SaveChunksAndReplaceEmbeddingsAsync that returns normally (including the ones
        // that skip the pgvector step because there is no vector store or no game) still completes the document, as
        // when IndexAsync came first; only a failure while saving leaves it in "processing".
        await _indexingPipeline.IndexAsync(
            pdfDocumentId: pdfDoc.Id,
            gameId: pdfDoc.SharedGameId,
            sharedGameId: pdfDoc.SharedGameId,
            chunkCount: chunkCount,
            totalCharacters: totalCharacters,
            language: language,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// #4660: replaces the text chunks of the PDF and the embeddings of its vector document in ONE transaction.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The embeddings carry <c>source_chunk_id</c> and <c>role_tags</c> of the text chunk they come from, and the
    /// chunks of a re-processed PDF get new ids. Written one after the other, a failure of the second write (the
    /// COPY) left the OLD embeddings — the only ones the index has, since the replacement keeps them when it fails —
    /// pointing at chunks the first write had already deleted. In one transaction a failure leaves the previous
    /// chunks and the previous embeddings, which still agree; and so does an exception from the chunk save.
    /// </para>
    /// <para>
    /// The delegate may run more than once: the context retries transient failures
    /// (<c>EnableRetryOnFailure</c>), which is why the unit of work owns the transaction, never this code. Hence
    /// the chunk entities of an earlier attempt are forgotten first, and everything that is slow or not repeatable
    /// (the classification, the embeddings, the DDL that makes sure the table exists) is done before.
    /// </para>
    /// <para>
    /// <paramref name="vectorDoc"/> is null when the row is not there when it is read back after
    /// <c>BeginIndexingAsync</c> (deleted in between): the chunks are still saved (keyword search reads them), and
    /// there are no embeddings to keep in step with. A conflict that <c>BeginIndexingAsync</c> swallowed does not
    /// make it null — the tracker still returns the row, unsaved — and the first save below sends it again and
    /// throws the conflict, which leaves through the unit of work.
    /// </para>
    /// <para>
    /// A failure rolls the database back, not the tracker: the catch below drops what the failed attempt left in it
    /// (the chunks of this run, saved or not, and anything else unsaved) before the exception goes on. The context is
    /// shared with the Quartz job, which saves its own failure through it right after, and a leftover insert or
    /// delete would fail that save too.
    /// </para>
    /// </remarks>
    private async Task SaveChunksAndReplaceEmbeddingsAsync(
        PdfDocumentEntity pdfDoc,
        List<TextChunkEntity> textChunks,
        List<(DocumentChunkInput chunk, string lang, bool isTranslation)> translatedChunks,
        List<float[]> embeddings,
        VectorDocumentEntity? vectorDoc,
        CancellationToken cancellationToken)
    {
        // Index embeddings in pgvector for semantic search
        IVectorStoreAdapter? vectorStore = null;
        List<KbEntities.Embedding>? replacement = null;
        var gameId = pdfDoc.PrivateGameId ?? pdfDoc.SharedGameId ?? Guid.Empty;
        if (vectorDoc is not null && _vectorStore != null && embeddings.Count == translatedChunks.Count)
        {
            // GameId resolution: same strategy as IndexPdfCommandHandler.effectiveGameId
            if (gameId == Guid.Empty)
            {
                _logger.LogWarning(
                    "[PdfPipeline] No GameId for PDF {PdfId}, skipping pgvector indexing",
                    pdfDoc.Id);
            }
            else
            {
                // Ensure pgvector table + HNSW index exist (idempotent). Outside the transaction: it is DDL, and
                // inside it the locks it takes would be held until the commit.
                var dimension = embeddings[0].Length;
                await _vectorStore.EnsureCollectionExistsAsync(gameId, dimension, cancellationToken)
                    .ConfigureAwait(false);

                vectorStore = _vectorStore;
                replacement = BuildEmbeddings(vectorDoc, textChunks, translatedChunks, embeddings);
            }
        }

        // #3636: ExecuteInTransactionAsync, not BeginTransactionAsync: under the retrying execution strategy a
        // transaction opened directly throws.
        try
        {
            await _unitOfWork.ExecuteInTransactionAsync(async ct =>
            {
                ForgetTrackedTextChunks();
                await ReplaceTextChunksAsync(pdfDoc, textChunks, ct).ConfigureAwait(false);

                if (vectorStore is not null && replacement is not null && vectorDoc is not null)
                {
                    // #4660: replaces the embeddings this document already had (re-processing) with the new ones.
                    // The adapter joins the transaction that is open on the context, so the DELETE and the COPY
                    // follow the outcome of the unit of work, and with them the chunks above.
                    await vectorStore.ReplaceByVectorDocumentIdAsync(vectorDoc.Id, replacement, ct).ConfigureAwait(false);
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Whatever the failure (a cancellation included: the job saves its own state through this context right
            // after): the transaction took the database back, not the tracker.
            ForgetTrackedTextChunks();
            DiscardUnsavedChanges();
            throw;
        }

        if (replacement is not null)
        {
            _logger.LogInformation(
                "[PdfPipeline] Indexed {Count} embeddings in pgvector for PDF {PdfId} (gameId={GameId})",
                replacement.Count, pdfDoc.Id, gameId);
        }
    }

    /// <summary>
    /// The pgvector rows of a run. <c>role_tags</c> and <c>source_chunk_id</c> are denormalized from the text chunk at
    /// the same position (<c>ChunkIndex</c>): both lists are built from the same <c>translatedChunks</c>, so the
    /// join is by index and cannot miss, and the semantic search can apply the role-match boost (#1391) without
    /// joining the parent table.
    /// </summary>
    private List<KbEntities.Embedding> BuildEmbeddings(
        VectorDocumentEntity vectorDoc,
        List<TextChunkEntity> textChunks,
        List<(DocumentChunkInput chunk, string lang, bool isTranslation)> translatedChunks,
        List<float[]> embeddings)
    {
        var modelName = _embeddingService.GetModelName();
        return translatedChunks.Select((item, i) => new KbEntities.Embedding(
            id: Guid.NewGuid(),
            vectorDocumentId: vectorDoc.Id,
            textContent: item.chunk.Text,
            vector: new KbValueObjects.Vector(embeddings[i]),
            model: modelName,
            chunkIndex: i,
            pageNumber: Math.Max(1, item.chunk.Page),
            language: item.lang,
            sourceChunkId: textChunks[i].Id,
            isTranslation: item.isTranslation,
            roleTags: (int)textChunks[i].RoleTags)).ToList();
    }

    /// <summary>
    /// #5477 (ADR-101 §12): the game RAPTOR and Graph RAG may work on for <paramref name="pdf"/>, or why they may not.
    /// Both send the PDF's text to the model through the gateway, which picks an external provider, so only a public
    /// PDF goes to them, as for the translation, with the visibility read with the claim. Their tables
    /// (<c>raptor_summaries</c>, <c>game_entity_relations</c>) point to <c>shared_games</c>, so the PDF must also be on
    /// a catalog game: a private game's summaries and relations cannot be saved, and its text would leave for nothing.
    /// </summary>
    private static (Guid? GameId, string? NotEnhancedBecause) EnhancementGame(PdfDocumentEntity pdf)
    {
        if (!pdf.IsPublic)
        {
            return (null, "it is not public");
        }

        if (pdf.PrivateGameId is not null)
        {
            return (null, "it belongs to a private game");
        }

        return pdf.SharedGameId is { } sharedGameId
            ? (sharedGameId, null)
            : (null, "it has no catalog game");
    }

    private async Task<List<TextChunkEntity>> BuildTextChunksAsync(
        PdfDocumentEntity pdfDoc,
        List<DocumentChunkInput> chunks,
        CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        // #4244: text_chunks.GameId is an FK to shared_games, so it only ever carries the shared
        // game; a private game goes in its own column.
        var textChunkEntities = chunks
            .Select((chunk, index) => new TextChunkEntity
            {
                Id = chunk.Id == Guid.Empty ? Guid.NewGuid() : chunk.Id,
                GameId = pdfDoc.SharedGameId,
                SharedGameId = pdfDoc.SharedGameId,
                PrivateGameId = pdfDoc.PrivateGameId,
                PdfDocumentId = pdfDoc.Id,
                Content = chunk.Text,
                ChunkIndex = index,
                PageNumber = ChunkPage.ForStorage(chunk.Page),
                CharacterCount = chunk.Text.Length,
                CreatedAt = now,
                // Issue #730: persist chunk hierarchy fields from chunking pipeline
                Heading = chunk.Heading,
                Level = chunk.Level,
                ParentChunkId = chunk.ParentChunkId,
                ElementType = chunk.ElementType,
                // SP-A (#3405): persist char offsets for citation grounding
                CharStart = chunk.CharStart,
                CharEnd = chunk.CharEnd,
                // SP-B (#3406): persist the normalized region for citation grounding
                BoundingBoxesJson = ChunkBoundingBoxJson.Serialize(chunk.BBox, chunk.Page)
            })
            .ToList();

        // Phase D4: classify chunks by GameBookRole (Tutorial/RulesReference/Narrative/etc.)
        // before persistence so the role_tags column is populated on insert.
        // #5477: the model only for a public PDF's chunks (ADR-101 §12).
        await TextChunkRoleClassifier.AssignRoleTagsAsync(
            _roleClassifier, textChunkEntities, chunks, pdfDoc.IsPublic, _logger, cancellationToken)
            .ConfigureAwait(false);

        return textChunkEntities;
    }

    /// <summary>
    /// An earlier attempt of the transaction may have left the chunks in the tracker: the new ones <c>Added</c> and the
    /// old ones <c>Deleted</c> when its save failed, or the new ones <c>Unchanged</c> when the save went through and the
    /// transaction was rolled back after. None of that is true of the database, so the attempt that runs again starts
    /// from a tracker without them: it deletes the old chunks it reads now and inserts the new ones, whatever state
    /// they were left in.
    /// <para>
    /// Measured (#4660): in the two retries the tests reproduce (a failed chunk save; a failure after the
    /// replacement) EF copes with the leftovers on its own — re-reading the old chunks next to their <c>Deleted</c>
    /// entries raises no identity conflict, and <c>AddRange</c> turns <c>Unchanged</c> entries back into inserts. The
    /// call at the head of the delegate is therefore not proved by a test; the one in the catch is.
    /// </para>
    /// </summary>
    private void ForgetTrackedTextChunks()
    {
        foreach (var entry in _db.ChangeTracker.Entries<TextChunkEntity>().ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    private async Task ReplaceTextChunksAsync(
        PdfDocumentEntity pdfDoc,
        List<TextChunkEntity> textChunks,
        CancellationToken cancellationToken)
    {
        // Delete existing chunks for re-processing
        var existingChunks = await _db.TextChunks
            .Where(tc => tc.PdfDocumentId == pdfDoc.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (existingChunks.Count > 0)
        {
            _db.TextChunks.RemoveRange(existingChunks);
        }

        _db.TextChunks.AddRange(textChunks);

        // A DbUpdateConcurrencyException is NOT handled here: it leaves through the unit of work, which rolls the
        // transaction back, and ProcessAsync answers it with AbortedConcurrency (nothing of this run was written).
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("[PdfPipeline] Saved {Count} text chunks for hybrid search (PDF {PdfId})",
            textChunks.Count, pdfDoc.Id);
    }

    private async Task SaveRaptorSummariesAsync(
        Guid pdfDocumentId, Guid gameId,
        List<RaptorSummaryNode> summaries,
        CancellationToken ct)
    {
        foreach (var summary in summaries)
        {
            var entity = new RaptorSummaryEntity
            {
                Id = Guid.NewGuid(),
                PdfDocumentId = pdfDocumentId,
                GameId = gameId,
                TreeLevel = summary.TreeLevel,
                ClusterIndex = summary.ClusterIndex,
                SummaryText = summary.SummaryText,
                SourceChunkCount = summary.SourceChunkCount,
                CreatedAt = DateTime.UtcNow
            };
            _db.RaptorSummaries.Add(entity);
        }
        try
        {
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            MeepleAiMetrics.RecordPdfConcurrencyConflict(
                nameof(PdfProcessingPipelineService),
                MeepleAiMetrics.PdfConcurrencyCategories.B);
            _logger.LogWarning(ex,
                "Concurrency conflict on RaptorSummaries for PDF {PdfId} in {Handler} (Category B) — admin mutation wins, pipeline will re-read on next tick",
                pdfDocumentId, nameof(PdfProcessingPipelineService));
        }
    }

    /// <summary>
    /// Drops what a failed save left unsaved in the change tracker, except the rows of the Quartz job that owns this
    /// run: added entities are detached, modified ones go back to the values they last had in the database (loaded or
    /// saved), deleted ones are kept (their rows stay in the database).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Not <c>ChangeTracker.Clear()</c> (as the upload path does, #4395): <c>PdfProcessingQuartzJob</c> shares this
    /// context and saves the failure of its job and steps through the entities it tracks, after the pipeline
    /// returns. Cleared, that save would be a no-op and the job would stay in Processing, holding a worker slot.
    /// </para>
    /// <para>
    /// No database access, on purpose: the database may be what failed, and a reload would also refresh the
    /// concurrency token (xmin) of a row someone else has since changed, so the write that follows would overwrite
    /// that change instead of losing to it (the "admin mutation wins" rule of the Category B handlers).
    /// </para>
    /// </remarks>
    private void DiscardUnsavedChanges()
    {
#pragma warning disable CA1031 // Failure handlers call this: it must not throw (Entries() runs DetectChanges)
        try
        {
            var entries = _db.ChangeTracker.Entries()
                .Where(e => e.State != EntityState.Unchanged
                    && e.State != EntityState.Detached
                    && e.Entity is not (Api.Infrastructure.Entities.DocumentProcessing.ProcessingJobEntity
                        or Api.Infrastructure.Entities.DocumentProcessing.ProcessingStepEntity))
                .ToList();

            foreach (var entry in entries)
            {
                switch (entry.State)
                {
                    case EntityState.Added:
                        entry.State = EntityState.Detached;
                        break;
                    case EntityState.Modified:
                    case EntityState.Deleted:
                        // Unchanged again: for a Modified entity EF restores the values it last had in the database
                        // (the contract test EfCore_AModifiedEntityPutBackToUnchanged_HasItsLastSavedValues guards it).
                        entry.State = EntityState.Unchanged;
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[PdfPipeline] Could not discard the unsaved changes left by a failed save");
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// Detaches Added/Modified entities of a given type from the change tracker.
    /// Used in catch blocks of the optional, non-blocking enhancement steps so a
    /// failed SaveChangesAsync does not poison subsequent saves with the same
    /// unflushed entities (and thus the same error).
    /// </summary>
    private void DetachUnsavedChanges<TEntity>() where TEntity : class
    {
        var entries = _db.ChangeTracker.Entries<TEntity>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified)
            .ToList();
        foreach (var entry in entries)
        {
            entry.State = EntityState.Detached;
        }
    }

    /// <summary>
    /// Issue #1831 Gap B (audit 2026-06-02): load PDF bytes con priorità blob storage
    /// (R2/S3 in prod) → filesystem fallback (dev senza bucket). Stesso pattern usato da
    /// <see cref="ExtractTextAsync"/> ma materializzato in byte[] perché
    /// <see cref="IPdfCoverExtractor.ExtractAsync"/> richiede un byte array (Docnet API).
    /// </summary>
    private async Task<byte[]> LoadPdfBytesAsync(
        Guid pdfDocumentId,
        string filePath,
        CancellationToken cancellationToken)
    {
        // Issue #2671 + #3846: neither the fileId nor the resourceKey can be reconstructed from the
        // pdfId — both are recorded in FilePath. See ExtractTextAsync for the full rationale. The ??
        // fallbacks preserve legacy behaviour for records with an empty/unparsable FilePath.
        var (fileId, resourceKey) = PdfStorageKey.Locate(pdfDocumentId, filePath);
        var stream = await _blobStorageService
            .RetrieveAsync(fileId, BlobCategory.Pdf, resourceKey, cancellationToken)
            .ConfigureAwait(false);

        if (stream is null)
        {
            // Fallback al filesystem locale per dev senza bucket (parity con ExtractTextAsync).
            if (!File.Exists(filePath))
            {
                throw new PdfStorageObjectMissingException(fileId, resourceKey, filePath);
            }
            stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        await using (stream.ConfigureAwait(false))
        {
            using var memoryStream = new MemoryStream();
            await stream.CopyToAsync(memoryStream, cancellationToken).ConfigureAwait(false);
            return memoryStream.ToArray();
        }
    }

    /// <summary>
    /// #4442: records the stage the document was in when it failed, as the upload path already does
    /// (<c>UploadPdfCommandHandler</c>). Informational: the admin KB document shows it; retries do not
    /// resume from it.
    /// </summary>
    private static void RecordFailedAtState(PdfDocumentEntity pdfDoc)
    {
        if (!string.Equals(pdfDoc.ProcessingState, nameof(PdfProcessingState.Failed), StringComparison.Ordinal))
        {
            pdfDoc.FailedAtState = pdfDoc.ProcessingState;
        }
    }

    private async Task MarkFailedAsync(PdfDocumentEntity pdfDoc, string errorMessage, ErrorCategory? category = null)
    {
        RecordFailedAtState(pdfDoc);
        // Issue #4215: Use Failed state
        pdfDoc.ProcessingState = nameof(PdfProcessingState.Failed);
        pdfDoc.ProcessingError = errorMessage;
        // #4437: a null category is retried by RetryFailedPdfsJob; the callers that know the failure is permanent say so.
        if (category is not null)
        {
            pdfDoc.ErrorCategory = category.Value.ToString();
        }
        pdfDoc.ProcessedAt = _timeProvider.GetUtcNow().UtcDateTime;
        try
        {
            await _db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            MeepleAiMetrics.RecordPdfConcurrencyConflict(
                nameof(PdfProcessingPipelineService),
                MeepleAiMetrics.PdfConcurrencyCategories.B);
            _logger.LogWarning(ex,
                "Concurrency conflict on PdfDocument {PdfId} in {Handler} (Category B) — admin mutation wins, pipeline will re-read on next tick",
                pdfDoc.Id, nameof(PdfProcessingPipelineService));
            // CRITICAL: do not throw — Quartz must see job as successful
        }
    }

    /// <summary>
    /// Best-effort attempt to mark a PDF as failed. Used in catch blocks where
    /// the original DbContext may be in a bad state.
    /// </summary>
    /// <param name="pdfDocumentId">The PDF document to mark as failed.</param>
    /// <param name="errorMessage">
    /// Persisted (truncated to 500 chars) as ProcessingError. #4660: a fixed text (<see cref="PdfFailureText"/>),
    /// never an exception message: that column is served to users by pdf-status.
    /// </param>
    /// <param name="category">
    /// #3589: when provided, persisted as PdfDocument.ErrorCategory so RetryFailedPdfsJob can
    /// exclude permanent failures from automatic retry. Omitted (null) preserves the
    /// pre-#3589 behavior of leaving ErrorCategory untouched (NULL — treated as retriable).
    /// </param>
    private async Task TryMarkFailedAsync(Guid pdfDocumentId, string errorMessage, ErrorCategory? category = null)
    {
        // Whatever failed may have left unsaved changes in the tracker: the vector document that IndexAsync already set
        // to "completed" in memory before its save failed (#4609), the text chunks of a failed chunk save, or the PDF
        // itself left Modified (or Ready) by a failed save of its own (#4660). The save below flushes the whole
        // context, so without this it would write the "completed" next to the failed PDF, or fail again on the same
        // chunks and never mark the PDF Failed, or skip the PDF because the tracker still says Ready.
        DiscardUnsavedChanges();

        try
        {
            // #3882: .AsTracking() richiesto — il default del DbContext e' NoTracking (PERF-06),
            // quindi senza di esso questa lettura e' DETACHED: le mutazioni sotto non raggiungono
            // il change tracker e SaveChangesAsync non scrive, e non solleva.
            var pdfDoc = await _db.PdfDocuments
                .AsTracking()
                .FirstOrDefaultAsync(p => p.Id == pdfDocumentId, CancellationToken.None)
                .ConfigureAwait(false);

            if (pdfDoc != null
                && !string.Equals(pdfDoc.ProcessingState, nameof(PdfProcessingState.Ready), StringComparison.Ordinal))
            {
                RecordFailedAtState(pdfDoc);
                // Issue #4215: Use Failed state
                pdfDoc.ProcessingState = nameof(PdfProcessingState.Failed);
                pdfDoc.ProcessingError = errorMessage.Length > 500
                    ? errorMessage[..500]
                    : errorMessage;
                pdfDoc.ProcessedAt = _timeProvider.GetUtcNow().UtcDateTime;
                if (category.HasValue)
                {
                    pdfDoc.ErrorCategory = category.Value.ToString();
                }
                await _db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (DbUpdateConcurrencyException ex)
        {
            MeepleAiMetrics.RecordPdfConcurrencyConflict(
                nameof(PdfProcessingPipelineService),
                MeepleAiMetrics.PdfConcurrencyCategories.B);
            _logger.LogWarning(ex,
                "Concurrency conflict on PdfDocument {PdfId} in {Handler} (Category B) — admin mutation wins, pipeline will re-read on next tick",
                pdfDocumentId, nameof(PdfProcessingPipelineService));

            // The PDF stays Modified with the old concurrency token: PdfProcessingQuartzJob shares this context and
            // saves the failure of its job through it right after, so the same stale row would fail that save too and
            // leave the job in Processing. Admin wins: drop our write.
            DiscardUnsavedChanges();
        }
#pragma warning disable CA1031 // Best-effort error marking must not throw
        catch (Exception ex)
        {
            _logger.LogError(ex, "[PdfPipeline] Failed to mark PDF {PdfId} as failed", pdfDocumentId);

            // Same reason: do not leave our unsaved write in the tracker for the job's own save to trip on.
            DiscardUnsavedChanges();
        }
#pragma warning restore CA1031

        // #4609 follow-up: the PDF failed, so its vector document (created "processing" by BeginIndexingAsync)
        // must not stay in flight. A PDF that failed before the indexing phase has none: a no-op. The text is the
        // category, not the exception message: this column is served to users by pdf-status.
        await _indexingPipeline.MarkIndexingFailedAsync(
            pdfDocumentId, PdfFailureText.For(category ?? ErrorCategory.Unknown), CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// Issue #2947 test seam: exposes <see cref="ExtractCoverImageAsync"/> to the
    /// unit-test assembly (InternalsVisibleTo Api.Tests) so the deterministic
    /// cover-key behaviour can be asserted directly without driving the full
    /// ProcessAsync pipeline.
    /// </summary>
    internal Task InvokeExtractCoverImageForTestAsync(
        PdfDocumentEntity pdfDoc, string filePath, CancellationToken cancellationToken)
        => ExtractCoverImageAsync(pdfDoc, filePath, cancellationToken);
}
