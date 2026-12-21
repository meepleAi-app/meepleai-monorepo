using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.Infrastructure;
using Api.Infrastructure.Persistence;
using Api.SharedKernel.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Api.BoundedContexts.KnowledgeBase.Infrastructure.Services;

/// <summary>
/// PostgreSQL-backed implementation of ITextChunkSearchService.
/// Uses full-text search (tsvector) for keyword matching and
/// EF Core for adjacent chunk retrieval.
/// </summary>
internal sealed class TextChunkSearchService : ITextChunkSearchService
{
    private readonly MeepleAiDbContext _dbContext;
    private readonly ILogger<TextChunkSearchService> _logger;

    public TextChunkSearchService(
        MeepleAiDbContext dbContext,
        ILogger<TextChunkSearchService> logger)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<List<TextChunkMatch>> FullTextSearchAsync(
        Guid gameId,
        string query,
        int limit,
        PdfViewer viewer,
        CancellationToken ct)
    {
        try
        {
            // Sanitize query for tsquery: replace special chars, join with & for AND search
            var sanitizedQuery = SanitizeForTsQuery(query);
            if (string.IsNullOrWhiteSpace(sanitizedQuery))
                return [];

            // Raw SQL for PostgreSQL full-text search using tsvector
            // #4955: un chunk che ha figli non è un candidato. Con un'estrazione senza titoli è il
            // documento intero, e qui vinceva sempre: plainto_tsquery chiede TUTTE le parole, che il
            // documento intero contiene quasi sempre e un chunk vero raramente, e ts_rank non divide
            // per la lunghezza. Misurato su Ark Nova: primo con 0,9999 contro 0,91 del miglior chunk.
            // Stesso filtro di KeywordSearchService e PgVectorStoreAdapter.
            // #5281: only the chunks of the PDFs the viewer may read (the public ones and theirs), in the WHERE, before
            // the LIMIT. Raw SQL with explicit parameters, so the predicate is the same text every search uses.
            var sql =
                """
                SELECT tc.*
                FROM text_chunks tc
                WHERE (tc."GameId" = @gameId OR tc."SharedGameId" = @gameId)
                  AND tc.search_vector @@ plainto_tsquery('english', @query)
                  AND NOT EXISTS (
                      SELECT 1 FROM text_chunks child
                      WHERE child."ParentChunkId" = tc."Id")
                  AND EXISTS (
                      SELECT 1 FROM pdf_documents pd
                      WHERE pd."Id" = tc."PdfDocumentId" AND
                """
                + PdfVisibility.SqlPredicate("pd")
                + """
                )
                ORDER BY ts_rank(tc.search_vector, plainto_tsquery('english', @query)) DESC
                LIMIT @limit
                """;
            var results = await _dbContext.TextChunks
                .FromSqlRaw(
                    sql,
                    new NpgsqlParameter("gameId", gameId),
                    new NpgsqlParameter("query", sanitizedQuery),
                    new NpgsqlParameter("limit", limit),
                    PdfVisibility.SqlParameter(viewer))
                .AsNoTracking()
                .Select(tc => new TextChunkMatch(
                    tc.PdfDocumentId,
                    tc.Content,
                    tc.ChunkIndex,
                    tc.PageNumber,
                    0f)) // Rank will be assigned during RRF fusion
                .ToListAsync(ct)
                .ConfigureAwait(false);

            _logger.LogDebug("FTS returned {Count} results for game {GameId}", results.Count, gameId);
            return results;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Full-text search failed for game {GameId}, returning empty", gameId);
            return [];
        }
    }

    public async Task<List<TextChunkMatch>> GetAdjacentChunksAsync(
        Guid pdfDocumentId,
        int chunkIndex,
        int radius,
        CancellationToken ct)
    {
        try
        {
            var minIndex = chunkIndex - radius;
            var maxIndex = chunkIndex + radius;

            // #3435 SP4: table chunks are appended PAST the narrative reading-order range
            // (ChunkIndex = maxNarrative + 1), so they are NOT linear-adjacency neighbours. A table
            // SEED has no narrative neighbours (return empty), and a table must never be pulled into a
            // narrative chunk's window as if it were positionally adjacent (it would inject the last
            // narrative chunk — often unrelated tail content — into the grounded answer + citations).
            var window = await _dbContext.TextChunks
                .AsNoTracking()
                .Where(tc => tc.PdfDocumentId == pdfDocumentId
                    && tc.ChunkIndex >= minIndex
                    && tc.ChunkIndex <= maxIndex)
                .Select(tc => new { tc.PdfDocumentId, tc.Content, tc.ChunkIndex, tc.PageNumber, tc.ElementType })
                .ToListAsync(ct)
                .ConfigureAwait(false);

            var seedIsTable = window.Any(c => c.ChunkIndex == chunkIndex
                && string.Equals(c.ElementType, "Table", StringComparison.Ordinal));
            if (seedIsTable)
            {
                return [];
            }

            var results = window
                .Where(c => c.ChunkIndex != chunkIndex // exclude the matched chunk itself
                    && !string.Equals(c.ElementType, "Table", StringComparison.Ordinal))
                .OrderBy(c => c.ChunkIndex)
                .Select(c => new TextChunkMatch(c.PdfDocumentId, c.Content, c.ChunkIndex, c.PageNumber, 0f))
                .ToList();

            return results;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Adjacent chunk retrieval failed for doc {DocId} chunk {ChunkIndex}",
                pdfDocumentId, chunkIndex);
            return [];
        }
    }

    public async Task<List<TextChunkMatch>> SearchRaptorSummariesAsync(
        Guid gameId,
        string query,
        int topK,
        PdfViewer viewer,
        CancellationToken ct)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(query) || topK <= 0)
                return [];

            var queryTerms = query
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(t => t.ToLowerInvariant())
                .Where(t => t.Length > 1)
                .ToArray();

            if (queryTerms.Length == 0)
                return [];

            var summaries = await _dbContext.RaptorSummaries
                .AsNoTracking()
                .Where(s => s.GameId == gameId)
                // #5281: the summary of a PDF the viewer may not read is not theirs to read either.
                .Where(s => PdfVisibility.VisiblePdfIds(_dbContext, viewer).Contains(s.PdfDocumentId))
                .OrderByDescending(s => s.TreeLevel)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            var scored = summaries
                .Select(s =>
                {
                    var lowerText = s.SummaryText.ToLowerInvariant();
                    var matchCount = queryTerms.Count(term => lowerText.Contains(term));
                    var score = queryTerms.Length > 0 ? (float)matchCount / queryTerms.Length : 0f;
                    return new { Summary = s, Score = score };
                })
                .Where(x => x.Score > 0f)
                .OrderByDescending(x => x.Score)
                .ThenByDescending(x => x.Summary.TreeLevel)
                .Take(topK)
                .Select(x => new TextChunkMatch(
                    x.Summary.PdfDocumentId,
                    x.Summary.SummaryText,
                    ChunkIndex: -1, // RAPTOR summaries don't have chunk indices
                    PageNumber: null,
                    x.Score))
                .ToList();

            _logger.LogDebug(
                "RAPTOR summary search returned {Count} results for game {GameId}",
                scored.Count, gameId);

            return scored;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "RAPTOR summary search failed for game {GameId}, returning empty", gameId);
            return [];
        }
    }

    /// <summary>
    /// Sanitizes a user query for safe use with plainto_tsquery.
    /// plainto_tsquery handles most sanitization, but we trim excess whitespace.
    /// </summary>
    private static string SanitizeForTsQuery(string query)
    {
        // plainto_tsquery is safe against injection and handles punctuation
        // Just trim and limit length
        var trimmed = query.Trim();
        return trimmed.Length > 500 ? trimmed[..500] : trimmed;
    }
}
