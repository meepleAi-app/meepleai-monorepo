using Api.BoundedContexts.SharedGameCatalog.Domain.Services;
using System.Diagnostics;
using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Domain.Repositories;
using Api.BoundedContexts.SharedGameCatalog.Infrastructure.Services;
using Api.Infrastructure;
using Api.Infrastructure.Persistence;
using Api.Observability;
using Api.Services;
using Api.Services.Pdf;
using Api.SharedKernel.Domain.Covers;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Configuration;

namespace Api.BoundedContexts.SharedGameCatalog.Application.Queries;

/// <summary>
/// Handler for getting a shared game by ID.
/// Uses HybridCache (see <see cref="DetailCacheL1Expiration"/> / <see cref="DetailCacheL2Expiration"/>) for performance.
/// Tagged with <c>shared-game:{id}</c> so cross-BC event handlers (toolkit/agent/KB
/// changes) can invalidate a single detail entry surgically rather than flushing
/// the whole search namespace. Issue #2371 Phase 2, extended #2373 Phase 4, #603 Wave A.4.
/// </summary>
internal sealed class GetSharedGameByIdQueryHandler : IRequestHandler<GetSharedGameByIdQuery, SharedGameDetailDto?>
{
    /// <summary>
    /// Default IsTopRated threshold; mirrors <see cref="SearchSharedGamesQueryHandler"/>
    /// (Wave A.3a → A.3b adjustment 4.5 → 4.0 to match mockup chip logic on 0..5 scale).
    /// </summary>
    private const decimal DefaultTopRatedThreshold = 4.0m;

    /// <summary>
    /// Default rolling window (days) for the IsNew flag — mirrors search handler.
    /// </summary>
    private const int DefaultNewWindowDays = 7;

    /// <summary>
    /// Top-N cap for nested toolkit previews to bound response size for very popular
    /// games while still showing a meaningful sample. Detail page renders the most
    /// recently updated entries first.
    /// </summary>
    private const int MaxToolkitPreviews = 20;

    /// <summary>
    /// Top-N cap for nested agent previews. Agents are typically fewer than toolkits
    /// so a smaller cap is appropriate.
    /// </summary>
    private const int MaxAgentPreviews = 10;

    /// <summary>
    /// Top-N cap for nested KB document previews. A single rulebook can have many
    /// indexed PDFs (base + expansions + errata); 30 covers the long tail without
    /// blowing up payload size.
    /// </summary>
    private const int MaxKbPreviews = 30;

    /// <summary>
    /// ApprovalStatus.Approved value mirroring the search handler. Using a const
    /// avoids cross-BC enum imports in the cross-context LINQ tree.
    /// </summary>
    private const int ApprovedStatus = 2;

    /// <summary>
    /// L1 (in-process Memory) cache lifetime for a single game detail entry.
    /// </summary>
    internal static readonly TimeSpan DetailCacheL1Expiration = TimeSpan.FromMinutes(30);

    /// <summary>
    /// L2 (Redis) cache lifetime for a single game detail entry. Issue #3620: this is
    /// the longest-lived surface that caches a resolved cover presigned URL (the DTO
    /// returned by <see cref="FetchGameDetailsAsync"/>, including
    /// <c>CoverUrlResolver</c>'s output, is baked into the cache entry for this whole
    /// window) — <c>CoverUrlResolver.CoverPresignExpirySeconds</c> must exceed it with
    /// an explicit margin, mechanically enforced by
    /// <c>CoverPresignCacheInvariantTests</c> rather than left as two numbers in two
    /// files that happen to agree today.
    /// </summary>
    internal static readonly TimeSpan DetailCacheL2Expiration = TimeSpan.FromHours(2);

    private readonly ISharedGameRepository _repository;
    private readonly MeepleAiDbContext _context;
    private readonly IBlobStorageService _blobStorage;
    private readonly HybridCache _cache;
    private readonly ILogger<GetSharedGameByIdQueryHandler> _logger;
    private readonly decimal _topRatedThreshold;
    private readonly int _newWindowDays;

    public GetSharedGameByIdQueryHandler(
        ISharedGameRepository repository,
        MeepleAiDbContext context,
        IBlobStorageService blobStorage,
        HybridCache cache,
        IConfiguration configuration,
        ILogger<GetSharedGameByIdQueryHandler> logger)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _blobStorage = blobStorage ?? throw new ArgumentNullException(nameof(blobStorage));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        ArgumentNullException.ThrowIfNull(configuration);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _topRatedThreshold = configuration.GetValue("SharedGameCatalog:TopRatedThreshold", DefaultTopRatedThreshold);
        var configuredWindow = configuration.GetValue("SharedGameCatalog:NewWindowDays", DefaultNewWindowDays);
        _newWindowDays = configuredWindow > 0 ? configuredWindow : DefaultNewWindowDays;
    }

    public async Task<SharedGameDetailDto?> Handle(GetSharedGameByIdQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        // Issue #614: end-to-end render duration + request-result + cache-hit instrumentation.
        // We must run a try/finally so error paths still emit a sample; the caught
        // OperationCanceledException is rethrown without an "error" label since
        // caller cancellation is not a backend error.
        var stopwatch = Stopwatch.StartNew();
        var factoryInvoked = false;
        var resultLabel = MeepleAiMetrics.SharedGameDetailResults.Error;

        try
        {
            // v2 = #5288: the details cached before it hold the old KbsCount and KB previews, another user's upload
            // included. The tag stays as it was, so every eviction still finds the entry.
            var cacheKey = $"shared-game:v2:{query.GameId}";
            var cacheTag = $"shared-game:{query.GameId}";

            // Try cache first (see DetailCacheL1Expiration / DetailCacheL2Expiration).
            // Tagged with the per-game key so toolkit/agent/KB event handlers can
            // invalidate this entry without touching the whole search-games namespace.
            var dto = await _cache.GetOrCreateAsync<SharedGameDetailDto?>(
                cacheKey,
                async cancel =>
                {
                    factoryInvoked = true;
                    _logger.LogInformation("Cache miss for shared game: {GameId}", query.GameId);
                    return await FetchGameDetailsAsync(query.GameId, cancel).ConfigureAwait(false);
                },
                new HybridCacheEntryOptions
                {
                    LocalCacheExpiration = DetailCacheL1Expiration,  // L1
                    Expiration = DetailCacheL2Expiration              // L2
                },
                tags: new[] { cacheTag },
                cancellationToken: cancellationToken).ConfigureAwait(false);

            resultLabel = dto is null
                ? MeepleAiMetrics.SharedGameDetailResults.NotFound
                : MeepleAiMetrics.SharedGameDetailResults.Success;

            return dto;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Caller-driven cancellation — record the request as cancelled by
            // the caller, NOT as a server error. We use the same Error bucket
            // that infrastructure exceptions use because Prometheus alerts
            // already exclude IsCancellationRequested via 4xx categorisation
            // upstream. Keeping the bucket narrow keeps cardinality bounded.
            // The request label remains Error and the duration sample still
            // emits via the finally block; the rethrow is essential so
            // ASP.NET cancels the response cleanly.
            throw;
        }
        finally
        {
            stopwatch.Stop();
            var elapsedSeconds = stopwatch.Elapsed.TotalSeconds;
            var cacheOutcome = factoryInvoked
                ? MeepleAiMetrics.SharedGameDetailCacheOutcomes.Origin
                : MeepleAiMetrics.SharedGameDetailCacheOutcomes.Hit;
            var cacheSource = factoryInvoked
                ? MeepleAiMetrics.CacheHitSources.Origin
                : MeepleAiMetrics.CacheHitSources.Hit;

            MeepleAiMetrics.RecordSharedGameDetailRequest(resultLabel);
            MeepleAiMetrics.RecordSharedGameDetailCacheHit(cacheSource);
            MeepleAiMetrics.RecordSharedGameDetailRenderDuration(elapsedSeconds, cacheOutcome);
        }
    }

    private async Task<SharedGameDetailDto?> FetchGameDetailsAsync(Guid gameId, CancellationToken cancellationToken)
    {
        var game = await _repository.GetByIdAsync(gameId, cancellationToken).ConfigureAwait(false);
        if (game is null)
        {
            _logger.LogWarning("Shared game not found: {GameId}", gameId);
            return null;
        }

        GameRulesDto? rulesDto = null;
        if (game.Rules is not null)
        {
            rulesDto = new GameRulesDto(game.Rules.Content, game.Rules.Language);
        }

        // #4565: FAQ ed errata si leggono con una proiezione dal DbContext, non dall'aggregato.
        // `GetByIdAsync` carica solo Designers e CoverAssignments, quindi `game.Faqs` e `game.Erratas`
        // erano sempre vuote e il dettaglio riportava `faqs: []` ed `erratas: []` anche con righe in
        // `game_faqs` e `game_errata`. Non si aggiunge un Include a `GetByIdAsync`: serve quasi ogni
        // comando sullo `SharedGame`, e ogni comando pagherebbe due JOIN che non usa (e, per gli
        // update, caricherebbe figli che `Update` poi riconcilia: vedi #4543 e #4557).
        //
        // Visibilita': il gioco e' gia' stato letto con il filtro globale `!IsDeleted`, quindi uno
        // soft-deleted e' null e arriva qui solo l'id di un gioco vivo. FAQ ed errata non hanno una
        // colonna `IsDeleted` propria ne' uno stato di pubblicazione: la rimozione e' un DELETE
        // (`RemoveFaq`/`RemoveErrata`), quindi ogni riga presente e' una riga da mostrare.
        //
        // Ordine: come prima (FAQ per DisplayOrder, errata dalla piu' recente), piu' uno spareggio.
        // Nella lettura in memoria a parita' di chiave restava l'ordine di arrivo; in SQL non e' definito,
        // e il dettaglio e' in cache: senza spareggio la stessa FAQ potrebbe cambiare posto fra due
        // rigenerazioni. Per le FAQ lo spareggio e' quello della lista pubblica (`GetGameFaqsQueryHandler`).
        var faqDtos = await _context.GameFaqs
            .AsNoTracking()
            .Where(f => f.SharedGameId == gameId)
            .OrderBy(f => f.DisplayOrder)
            .ThenByDescending(f => f.UpvoteCount)
            .ThenBy(f => f.CreatedAt)
            .Select(f => new GameFaqDto(f.Id, f.SharedGameId, f.Question, f.Answer, f.DisplayOrder, f.UpvoteCount, f.CreatedAt, f.UpdatedAt))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var errataDtos = await _context.GameErrata
            .AsNoTracking()
            .Where(e => e.SharedGameId == gameId)
            .OrderByDescending(e => e.PublishedDate)
            .ThenByDescending(e => e.CreatedAt)
            .Select(e => new GameErrataDto(e.Id, e.Description, e.PageReference, e.PublishedDate, e.CreatedAt))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var designerDtos = game.Designers.Select(d => new GameDesignerDto(d.Id, d.Name)).ToList();
        var publisherDtos = game.Publishers.Select(p => new GamePublisherDto(p.Id, p.Name)).ToList();
        var categoryDtos = game.Categories.Select(c => new GameCategorySimpleDto(c.Id, c.Name, c.Slug)).ToList();
        var mechanicDtos = game.Mechanics.Select(m => new GameMechanicSimpleDto(m.Id, m.Name, m.Slug)).ToList();

        // === A.4 (Issue #603) cross-BC projections ===
        // Capture DbContext sets once so the LINQ tree closes over stable locals.
        // Soft-delete note: Toolkit / AgentDefinition / VectorDocument do NOT have
        // IsDeleted columns (mirrors A.3a §6 comment in SearchSharedGamesQueryHandler).
        var ctxGames = _context.SharedGames;
        var ctxToolkits = _context.Toolkits;
        var ctxAgents = _context.AgentDefinitions;
        var ctxVectors = _context.VectorDocuments;
        // #5288: the game's KBs are the PDFs that answer everyone, the rule of the has_knowledge_base flag
        // (KbIndex.PublicCatalogPdfs). The detail is anonymous and one cache entry serves every viewer.
        var publicKbPdfs = KbIndex.PublicCatalogPdfs(_context);
        var ctxUsers = _context.Users;
        var newCutoff = DateTime.UtcNow.AddDays(-_newWindowDays);

        // Top-N toolkit previews — non-default, approved-Game-linked, ordered by
        // recency. Toolkit.UpdatedAt is non-nullable (set on factory + every mutator),
        // so no coalesce. OwnerName resolved via Users join (DisplayName fallback to
        // Email per UserEntity contract).
        // Issue #614: per-fan-out duration histogram for cross-BC attribution.
        var toolkitStart = Stopwatch.GetTimestamp();
        List<PublishedToolkitPreviewDto> toolkitPreviews;
        try
        {
            toolkitPreviews = await ctxToolkits
                .AsNoTracking()
                .Where(t =>
                    !t.IsDefault &&
                    t.OwnerUserId != null &&
                    ctxGames.Any(g =>
                        g.Id == t.GameId &&
                        g.Id == gameId &&
                        g.Status == ApprovedStatus))
                .OrderByDescending(t => t.UpdatedAt)
                .Take(MaxToolkitPreviews)
                .Select(t => new PublishedToolkitPreviewDto(
                    t.Id,
                    t.DisplayName ?? string.Empty,
                    t.OwnerUserId!.Value,
                    ctxUsers
                        .Where(u => u.Id == t.OwnerUserId)
                        .Select(u => u.DisplayName ?? u.Email)
                        .FirstOrDefault() ?? string.Empty,
                    t.UpdatedAt))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            MeepleAiMetrics.RecordSharedGameDetailCrossBcQuery(
                Stopwatch.GetElapsedTime(toolkitStart).TotalSeconds,
                MeepleAiMetrics.SharedGameDetailBoundedContexts.Toolkit);
        }

        // Top-N agent previews — approved-Game-linked, ordered by recency.
        // AgentDefinition.UpdatedAt is nullable (entity uses lazy-init pattern), so
        // coalesce to CreatedAt for both projection and sort. AgentDefinition.GameId
        // is exposed via private backing field `_gameId` mapped by EF; we use
        // EF.Property to access it in translatable LINQ trees.
        // Issue #614: per-fan-out duration histogram for cross-BC attribution.
        var agentStart = Stopwatch.GetTimestamp();
        List<PublishedAgentPreviewDto> agentPreviews;
        try
        {
            agentPreviews = await ctxAgents
                .AsNoTracking()
                .Where(a =>
                    EF.Property<Guid?>(a, "_gameId") != null &&
                    ctxGames.Any(g =>
                        g.Id == EF.Property<Guid?>(a, "_gameId") &&
                        g.Id == gameId &&
                        g.Status == ApprovedStatus))
                .OrderByDescending(a => a.UpdatedAt ?? a.CreatedAt)
                .Take(MaxAgentPreviews)
                .Select(a => new PublishedAgentPreviewDto(
                    a.Id,
                    a.Name,
                    a.InvocationCount,
                    a.UpdatedAt ?? a.CreatedAt))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            MeepleAiMetrics.RecordSharedGameDetailCrossBcQuery(
                Stopwatch.GetElapsedTime(agentStart).TotalSeconds,
                MeepleAiMetrics.SharedGameDetailBoundedContexts.Agent);
        }

        // Top-N KB previews (#5288): the indexes of the PDFs KbsCount counts, so the tab lists what it counts, up to
        // MaxKbPreviews, and nobody's private upload. IndexedAt.HasValue keeps the DTO's non-null date: every writer that
        // completes an index sets it, and an undated one would be counted and not listed. Language sourced from
        // PdfDocument nav prop (the only place ISO-639-1 lives — VectorDocumentEntity has no own Language column).
        // Issue #614: per-fan-out duration histogram for cross-BC attribution.
        var kbStart = Stopwatch.GetTimestamp();
        List<PublishedKbPreviewDto> kbPreviews;
        try
        {
            kbPreviews = await ctxVectors
                .AsNoTracking()
                .Where(vd =>
                    publicKbPdfs.Any(p => p.Id == vd.PdfDocumentId && p.SharedGameId == gameId) &&
                    vd.IndexedAt.HasValue)
                .OrderByDescending(vd => vd.IndexedAt)
                .Take(MaxKbPreviews)
                .Select(vd => new PublishedKbPreviewDto(
                    vd.Id,
                    vd.PdfDocument.Language,
                    vd.ChunkCount,
                    vd.IndexedAt!.Value))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            MeepleAiMetrics.RecordSharedGameDetailCrossBcQuery(
                Stopwatch.GetElapsedTime(kbStart).TotalSeconds,
                MeepleAiMetrics.SharedGameDetailBoundedContexts.Kb);
        }

        // Aggregate counts — same projection logic as SearchSharedGamesQueryHandler
        // §6.1 but scoped to a single SharedGame (no per-row sub-query, single aggregation
        // round-trip). Combined into one EF query so all four counts hit DB in parallel
        // sub-selects rather than four separate round-trips.
        var aggregates = await _context.SharedGames
            .AsNoTracking()
            .Where(g => g.Id == gameId)
            .Select(g => new
            {
                ToolkitsCount = ctxToolkits.Count(t =>
                    !t.IsDefault &&
                    ctxGames.Any(game =>
                        game.Id == t.GameId &&
                        game.Id == g.Id &&
                        game.Status == ApprovedStatus)),
                AgentsCount = ctxAgents.Count(a =>
                    EF.Property<Guid?>(a, "_gameId") != null &&
                    ctxGames.Any(game =>
                        game.Id == EF.Property<Guid?>(a, "_gameId") &&
                        game.Id == g.Id &&
                        game.Status == ApprovedStatus)),
                KbsCount = publicKbPdfs.Count(p => p.SharedGameId == g.Id),
                // ContributorsCount: same A.3a approximation (distinct Toolkit.OwnerUserId)
                // — AgentDefinition / VectorDocument lack a CreatedBy column. Tracked
                // limitation; full DISTINCT(UserId) over Toolkits ∪ Agents ∪ KBs needs
                // entity changes deferred per spec.
                ContributorsCount = ctxToolkits
                    .Where(t =>
                        !t.IsDefault &&
                        t.OwnerUserId != null &&
                        ctxGames.Any(game =>
                            game.Id == t.GameId &&
                            game.Id == g.Id &&
                            game.Status == ApprovedStatus))
                    .Select(t => t.OwnerUserId)
                    .Distinct()
                    .Count(),
                // IsNew indicator at the detail level uses the same NewThisWeekCount
                // formula as the search handler so the badge stays consistent
                // between index card and detail page.
                NewThisWeekCount =
                    ctxToolkits.Count(t =>
                        !t.IsDefault &&
                        t.CreatedAt >= newCutoff &&
                        ctxGames.Any(game =>
                            game.Id == t.GameId &&
                            game.Id == g.Id &&
                            game.Status == ApprovedStatus)) +
                    ctxAgents.Count(a =>
                        EF.Property<Guid?>(a, "_gameId") != null &&
                        a.CreatedAt >= newCutoff &&
                        ctxGames.Any(game =>
                            game.Id == EF.Property<Guid?>(a, "_gameId") &&
                            game.Id == g.Id &&
                            game.Status == ApprovedStatus)) +
                    publicKbPdfs.Count(p =>
                        p.SharedGameId == g.Id &&
                        ctxVectors.Any(vd => vd.PdfDocumentId == p.Id && vd.IndexedAt >= newCutoff))
            })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        var toolkitsCount = aggregates?.ToolkitsCount ?? 0;
        var agentsCount = aggregates?.AgentsCount ?? 0;
        var kbsCount = aggregates?.KbsCount ?? 0;
        var contributorsCount = aggregates?.ContributorsCount ?? 0;
        var newThisWeekCount = aggregates?.NewThisWeekCount ?? 0;

        var hasKnowledgeBase = kbsCount > 0;
        var isTopRated = game.AverageRating.HasValue && game.AverageRating.Value >= _topRatedThreshold;
        // IsNew uses the same `>= 2` threshold as the index chip (mockup
        // sp3-shared-games.jsx:127) for cross-page consistency.
        var isNew = newThisWeekCount >= 2;

        // Issue #1852 (Gap A): CoverUrlResolver requires the EF entity (carries both
        // PdfCoverR2Key and WikidataCoverR2Key). The domain aggregate only exposes
        // PdfCoverR2Key, so we load the entity here from the already-open DbContext.
        // _context.SharedGames is already queried above (aggregates query), so EF's
        // identity map will typically satisfy this from its first-level cache.
        // Epic #3470 Slice 2: eager-load CoverAssignments so the per-context (Hero)
        // resolver can honor an admin override; without the Include it silently falls
        // through to the implicit precedence (the assignment appears ignored).
        var sharedGameEntity = await _context.SharedGames
            .AsNoTracking()
            .Include(g => g.CoverAssignments)
            .Where(g => g.Id == gameId)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        // Epic #3470 Slice 2 — the detail page is the sole Hero surface, so resolve the
        // cover for the Hero context (admin per-context override → implicit precedence
        // fall-through) AND its winning source. Source-aware so the attribution footer
        // follows the actual image (Slice 1d-a: previously emitted Wikidata license/
        // attribution unconditionally, even for a PDF/BGG-sourced cover).
        string? coverUrl = null;
        string? coverLicense = null, coverAttribution = null, coverSourceUrl = null;
        string? socialCoverUrl = null;
        double coverFocalX = 0.5, coverFocalY = 0.5;
        if (sharedGameEntity is not null)
        {
            var cover = await CoverUrlResolver
                .ResolveForContextWithSourceAsync(sharedGameEntity, CoverContext.Hero, _blobStorage)
                .ConfigureAwait(false);
            coverUrl = cover.Url;
            coverFocalX = cover.FocalX;
            coverFocalY = cover.FocalY;
            (coverLicense, coverAttribution, coverSourceUrl) =
                CoverAttribution.ForWinningSource(cover.Kind, sharedGameEntity);

            // Epic #3470 Slice 2d (AC-2) — the Social-context cover feeds the FE OpenGraph
            // meta (#3452). Independent of the Hero cover; falls through to the implicit
            // precedence when no Social override is pinned.
            socialCoverUrl = await CoverUrlResolver
                .ResolveForContextAsync(sharedGameEntity, CoverContext.Social, _blobStorage)
                .ConfigureAwait(false);
        }

        return new SharedGameDetailDto(
            game.Id,
            game.BggId,
            game.Title,
            game.YearPublished,
            game.Description,
            game.MinPlayers,
            game.MaxPlayers,
            game.PlayingTimeMinutes,
            game.MinAge,
            game.ComplexityRating,
            game.AverageRating,
            game.ImageUrl,
            game.ThumbnailUrl,
            rulesDto,
            game.Status,
            game.CreatedBy,
            game.ModifiedBy,
            game.CreatedAt,
            game.ModifiedAt,
            faqDtos,
            errataDtos,
            designerDtos,
            publisherDtos,
            categoryDtos,
            mechanicDtos,
            // === A.4 extensions ===
            toolkitPreviews,
            agentPreviews,
            kbPreviews,
            toolkitsCount,
            agentsCount,
            kbsCount,
            contributorsCount,
            hasKnowledgeBase,
            isTopRated,
            isNew,
            CoverUrl: coverUrl,
            // Epic #3470 Slice 1d-a — source-aware attribution (read from the entity, gated
            // on the winning cover source; was emitted unconditionally from the aggregate).
            CoverLicense: coverLicense,
            CoverAttribution: coverAttribution,
            CoverSourceUrl: coverSourceUrl,
            SocialCoverUrl: socialCoverUrl,
            CoverFocalX: coverFocalX,
            CoverFocalY: coverFocalY,
            // #5305 — la tinta effettiva, dalle colonne dell'entità già caricata qui sopra.
            Tint: GameTintPicker.Effective(sharedGameEntity?.TintOverride, sharedGameEntity?.TintAuto),
            TintIsOverridden: sharedGameEntity?.TintOverride is not null);
    }
}
