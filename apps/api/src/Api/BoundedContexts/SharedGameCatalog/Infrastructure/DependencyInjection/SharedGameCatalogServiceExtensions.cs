using Api.Observability;
using Api.SharedKernel.Constants;
using Api.BoundedContexts.SharedGameCatalog.Application.Configuration;
using Api.BoundedContexts.SharedGameCatalog.Application.Jobs;
using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.BoundedContexts.SharedGameCatalog.Application.Services.BackgroundAnalysis;
using Api.BoundedContexts.SharedGameCatalog.Application.Services.MechanicExtractor;
using Api.BoundedContexts.SharedGameCatalog.Application.Services.MechanicExtractor.Guardrails;
using Api.BoundedContexts.SharedGameCatalog.Domain.Repositories;
using Api.BoundedContexts.SharedGameCatalog.Domain.Services;
using Api.BoundedContexts.SharedGameCatalog.Infrastructure.Providers;
using Api.BoundedContexts.SharedGameCatalog.Infrastructure.Repositories;
using Api.BoundedContexts.SharedGameCatalog.Infrastructure.Resilience;
using Api.BoundedContexts.SharedGameCatalog.Infrastructure.Services;
using Api.Services.Pdf;
using Api.SharedKernel.Infrastructure.Http;
using Api.SharedKernel.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Quartz;

// Issue #3918: Catalog Trending Analytics Service

namespace Api.BoundedContexts.SharedGameCatalog.Infrastructure.DependencyInjection;

/// <summary>
/// Dependency injection extensions for SharedGameCatalog bounded context.
/// </summary>
internal static class SharedGameCatalogServiceExtensions
{
    /// <summary>
    /// Registers all SharedGameCatalog bounded context services.
    /// Issue #2370 Phase 1
    /// Issue #2454: Background processing services
    /// </summary>
    public static IServiceCollection AddSharedGameCatalogContext(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // Issue #2454: Configure background analysis options
        services.Configure<BackgroundAnalysisOptions>(
            configuration.GetSection(BackgroundAnalysisOptions.SectionName));

        // Issue #525 / M1.3: Mechanic guardrail thresholds (ADR-051).
        services.Configure<MechanicGuardrailOptions>(
            configuration.GetSection(MechanicGuardrailOptions.SectionName));

        // #2951: Mechanic Extractor default LLM provider/model — config-driven so the wired
        // default (DeepSeek) can be overridden per-environment without a redeploy when it is
        // unavailable (e.g. credit exhausted → 402). Routing is by model name (ADR-007).
        services.Configure<MechanicExtractorLlmOptions>(
            configuration.GetSection(MechanicExtractorLlmOptions.SectionName));


        // Register repositories
        services.AddScoped<ISharedGameRepository, SharedGameRepository>();
        services.AddScoped<ISharedGameDeleteRequestRepository, SharedGameDeleteRequestRepository>();
        services.AddScoped<ISharedGameDocumentRepository, SharedGameDocumentRepository>(); // Issue #2391 Sprint 1
        services.AddScoped<IGameStateTemplateRepository, GameStateTemplateRepository>(); // Issue #2400 Sprint 3
        services.AddScoped<IRulebookAnalysisRepository, RulebookAnalysisRepository>(); // Issue #2402 Sprint 3
        services.AddScoped<IMechanicAnalysisRepository, MechanicAnalysisRepository>(); // Issue #523: M1.1 Mechanic Analysis persistence
        services.AddScoped<IMechanicCardRepository, MechanicCardRepository>(); // #527: M1.5 Mechanic Card persistence
        services.AddScoped<IMechanicGoldenClaimRepository, MechanicGoldenClaimRepository>(); // ADR-051 Sprint 1 / Task 15: golden claims
        services.AddScoped<IMechanicGoldenBggTagRepository, MechanicGoldenBggTagRepository>(); // ADR-051 Sprint 1 / Task 15: BGG mechanic tags
        services.AddScoped<IMechanicAnalysisMetricsRepository, MechanicAnalysisMetricsRepository>(); // ADR-051 Sprint 1 / Task 15: metrics snapshots
        services.AddScoped<ICertificationThresholdsConfigRepository, CertificationThresholdsConfigRepository>(); // ADR-051 Sprint 1 / Task 15: thresholds config
        services.AddScoped<IMechanicRecalcJobRepository, MechanicRecalcJobRepository>(); // ADR-051 Sprint 2 / Task 7: async recalc job persistence + SKIP LOCKED claim
        services.AddScoped<ICatalogSyncRunRepository, CatalogSyncRunRepository>(); // #1861: F4-A6 catalog sync run history
        services.AddScoped<IEnrichmentQueueRepository, EnrichmentQueueRepository>(); // #1874: queued BGG enrichment requests
        services.AddScoped<IEnrichmentAttemptRepository, EnrichmentAttemptRepository>(); // #1874: BGG enrichment outcome history
        services.AddScoped<IWikidataCoverEnrichmentAttemptRepository, WikidataCoverEnrichmentAttemptRepository>(); // #1823 M9: Wikidata cover enrichment outcome history
        services.AddScoped<ICatalogSeedDraftRepository, CatalogSeedDraftRepository>(); // #1903 M1.5
        services.AddScoped<IShareRequestRepository, ShareRequestRepository>(); // Issue #2724: CreateShareRequest
        services.AddScoped<IBadgeRepository, BadgeRepository>(); // Issue #2731: Badge gamification system
        services.AddScoped<IUserBadgeRepository, UserBadgeRepository>(); // Issue #2731: User badge awards
        services.AddScoped<IContributorRepository, ContributorRepository>(); // Issue #2735: Contributor stats endpoints
        services.AddScoped<IGameAnalyticsEventRepository, GameAnalyticsEventRepository>(); // Issue #3918: Trending analytics
        services.AddScoped<ISharedGameTranslationRepository, SharedGameTranslationRepository>(); // Issue #2339: Shared game non-EN translations
        services.AddScoped<IGameTitleResolver, GameTitleResolver>(); // Issue #2339: Batch translation enricher for list queries
        services.AddScoped<ISharedGameCacheInvalidator, SharedGameCacheInvalidator>(); // #4603: unico punto di evizione di dettaglio e lista
        services.AddScoped<IGameTintSweep, GameTintSweep>(); // #5305: tinta del gioco dalla copertina della card
        services.AddScoped<ICatalogKbFlagProjection, CatalogKbFlagProjection>(); // #5280: has_knowledge_base ricalcolato dalla fonte

        // Register domain services
        services.AddScoped<DocumentVersioningService>(); // Issue #2391 Sprint 1
        services.AddScoped<TemplateVersioningService>(); // Issue #2400 Sprint 3
        services.AddScoped<IBadgeEvaluator, BadgeEvaluator>(); // Issue #2728: Badge assignment logic

        // Register application services
        services.AddScoped<IGameStateSchemaGenerator, LlmGameStateSchemaGenerator>(); // Issue #2400 Sprint 3
        services.AddScoped<IQuickQuestionGenerator, LlmQuickQuestionGenerator>(); // Issue #2401 Sprint 3
        services.AddScoped<IRulebookAnalyzer, LlmRulebookAnalyzer>(); // Issue #2402 Sprint 3

        // Issue #2454: Background analysis services
        services.AddScoped<IRulebookOverviewExtractor, LlmRulebookOverviewExtractor>();
        services.AddScoped<ISemanticChunker, EmbeddingBasedSemanticChunker>();
        services.AddScoped<IRulebookChunkAnalyzer, LlmRulebookChunkAnalyzer>();
        services.AddScoped<IRulebookMerger, LlmRulebookMerger>();
        services.AddScoped<IBackgroundRulebookAnalysisOrchestrator, BackgroundRulebookAnalysisOrchestrator>();

        // ISSUE-524 / M1.2: Mechanic Extractor services (ADR-051).
        // Pipeline flow: handler → create Draft aggregate → enqueue IMechanicAnalysisExecutor
        // on a fresh DI scope → executor loads aggregate, runs IMechanicAnalysisPipeline,
        // parses with MechanicOutputParser, persists, publishes domain events.
        // Singleton: prompts are embedded assembly resources + internal ConcurrentDictionary cache.
        // Scoped would silently defeat the cache (new instance per request).
        services.AddSingleton<IMechanicPromptProvider, EmbeddedMechanicPromptProvider>();
        // Issue #525 / M1.3: guardrail chain (T1 quote cap, T3a citation presence, T4 page/substring,
        // T2 long-verbatim, T3b grounding) — evaluated cheapest-first / fail-fast by the orchestrator.
        services.AddScoped<IMechanicGuardrail, QuoteCapGuardrail>();
        services.AddScoped<IMechanicGuardrail, CitationPresenceGuardrail>();
        // T5 (claims v3 structure) is advisory: flags claims, never fails the section nor retries.
        services.AddScoped<IMechanicGuardrail, RuleStructureGuardrail>();
        services.AddScoped<IMechanicGuardrail, PageSubstringGuardrail>();
        services.AddScoped<IMechanicGuardrail, RejectionSamplingGuardrail>();
        services.AddScoped<IMechanicGuardrail, GroundingGuardrail>();
        services.AddScoped<IMechanicOutputValidator, MechanicOutputValidator>();
        services.AddScoped<IAnalysisCostEstimator, AnalysisCostEstimator>();
        services.AddScoped<IMechanicAnalysisPipeline, MechanicAnalysisPipeline>();
        services.AddScoped<IMechanicAnalysisExecutor, MechanicAnalysisExecutor>();

        // ADR-051 Sprint 1 / Task 18: AI comprehension validation - matching engine + keyword extractor.
        // Consumed by CalculateMechanicAnalysisMetricsCommand to compute coverage/page-accuracy/BGG-match
        // percentages by comparing analysis claims against curated golden claims + BGG mechanic tags.
        services.AddScoped<IKeywordExtractor, BagOfWordsKeywordExtractor>();
        services.AddScoped<IMechanicMatchingEngine, MechanicMatchingEngine>();

        // ADR-051 Sprint 1: Bounded-context embedding adapter.
        // Wraps Api.Services.IEmbeddingService to satisfy the narrow domain abstraction
        // consumed by the golden-claim CRUD handlers and CalculateMechanicAnalysisMetricsHandler.
        // CLAUDE.md pitfall #2565: register both the interface and the implementation.
        services.AddScoped<IEmbeddingService, EmbeddingServiceAdapter>();

        // Issue #2729: Review lock configuration service with caching (Singleton for cache sharing)
        services.AddSingleton<IReviewLockConfigService, ReviewLockConfigService>();

        // Register Unit of Work (shared across bounded contexts)
        services.AddScoped<IUnitOfWork, EfCoreUnitOfWork>();

        // Issue #2729: Quartz.NET job registration for review lock auto-release
        // Issue #2807: Quartz.NET job registration for top contributor badge assignment
        // Note: Quartz scheduler is configured globally in Administration context.
        // Only register job definition here - do NOT call AddQuartzHostedService (would duplicate).
        services.AddQuartz(q =>
        {
            // Register auto-release expired reviews job
            q.AddJob<AutoReleaseExpiredReviewsJob>(opts => opts
                .WithIdentity("auto-release-expired-reviews-job", "shared-game-catalog")
                .StoreDurably(true));

            // Trigger: Run every 5 minutes
            q.AddTrigger(opts => opts
                .ForJob("auto-release-expired-reviews-job", "shared-game-catalog")
                .WithIdentity("auto-release-expired-reviews-trigger", "shared-game-catalog")
                .WithSimpleSchedule(x => x
                    .WithIntervalInMinutes(5)
                    .RepeatForever())
                .WithDescription("Runs every 5 minutes to auto-release expired review locks"));

            // #5305: la tinta dei giochi del catalogo, calcolata dalla copertina della card.
            q.AddJob<GameTintSweepJob>(opts => opts
                .WithIdentity("game-tint-sweep-job", "shared-game-catalog")
                .StoreDurably(true));

            q.AddTrigger(opts => opts
                .ForJob("game-tint-sweep-job", "shared-game-catalog")
                .WithIdentity("game-tint-sweep-trigger", "shared-game-catalog")
                .WithSimpleSchedule(x => x
                    .WithIntervalInMinutes(GameTintSweepJob.IntervalMinutes)
                    .RepeatForever())
                .WithDescription("Computes the tint of catalog games from their card cover (#5305)"));

            // Register top contributor badge job (Issue #2807)
            q.AddJob<TopContributorBadgeJob>(opts => opts
                .WithIdentity("top-contributor-badge-job", "shared-game-catalog")
                .StoreDurably(true));

            // Trigger: monthly, on the 1st at midnight UTC (#5136). The cron was "0 0 1 * * ?" (seconds, minutes, hours:
            // every day at 01:00) while this description said monthly; the job judges the month just closed.
            q.AddTrigger(opts => opts
                .ForJob("top-contributor-badge-job", "shared-game-catalog")
                .WithIdentity("top-contributor-badge-trigger", "shared-game-catalog")
                // In UTC explicitly: Quartz reads a cron in the server's local zone, and the month is judged in UTC.
                // Daily, not monthly: every run of a month judges the same closed month, so the result is the same, and
                // a restart at midnight on the 1st does not lose the month (the store is in memory; review of #5137).
                .WithCronSchedule("0 0 0 * * ?", cron => cron.InTimeZone(TimeZoneInfo.Utc))
                .WithDescription("Runs daily at midnight UTC to award the leaderboard badges of the month just closed"));

            // Issue #3918: Register trending calculation job
            q.AddJob<CalculateTrendingJob>(opts => opts
                .WithIdentity("calculate-trending-job", "shared-game-catalog")
                .StoreDurably(true));

            // Trigger: Run daily at 03:00 UTC
            q.AddTrigger(opts => opts
                .ForJob("calculate-trending-job", "shared-game-catalog")
                .WithIdentity("calculate-trending-trigger", "shared-game-catalog")
                .WithCronSchedule("0 0 3 * * ?")
                .WithDescription("Runs daily at 03:00 UTC to pre-compute trending game scores"));

            // Issue #613: Register scheduled bulk invalidation job — defensive
            // safety net catching any cache staleness left behind by a permanent
            // event-handler retry exhaustion (e.g. multi-minute Redis outage).
            q.AddJob<ScheduledBulkInvalidationJob>(opts => opts
                .WithIdentity("scheduled-bulk-invalidation-job", "shared-game-catalog")
                .StoreDurably(true));

            // Trigger: Run every 15 minutes
            q.AddTrigger(opts => opts
                .ForJob("scheduled-bulk-invalidation-job", "shared-game-catalog")
                .WithIdentity("scheduled-bulk-invalidation-trigger", "shared-game-catalog")
                .WithCronSchedule("0 */15 * * * ?")
                .WithDescription("Runs every 15 min to evict shared-game detail tags for top-N most-viewed games and the search-games list tag"));
        });

        // #3495: DNS-resolution seam shared by the SSRF connect pin (promoted to
        // Api.SharedKernel.Infrastructure.Http in fix 3/N so every egress sink can share it).
        services.TryAddSingleton<IDnsResolver, SystemDnsResolver>();

        // Gap G2: BGG cover re-upload service (typed HttpClient pattern). 10s timeout — BGG CDN
        // images are typically < 500 KB (BggCoverDownloader stream-caps the body at 10MB).
        // #3495: ConfigureSsrfPin resolves once and dials the validated IP, so DNS-rebinding and
        // redirect-to-internal are closed by construction on EVERY connection (the initial
        // request and each of the ≤5 auto-redirect hops).
        AddBggCoverDownloader(services);

        // #3495 fix 5/N: the arbitrary-URL manual/PDF download client (SsrfSafeHttpClient) — the
        // prerequisite egress client for #3470 Slice 3. Pinned like the cover clients, but with
        // AllowAutoRedirect=false so the client follows redirects itself through an HTTPS-only
        // per-hop scheme gate (the pin only re-checks the IP). 30s timeout accommodates larger PDFs.
        AddSsrfSafeHttpClient(services);

        // Issue #1903 M5.2: register HttpClients, keyed catalog providers,
        // aggregator, and Quartz CatalogSeedFetchJob.
        RegisterCatalogSeedProviders(services);
        RegisterCatalogSeedFetchJob(services);

        // Issue #1903 M7.1: monthly BGG ToS hash watcher (spec §8.5.6).
        RegisterBggTosWatcherJob(services);

        // Issue #1903 M6.1: in-memory SSE event broadcaster for the admin
        // catalog seed pipeline. Singleton so the Quartz job publisher and
        // HTTP SSE subscribers share state across the process.
        services.AddSingleton<ICatalogSeedStreamService, CatalogSeedStreamService>();

        // Issue #1903 M7.2: kill-switch feature flag backed by IConfigurationService.
        // Scoped to match the lifetime of the underlying IConfigurationService.
        services.AddScoped<ICatalogSeedFeatureFlag, CatalogSeedFeatureFlag>();

        // Issue #1823 Phase B (ADR DEC-3e): single shared Wikimedia rate-limiter
        // coordinates the 5 RPS cap across Wikidata SPARQL + Commons API consumers.
        // Singleton — token bucket state is process-scoped; DEC-3e locks single-pod
        // batch (HPA=1), so an in-memory limiter is sufficient.
        services.AddSingleton<IWikimediaRateLimiter, InMemoryWikimediaRateLimiter>();

        // Issue #1823 Phase B M6 (ADR DEC-3d + DEC-3d-1 LOCKED 2026-06-20, issue #2055):
        // WebP variant generator backed by Magick.NET-Q8-AnyCPU 14.x (Apache 2.0,
        // ~70MB native deps) — replaced SixLabors.ImageSharp 3.1.12 which switched
        // to the Six Labors Split License (commercial use requires paid license).
        // Produces 200x300 aspect-ratio-preserving center crops at WebP quality 85
        // for R2-hosted cover thumbnails. Singleton — the generator is stateless
        // and Magick.NET's encoder/decoder pipeline is thread-safe.
        services.AddSingleton<IWebpVariantGenerator, WebpVariantGenerator>();
        services.AddSingleton<ICoverDominantColorExtractor, CoverDominantColorExtractor>(); // #5305: tinta del gioco

        // Issue #1823 Phase B (ADR DEC-3h): R2 cover upload pipeline. Singleton
        // because the underlying AmazonS3Client is thread-safe and reuses
        // a connection pool — matching the BlobStorageServiceFactory lifetime.
        // CLAUDE.md pitfall #2565: register both the interface and the
        // implementation.
        //
        // #3886: la nota precedente diceva che «se STORAGE_PROVIDER non è "s3" la pipeline resta
        // registrata ma UploadAsync lancia alla prima chiamata». Non è così: la factory legge le
        // S3_* e lancia alla RISOLUZIONE, non all'uso — quindi il difetto non colpisce l'upload di
        // una cover, colpisce ogni richiesta che risolve un consumer di questa pipeline.
        RegisterCoverR2UploadPipeline(services, configuration);

        // Issue #2947 — BGG cover R2 upload pipeline (deterministic key). Same
        // S3_* config + lifetime as RegisterCoverR2UploadPipeline. Register both
        // the interface and the concrete type (CLAUDE.md pitfall #2565).
        RegisterBggCoverUploadPipeline(services, configuration);

        // Issue #1823 Wave 3 M9 (ADR DEC-3j): retry/dead-letter classifier for
        // the WikidataCoverEnrichmentJob scheduler. Stateless + thread-safe —
        // singleton lifetime.
        services.AddSingleton<IWikidataCoverEnrichmentRetryPolicy, WikidataCoverEnrichmentRetryPolicy>();

        // Issue #1823 Wave 3 M12: single source of truth for the enrich+record
        // workflow (M9 scheduler + M12 admin trigger endpoint). Scoped — uses
        // the request UoW + repository.
        services.AddScoped<IWikidataCoverEnrichmentRunner, WikidataCoverEnrichmentRunner>();

        // Issue #1823 Phase E F4 + Issue #2256: SSE pub/sub for live admin
        // dead-letter row updates. Default = in-memory (single-pod, ADR DEC-3e).
        // Setting WIKIDATA_SSE_BACKPLANE=redis switches to the Redis pub/sub
        // backplane for multi-pod fan-out — the SSE endpoint contract and
        // publisher (M9 scheduler / M12 trigger) are unchanged.
        services.AddWikidataEnrichmentEventBroadcaster(configuration);

        // Issue #2470 (DEC-C): FE↔BE correlation for the SSE starvation
        // alert. The wikidata-dead-letters page POSTs a heartbeat every 30s
        // while open; the tracker exposes the count via the
        // meepleai_wikidata_sse_admin_clients_connected gauge. Singleton so
        // the TTL'd map survives across requests.
        services.AddSingleton<IWikidataAdminClientHeartbeatTracker, WikidataAdminClientHeartbeatTracker>();

        // Issue #2470: hosted service that binds the static
        // MeepleAiMetrics SSE gauges to runtime sources (broadcaster +
        // tracker) once DI is wired. See class remarks re: idempotent re-bind.
        services.AddHostedService<WikidataSseGaugeBinder>();

        // Issue #1823 Wave 3 M9: Quartz scheduler for batch Wikidata cover
        // enrichment. Runs every 1 minute (HPA=1 per DEC-3e). [DisallowConcurrentExecution]
        // on the job class is the belt-and-braces guarantee that we never have
        // two ticks executing simultaneously.
        RegisterWikidataCoverEnrichmentJob(services);

        // Issue #1823 Wave 3 retention sweep (ADR DEC-3j): Quartz job that
        // deletes dead-letter rows older than 7 days. Runs daily at 03:00 UTC.
        RegisterWikidataCoverDeadLetterRetentionJob(services);

        // Issue #534 ME-M3.2: hourly job that aggregates mechanic-card feedback and
        // auto-suppresses cards breaching the admin-tunable thresholds.
        RegisterMechanicCardAutoSuppressionJob(services);

        // Issue #4503: every 15 minutes, rejects mechanic analyses left in Draft past the configured age by a
        // pipeline that died with the process, so they stop holding their (game, PDF, prompt) slot.
        RegisterMechanicAnalysisStaleDraftExpirationJob(services);

        // Issue #1823 Wave 3 M15 (ADR DEC-3i): Quartz quarterly cron that
        // resets WikidataQidLastVerifiedAt on stale games (>90gg) so the M9
        // scheduler picks them up for re-enrichment. Runs every 3 months at
        // 04:00 UTC.
        RegisterWikidataQuarterlyReVerificationJob(services);

        // MediatR handlers are auto-registered via assembly scanning in Program.cs

        return services;
    }

    /// <summary>
    /// Issue #1823 Phase B (ADR DEC-3h) — registers
    /// <see cref="ICoverR2UploadPipeline"/> as a singleton backed by a
    /// lazily-constructed <see cref="Amazon.S3.IAmazonS3"/> client. The S3
    /// client is built from the same <c>S3_*</c> env vars used by
    /// <see cref="BlobStorageServiceFactory"/> so we don't drift on
    /// endpoint/credentials between the two consumers. Singleton lifetime
    /// matches the long-lived AWS SDK client (thread-safe + connection pool).
    /// </summary>
    private static void RegisterCoverR2UploadPipeline(IServiceCollection services, IConfiguration configuration)
    {
        // #3886 (stesso difetto di #3363, altro bounded context): la factory pretende le S3_* e
        // lancia alla RISOLUZIONE. Il consumer viene risolto da MediatR mentre costruisce l'handler,
        // quindi in un ambiente local-storage la richiesta moriva con
        // «S3_ENDPOINT is required» PRIMA di entrare nell'handler — 500 su qualunque input, non solo
        // sul percorso che carica una cover. Misurato sul wizard: un PdfDocumentId inesistente
        // rispondeva 500 invece del 404 che l'handler avrebbe prodotto.
        //
        // Come in #3363: si registra SOLO con STORAGE_PROVIDER=s3 (stesso criterio di
        // BlobStorageServiceFactory). In locale resta non registrata, l'iniezione opzionale risolve
        // a null e il passo cover — che è arricchimento best-effort — si salta.
        var storageProvider = configuration["STORAGE_PROVIDER"]?.ToLowerInvariant() ?? "local";
        if (!string.Equals(storageProvider, "s3", StringComparison.Ordinal))
        {
            return;
        }

        services.AddSingleton<ICoverR2UploadPipeline>(sp =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            var logger = sp.GetRequiredService<ILogger<CoverR2UploadPipeline>>();

            var options = new S3StorageOptions
            {
                Endpoint = config["S3_ENDPOINT"] ?? throw new InvalidOperationException("S3_ENDPOINT is required for CoverR2UploadPipeline"),
                AccessKey = config["S3_ACCESS_KEY"] ?? throw new InvalidOperationException("S3_ACCESS_KEY is required for CoverR2UploadPipeline"),
                SecretKey = config["S3_SECRET_KEY"] ?? throw new InvalidOperationException("S3_SECRET_KEY is required for CoverR2UploadPipeline"),
                BucketName = config["S3_BUCKET_NAME"] ?? throw new InvalidOperationException("S3_BUCKET_NAME is required for CoverR2UploadPipeline"),
                Region = config["S3_REGION"] ?? "auto",
                ForcePathStyle = bool.TryParse(config["S3_FORCE_PATH_STYLE"], out var forcePathStyle) && forcePathStyle,
            };

            var s3Config = new Amazon.S3.AmazonS3Config
            {
                ServiceURL = options.Endpoint,
                ForcePathStyle = options.ForcePathStyle,
                AuthenticationRegion = options.Region,
            };

            if (!string.Equals(options.Region, "auto", StringComparison.Ordinal)
                && Amazon.RegionEndpoint.GetBySystemName(options.Region) != null)
            {
                s3Config.RegionEndpoint = Amazon.RegionEndpoint.GetBySystemName(options.Region);
            }

            var credentials = new Amazon.Runtime.BasicAWSCredentials(options.AccessKey, options.SecretKey);
            var s3Client = new Amazon.S3.AmazonS3Client(credentials, s3Config);

            // Issue #1357: R2 rejects x-amz-tagging-directive; strip it
            // defensively (same hook used by BlobStorageServiceFactory).
            s3Client.BeforeRequestEvent += BlobStorageServiceFactory.StripUnsupportedR2Headers;

            return new CoverR2UploadPipeline(s3Client, options, logger);
        });
    }

    /// <summary>
    /// Issue #2947 — registers <see cref="IBggCoverUploadPipeline"/> as a
    /// singleton backed by a lazily-constructed <see cref="Amazon.S3.IAmazonS3"/>
    /// client. Mirrors <see cref="RegisterCoverR2UploadPipeline"/> (same S3_* env
    /// vars, same R2 header-strip hook, same singleton lifetime).
    /// </summary>
    private static void RegisterBggCoverUploadPipeline(IServiceCollection services, IConfiguration configuration)
    {
        // #3886 (stesso difetto di #3363, altro bounded context): la factory pretende le S3_* e
        // lancia alla RISOLUZIONE. Il consumer viene risolto da MediatR mentre costruisce l'handler,
        // quindi in un ambiente local-storage la richiesta moriva con
        // «S3_ENDPOINT is required» PRIMA di entrare nell'handler — 500 su qualunque input, non solo
        // sul percorso che carica una cover. Misurato sul wizard: un PdfDocumentId inesistente
        // rispondeva 500 invece del 404 che l'handler avrebbe prodotto.
        //
        // Come in #3363: si registra SOLO con STORAGE_PROVIDER=s3 (stesso criterio di
        // BlobStorageServiceFactory). In locale resta non registrata, l'iniezione opzionale risolve
        // a null e il passo cover — che è arricchimento best-effort — si salta.
        var storageProvider = configuration["STORAGE_PROVIDER"]?.ToLowerInvariant() ?? "local";
        if (!string.Equals(storageProvider, "s3", StringComparison.Ordinal))
        {
            return;
        }

        services.AddSingleton<IBggCoverUploadPipeline>(sp =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            var logger = sp.GetRequiredService<ILogger<BggCoverUploadPipeline>>();
            return BuildBggCoverUploadPipeline(config, logger);
        });
    }

    /// <summary>
    /// Test seam (Issue #2947): registers only the BGG cover pipeline against a
    /// caller-supplied service collection so a DI-resolution unit test can verify
    /// the registration without spinning up the whole catalog context. The caller
    /// MUST have already registered an <see cref="IConfiguration"/> on the same
    /// collection (the singleton factory resolves it via
    /// <c>sp.GetRequiredService&lt;IConfiguration&gt;()</c>).
    /// </summary>
    /// <remarks>
    /// #3886: il seam prende ora la <see cref="IConfiguration"/> perché la registrazione è
    /// condizionata a <c>STORAGE_PROVIDER=s3</c>. Un test che vuole la pipeline registrata deve
    /// dirlo esplicitamente, com'è giusto: è la stessa condizione che vale in produzione.
    /// </remarks>
    internal static void RegisterBggCoverUploadPipelineForTests(
        IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddLogging();
        RegisterBggCoverUploadPipeline(services, configuration);
    }

    /// <summary>
    /// Issue #3495 fix 3/N — registers the BGG cover-download typed <see cref="HttpClient"/> with
    /// the SSRF connect-pin (<c>ConfigureSsrfPin</c>) as its primary handler. Extracted so the prod
    /// registration and the DI test seam (<see cref="AddBggCoverDownloaderForTests"/>) share the
    /// exact same pin wiring — drop the pin here and both prod and the fail-closed test lose it.
    /// </summary>
    private static void AddBggCoverDownloader(IServiceCollection services) =>
        services.AddHttpClient<IBggCoverDownloader, BggCoverDownloader>(client =>
        {
            // Outer wall-clock ceiling for the whole exchange, INCLUDING the streamed 10MB body read
            // (HttpClient.Timeout keeps running under ResponseHeadersRead). The tight budget on the
            // connect + headers is the per-try timeout below.
            client.Timeout = TimeSpan.FromSeconds(30);
        })
        // #3495 H8/C3 (Slice E): per-sink budget + breaker. A BGG CDN outage degrades cover fetching
        // alone — it cannot open the breaker of any other sink, and the pin below stays innermost.
        .AddHttpMessageHandler(sp => new EgressResilienceHandler(
            sp.GetRequiredService<ILogger<EgressResilienceHandler>>(),
            sink: MeepleAiMetrics.EgressSinks.BggCover,
            perTryTimeout: TimeSpan.FromSeconds(10),
            failureThreshold: 3,
            samplingWindow: TimeSpan.FromSeconds(60),
            breakDuration: TimeSpan.FromMinutes(1)))
        .ConfigureSsrfPin(
            MeepleAiMetrics.EgressSinks.BggCover,
            allowedHostSuffixes: EgressAllowLists.BggCover);

    /// <summary>
    /// Issue #3495 fix 5/N — registers the hardened arbitrary-URL download client
    /// (<see cref="SsrfSafeHttpClient"/>, the #3470 Slice 3 prerequisite) with the SSRF connect-pin.
    /// <c>allowAutoRedirect: false</c> so the client follows redirects manually through an HTTPS-only
    /// per-hop scheme gate — the connect-pin re-validates the IP of each hop but not the scheme.
    /// </summary>
    private static void AddSsrfSafeHttpClient(IServiceCollection services) =>
        services.AddHttpClient<SsrfSafeHttpClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
        })
        .ConfigureSsrfPin(MeepleAiMetrics.EgressSinks.Manual, allowAutoRedirect: false);

    /// <summary>
    /// Test seam (issue #3495 fix 3/N): registers ONLY the SSRF-pinned BGG cover-download client so
    /// a DI-resolution test can prove a private-resolving cover host fails closed at the connect-pin.
    /// The caller MUST register an <see cref="IBggCoverUploadPipeline"/> + <see cref="IDnsResolver"/>
    /// on the same collection before resolving <see cref="IBggCoverDownloader"/>.
    /// </summary>
    internal static void AddBggCoverDownloaderForTests(IServiceCollection services)
    {
        services.AddLogging();
        services.TryAddSingleton<IDnsResolver, SystemDnsResolver>();
        AddBggCoverDownloader(services);
    }

    /// <summary>
    /// Test seam (issue #3495 fix 5/N): registers ONLY the SSRF-pinned arbitrary-URL client
    /// (<see cref="SsrfSafeHttpClient"/>) so a DI-resolution test can prove a private-resolving host
    /// fails closed at the connect-pin. The caller MUST register an <see cref="IDnsResolver"/> on the
    /// same collection before resolving to override the <c>TryAddSingleton</c> default.
    /// </summary>
    internal static void AddSsrfSafeHttpClientForTests(IServiceCollection services)
    {
        services.AddLogging();
        services.TryAddSingleton<IDnsResolver, SystemDnsResolver>();
        AddSsrfSafeHttpClient(services);
    }

    private static BggCoverUploadPipeline BuildBggCoverUploadPipeline(
        IConfiguration config,
        ILogger<BggCoverUploadPipeline> logger)
    {
        var options = new S3StorageOptions
        {
            Endpoint = config["S3_ENDPOINT"] ?? throw new InvalidOperationException("S3_ENDPOINT is required for BggCoverUploadPipeline"),
            AccessKey = config["S3_ACCESS_KEY"] ?? throw new InvalidOperationException("S3_ACCESS_KEY is required for BggCoverUploadPipeline"),
            SecretKey = config["S3_SECRET_KEY"] ?? throw new InvalidOperationException("S3_SECRET_KEY is required for BggCoverUploadPipeline"),
            BucketName = config["S3_BUCKET_NAME"] ?? throw new InvalidOperationException("S3_BUCKET_NAME is required for BggCoverUploadPipeline"),
            Region = config["S3_REGION"] ?? "auto",
            ForcePathStyle = bool.TryParse(config["S3_FORCE_PATH_STYLE"], out var forcePathStyle) && forcePathStyle,
        };

        var s3Config = new Amazon.S3.AmazonS3Config
        {
            ServiceURL = options.Endpoint,
            ForcePathStyle = options.ForcePathStyle,
            AuthenticationRegion = options.Region,
        };

        if (!string.Equals(options.Region, "auto", StringComparison.Ordinal)
            && Amazon.RegionEndpoint.GetBySystemName(options.Region) != null)
        {
            s3Config.RegionEndpoint = Amazon.RegionEndpoint.GetBySystemName(options.Region);
        }

        var credentials = new Amazon.Runtime.BasicAWSCredentials(options.AccessKey, options.SecretKey);
        var s3Client = new Amazon.S3.AmazonS3Client(credentials, s3Config);

        // Issue #1357: R2 rejects x-amz-tagging-directive; strip it defensively.
        s3Client.BeforeRequestEvent += BlobStorageServiceFactory.StripUnsupportedR2Headers;

        return new BggCoverUploadPipeline(s3Client, options, logger);
    }

    /// <summary>
    /// Issue #1903 M5.2 — registers Wikidata SPARQL + BGG XMLAPI2 HttpClients with
    /// the spec-mandated <c>User-Agent</c> (admin-catalog-seed; abuse@meepleai.app),
    /// then exposes the providers as keyed <see cref="ICatalogProvider"/> services
    /// (<c>"wikidata"</c> primary, <c>"bgg"</c> fallback) so
    /// <see cref="ICatalogSeedAggregator"/> can resolve them explicitly without
    /// relying on registration order.
    /// </summary>
    /// <remarks>
    /// Spec: 2026-06-04-admin-catalog-seed-design.md §7. The User-Agent string is
    /// mandatory per BGG ToS so they can reach out before legal escalation.
    /// </remarks>
    private static void RegisterCatalogSeedProviders(IServiceCollection services)
    {
        const string CatalogUserAgent = "MeepleAI/1.0 (admin-catalog-seed; abuse@meepleai.app)";

        // Spec-mandated public endpoints (2026-06-04-admin-catalog-seed-design.md §7).
        // S1075 suppressed: these are stable third-party service URLs, not internal infra.
#pragma warning disable S1075 // URIs should not be hardcoded
        const string WikidataBaseUrl = "https://query.wikidata.org/";
        const string BggBaseUrl = "https://boardgamegeek.com/";
#pragma warning restore S1075

        services.AddHttpClient<WikidataCatalogProvider>(client =>
        {
            client.BaseAddress = new Uri(WikidataBaseUrl);
            client.DefaultRequestHeaders.UserAgent.ParseAdd(CatalogUserAgent);
            client.Timeout = TimeSpan.FromSeconds(30);
        })
        // Issue #1823 Wave 3 M10 (ADR DEC-3f): circuit breaker per-client.
        // Wikidata SPARQL outage MUST NOT collapse Commons traffic and vice
        // versa — separate handler instances per typed client.
        .AddHttpMessageHandler(sp => new WikimediaCircuitBreakerHandler(
            sp.GetRequiredService<ILogger<WikimediaCircuitBreakerHandler>>(),
            clientName: "wikidata-sparql"))
        // #3495 follow-up: SSRF connect-pin — defense-in-depth on a fixed public host (DNS-rebinding).
        // ConfigureSsrfPin uses ConfigurePrimaryHttpMessageHandler (innermost), so the circuit-breaker
        // delegating handler above stays outer (CB → pin), matching the Slack registration.
        .ConfigureSsrfPin(
            MeepleAiMetrics.EgressSinks.Wikidata,
            allowedHostSuffixes: EgressAllowLists.Wikidata);

        // Issue #1823 M4 (ADR DEC-3b/3c/3e): Wikimedia Commons license fetcher.
        // Consumed by the M8 orchestrator AFTER the Wikidata SPARQL pass resolves
        // a wdt:P18 IRI to a filename. Shares the 5 RPS IWikimediaRateLimiter
        // (registered as Singleton above) with WikidataCatalogProvider so the
        // combined SPARQL + Commons traffic stays under the cap. The S1075
        // suppression below covers the public Commons API endpoint just like
        // the other catalog providers.
        //
        // #3495 Slice D (finding H1) — SUPERSEDES the #1823 M8 invariant "do NOT disable redirects".
        // The Special:FilePath 302 → upload.wikimedia.org is STILL followed (the image bytes stay
        // reachable), but by WikimediaCommonsClient through HardenedRedirectFetch instead of by the
        // handler: every hop is re-validated (HTTPS-only, default port) and the body is read under a
        // ceiling with a total wall-clock deadline. Auto-redirect must therefore be OFF, or the
        // handler would follow a downgrade before the gate could refuse it.
#pragma warning disable S1075 // URIs should not be hardcoded
        const string CommonsBaseUrl = "https://commons.wikimedia.org/";
#pragma warning restore S1075
        services.AddHttpClient<IWikimediaCommonsClient, WikimediaCommonsClient>(client =>
        {
            client.BaseAddress = new Uri(CommonsBaseUrl);
            client.DefaultRequestHeaders.UserAgent.ParseAdd(CatalogUserAgent);
            client.Timeout = TimeSpan.FromSeconds(30);
        })
        // Issue #1823 Wave 3 M10 (ADR DEC-3f): separate circuit breaker instance
        // from the Wikidata SPARQL client so a Commons CDN outage opens this
        // breaker independently.
        .AddHttpMessageHandler(sp => new WikimediaCircuitBreakerHandler(
            sp.GetRequiredService<ILogger<WikimediaCircuitBreakerHandler>>(),
            clientName: "commons-api"))
        // #3495 Slice D: the pin keeps owning the IP boundary per connection (each hop re-resolved,
        // upload.wikimedia.org is public → allowed), and auto-redirect is now OFF so the 3xx surfaces
        // in WikimediaCommonsClient and is followed through the hardened gate. Do NOT add any other
        // ConfigurePrimaryHttpMessageHandler here: it would override the pin.
        .ConfigureSsrfPin(
            MeepleAiMetrics.EgressSinks.Wikimedia,
            allowAutoRedirect: false,
            allowedHostSuffixes: EgressAllowLists.Wikimedia);

        services.AddHttpClient<BggCatalogProvider>(client =>
        {
            client.BaseAddress = new Uri(BggBaseUrl);
            client.DefaultRequestHeaders.UserAgent.ParseAdd(CatalogUserAgent);
            client.Timeout = TimeSpan.FromSeconds(30);
        })
        // #3495 follow-up: SSRF connect-pin — defense-in-depth on a fixed public host (DNS-rebinding).
        .ConfigureSsrfPin(
            MeepleAiMetrics.EgressSinks.Bgg,
            allowedHostSuffixes: EgressAllowLists.Bgg);

        // Keyed registration so CatalogSeedAggregator can resolve "wikidata" (primary)
        // and "bgg" (fallback) explicitly — avoids relying on registration order.
        services.AddKeyedScoped<ICatalogProvider>("wikidata", (sp, _) =>
            sp.GetRequiredService<WikidataCatalogProvider>());
        services.AddKeyedScoped<ICatalogProvider>("bgg", (sp, _) =>
            sp.GetRequiredService<BggCatalogProvider>());

        services.AddScoped<ICatalogSeedAggregator>(sp =>
        {
            var wikidata = sp.GetRequiredKeyedService<ICatalogProvider>("wikidata");
            var bgg = sp.GetRequiredKeyedService<ICatalogProvider>("bgg");
            var logger = sp.GetRequiredService<ILogger<CatalogSeedAggregator>>();
            return new CatalogSeedAggregator(wikidata, bgg, logger);
        });
    }

    /// <summary>
    /// Test seam (issue #3495 follow-up): registers the catalog-seed external egress clients via the
    /// REAL <see cref="RegisterCatalogSeedProviders"/> so a DI-resolution test can prove the SSRF
    /// connect-pin is actually applied — resolving through the production registration guards against
    /// the pin being silently dropped. Adds the ambient deps those clients need (logging, the
    /// <see cref="IDnsResolver"/> seam, the Wikimedia rate limiter). Register a controlling
    /// <see cref="IDnsResolver"/> BEFORE calling this to steer the pin (the TryAdd below won't override it).
    /// </summary>
    internal static void AddCatalogSeedProvidersForTests(IServiceCollection services)
    {
        services.AddLogging();
        services.TryAddSingleton<IDnsResolver, SystemDnsResolver>();
        services.TryAddSingleton<IWikimediaRateLimiter, InMemoryWikimediaRateLimiter>();
        RegisterCatalogSeedProviders(services);
    }

    /// <summary>
    /// Issue #1823 Wave 3 M15 (ADR DEC-3i) — registers
    /// <see cref="WikidataQuarterlyReVerificationJob"/> with the Quartz
    /// scheduler. Runs at 04:00 UTC on the 1st day of every 3rd month
    /// (Jan / Apr / Jul / Oct). Idempotent re-runs on the same day touch
    /// zero rows.
    /// </summary>
    private static void RegisterWikidataQuarterlyReVerificationJob(IServiceCollection services)
    {
        services.AddQuartz(q =>
        {
            var jobKey = new JobKey("WikidataQuarterlyReVerificationJob", "SharedGameCatalog");

            q.AddJob<WikidataQuarterlyReVerificationJob>(opts => opts
                .WithIdentity(jobKey)
                .StoreDurably(true));

            q.AddTrigger(opts => opts
                .ForJob(jobKey)
                .WithIdentity("WikidataQuarterlyReVerificationTrigger", "SharedGameCatalog")
                // 04:00 UTC on the 1st day of every 3rd month (Jan / Apr / Jul / Oct).
                // 1 hour later than the 03:00 retention sweep so the two jobs do
                // not contend over the same connection pool.
                .WithCronSchedule("0 0 4 1 */3 ?")
                .WithDescription("Issue #1823 Wave 3 ADR DEC-3i: resets WikidataQidLastVerifiedAt for SharedGames whose last verification is older than 90 days. Runs quarterly at 04:00 UTC."));
        });
    }

    /// <summary>
    /// Issue #1823 Wave 3 retention sweep (ADR DEC-3j) — registers
    /// <see cref="WikidataCoverDeadLetterRetentionJob"/> with the Quartz
    /// scheduler. Runs daily at 03:00 UTC. Idempotent: sweeping twice the same
    /// day yields zero additional deletions.
    /// </summary>
    private static void RegisterWikidataCoverDeadLetterRetentionJob(IServiceCollection services)
    {
        services.AddQuartz(q =>
        {
            var jobKey = new JobKey("WikidataCoverDeadLetterRetentionJob", "SharedGameCatalog");

            q.AddJob<WikidataCoverDeadLetterRetentionJob>(opts => opts
                .WithIdentity(jobKey)
                .StoreDurably(true));

            q.AddTrigger(opts => opts
                .ForJob(jobKey)
                .WithIdentity("WikidataCoverDeadLetterRetentionTrigger", "SharedGameCatalog")
                .WithCronSchedule("0 0 3 * * ?")
                .WithDescription("Issue #1823 Wave 3 ADR DEC-3j: deletes wikidata_cover_enrichment_attempts rows whose dead_lettered_at is older than 7 days. Runs daily at 03:00 UTC."));
        });
    }

    /// <summary>
    /// Issue #1823 Wave 3 M9 — registers <see cref="WikidataCoverEnrichmentJob"/>
    /// with the Quartz scheduler. Runs every 1 minute (single-pod batch, HPA=1
    /// per DEC-3e). The job picks up to 30 games per tick that are due for
    /// enrichment, throttling 1s between items.
    /// </summary>
    private static void RegisterWikidataCoverEnrichmentJob(IServiceCollection services)
    {
        services.AddQuartz(q =>
        {
            var jobKey = new JobKey("WikidataCoverEnrichmentJob", "SharedGameCatalog");

            q.AddJob<WikidataCoverEnrichmentJob>(opts => opts
                .WithIdentity(jobKey)
                .StoreDurably(true));

            q.AddTrigger(opts => opts
                .ForJob(jobKey)
                .WithIdentity("WikidataCoverEnrichmentTrigger", "SharedGameCatalog")
                .WithSimpleSchedule(x => x
                    .WithIntervalInMinutes(1)
                    .RepeatForever())
                .WithDescription("Issue #1823 Wave 3 M9: drives the Wikidata cover enrichment pipeline every 1 minute. DEC-3j retry + dead-letter policy is applied per game."));
        });
    }

    /// <summary>
    /// Issue #534 ME-M3.2 — registers <see cref="MechanicCardAutoSuppressionJob"/> with the Quartz
    /// scheduler. Runs at the top of every hour: aggregates <c>mechanic_card_feedback</c> into per-card
    /// counters and auto-suppresses active cards breaching the admin-tunable thresholds. Not time-critical.
    /// </summary>
    private static void RegisterMechanicCardAutoSuppressionJob(IServiceCollection services)
    {
        services.AddQuartz(q =>
        {
            var jobKey = new JobKey("MechanicCardAutoSuppressionJob", "SharedGameCatalog");

            q.AddJob<MechanicCardAutoSuppressionJob>(opts => opts
                .WithIdentity(jobKey)
                .StoreDurably(true));

            q.AddTrigger(opts => opts
                .ForJob(jobKey)
                .WithIdentity("MechanicCardAutoSuppressionTrigger", "SharedGameCatalog")
                .WithCronSchedule("0 0 * * * ?")
                .WithDescription("Issue #534 ME-M3.2: hourly aggregate of mechanic-card feedback + auto-suppression of cards breaching the admin-tunable thresholds."));
        });
    }

    /// <summary>
    /// Issue #4503 — registers <see cref="MechanicAnalysisStaleDraftExpirationJob"/> with the Quartz scheduler and binds
    /// <see cref="MechanicAnalysisStaleDraftOptions"/>. Runs every 15 minutes: the pipeline runs in memory
    /// (<c>BackgroundTaskService</c>), so a restart or a crash leaves its analysis in <c>Draft</c> for good, and the
    /// filtered unique index counts a <c>Draft</c>. The threshold (default two hours) is the age past which a
    /// <c>Draft</c> is presumed orphaned.
    /// </summary>
    private static void RegisterMechanicAnalysisStaleDraftExpirationJob(IServiceCollection services)
    {
        services.AddOptions<MechanicAnalysisStaleDraftOptions>()
            .Configure<IConfiguration>((opts, cfg) =>
                cfg.GetSection(MechanicAnalysisStaleDraftOptions.SectionKey).Bind(opts));

        services.AddQuartz(q =>
        {
            var jobKey = new JobKey("MechanicAnalysisStaleDraftExpirationJob", "SharedGameCatalog");

            q.AddJob<MechanicAnalysisStaleDraftExpirationJob>(opts => opts
                .WithIdentity(jobKey)
                .StoreDurably(true));

            q.AddTrigger(opts => opts
                .ForJob(jobKey)
                .WithIdentity("MechanicAnalysisStaleDraftExpirationTrigger", "SharedGameCatalog")
                .WithCronSchedule("0 0/15 * * * ?")
                .WithDescription("Issue #4503: every 15 minutes, reject mechanic analyses left in Draft past the configured age."));
        });
    }

    /// <summary>
    /// Issue #1903 M5.2 — registers <see cref="CatalogSeedFetchJob"/> with the
    /// Quartz scheduler. Runs every 1 minute to fetch provider data for
    /// <c>Pending</c> drafts (batch size 10, 1s inter-item throttle per spec §7).
    /// </summary>
    private static void RegisterCatalogSeedFetchJob(IServiceCollection services)
    {
        services.AddQuartz(q =>
        {
            var jobKey = new JobKey("CatalogSeedFetchJob", "SharedGameCatalog");

            q.AddJob<CatalogSeedFetchJob>(opts => opts.WithIdentity(jobKey));

            q.AddTrigger(opts => opts
                .ForJob(jobKey)
                .WithIdentity("CatalogSeedFetchTrigger", "SharedGameCatalog")
                .WithSimpleSchedule(x => x
                    .WithIntervalInMinutes(1)
                    .RepeatForever())
                .WithDescription("Fetches provider data for Pending CatalogSeedDraft entries every 1 minute"));
        });
    }

    /// <summary>
    /// Issue #1903 M7.1 — registers <see cref="BggTosWatcherJob"/> with the
    /// Quartz scheduler. Runs every 30 days at the trigger's start time + a
    /// 1-minute kickoff after process start, so the first deploy primes the
    /// singleton row almost immediately. Pure HTTP GET against the BGG ToS
    /// URL; no rate-limit concerns at monthly cadence.
    /// </summary>
    private static void RegisterBggTosWatcherJob(IServiceCollection services)
    {
        // The job uses IHttpClientFactory.CreateClient() (default client) so we
        // don't need a typed AddHttpClient registration here. AddHttpClient is
        // already exposed via Program.cs / other contexts that register typed
        // clients, which transitively registers IHttpClientFactory itself.
        services.AddHttpClient();

        services.AddQuartz(q =>
        {
            var jobKey = new JobKey("BggTosWatcherJob", "SharedGameCatalog");

            q.AddJob<BggTosWatcherJob>(opts => opts
                .WithIdentity(jobKey)
                .StoreDurably(true));

            q.AddTrigger(opts => opts
                .ForJob(jobKey)
                .WithIdentity("BggTosWatcherTrigger", "SharedGameCatalog")
                // 30-day interval (~monthly). Quartz SimpleSchedule supports hours,
                // so 24 * 30 = 720 hours.
                .WithSimpleSchedule(x => x
                    .WithIntervalInHours(24 * 30)
                    .RepeatForever())
                // Kick off 1 minute after process start so the first deploy
                // primes the singleton row without delaying boot.
                .StartAt(DateBuilder.FutureDate(1, IntervalUnit.Minute))
                .WithDescription("Monthly BGG ToS hash watcher (issue #1903 M7.1, spec §8.5.6)"));
        });
    }

    /// <summary>
    /// Registers authorization policies for SharedGameCatalog endpoints.
    /// Issue #2371 Phase 2
    /// </summary>
    public static IServiceCollection AddSharedGameCatalogPolicies(this IServiceCollection services)
    {
        services.AddAuthorizationBuilder()
            .AddPolicy("AdminOrEditorPolicy", policy =>
                policy.RequireRole("SuperAdmin", "Admin", "Editor"))
            .AddPolicy("AdminOnlyPolicy", policy =>
                policy.RequireRole("SuperAdmin", "Admin"))
            // Issue #3472: policy names referenced by endpoints via .RequireAuthorization("...")
            // but previously never registered — an unregistered policy makes the authorization
            // middleware throw "AuthorizationPolicy named 'X' was not found" → HTTP 500 at request
            // time. "AdminPolicy" (GameToolkitRoutes review routes + RemoveRag full-cleanup) mirrors
            // AdminOnlyPolicy; "EditorOnlyPolicy" (bulk approve/reject share-requests) mirrors
            // AdminOrEditorPolicy (editor tier and above — admins are never below editors).
            .AddPolicy("AdminPolicy", policy =>
                policy.RequireRole("SuperAdmin", "Admin"))
            .AddPolicy("EditorOnlyPolicy", policy =>
                policy.RequireRole("SuperAdmin", "Admin", "Editor"));

        return services;
    }
}
