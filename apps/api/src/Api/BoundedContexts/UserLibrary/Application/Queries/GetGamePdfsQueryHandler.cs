using Api.BoundedContexts.UserLibrary.Application.DTOs;
using Api.BoundedContexts.UserLibrary.Application.Queries;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.UserLibrary.Application.Queries;

/// <summary>
/// Handler for GetGamePdfsQuery.
/// Retrieves all PDFs associated with a game from the pdf_documents table.
/// Issue #3152: Game Detail Split View - PDF selector support
/// Issue #1529: Enriched with <c>ProcessingStatus</c> (FE-friendly badge) and
/// per-PDF <c>ChunkCount</c> (PostgreSQL <c>COUNT(*)</c> grouped on <c>PdfDocumentId</c>).
/// </summary>
internal class GetGamePdfsQueryHandler : IRequestHandler<GetGamePdfsQuery, List<GamePdfDto>>
{
    private readonly MeepleAiDbContext _db;
    private readonly ILogger<GetGamePdfsQueryHandler> _logger;

    public GetGamePdfsQueryHandler(
        MeepleAiDbContext db,
        ILogger<GetGamePdfsQueryHandler> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<List<GamePdfDto>> Handle(
        GetGamePdfsQuery request,
        CancellationToken cancellationToken)
    {
        // request.GameId may be a games.Id, a shared_games.Id, or a private_games.Id.
        //
        // Bug fix (post-PR #267): the previous implementation resolved a SINGLE games row via
        // FirstOrDefault and then filtered pdf_documents.GameId by that one Id. When multiple
        // games rows share the same SharedGameId (e.g. different version/language entries),
        // PDFs uploaded against the other games rows were silently dropped.
        //
        // Fix: query through games.SharedGameId via EXISTS subquery so we catch every PDF whose
        // games row links to the requested shared game, regardless of which games row was picked
        // by the legacy resolver.

        // For private games, verify the requesting user owns the game
        var ownedPrivateGameId = await _db.PrivateGames
            .AsNoTracking()
            .Where(pg => pg.Id == request.GameId && pg.OwnerId == request.UserId)
            .Select(pg => (Guid?)pg.Id)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        var candidates = await _db.PdfDocuments
            .AsNoTracking()
            .Where(p =>
                // Direct shared catalog link (request.GameId == SharedGames.Id)
                p.SharedGameId == request.GameId ||
                // Resolve via games: p.PrivateGameId points to a games row whose SharedGameId == request.GameId
                // (catches PDFs uploaded against any games row linked to the same shared catalog entry)
                _db.SharedGames.Any(g => g.Id == p.PrivateGameId && g.Id == request.GameId) ||
                // Owned private games
                (ownedPrivateGameId != null && p.PrivateGameId == ownedPrivateGameId))
            .OrderByDescending(p => p.UploadedAt)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        // #5281: this list is where the user opens, reads and manages a PDF of the game, so it lists exactly the PDFs they
        // may download (ADR-101 §10): the public ones, their own, all of them when they declared to own the game, and all
        // of them for an admin. It listed every PDF of the catalog game, other users' private uploads included.
        // The ownership is read only when a PDF depends on it: one that is neither public nor the user's.
        var declaredOwnership = !request.RequesterIsAdmin
            && candidates.Exists(p => !PdfVisibility.MayReadTheFile(
                Facts(p), request.UserId, requesterIsAdmin: false, requesterDeclaredOwnership: false))
            && await PdfVisibility.HasDeclaredOwnershipAsync(_db, request.UserId, request.GameId, cancellationToken)
                .ConfigureAwait(false);
        var entities = candidates
            .Where(p => PdfVisibility.MayReadTheFile(Facts(p), request.UserId, request.RequesterIsAdmin, declaredOwnership))
            .ToList();

        // Issue #1529: Bulk-fetch chunk counts grouped by PdfDocumentId so we avoid N+1.
        var pdfIds = entities.Select(p => p.Id).ToList();
        var chunkCountByPdfId = pdfIds.Count == 0
            ? new Dictionary<Guid, int>()
            : await _db.TextChunks
                .AsNoTracking()
                .Where(tc => pdfIds.Contains(tc.PdfDocumentId))
                .GroupBy(tc => tc.PdfDocumentId)
                .Select(g => new { PdfId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.PdfId, x => x.Count, cancellationToken)
                .ConfigureAwait(false);

        var pdfs = entities.Select(p => new GamePdfDto(
            Id: p.Id.ToString(),
            Name: p.FileName.Replace(".pdf", "", StringComparison.OrdinalIgnoreCase),
            PageCount: p.PageCount ?? 0,
            FileSizeBytes: p.FileSizeBytes,
            UploadedAt: p.UploadedAt,
            Source: p.PrivateGameId != null ? "Custom" : "Catalog",
            Language: p.Language,
            ProcessingState: p.ProcessingState,
            ProcessingStatus: MapProcessingStatus(p.ProcessingState),
            ChunkCount: chunkCountByPdfId.TryGetValue(p.Id, out var count) ? count : 0
        )).ToList();

        _logger.LogInformation(
            "Retrieved {Count} PDFs for game {GameId}, user {UserId}",
            pdfs.Count, request.GameId, request.UserId);

        return pdfs;
    }

    private static PdfFileFacts Facts(PdfDocumentEntity pdf) =>
        new(pdf.IsPublic, pdf.UploadedByUserId, pdf.SharedGameId, pdf.PrivateGameId);

    /// <summary>
    /// Issue #1529: Maps the granular 7-state pipeline value (Pending|Uploading|Extracting|
    /// Chunking|Embedding|Indexing|Ready|Failed) to the FE badge contract
    /// (<c>ready|indexing|stale|failed</c>).
    /// <para>
    /// <c>stale</c> is reserved for a future "PDF mtime &gt; last-reindex" detection and is
    /// NOT emitted by this iteration; #1529 explicitly defers staleness checks to a separate
    /// follow-up (would require comparing <c>PdfDocumentEntity.UpdatedAt</c> against
    /// <c>VectorDocument.IndexedAt</c> with a tolerance policy).
    /// </para>
    /// </summary>
    private static string MapProcessingStatus(string? processingState)
    {
        if (string.IsNullOrWhiteSpace(processingState))
            return "indexing";

        return processingState.Trim() switch
        {
            "Ready" => "ready",
            "Failed" => "failed",
            // Pending | Uploading | Extracting | Chunking | Embedding | Indexing → "indexing"
            _ => "indexing"
        };
    }
}
