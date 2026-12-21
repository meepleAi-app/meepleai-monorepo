using Api.BoundedContexts.Administration.Domain.Entities;
using Api.BoundedContexts.Administration.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Persistence;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Persistence;
using Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.Administration.Application.Services;

/// <summary>
/// Re-embeds the completed vector documents using the current embedding provider (mxbai-embed-large).
/// Used for model migration: e5-large → mxbai-embed-large.
/// Reads text from TextChunks table, generates new embeddings, writes to pgvector.
/// </summary>
/// <remarks>
/// #5331: only a <c>completed</c> index, and its status is left as it is. The search reads only those
/// (<see cref="KbIndex"/>); a failed or processing index gets its embeddings from the
/// pipeline, with the current model, when it is retried or finishes. Completed here, it was searchable without the
/// pipeline (no indexed event, so no catalog KB flag, and its PDF still Failed), and a processing one raced it.
/// </remarks>
internal sealed class VectorReembeddingService
{
    private readonly MeepleAiDbContext _dbContext;
    private readonly IEmbeddingService _embeddingService;
    private readonly IVectorStoreAdapter _vectorStore;
    private readonly IBatchJobRepository _batchJobRepository;
    private readonly ILogger<VectorReembeddingService> _logger;

    public VectorReembeddingService(
        MeepleAiDbContext dbContext,
        IEmbeddingService embeddingService,
        IVectorStoreAdapter vectorStore,
        IBatchJobRepository batchJobRepository,
        ILogger<VectorReembeddingService> logger)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _embeddingService = embeddingService ?? throw new ArgumentNullException(nameof(embeddingService));
        _vectorStore = vectorStore ?? throw new ArgumentNullException(nameof(vectorStore));
        _batchJobRepository = batchJobRepository ?? throw new ArgumentNullException(nameof(batchJobRepository));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Re-embeds the completed vector documents, updating the batch job with progress.
    /// </summary>
    public async Task ExecuteAsync(BatchJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);

        // The completed vector documents (#5331), ordered by game for efficient processing. AsTracking is required:
        // the context defaults to NoTracking (PERF-06), and without it the metadata written at the end of
        // ReembedDocumentAsync (model, dimensions, IndexedAt) was never saved, so every document kept describing the
        // old model.
        var vectorDocs = await _dbContext.Set<VectorDocumentEntity>()
            .AsTracking()
            .Where(vd => vd.IndexingStatus == KbIndex.CompletedStatus)
            .OrderBy(vd => vd.GameId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var notCompleted = await _dbContext.Set<VectorDocumentEntity>()
            .CountAsync(vd => vd.IndexingStatus != KbIndex.CompletedStatus, cancellationToken).ConfigureAwait(false);
        if (notCompleted > 0)
        {
            _logger.LogInformation(
                "Re-embedding leaves out {NotCompleted} vector documents that are not completed: the pipeline embeds them",
                notCompleted);
        }

        if (vectorDocs.Count == 0)
        {
            _logger.LogInformation("No completed vector documents found for re-embedding");
            return;
        }

        _logger.LogInformation(
            "Starting re-embedding of {DocCount} vector documents using {Model}",
            vectorDocs.Count, _embeddingService.GetModelName());

        // Ensure pgvector table exists
        await _vectorStore.EnsureCollectionExistsAsync(
            vectorDocs[0].GameId ?? Guid.Empty,
            _embeddingService.GetEmbeddingDimensions(),
            cancellationToken).ConfigureAwait(false);

        var totalProcessed = 0;
        var totalEmbeddings = 0;
        var leftToThePipeline = 0;
        var errors = new List<string>();

        for (var i = 0; i < vectorDocs.Count; i++)
        {
            var doc = vectorDocs[i];
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var embeddingCount = await ReembedDocumentAsync(doc, cancellationToken).ConfigureAwait(false);
                if (embeddingCount is not { } count)
                {
                    leftToThePipeline++;
                }
                else
                {
                    totalEmbeddings += count;
                    totalProcessed++;

                    _logger.LogInformation(
                        "Re-embedded document {DocId} ({Index}/{Total}): {ChunkCount} embeddings",
                        doc.Id, i + 1, vectorDocs.Count, count);
                }
            }
            catch (Exception ex)
            {
                var errorMsg = $"Document {doc.Id}: {ex.Message}";
                errors.Add(errorMsg);
                _logger.LogError(ex, "Failed to re-embed document {DocId}", doc.Id);

                // #5331: the job repository saves this same context (one scope) right below. An update that failed
                // here (the row was deleted after the last check) would go again with it, and throw out of the batch.
                _dbContext.Entry(doc).State = EntityState.Detached;
            }

            // Update progress
            var progress = (int)((i + 1) * 100.0 / vectorDocs.Count);
            job.UpdateProgress(progress);
            await _batchJobRepository.UpdateAsync(job, cancellationToken).ConfigureAwait(false);
        }

        var summary = $"Re-embedded {totalProcessed}/{vectorDocs.Count} documents, {totalEmbeddings} total embeddings using {_embeddingService.GetModelName()}";
        if (leftToThePipeline > 0)
        {
            summary += $". {leftToThePipeline} left to their pipeline: no longer completed, or their chunks changed";
        }

        if (errors.Count > 0)
        {
            summary += $". {errors.Count} errors.";
        }

        _logger.LogInformation("Re-embedding complete: {Summary}", summary);
    }

    /// <returns>The embeddings written, or <c>null</c> when the document was no longer completed (#5331).</returns>
    private async Task<int?> ReembedDocumentAsync(
        VectorDocumentEntity doc,
        CancellationToken cancellationToken)
    {
        // #5331: the status read when the batch started gets old, and the batch can run for hours. A document that is
        // no longer completed when its turn comes is not paid for.
        if (!await IsStillCompletedAsync(doc, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        // Get text chunks from the TextChunks table (stored during PDF upload)
        var textChunks = await _dbContext.TextChunks
            .Where(tc => tc.PdfDocumentId == doc.PdfDocumentId)
            .OrderBy(tc => tc.ChunkIndex)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        if (textChunks.Count == 0)
        {
            _logger.LogWarning("No text chunks found for document {DocId} (PdfId={PdfId})", doc.Id, doc.PdfDocumentId);
            return 0;
        }

        // Generate ALL the new embeddings first, in batches. The old ones stay where they are until the new set is
        // complete: this used to delete them here, in autocommit, and a failure of the embedding service halfway
        // (or anywhere before the insert) left the document "completed" with no embeddings at all (#4660).
        var texts = textChunks.Select(tc => tc.Content).ToList();
        var embeddings = new List<Embedding>();
        var batchSize = 10; // Sequential Ollama - keep batches small

        for (var i = 0; i < texts.Count; i += batchSize)
        {
            var batch = texts.Skip(i).Take(batchSize).ToList();
            var result = await _embeddingService.GenerateEmbeddingsAsync(batch, cancellationToken).ConfigureAwait(false);

            if (!result.Success || result.Embeddings.Count != batch.Count)
            {
                throw new InvalidOperationException(
                    $"Embedding generation failed for document {doc.Id}: {result.ErrorMessage}");
            }

            for (var j = 0; j < batch.Count; j++)
            {
                var chunkIndex = i + j;
                var textChunk = textChunks[chunkIndex];
                var vector = new Vector(result.Embeddings[j]);

                // Issue #1391: propagate text_chunks.role_tags into the denormalized
                // pgvector_embeddings.role_tags column so semantic-mode searches can
                // apply the role-match boost. SourceChunkId pins the sync invariant.
                embeddings.Add(new Embedding(
                    id: Guid.NewGuid(),
                    vectorDocumentId: doc.Id,
                    textContent: textChunk.Content,
                    vector: vector,
                    model: _embeddingService.GetModelName(),
                    chunkIndex: chunkIndex,
                    pageNumber: Math.Max(1, textChunk.PageNumber ?? 1),
                    sourceChunkId: textChunk.Id,
                    roleTags: (int)textChunk.RoleTags));
            }
        }

        // #5331: and again before the swap, since computing the embeddings takes minutes. A reindex started meanwhile
        // owns the row, and its pipeline writes the embeddings: IndexPdfCommandHandler marks it processing, the queued
        // pipeline leaves it completed and replaces its chunks (new ids) and their embeddings in one transaction. So the
        // chunks read above must still be the document's, all of them and no other, or the swap would put embeddings of
        // chunks that are gone over the pipeline's.
        if (!await IsStillCompletedAsync(doc, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var currentChunkIds = await _dbContext.TextChunks
            .Where(tc => tc.PdfDocumentId == doc.PdfDocumentId)
            .Select(tc => tc.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (!textChunks.Select(tc => tc.Id).ToHashSet().SetEquals(currentChunkIds))
        {
            _logger.LogInformation(
                "The chunks of vector document {DocId} changed while its embeddings were computed: left to its pipeline", doc.Id);
            return null;
        }

        // Swap the old embeddings for the new set in one transaction: if the insert fails the old ones stay (the
        // table only: see IVectorStoreAdapter.ReplaceByVectorDocumentIdAsync). Never empty here: every text chunk
        // yielded an embedding, or the batch loop threw.
        await _vectorStore.ReplaceByVectorDocumentIdAsync(doc.Id, embeddings, cancellationToken).ConfigureAwait(false);

        // Update VectorDocumentEntity metadata. Not the status (#5331: it was completed and stays so) nor the first
        // date (#5324: a re-embedding is not a new KB).
        doc.EmbeddingModel = _embeddingService.GetModelName();
        doc.EmbeddingDimensions = _embeddingService.GetEmbeddingDimensions();
        doc.IndexedAt = DateTime.UtcNow;
        await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return embeddings.Count;
    }

    /// <summary>
    /// Whether the document is still a completed index, read from the database: the change tracker still holds the value
    /// loaded when the batch started. A deleted document is not.
    /// </summary>
    private async Task<bool> IsStillCompletedAsync(VectorDocumentEntity doc, CancellationToken cancellationToken)
    {
        var status = await _dbContext.Set<VectorDocumentEntity>()
            .Where(vd => vd.Id == doc.Id)
            .Select(vd => vd.IndexingStatus)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (string.Equals(status, KbIndex.CompletedStatus, StringComparison.Ordinal))
        {
            return true;
        }

        _logger.LogInformation(
            "Vector document {DocId} is no longer completed ({Status}): left to its pipeline", doc.Id, status ?? "deleted");
        return false;
    }
}
