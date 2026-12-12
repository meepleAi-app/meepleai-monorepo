using System.Security.Cryptography;
using System.Text;
using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Infrastructure.Services;
using Api.Infrastructure;
using Api.Infrastructure.Persistence;
using Api.Models;
using Api.Services;
using Api.Services.Pdf;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.Covers;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Configuration;

namespace Api.BoundedContexts.SharedGameCatalog.Application.Queries;

/// <summary>
/// Handler for searching shared games with full-text search and filtering.
/// Uses PostgreSQL full-text search for optimal Italian language support.
/// Uses HybridCache (see <see cref="SearchCacheL1Expiration"/> / <see cref="SearchCacheL2Expiration"/>) with query parameter hashing.
/// Issue #2371 Phase 2
/// </summary>
internal sealed class SearchSharedGamesQueryHandler : IRequestHandler<SearchSharedGamesQuery, PagedResult<SharedGameDto>>
{
    /// <summary>
    /// Default IsTopRated threshold when <c>SharedGameCatalog:TopRatedThreshold</c>
    /// is missing from configuration. Spec §9 decision 1 (Issue #593).
    /// Adjusted from 4.5 → 4.0 in Wave A.3b (Issue #596) to match mockup
    /// `sp3-shared-games.jsx:126` filter `(g.rating || 0) >= 8` (0..10 scale,
    /// equivalent to ≥4.0 on the entity's 0..5 scale).
    /// </summary>
    private const decimal DefaultTopRatedThreshold = 4.0m;

    /// <summary>
    /// Default rolling window (days) for <c>NewThisWeekCount</c> when
    /// <c>SharedGameCatalog:NewWindowDays</c> is missing. Spec §9 decision 2 (Issue #593).
    /// </summary>
    private const int DefaultNewWindowDays = 7;

    /// <summary>
    /// Threshold above which <c>IsNew</c> evaluates to <c>true</c>. Mockup
    /// <c>sp3-shared-games.jsx:127</c> uses <c>newWeek &gt;= 2</c>.
    /// </summary>
    private const int IsNewMinThreshold = 2;

    /// <summary>
    /// L1 (in-process Memory) cache lifetime for a search results page.
    /// </summary>
    internal static readonly TimeSpan SearchCacheL1Expiration = TimeSpan.FromMinutes(15);

    /// <summary>
    /// L2 (Redis) cache lifetime for a search results page. Issue #3620: each cached
    /// page's <see cref="SharedGameDto"/> items carry a resolved cover presigned URL
    /// (<c>ExecuteSearchAsync</c> resolves via <c>CoverUrlResolver</c> INSIDE the
    /// cache's <c>GetOrCreateAsync</c> factory), so
    /// <c>CoverUrlResolver.CoverPresignExpirySeconds</c> must exceed this TTL with an
    /// explicit margin — mechanically enforced by
    /// <c>CoverPresignCacheInvariantTests</c> against
    /// <see cref="Api.BoundedContexts.SharedGameCatalog.Application.Queries.GetSharedGameByIdQueryHandler.DetailCacheL2Expiration"/>
    /// (the longer of the two) rather than left as an implicit assumption.
    /// </summary>
    internal static readonly TimeSpan SearchCacheL2Expiration = TimeSpan.FromHours(1);

    private readonly MeepleAiDbContext _context;
    private readonly IBlobStorageService _blobStorage;
    private readonly HybridCache _cache;
    private readonly ILogger<SearchSharedGamesQueryHandler> _logger;
    private readonly IGameTitleResolver _titleResolver;
    private readonly decimal _topRatedThreshold;
    private readonly int _newWindowDays;

    public SearchSharedGamesQueryHandler(
        MeepleAiDbContext context,
        IBlobStorageService blobStorage,
        HybridCache cache,
        IConfiguration configuration,
        ILogger<SearchSharedGamesQueryHandler> logger,
        IGameTitleResolver titleResolver)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _blobStorage = blobStorage ?? throw new ArgumentNullException(nameof(blobStorage));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        ArgumentNullException.ThrowIfNull(configuration);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _titleResolver = titleResolver ?? throw new ArgumentNullException(nameof(titleResolver));

        // Issue #593: top-rated threshold is runtime-tunable via IConfiguration.
        // Resolved once at construction (handler is a transient/scoped service per
        // MediatR conventions, so re-reading per request would just be wasteful).
        _topRatedThreshold = configuration.GetValue("SharedGameCatalog:TopRatedThreshold", DefaultTopRatedThreshold);

        // Issue #593: rolling window for "new this week" badges. Configurable via
        // SharedGameCatalog:NewWindowDays (default 7). A negative or zero value
        // falls back to DefaultNewWindowDays (7) — a window of 0 days would
        // always return 0 new entries, defeating the chip's purpose.
        var configuredWindow = configuration.GetValue("SharedGameCatalog:NewWindowDays", DefaultNewWindowDays);
        _newWindowDays = configuredWindow > 0 ? configuredWindow : DefaultNewWindowDays;
    }

    public async Task<PagedResult<SharedGameDto>> Handle(SearchSharedGamesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        // Generate cache key from query parameters
        var cacheKey = GenerateCacheKey(query);

        _logger.LogInformation(
            "Searching shared games: SearchTerm={SearchTerm}, Categories={CategoryCount}, Mechanics={MechanicCount}, Page={Page}",
            query.SearchTerm,
            query.CategoryIds?.Count ?? 0,
            query.MechanicIds?.Count ?? 0,
            query.PageNumber);

        // Try cache first (see SearchCacheL1Expiration / SearchCacheL2Expiration).
        // Tagged "search-games" so event handlers (e.g. VectorDocumentIndexedForKbFlagHandler)
        // can invalidate the whole namespace on relevant domain events.
        return await _cache.GetOrCreateAsync<PagedResult<SharedGameDto>>(
            cacheKey,
            async cancel => await ExecuteSearchAsync(query, cancel).ConfigureAwait(false),
            new HybridCacheEntryOptions
            {
                LocalCacheExpiration = SearchCacheL1Expiration,  // L1
                Expiration = SearchCacheL2Expiration  // L2
            },
            tags: _searchGamesTags,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Cache tag used to invalidate all SearchSharedGamesQueryHandler entries
    /// when the underlying projection changes (e.g. HasKnowledgeBase flip).
    /// </summary>
    private static readonly IReadOnlyList<string> _searchGamesTags = new[] { "search-games" };

    private async Task<PagedResult<SharedGameDto>> ExecuteSearchAsync(SearchSharedGamesQuery query, CancellationToken cancellationToken)
    {
        var dbQuery = _context.SharedGames.AsNoTracking();

        // Default filter: Published games only (unless specific Status is requested)
        if (query.Status is null)
        {
            dbQuery = dbQuery.Where(g => g.Status == (int)GameStatus.Published);
        }
        else
        {
            dbQuery = dbQuery.Where(g => g.Status == (int)query.Status);
        }

        // Full-text search: SearchTerm using PostgreSQL FTS with prefix matching
        var prefixQuery = BuildPrefixQuery(query.SearchTerm);
        if (prefixQuery is not null)
        {
            dbQuery = dbQuery.Where(g =>
                EF.Functions.ToTsVector("italian", g.Title + " " + g.Description)
                    .Matches(EF.Functions.ToTsQuery("italian", prefixQuery)));
        }

        // Category filter: Any match
        if (query.CategoryIds is not null && query.CategoryIds.Count > 0)
        {
            dbQuery = dbQuery.Where(g =>
                g.Categories.Any(c => query.CategoryIds.Contains(c.Id)));
        }

        // Mechanic filter: Any match
        if (query.MechanicIds is not null && query.MechanicIds.Count > 0)
        {
            dbQuery = dbQuery.Where(g =>
                g.Mechanics.Any(m => query.MechanicIds.Contains(m.Id)));
        }

        // Player count filter
        if (query.MinPlayers.HasValue)
        {
            dbQuery = dbQuery.Where(g => g.MaxPlayers >= query.MinPlayers.Value);
        }

        if (query.MaxPlayers.HasValue)
        {
            dbQuery = dbQuery.Where(g => g.MinPlayers <= query.MaxPlayers.Value);
        }

        // Playing time filter
        if (query.MaxPlayingTime.HasValue)
        {
            dbQuery = dbQuery.Where(g => g.PlayingTimeMinutes <= query.MaxPlayingTime.Value);
        }

        // Complexity rating filter
        if (query.MinComplexity.HasValue)
        {
            dbQuery = dbQuery.Where(g => g.ComplexityRating >= query.MinComplexity.Value);
        }

        if (query.MaxComplexity.HasValue)
        {
            dbQuery = dbQuery.Where(g => g.ComplexityRating <= query.MaxComplexity.Value);
        }

        // S2 — Knowledge Base filter: only games with indexed KB
        if (query.HasKnowledgeBase.HasValue)
        {
            dbQuery = dbQuery.Where(g => g.HasKnowledgeBase == query.HasKnowledgeBase.Value);
        }

        // Issue #593 (Wave A.3a) — chip filters from `sp3-shared-games.jsx`.
        // Post-Phase2d: GameEntity is gone; Toolkits/AgentDefinitions reference shared_games.id directly via GameId.

        // Capture DbContext set references + computed timestamp constants once,
        // *before* the filter section, so both the filter sub-queries (e.g. IsNew)
        // and the post-filter aggregate projection can close over the same locals
        // without duplicate evaluations.
        // ----------------------------------------------------------------------
        // Soft-delete note (Spec §8 risk): Toolkit, AgentDefinition, and
        // VectorDocument do NOT carry IsDeleted/DeletedAt columns on their
        // domain entities — the project-wide soft-delete pattern (and matching
        // EF Core HasQueryFilter) is not configured for these three types.
        // No explicit `.Where(!e.IsDeleted)` guard is therefore added here.
        // If/when soft-delete is introduced (out of scope per spec §10 "no EF
        // migration in A.3a"), the filter blocks below and the projection
        // sub-queries must both be updated.
        var ctxToolkits = _context.Toolkits;
        var ctxAgents = _context.AgentDefinitions;
        var ctxVectors = _context.VectorDocuments;
        // #5288: the KBs a catalog card counts are the PDFs that give the game a KB for everyone — the rule of the
        // has_knowledge_base flag (KbIndex.PublicCatalogPdfs). The list is anonymous and one cached page serves every
        // viewer: it cannot count a user's private upload, nor an index the search does not read.
        var publicKbPdfs = KbIndex.PublicCatalogPdfs(_context);
        var topRatedThreshold = _topRatedThreshold;
        // Rolling window cutoff for NewThisWeekCount / IsNew. Computed once per
        // query so EF Core parameterizes a single timestamp constant rather than
        // re-evaluating `DateTime.UtcNow` per row.
        var newCutoff = DateTime.UtcNow.AddDays(-_newWindowDays);

        if (query.HasToolkit.HasValue)
        {
            // chip "with-toolkit": at least one *non-default* Toolkit (BR-02 from
            // Issue #5144 — exclude the read-only system default) tied to any
            // approved Game of this SharedGame.
            if (query.HasToolkit.Value)
            {
                dbQuery = dbQuery.Where(g => _context.Toolkits.Any(t =>
                    !t.IsDefault &&
                    t.GameId == g.Id));
            }
            else
            {
                dbQuery = dbQuery.Where(g => !_context.Toolkits.Any(t =>
                    !t.IsDefault &&
                    t.GameId == g.Id));
            }
        }

        if (query.HasAgent.HasValue)
        {
            // chip "with-agent": at least one AgentDefinition tied to any approved
            // Game of this SharedGame.
            if (query.HasAgent.Value)
            {
                dbQuery = dbQuery.Where(g => _context.AgentDefinitions.Any(a =>
                    EF.Property<Guid?>(a, "_gameId") != null &&
                    EF.Property<Guid?>(a, "_gameId") == g.Id));
            }
            else
            {
                dbQuery = dbQuery.Where(g => !_context.AgentDefinitions.Any(a =>
                    EF.Property<Guid?>(a, "_gameId") != null &&
                    EF.Property<Guid?>(a, "_gameId") == g.Id));
            }
        }

        if (query.IsTopRated.HasValue)
        {
            // chip "top-rated": AverageRating >= threshold (configured, default 4.5).
            dbQuery = query.IsTopRated.Value
                ? dbQuery.Where(g => g.AverageRating != null && g.AverageRating >= topRatedThreshold)
                : dbQuery.Where(g => g.AverageRating == null || g.AverageRating < topRatedThreshold);
        }

        if (query.IsNew.HasValue)
        {
            // chip "new": same NewThisWeekCount sum as the projection arm below
            // (non-default Toolkits + Agents + KBs created in the rolling window),
            // gated by `>= IsNewMinThreshold` (default 2 per mockup line 127).
            // True branch keeps games above threshold; False branch keeps the
            // complement (strictly below threshold — explicit so it survives EF
            // expression translation without DeMorgan rewrites).
            if (query.IsNew.Value)
            {
                dbQuery = dbQuery.Where(g =>
                    (ctxToolkits.Count(t =>
                        !t.IsDefault &&
                        t.CreatedAt >= newCutoff &&
                        t.GameId == g.Id) +
                     ctxAgents.Count(a =>
                        EF.Property<Guid?>(a, "_gameId") != null &&
                        a.CreatedAt >= newCutoff &&
                        EF.Property<Guid?>(a, "_gameId") == g.Id) +
                     publicKbPdfs.Count(p =>
                        p.SharedGameId == g.Id &&
                        ctxVectors.Any(vd => vd.PdfDocumentId == p.Id && vd.IndexedAt >= newCutoff))
                    ) >= IsNewMinThreshold);
            }
            else
            {
                dbQuery = dbQuery.Where(g =>
                    (ctxToolkits.Count(t =>
                        !t.IsDefault &&
                        t.CreatedAt >= newCutoff &&
                        t.GameId == g.Id) +
                     ctxAgents.Count(a =>
                        EF.Property<Guid?>(a, "_gameId") != null &&
                        a.CreatedAt >= newCutoff &&
                        EF.Property<Guid?>(a, "_gameId") == g.Id) +
                     publicKbPdfs.Count(p =>
                        p.SharedGameId == g.Id &&
                        ctxVectors.Any(vd => vd.PdfDocumentId == p.Id && vd.IndexedAt >= newCutoff))
                    ) < IsNewMinThreshold);
            }
        }

        // Pagination — `total` reflects the post-filter row count and is independent
        // from the sort/projection that follows.
        var total = await dbQuery.CountAsync(cancellationToken).ConfigureAwait(false);

        // Project to anonymous shape carrying the entity + computed aggregates *before*
        // sort/page. This lets us ORDER BY ContributorsCount / NewThisWeekCount (Spec §6.1
        // sort options "Contrib" / "New") without recomputing the sub-queries inside the
        // OrderBy expression — Postgres still computes them once per row, but the LINQ
        // tree stays readable and avoids duplicate sub-tree expansion.
        var projected = dbQuery.Select(g => new
        {
            Game = g,
            // Epic #3470 Slice 2: project the per-context cover assignments explicitly.
            // A bare `.Include(g => g.CoverAssignments)` is IGNORED once the query has a
            // Select projection (EF Core "ignored includes"), so the Card resolver would
            // never see the admin override. Projecting the collection here loads it; the
            // materialization loop assigns it back onto `Game` before resolving.
            Assignments = g.CoverAssignments.ToList(),
            // ToolkitsCount: per-user custom toolkits (excludes the read-only default
            // BR-02 from Issue #5144) for any approved Game linked to this SharedGame.
            ToolkitsCount = ctxToolkits.Count(t =>
                !t.IsDefault &&
                t.GameId == g.Id),
            // AgentsCount: AgentDefinitions linked to any approved Game of this SharedGame.
            AgentsCount = ctxAgents.Count(a =>
                EF.Property<Guid?>(a, "_gameId") != null &&
                EF.Property<Guid?>(a, "_gameId") == g.Id),
            // KbsCount (#5288): the game's PDFs that answer everyone, one per index
            // (vector_documents.pdf_document_id is unique). Keyed on the PDF's game, as the flag.
            KbsCount = publicKbPdfs.Count(p => p.SharedGameId == g.Id),
            // NewThisWeekCount: sum of (non-default toolkits + agents + KBs) created in the
            // last `_newWindowDays` days for any approved Game of this SharedGame
            // (KBs: the PDFs of KbsCount whose index is new, #5288; entity timestamps: Toolkit.CreatedAt,
            // AgentDefinition.CreatedAt, VectorDocument.IndexedAt). Spec §6.3.
            NewThisWeekCount =
                ctxToolkits.Count(t =>
                    !t.IsDefault &&
                    t.CreatedAt >= newCutoff &&
                    t.GameId == g.Id) +
                ctxAgents.Count(a =>
                    EF.Property<Guid?>(a, "_gameId") != null &&
                    a.CreatedAt >= newCutoff &&
                    EF.Property<Guid?>(a, "_gameId") == g.Id) +
                publicKbPdfs.Count(p =>
                    p.SharedGameId == g.Id &&
                    ctxVectors.Any(vd => vd.PdfDocumentId == p.Id && vd.IndexedAt >= newCutoff)),
            // ContributorsCount: distinct authors who contributed to this SharedGame.
            // Spec §6.4 envisions DISTINCT(UserId) over Toolkits ∪ Agents ∪ KBs but only
            // Toolkit.OwnerUserId is exposed on the domain model right now (AgentDefinition
            // and VectorDocument do not carry a CreatedBy/UserId field — adding one is out
            // of scope per spec §10 "No EF migration in A.3a"). We therefore approximate
            // with distinct Toolkit.OwnerUserId on approved Games. Tracked as A.3a
            // limitation; full union deferred to A.3b once user-tracking columns are added.
            ContributorsCount = ctxToolkits
                .Where(t =>
                    !t.IsDefault &&
                    t.OwnerUserId != null &&
                    t.GameId == g.Id)
                .Select(t => t.OwnerUserId)
                .Distinct()
                .Count()
        });

        // The default order: games with a knowledge base first, then by title.
        // #4267: with a text to search, before that come the games whose TITLE matches it.
        // The filter above also looks in the description, so without this a game typed by
        // name sorted after every game that merely mentions the text, and on a short page
        // (a typeahead) it did not show up at all. A sort asked for explicitly is left alone.
        var byRelevance = prefixQuery is null
            ? projected.OrderBy(p => p.Game.HasKnowledgeBase ? 0 : 1)
            : projected
                .OrderBy(p => EF.Functions.ToTsVector("italian", p.Game.Title)
                    .Matches(EF.Functions.ToTsQuery("italian", prefixQuery)) ? 0 : 1)
                .ThenBy(p => p.Game.HasKnowledgeBase ? 0 : 1);

        // Apply sorting on the projected shape (post-aggregate computation).
        var sorted = query.SortBy switch
        {
            "YearPublished" => query.SortDescending
                ? projected.OrderByDescending(p => p.Game.YearPublished).ThenBy(p => p.Game.Title)
                : projected.OrderBy(p => p.Game.YearPublished).ThenBy(p => p.Game.Title),

            "AverageRating" => query.SortDescending
                ? projected.OrderByDescending(p => p.Game.AverageRating).ThenBy(p => p.Game.Title)
                : projected.OrderBy(p => p.Game.AverageRating).ThenBy(p => p.Game.Title),

            "CreatedAt" => query.SortDescending
                ? projected.OrderByDescending(p => p.Game.CreatedAt).ThenBy(p => p.Game.Title)
                : projected.OrderBy(p => p.Game.CreatedAt).ThenBy(p => p.Game.Title),

            "ComplexityRating" => query.SortDescending
                ? projected.OrderByDescending(p => p.Game.ComplexityRating).ThenBy(p => p.Game.Title)
                : projected.OrderBy(p => p.Game.ComplexityRating).ThenBy(p => p.Game.Title),

            // Issue #593 Commit 1b — sort by computed aggregates.
            "Contrib" => query.SortDescending
                ? projected.OrderByDescending(p => p.ContributorsCount).ThenBy(p => p.Game.Title)
                : projected.OrderBy(p => p.ContributorsCount).ThenBy(p => p.Game.Title),

            "New" => query.SortDescending
                ? projected.OrderByDescending(p => p.NewThisWeekCount).ThenByDescending(p => p.Game.CreatedAt).ThenBy(p => p.Game.Title)
                : projected.OrderBy(p => p.NewThisWeekCount).ThenBy(p => p.Game.CreatedAt).ThenBy(p => p.Game.Title),

            _ => query.SortDescending
                ? byRelevance.ThenByDescending(p => p.Game.Title)
                : byRelevance.ThenBy(p => p.Game.Title)
        };

        // Materialize the projected shape first; CoverUrlResolver is async and cannot
        // be called inside an EF expression tree. Issue #1852 (Gap A).
        var projected2 = await sorted
            .Skip((query.PageNumber - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var games = new List<SharedGameDto>(projected2.Count);
        foreach (var p in projected2)
        {
            // Attach the separately-projected assignments (AsNoTracking does no fixup)
            // so the context resolver can read them off the entity.
            p.Game.CoverAssignments = p.Assignments;

            // Epic #3470 Slice 2 — catalog grid cards are the Card context: honor an
            // admin per-context override, else fall through to implicit precedence.
            // Source-aware so the card attribution follows the winning source.
            var cover = await CoverUrlResolver
                .ResolveForContextWithSourceAsync(p.Game, CoverContext.Card, _blobStorage)
                .ConfigureAwait(false);
            var (coverLicense, coverAttribution, coverSourceUrl) = CoverAttribution.ForWinningSource(cover.Kind, p.Game);

            games.Add(new SharedGameDto(
                p.Game.Id,
                p.Game.BggId,
                p.Game.Title,
                p.Game.YearPublished,
                p.Game.Description,
                p.Game.MinPlayers,
                p.Game.MaxPlayers,
                p.Game.PlayingTimeMinutes,
                p.Game.MinAge,
                p.Game.ComplexityRating,
                p.Game.AverageRating,
                // Issue #2123 — tombstone fields (entity columns now nullable post Phase A).
                p.Game.ImageUrl ?? string.Empty,
                p.Game.ThumbnailUrl ?? string.Empty,
                (GameStatus)p.Game.Status,
                p.Game.CreatedAt,
                p.Game.ModifiedAt,
                p.Game.IsRagPublic,
                p.Game.HasKnowledgeBase,
                p.ToolkitsCount,
                p.AgentsCount,
                p.KbsCount,
                p.NewThisWeekCount,
                p.ContributorsCount,
                // IsTopRated: AverageRating >= configured threshold (spec §9 decision 1).
                p.Game.AverageRating != null && p.Game.AverageRating >= topRatedThreshold,
                // IsNew: derived from NewThisWeekCount per mockup sp3-shared-games.jsx:127.
                p.NewThisWeekCount >= IsNewMinThreshold,
                CoverUrl: cover.Url,
                CoverFocalX: cover.FocalX,
                CoverFocalY: cover.FocalY,
                // Epic #3470 Slice 1d-a — attribution follows the winning source.
                CoverLicense: coverLicense,
                CoverAttribution: coverAttribution,
                CoverSourceUrl: coverSourceUrl));
        }

        // Issue #2339 (Wave 4 Task 13 — DEC-WIRING): enrich SharedGameDto.Translations
        // for the page. Batch one round-trip via IGameTitleResolver.GetByGameIdsAsync.
        // Enrichment lives inside ExecuteSearchAsync so cached payloads include the
        // translations — invalidation is governed by the `search-games` cache tag and
        // the SearchCacheL2Expiration TTL, both acceptable given translations are
        // admin-curated and change rarely.
        var enriched = await _titleResolver
            .EnrichAsync(games, cancellationToken)
            .ConfigureAwait(false);

        _logger.LogInformation(
            "Search completed: Found {Count} games (Total: {Total}) for page {Page}",
            enriched.Count,
            total,
            query.PageNumber);

        return new PagedResult<SharedGameDto>(
            Items: enriched,
            Total: total,
            Page: query.PageNumber,
            PageSize: query.PageSize);
    }

    /// <summary>
    /// The prefix tsquery for a search text: "wing span" → "wing:* &amp; span:*", so that a
    /// partial word matches ("wing" finds "Wingspan"). Null when the text holds no letter
    /// or digit to search for.
    /// </summary>
    private static string? BuildPrefixQuery(string? searchTerm)
    {
        if (string.IsNullOrWhiteSpace(searchTerm))
        {
            return null;
        }

        var words = searchTerm
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(w => string.Concat(w.Where(c => char.IsLetterOrDigit(c))))
            .Where(w => w.Length > 0)
            .Select(w => w + ":*");
        var prefixQuery = string.Join(" & ", words);

        return prefixQuery.Length > 0 ? prefixQuery : null;
    }

    private static string GenerateCacheKey(SearchSharedGamesQuery query)
    {
        // Build cache key from all query parameters
        var categoryIds = query.CategoryIds is not null && query.CategoryIds.Count > 0
            ? string.Join(",", query.CategoryIds.OrderBy(x => x))
            : "none";

        var mechanicIds = query.MechanicIds is not null && query.MechanicIds.Count > 0
            ? string.Join(",", query.MechanicIds.OrderBy(x => x))
            : "none";

        var searchTerm = query.SearchTerm ?? "none";
        var statusStr = query.Status?.ToString() ?? "null";

        // Create compact hash for long parameter combinations.
        // The `v` prefix is the projection/query-shape schema version — bump when
        // SharedGameDto fields OR query params change so pre-existing cached entries
        // (with the old shape) are invalidated automatically without a separate flush.
        //   v2 = Issue #593 aggregate counts (Commit 1)
        //   v3 = Issue #593 chip filters: HasToolkit / HasAgent / IsTopRated (Commit 2)
        //   v4 = Issue #593 NewThisWeekCount + ContributorsCount + IsNew + sort options
        //        "Contrib" / "New" (Commit 1b — projection shape changed)
        //   v5 = Issue #2339 (Wave 4 Task 13 — DEC-WIRING) SharedGameDto.Translations
        //        enrichment via IGameTitleResolver — cached payloads now carry
        //        per-game translation lists alongside the existing aggregates.
        //   v6 = #4267 title matches first under the default sort — same shape, but the
        //        pages cached for a search text hold the old order.
        //   v7 = #5288 KbsCount and the KB term of NewThisWeekCount count the PDFs that answer
        //        everyone — same shape, but the cached pages hold the old counts.
        var keyComponents = $"v7|{searchTerm}|{categoryIds}|{mechanicIds}|{query.MinPlayers}|{query.MaxPlayers}|{query.MaxPlayingTime}|{query.MinComplexity}|{query.MaxComplexity}|{statusStr}|{query.PageNumber}|{query.PageSize}|{query.SortBy}|{query.SortDescending}|{query.HasKnowledgeBase?.ToString() ?? "null"}|{query.HasToolkit?.ToString() ?? "null"}|{query.HasAgent?.ToString() ?? "null"}|{query.IsTopRated?.ToString() ?? "null"}|{query.IsNew?.ToString() ?? "null"}";

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(keyComponents)));

        return $"search-games:{hash}";
    }
}
