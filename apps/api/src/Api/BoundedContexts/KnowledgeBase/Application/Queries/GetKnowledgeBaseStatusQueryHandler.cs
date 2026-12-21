using System.Text.Json;
using Api.BoundedContexts.DocumentProcessing.Domain.Enums;
using Api.BoundedContexts.KnowledgeBase.Application.DTOs;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Persistence;
using Api.Models;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.KnowledgeBase.Application.Queries;

/// <summary>
/// Handles GetKnowledgeBaseStatusQuery.
/// Queries the most recent PDF for a game and maps its processing state
/// to the EmbeddingStatus enum expected by the frontend RAG readiness indicator.
/// Issue #4065: RAG readiness polling
/// Issue #3664: Private game PDF support — when IsPrivateGame=true, filters by PrivateGameId.
/// #5280: also how many PDFs the caller's answers can read (<c>IndexedDocumentCount</c>) and whether a question would
/// be refused now (<c>ReadinessErrorCode</c>). The chat panel polled the most recent PDF's state every 2 s until it was
/// Completed or Failed, so a PDF that stays in between (the demo seed's rows) kept it polling for as long as it was open.
/// </summary>
internal class GetKnowledgeBaseStatusQueryHandler : IQueryHandler<GetKnowledgeBaseStatusQuery, KnowledgeBaseStatusDto?>
{
    private static readonly JsonSerializerOptions _jsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly MeepleAiDbContext _dbContext;
    private readonly IRagAccessService _ragAccessService;
    private readonly ILogger<GetKnowledgeBaseStatusQueryHandler> _logger;

    public GetKnowledgeBaseStatusQueryHandler(
        MeepleAiDbContext dbContext,
        IRagAccessService ragAccessService,
        ILogger<GetKnowledgeBaseStatusQueryHandler> logger)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _ragAccessService = ragAccessService ?? throw new ArgumentNullException(nameof(ragAccessService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<KnowledgeBaseStatusDto?> Handle(
        GetKnowledgeBaseStatusQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        // Issue #4137: authorize before reading anything. This covers both shapes with
        // one rule set — CanAccessRagAsync rules 1-3 for shared games, rule 4 for the
        // caller's own private game.
        //
        // A denial returns null, which both endpoints map to 404 rather than 403. That
        // is deliberate for a status probe: a 403 would confirm that the id exists and
        // belongs to someone else, which is the thing the caller must not learn.
        var role = Enum.TryParse<UserRole>(query.RequestingUserRole, ignoreCase: true, out var parsedRole)
            ? parsedRole
            : UserRole.User;

        var canAccess = await _ragAccessService
            .CanAccessRagAsync(query.RequestingUserId, query.GameId, role, cancellationToken)
            .ConfigureAwait(false);

        if (!canAccess)
        {
            _logger.LogInformation(
                "KB status denied for user {UserId} on game {GameId} (isPrivate={IsPrivate})",
                query.RequestingUserId, query.GameId, query.IsPrivateGame);
            return null;
        }

        try
        {
            // #4349: la rotta generica riceve anche l'id di un gioco privato — il pannello della
            // chat non sa se il gioco è privato —, e cercando il PDF nel catalogo rispondeva
            // "Pending" per sempre. L'accesso è già deciso sopra, con la regola 4 per il gioco
            // privato del chiamante: qui si sceglie solo dove guardare.
            var isPrivateGame = query.IsPrivateGame
                || await _dbContext.PrivateGames
                    .AsNoTracking()
                    .AnyAsync(g => g.Id == query.GameId, cancellationToken)
                    .ConfigureAwait(false);

            string? gameName;
            if (isPrivateGame)
            {
                // Private games are in PrivateGames table and use .Title
                gameName = await _dbContext.PrivateGames
                    .Where(g => g.Id == query.GameId)
                    .Select(g => g.Title)
                    .FirstOrDefaultAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                // Shared catalog games use .Title
                gameName = await _dbContext.SharedGames
                    .Where(g => g.Id == query.GameId)
                    .Select(g => g.Title)
                    .FirstOrDefaultAsync(cancellationToken)
                    .ConfigureAwait(false);
            }

            // Get the most recent PDF for the game (any processing state)
            var pdf = await _dbContext.PdfDocuments
                .Where(p => isPrivateGame
                    ? p.PrivateGameId == query.GameId
                    : p.SharedGameId == query.GameId)
                .OrderByDescending(p => p.UploadedAt)
                .AsNoTracking()
                .Select(p => new
                {
                    p.Id,
                    p.ProcessingState,
                    p.ProcessingProgressJson,
                    p.ProcessingError,
                })
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

            if (pdf is null)
            {
                // No PDFs yet for this game — return Pending. Nothing is in progress, so a client stops polling.
                return new KnowledgeBaseStatusDto(
                    Status: "Pending",
                    Progress: 0,
                    TotalChunks: 0,
                    ProcessedChunks: 0,
                    ErrorMessage: null,
                    GameName: gameName,
                    IndexedDocumentCount: 0,
                    ReadinessErrorCode: null);
            }

            // Issue #2243 (epic #2242) Block D: fetch the actual ChunkCount for the most-recent
            // PDF so the "Ready" branch can return real totals instead of (0, 0). Indexed chunks
            // live on the VectorDocument row that the ingestion pipeline writes/updates at
            // IndexInVectorStoreAsync; we keep this projection-only and cheap.
            var indexedChunkCount = await _dbContext.VectorDocuments
                .AsNoTracking()
                .Where(v => v.PdfDocumentId == pdf.Id)
                .Select(v => v.ChunkCount)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

            var (status, progress, totalChunks, processedChunks, errorMessage) =
                MapProcessingState(pdf.ProcessingState, pdf.ProcessingProgressJson, pdf.ProcessingError, indexedChunkCount);

            // #5280: what the caller's answers read — the answers' viewer is the caller, no admin override (ADR-101).
            var viewer = PdfViewer.Of(query.RequestingUserId);
            var indexed = KbIndex.IndexedPdfIds(_dbContext);
            var indexedDocumentCount = await _dbContext.PdfDocuments
                .AsNoTracking()
                .Where(p => isPrivateGame
                    ? p.PrivateGameId == query.GameId
                    : p.SharedGameId == query.GameId && p.PrivateGameId == null)
                .Where(PdfVisibility.VisibleTo(viewer))
                .CountAsync(p => indexed.Contains(p.Id), cancellationToken)
                .ConfigureAwait(false);

            // #5280: the rule that refuses or flags a question (AnswerPipeline, AskQuestionQueryHandler), on the PDFs
            // GameDocuments.ReadinessOfGameAsync reads for them: the game's, by SharedGameId, or by PrivateGameId for a
            // private game (the ids do not overlap). Only the columns the rule reads: the panel polls this every 2 s while
            // something is in progress, and a whole row carries the extracted text (review of #5280).
            var documents = (await _dbContext.PdfDocuments
                    .AsNoTracking()
                    .Where(p => p.SharedGameId == query.GameId || p.PrivateGameId == query.GameId)
                    .Select(p => new
                    {
                        p.IsPublic, p.UploadedByUserId, p.ProcessingState, p.IsActiveForRag,
                        HasSearchableIndex = indexed.Contains(p.Id),
                    })
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false))
                .Select(p => new PdfReadinessFacts(
                    p.IsPublic, p.UploadedByUserId, ParseState(p.ProcessingState), p.IsActiveForRag, p.HasSearchableIndex))
                .ToList();
            var readiness = DocumentReadiness.OfFacts(documents, viewer);

            return new KnowledgeBaseStatusDto(
                Status: status,
                Progress: progress,
                TotalChunks: totalChunks,
                ProcessedChunks: processedChunks,
                ErrorMessage: errorMessage,
                GameName: gameName,
                IndexedDocumentCount: indexedDocumentCount,
                ReadinessErrorCode: readiness.ErrorCode);
        }
        // #5315: a fault is not a denial. It used to return null here, which the routes answer 404 like a denial, and the
        // game page reads that 404 as «declare that you own the game». It is logged here with the game and leaves: the
        // global middleware answers 500. A cancelled request leaves untouched and is not logged here; the global
        // middleware has no case for a cancellation, and answers and logs it as it does on every other route.
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Error retrieving knowledge base status for game {GameId}", query.GameId);
            throw;
        }
    }

    /// <summary>
    /// The stored state as the domain reads it (<c>PdfDocumentRepository</c>); a value it does not know counts as still
    /// in progress, which keeps a client waiting rather than telling it the game is ready.
    /// </summary>
    internal static PdfProcessingState ParseState(string? state) =>
        !string.IsNullOrWhiteSpace(state) && Enum.TryParse<PdfProcessingState>(state, ignoreCase: true, out var parsed)
            ? parsed
            : PdfProcessingState.Pending;

    /// <summary>
    /// Maps the 7-state ProcessingState field to the 6-state EmbeddingStatus enum
    /// expected by the frontend knowledge base status schema.
    /// </summary>
    private static (string status, int progress, int totalChunks, int processedChunks, string? errorMessage)
        MapProcessingState(
            string processingState,
            string? processingProgressJson,
            string? processingError,
            int indexedChunkCount)
    {
        // Deserialize stored ProcessingProgress JSON if present
        ProcessingProgress? prog = null;
        if (!string.IsNullOrEmpty(processingProgressJson))
        {
            try
            {
                prog = JsonSerializer.Deserialize<ProcessingProgress>(
                    processingProgressJson,
                    _jsonOptions);
            }
            catch
            {
                // Ignore deserialization errors — fall back to defaults
            }
        }

        // ProcessingState values: Pending, Uploading, Extracting, Chunking, Embedding, Indexing, Ready, Failed
        // EmbeddingStatus values: Pending, Extracting, Chunking, Embedding, Completed, Failed
        return processingState switch
        {
            "Pending" => ("Pending", 0, 0, 0, null),
            "Uploading" => ("Extracting", prog?.PercentComplete ?? 10, 0, 0, null),
            "Extracting" => (
                "Extracting",
                prog?.PercentComplete ?? 25,
                prog?.TotalPages ?? 0,
                prog?.PagesProcessed ?? 0,
                null),
            "Chunking" => (
                "Chunking",
                prog?.PercentComplete ?? 50,
                0,
                0,
                null),
            "Embedding" => (
                "Embedding",
                prog?.PercentComplete ?? 70,
                prog?.TotalPages ?? 0,
                prog?.PagesProcessed ?? 0,
                null),
            "Indexing" => (
                "Embedding",
                prog?.PercentComplete ?? 90,
                0,
                0,
                null),
            // Issue #2243 Block D: real chunk count instead of (0, 0). All chunks are
            // processed by the time we hit Ready, so processed == total.
            "Ready" => ("Completed", 100, indexedChunkCount, indexedChunkCount, null),
            "Failed" => ("Failed", 0, 0, 0, processingError ?? prog?.ErrorMessage ?? "PDF processing failed"),
            _ => ("Pending", 0, 0, 0, null),
        };
    }
}
