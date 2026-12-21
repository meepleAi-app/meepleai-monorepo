using Api.BoundedContexts.SharedGameCatalog.Domain.Repositories;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Persistence;
using Api.Services;
using Api.SharedKernel.Domain.ValueObjects;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.KnowledgeBase.Application.Queries.GetRecentKbDocs;

/// <summary>
/// Handler for <see cref="GetRecentKbDocsQuery"/> — returns the most recently
/// indexed knowledge-base PDF documents (a searchable index, #5288) sorted by
/// the first completion of their index (<c>VectorDocumentEntity.FirstIndexedAt</c>,
/// #5324, the date the catalog's «new this week» reads), newest first. A reindex,
/// a retry, a re-embedding or a RAG import does not move it; the PDF's
/// <c>ProcessedAt</c>, then <c>UploadedAt</c>, stand in only for an index without one.
/// Wave 3 Phase 1, PR #732 §4.3.5 / Issue #805.
/// </summary>
/// <remarks>
/// <para><b>Filter</b> (#5288): a searchable index (<c>KbIndex</c>: a completed
/// vector_document with at least one chunk, of a PDF active for RAG), whatever
/// the PDF's processing state. A first ingest in flight or failed has none (a
/// share-request copy made since #5279 is one: <c>Pending</c>, its job queued);
/// a Ready PDF without one (a seed, a share-request copy made before #5279) is
/// nothing the answers read; a reindex in the queue keeps its index and stays.</para>
///
/// <para><b>Cache</b>: Redis 5min via HybridCache (PR #732 §3.2 caching matrix).
/// Tags <c>["kb", "discover", "recentDocs"]</c> for batch invalidation when a
/// new doc enters the Ready state.</para>
///
/// <para><b>Cross-BC read</b>: persistence model lives in DocumentProcessing
/// (<see cref="PdfDocumentEntity"/>) but the query is owned by the KnowledgeBase
/// BC because /discover is a KB-product surface. Bulk-fetches game names from
/// SharedGameCatalog for the ordered slice (no N+1).</para>
/// </remarks>
internal sealed class GetRecentKbDocsQueryHandler
    : IRequestHandler<GetRecentKbDocsQuery, IReadOnlyList<RecentKbDocDto>>
{
    // v2 = #5324: the rows are dated by the first index, and the entries cached before hold the old order.
    private const string CacheKey = "discover:recentKbDocs:v2";
    private const int MaxCacheLimit = 50;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);

    private readonly MeepleAiDbContext _context;
    private readonly ISharedGameRepository _sharedGameRepository;
    private readonly IHybridCacheService _cache;
    private readonly ILogger<GetRecentKbDocsQueryHandler> _logger;

    public GetRecentKbDocsQueryHandler(
        MeepleAiDbContext context,
        ISharedGameRepository sharedGameRepository,
        IHybridCacheService cache,
        ILogger<GetRecentKbDocsQueryHandler> logger)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _sharedGameRepository = sharedGameRepository
            ?? throw new ArgumentNullException(nameof(sharedGameRepository));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<IReadOnlyList<RecentKbDocDto>> Handle(
        GetRecentKbDocsQuery request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var allRecent = await _cache.GetOrCreateAsync(
            CacheKey,
            async ct => await ComputeRecentDocsAsync(MaxCacheLimit, ct).ConfigureAwait(false),
            tags: ["kb", "discover", "recentDocs"],
            expiration: CacheTtl,
            ct: cancellationToken).ConfigureAwait(false);

        var trimmed = allRecent.Take(request.Limit).ToArray();

        _logger.LogInformation(
            "Returning {Count} recent KB docs (limit={Limit}) from cache/compute",
            trimmed.Length,
            request.Limit);

        return trimmed;
    }

    private async Task<List<RecentKbDocDto>> ComputeRecentDocsAsync(
        int limit,
        CancellationToken cancellationToken)
    {
        // Read the PdfDocumentEntity rows with a searchable index (#5288). The chunk
        // count comes from their VectorDocument (one-to-one: pdf_document_id is unique).
        // The date is the first completion of the index (#5324), the one the catalog's «new this week» reads
        // (KbIndex.PublicCatalogPdfsFirstIndexedSince): a reindex, a retry, a re-embedding or a RAG import does
        // not bring an old KB back to the top. #5325 dated a Ready PDF by its ProcessedAt, which a completed
        // reindex rewrites and an import leaves empty. The PDF's own dates are only a guard for an index that has
        // no first date, which a searchable one always has after the migration's backfill.
        var indexed = KbIndex.IndexedPdfIds(_context);
        var vectors = _context.Set<VectorDocumentEntity>();
        var rows = await _context.Set<PdfDocumentEntity>()
            .AsNoTracking()
            // #4244: never the PDF of a private game. This list is the same for every signed-in
            // user and sits in a shared cache; a private game belongs to its owner alone.
            // #5281: and only the public ones. The feed is the same for every user (one shared cache), so a PDF that is
            // not public — another user's upload on a catalog game — is nobody's to list here (ADR-101: nobody asking).
            .Where(PdfVisibility.VisibleTo(PdfViewer.PublicOnly))
            .Where(p => p.PrivateGameId == null && indexed.Contains(p.Id))
            .Select(p => new
            {
                p.Id,
                p.FileName,
                p.SharedGameId,
                p.DocumentCategory,
                IngestedAt = vectors
                    .Where(v => v.PdfDocumentId == p.Id)
                    .Select(v => v.FirstIndexedAt)
                    .FirstOrDefault() ?? p.ProcessedAt ?? p.UploadedAt,
                ChunkCount = vectors
                    .Where(v => v.PdfDocumentId == p.Id)
                    .Select(v => (int?)v.ChunkCount)
                    .FirstOrDefault() ?? 0
            })
            .OrderByDescending(r => r.IngestedAt)
            .Take(limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var gameIds = rows
            .Where(r => r.SharedGameId.HasValue)
            .Select(r => r.SharedGameId!.Value)
            .Distinct()
            .ToList();

        var gameNames = gameIds.Count > 0
            ? await _sharedGameRepository
                .GetNamesByIdsAsync(gameIds, cancellationToken)
                .ConfigureAwait(false)
            : new Dictionary<Guid, string>();

        return rows.Select(r =>
        {
            var gameName = r.SharedGameId.HasValue
                && gameNames.TryGetValue(r.SharedGameId.Value, out var name)
                    ? name
                    : null;

            return new RecentKbDocDto(
                Id: r.Id,
                Title: DeriveTitle(r.FileName),
                GameId: r.SharedGameId,
                GameName: gameName,
                DocType: MapDocType(r.DocumentCategory),
                LastIngestedAt: r.IngestedAt,
                ChunkCount: r.ChunkCount);
        }).ToList();
    }

    /// <summary>
    /// Strips the trailing <c>.pdf</c> extension (case-insensitive) so the FE
    /// can render a clean title without an additional transform. Falls back to
    /// the raw filename when no extension is present.
    /// </summary>
    private static string DeriveTitle(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return string.Empty;
        }

        const string pdfExt = ".pdf";
        return fileName.EndsWith(pdfExt, StringComparison.OrdinalIgnoreCase)
            ? fileName[..^pdfExt.Length]
            : fileName;
    }

    /// <summary>
    /// Collapses the 7-value <see cref="DocumentProcessing.Domain.Enums.DocumentCategory"/>
    /// enum into the 4-value FE wire vocabulary documented on
    /// <see cref="RecentKbDocDto"/>.
    /// </summary>
    private static string MapDocType(string documentCategory) => documentCategory switch
    {
        "Rulebook" => "rulebook",
        "Errata" => "errata",
        // Expansion, QuickStart, Reference, PlayerAid, Other → "guide"
        _ => "guide"
    };
}
