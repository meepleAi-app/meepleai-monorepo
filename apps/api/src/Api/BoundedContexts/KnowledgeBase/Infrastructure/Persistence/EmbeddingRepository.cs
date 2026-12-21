using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.Infrastructure;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Api.SharedKernel.Domain.ValueObjects;

namespace Api.BoundedContexts.KnowledgeBase.Infrastructure.Persistence;

/// <summary>
/// EF Core implementation of IEmbeddingRepository.
/// Embeddings are stored in PostgreSQL via pgvector (IVectorStoreAdapter → PgVectorStoreAdapter).
/// </summary>
internal class EmbeddingRepository : RepositoryBase, IEmbeddingRepository
{
    private readonly IVectorStoreAdapter _vectorStore;

    public EmbeddingRepository(
        MeepleAiDbContext dbContext,
        IDomainEventCollector eventCollector,
        IVectorStoreAdapter vectorStore)
        : base(dbContext, eventCollector)
    {
        _vectorStore = vectorStore ?? throw new ArgumentNullException(nameof(vectorStore));
    }

    public async Task<Embedding?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        // Direct lookup by embedding ID is not used — pgvector search is vector-based
        // Return null; callers rely on SearchByVectorAsync for retrieval
        return await Task.FromResult<Embedding?>(null).ConfigureAwait(false);
    }

    public async Task<List<Embedding>> GetByVectorDocumentIdAsync(
        Guid vectorDocumentId,
        CancellationToken cancellationToken = default)
    {
        // Filtering embeddings by VectorDocument ID is not exposed via IVectorStoreAdapter
        // Use SearchByVectorAsync for actual retrieval
        return await Task.FromResult(new List<Embedding>()).ConfigureAwait(false);
    }

    public async Task<List<Embedding>> GetByGameIdAsync(
        Guid gameId,
        CancellationToken cancellationToken = default)
    {
        // Bulk retrieval by gameId is not exposed via IVectorStoreAdapter
        // Use SearchByVectorAsync for similarity-based retrieval
        return await Task.FromResult(new List<Embedding>()).ConfigureAwait(false);
    }

    public async Task<List<Embedding>> SearchByVectorAsync(
        Guid gameId,
        Vector queryVector,
        int topK,
        double minScore,
        PdfViewer viewer,
        IReadOnlyList<Guid>? pdfDocumentIds = null,
        CancellationToken cancellationToken = default)
    {
        // Delegate to pgvector adapter for vector similarity search
        // Issue #2051: pass the document filter (PDF ids, #4243)
        return await _vectorStore.SearchAsync(
            gameId,
            queryVector,
            topK,
            minScore,
            viewer,
            pdfDocumentIds,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<List<Embedding>> SearchByMultipleGameIdsAsync(
        IReadOnlyList<Guid> gameIds,
        Vector queryVector,
        int topK,
        double minScore,
        PdfViewer viewer,
        IReadOnlyList<Guid>? pdfDocumentIds = null,
        CancellationToken cancellationToken = default)
    {
        // Early return: no adapter call when game list is empty (Issue #1661)
        if (gameIds.Count == 0) return new List<Embedding>();

        return await _vectorStore.SearchByMultipleGameIdsAsync(
            gameIds,
            queryVector,
            topK,
            minScore,
            viewer,
            pdfDocumentIds,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task AddBatchAsync(
        List<Embedding> embeddings,
        CancellationToken cancellationToken = default)
    {
        // Delegate to pgvector adapter for batch insertion
        await _vectorStore.IndexBatchAsync(embeddings, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteByVectorDocumentIdAsync(
        Guid vectorDocumentId,
        CancellationToken cancellationToken = default)
    {
        // Delegate to pgvector adapter for deletion
        await _vectorStore.DeleteByVectorDocumentIdAsync(vectorDocumentId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> GetCountByGameIdAsync(
        Guid gameId,
        CancellationToken cancellationToken = default)
    {
        // Query from PostgreSQL VectorDocuments table
        return await DbContext.VectorDocuments
            .Where(vd => vd.GameId == gameId)
            .SumAsync(vd => vd.ChunkCount, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ScoredEmbedding>> SearchByVectorWithScoresAsync(
        Guid gameId,
        Vector queryVector,
        int topK,
        double minScore,
        PdfViewer viewer,
        IReadOnlyList<Guid>? pdfDocumentIds = null,
        CancellationToken cancellationToken = default)
    {
        // Delegate to pgvector adapter for score-returning similarity search.
        // Issue #1653: additive — does not replace SearchByVectorAsync.
        return await _vectorStore.SearchWithScoresAsync(
            gameId,
            queryVector,
            topK,
            minScore,
            viewer,
            pdfDocumentIds,
            cancellationToken).ConfigureAwait(false);
    }
}
