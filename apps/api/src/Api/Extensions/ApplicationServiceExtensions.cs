using Api.BoundedContexts.Administration.Application.Services;
using Api.BoundedContexts.Administration.Domain.Services;
using Api.BoundedContexts.Administration.Infrastructure.DependencyInjection;
using Api.BoundedContexts.Authentication.Infrastructure.DependencyInjection;
using Api.BoundedContexts.DocumentProcessing.Infrastructure.DependencyInjection;
using Api.BoundedContexts.EntityRelationships.Infrastructure.DependencyInjection;
using Api.BoundedContexts.GameManagement.Infrastructure.DependencyInjection;
using Api.BoundedContexts.GameToolbox.Infrastructure.DependencyInjection;
using Api.BoundedContexts.GameToolkit.Infrastructure.DependencyInjection;
using Api.BoundedContexts.KnowledgeBase.Application.Evaluation.Services;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.DependencyInjection;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.EmbeddingProviders;
using Api.Helpers;
using Api.Infrastructure;
using Api.Observability;
using Api.Services.Pdf;
using Api.Services.Rag;
using Api.Services;
using Api.SharedKernel.Application;
using FluentValidation;

namespace Api.Extensions;

internal static class ApplicationServiceExtensions
{
    internal static IServiceCollection AddVectorSearchServices(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // ADR-016 Phase 2: Multi-provider embedding configuration.
        // #5469: validated at startup. A removed provider (OpenRouterLarge, OpenRouterSmall, HuggingFaceBgeM3) does not
        // bind, and a number that no member carries fails the validation: in both cases the API does not start, instead
        // of failing at the first embedding.
        services.AddOptions<EmbeddingConfiguration>()
            .Bind(configuration.GetSection(EmbeddingConfiguration.SectionName))
            .Validate(
                config => config.HasKnownProviders(),
                "Embedding:Provider and Embedding:FallbackProvider must be External, OllamaNomic or OllamaMxbai (#5469)")
            .ValidateOnStart();

        // ADR-016 Phase 2: Embedding provider factory for multi-provider support
        services.AddScoped<IEmbeddingProviderFactory, EmbeddingProviderFactory>();

        services.AddScoped<IEmbeddingService, EmbeddingService>();
        services.AddScoped<ITextChunkingService, TextChunkingService>();

        return services;
    }

    internal static IServiceCollection AddDomainServices(this IServiceCollection services)
    {
        // Game and RuleSpec services
        // Issue #1185: RuleSpecService migrated to CQRS pattern in GameManagement bounded context
        // Issue #1189: RuleSpec Comment/Diff services migrated to CQRS pattern
        services.AddScoped<Api.BoundedContexts.GameManagement.Domain.Services.RuleSpecDiffDomainService>();

        // Issue #1320: Cross-BC game data resolver (SharedGame + PrivateGame dual-source lookup)
        services.AddScoped<IGameCoreDataProvider, GameCoreDataProvider>();

        // CONFIG-01: Dynamic configuration service (still used by legacy services/helpers)
        services.AddScoped<IConfigurationService, ConfigurationService>();

        // CONFIG: Configuration wrapper (TEST-900 RC-1: enables mocking of IConfiguration extension methods)
        services.AddSingleton<IConfigurationWrapper>(sp =>
            new ConfigurationWrapper(sp.GetRequiredService<IConfiguration>()));

        // CONFIG: Configuration helper for 3-tier fallback (Database → Config → Defaults)
        services.AddScoped<ConfigurationHelper>();

        // CONFIG-05: Feature flags service
        services.AddScoped<IFeatureFlagService, FeatureFlagService>();

        return services;
    }

    internal static IServiceCollection AddAiServices(this IServiceCollection services)
    {
        // ISSUE-958: ILlmService now registered in KnowledgeBaseServiceExtensions as HybridLlmService
        // (Removed old LlmService registration to prevent duplicate)

        // AI-09: Language detection for multi-language support
        services.AddSingleton<ILanguageDetectionService, LanguageDetectionService>();

        // AI-05: AI response caching (PERF-03: Changed from Singleton to Scoped due to MeepleAiDbContext dependency)
        services.AddScoped<IAiResponseCacheService, AiResponseCacheService>();

        // SOLID Phase 3: RAG sub-services (specialized services extracted from RagService)
        services.AddScoped<ISearchResultReranker, SearchResultReranker>();
        services.AddScoped<ICitationExtractorService, CitationExtractorService>();
        services.AddScoped<IRagConfigurationProvider, RagConfigurationProvider>(); // Issue #1441: RAG configuration provider

        // RAG and search services
        services.AddScoped<IRagService, RagService>(); // AI-04: RAG service (now a facade over specialized sub-services)
        services.AddScoped<IKeywordSearchService, KeywordSearchService>(); // AI-14: PostgreSQL full-text keyword search
        services.AddScoped<IHybridSearchService, HybridSearchService>(); // AI-14: Hybrid search with RRF fusion

        // Issue #1186: Streaming services migrated to CQRS handlers
        // Removed: IStreamingRagService, IStreamingQaService, SetupGuideService
        // Now using: StreamExplainQueryHandler, StreamQaQueryHandler, StreamSetupGuideQueryHandler

        // Setup and prompt services
        services.AddScoped<IPromptTemplateService, PromptTemplateService>(); // AI-07.1: Prompt template service
        services.AddScoped<IPromptEvaluationService, PromptEvaluationService>(); // ADMIN-01 Phase 4: Prompt evaluation

        // AI-06: RAG offline evaluation service
        services.AddScoped<IRagEvaluationService, RagEvaluationService>();

        // #3438: sandboxes the dataset paths accepted by the admin eval endpoints against a
        // configured root. Singleton — it only normalises the root once from IConfiguration and
        // holds no per-request state.
        services.AddSingleton<IEvalDatasetPathResolver, EvalDatasetPathResolver>();

        // AI-07: Prompt versioning and management service

        // Audit and logging
        services.AddScoped<AuditService>();
        // AiRequestLogService migrated to CQRS (LogAiRequestCommand)

        // SP5 Admin Security S1 T4: register the audit outbox processor as both a hosted
        // background service (production drain loop) and a singleton (for integration tests
        // that invoke RunOnceAsync deterministically without depending on the poll interval).
        // T4b: register the health tracker singleton consumed by the processor + observable gauges.
        services.AddSingleton<
            Api.BoundedContexts.Administration.Infrastructure.Health.IAuditOutboxHealthTracker,
            Api.BoundedContexts.Administration.Infrastructure.Health.AuditOutboxHealthTracker>();
        services.AddSingleton<Api.BoundedContexts.Administration.Infrastructure.BackgroundJobs.AuditOutboxProcessor>();
        services.AddHostedService(sp =>
            sp.GetRequiredService<Api.BoundedContexts.Administration.Infrastructure.BackgroundJobs.AuditOutboxProcessor>());

        // Issue #1535 T6: register the domain_event_outbox health tracker singleton here
        // (NOT inside the Testing-gated AddDatabaseServices block) so Program.cs's
        // RegisterDomainEventOutboxGauges resolve call succeeds in both production AND
        // HTTP integration tests. The tracker holds the latest aggregate-counter snapshot
        // used by the /metrics ObservableGauges and the admin dashboard.
        services.AddSingleton<
            Api.Infrastructure.DomainEventOutbox.IDomainEventOutboxHealthTracker,
            Api.Infrastructure.DomainEventOutbox.DomainEventOutboxHealthTracker>();

        // SP5 Admin Security S2 T7: impersonation active-count health tracker + periodic refresh
        // service feeding the meepleai.security.impersonation.active.count gauge.
        services.AddSingleton<
            Api.BoundedContexts.Administration.Infrastructure.Health.IImpersonationHealthTracker,
            Api.BoundedContexts.Administration.Infrastructure.Health.ImpersonationHealthTracker>();
        services.AddHostedService<Api.BoundedContexts.Administration.Infrastructure.BackgroundJobs.ImpersonationMetricsRefreshService>();

        // #3383 (ADR-087 D4) — il gauge dead-letter deve essere DB-derivato per restare corretto
        // sotto max() a più di un'istanza: l'incremento in memoria del runner divergeva per processo.
        services.AddHostedService<Api.BoundedContexts.SharedGameCatalog.Infrastructure.BackgroundJobs.WikidataDeadLetterMetricsRefreshService>();

        return services;
    }

    internal static IServiceCollection AddPdfServices(this IServiceCollection services, IConfiguration? configuration = null)
    {
        // Issue #1314 PR 2 + #1399 Phase 4 cleanup: only the MigrationEnabled
        // toggle remains on StorageLayoutOptions, driving the outbox drainer.
        // Bound via Options pattern so the background service can resolve it.
        if (configuration is not null)
        {
            services.Configure<StorageLayoutOptions>(configuration.GetSection(StorageLayoutOptions.SectionName));
        }
        else
        {
            services.Configure<StorageLayoutOptions>(_ => { });
        }

        // Issue #2703: Factory pattern for storage provider selection (local or S3)
        services.AddScoped<IBlobStorageService>(sp => BlobStorageServiceFactory.Create(sp));

        // PDF main services
        // DDD-COMPLETE: PDF services fully migrated to CQRS in DocumentProcessing bounded context

        // Issue #940 Phase 3: DDD PDF text extraction adapter
        services.AddScoped<BoundedContexts.DocumentProcessing.Infrastructure.External.IPdfTextExtractor,
            BoundedContexts.DocumentProcessing.Infrastructure.External.DocnetPdfTextExtractor>();

        // #4437: no OCR here. Docnet reads the text layer only; the OCR fallback that used to hang off it (a Windows-only
        // Tesseract adapter with no tessdata in the image) never ran, and is gone. Scans are the business of an extractor
        // that OCRs (Unstructured, #4436). SessionTracking keeps its own IOcrService, for the gamebook photos.

        return services;
    }

    internal static IServiceCollection AddChatServices(this IServiceCollection services)
    {
        // CHAT-05: Chat export services
        services.AddScoped<IChatExportService, ChatExportService>();
        services.AddScoped<IExportFormatter, TxtExportFormatter>();
        services.AddScoped<IExportFormatter, MdExportFormatter>();
        services.AddScoped<IExportFormatter, PdfExportFormatter>();

        return services;
    }

    internal static IServiceCollection AddAdminServices(this IServiceCollection services)
    {
        // ADMIN-01: User management - MIGRATED TO DDD/CQRS (handlers in Administration bounded context)
        // UserManagementService REMOVED (243 lines eliminated)

        // ADMIN-02: Analytics dashboard service (still used by handlers as infrastructure)
        services.AddScoped<IAdminStatsService, AdminStatsService>();

        // Issue #3694: Resource metrics service for extended KPIs
        services.AddScoped<IResourceMetricsService, ResourceMetricsService>();

        // Issue #3041: Self-contained system resource metrics (Singleton — holds CPU delta snapshot)
        services.AddSingleton<ISystemResourceService, SystemResourceService>();

        // Issue #2854: User dashboard service for aggregated dashboard data
        services.AddScoped<IUserDashboardService, UserDashboardService>();

        // Issue #3973: Activity timeline aggregation service
        services.AddScoped<IActivityTimelineService, ActivityTimelineService>();

        return services;
    }

    internal static IServiceCollection AddBggServices(this IServiceCollection services)
    {
        // AI-13: BoardGameGeek API integration
        services.AddScoped<IBggApiService, BggApiService>();

        return services;
    }

    internal static IServiceCollection AddQualityServices(this IServiceCollection services)
    {
        // AI-11: Quality tracking services
        // DDD Migration Phase 3.1: ResponseQualityService removed - quality logic now in QualityTrackingDomainService
        services.AddSingleton<QualityMetrics>();
        services.AddSingleton<QualityReportService>();
        services.AddSingleton<IQualityReportService>(sp => sp.GetRequiredService<QualityReportService>());
        services.AddHostedService(sp => sp.GetRequiredService<QualityReportService>());

        // BGAI-042: Weekly automated quality evaluation
        services.AddHostedService<WeeklyEvaluationService>();

        return services;
    }

    /// <summary>
    /// Registers FluentValidation validators for CQRS pipeline validation.
    /// Issue #1449: FluentValidation for Authentication bounded context.
    /// Issue #2473: FluentValidation for KnowledgeBase bounded context.
    /// </summary>
    public static IServiceCollection AddFluentValidation(this IServiceCollection services)
    {
        // #3847 — una regola che dereferenzia un campo assente diventava un 500.
        //
        // Il modo idiomatico di scrivere una regola in questo repo e'
        //     RuleFor(x => x.PdfIds).NotEmpty().Must(ids => ids.Count <= 50)
        // e con la cascata di default (Continue) il .Must gira ANCHE quando .NotEmpty ha gia'
        // fallito: su un corpo vuoto solleva NullReferenceException, che attraversa la pipeline e
        // arriva al client come 500. Chi chiama non distingue piu' "ho dimenticato un campo" da
        // "il server e' rotto".
        //
        // Stop fa quello che l'autore di quelle regole intendeva: se .NotEmpty fallisce, il resto
        // della catena non viene provato. In cambio ogni proprieta' riporta il PRIMO errore invece
        // di tutti — accettabile, perche' i messaggi successivi descrivono comunque vincoli su un
        // valore che non c'e'.
        //
        // Non copre le condizioni .When(...) che dereferenziano: quelle vanno guardate una a una.
        ValidatorOptions.Global.DefaultRuleLevelCascadeMode = CascadeMode.Stop;

        // Register all validators from the Authentication bounded context
        // NOTE: includeInternalTypes: true required because validators are internal sealed classes
        services.AddValidatorsFromAssemblyContaining<BoundedContexts.Authentication.Application.Validators.LoginCommandValidator>(
            includeInternalTypes: true);

        // Issue #2473: Register validators from KnowledgeBase bounded context
        services.AddValidatorsFromAssemblyContaining<BoundedContexts.KnowledgeBase.Application.Validators.SuggestPlayerMoveCommandValidator>(
            includeInternalTypes: true);

        // Issue #3139: Register validators from Administration bounded context
        services.AddValidatorsFromAssemblyContaining<BoundedContexts.Administration.Application.Validators.GetUserLibraryStatsQueryValidator>(
            includeInternalTypes: true);

        // GST-003: Register validators from SessionTracking bounded context
        services.AddValidatorsFromAssemblyContaining<BoundedContexts.SessionTracking.Application.Commands.CreateSessionCommandValidator>(
            includeInternalTypes: true);

        // Issue #4753: Register validators from GameToolkit bounded context
        services.AddValidatorsFromAssemblyContaining<BoundedContexts.GameToolkit.Application.Validators.CreateToolkitCommandValidator>(
            includeInternalTypes: true);

        // Issue #5133: Register validators from EntityRelationships bounded context
        services.AddValidatorsFromAssemblyContaining<BoundedContexts.EntityRelationships.Application.Validators.CreateEntityLinkCommandValidator>(
            includeInternalTypes: true);

        // Register validators from BusinessSimulations bounded context
        services.AddValidatorsFromAssemblyContaining<BoundedContexts.BusinessSimulations.Application.Commands.CreateManualLedgerEntryCommandValidator>(
            includeInternalTypes: true);

        // Register validators from DatabaseSync bounded context
        services.AddValidatorsFromAssemblyContaining<BoundedContexts.DatabaseSync.Application.Commands.ApplyMigrationsCommandValidator>(
            includeInternalTypes: true);

        // Register validators from GameManagement bounded context
        services.AddValidatorsFromAssemblyContaining<BoundedContexts.GameManagement.Application.Validators.GameNights.CreateGameNightCommandValidator>(
            includeInternalTypes: true);

        // Register validators from SharedGameCatalog bounded context
        services.AddValidatorsFromAssemblyContaining<BoundedContexts.SharedGameCatalog.Application.Commands.ActivateGameStateTemplateCommandValidator>(
            includeInternalTypes: true);

        // Register validators from DocumentProcessing bounded context
        services.AddValidatorsFromAssemblyContaining<BoundedContexts.DocumentProcessing.Application.Commands.BulkDeletePdfsCommandValidator>(
            includeInternalTypes: true);

        // Register validators from SystemConfiguration bounded context
        services.AddValidatorsFromAssemblyContaining<BoundedContexts.SystemConfiguration.Application.Commands.CreateUserRateLimitOverride.CreateUserRateLimitOverrideValidator>(
            includeInternalTypes: true);

        // Register validators from UserNotifications bounded context
        services.AddValidatorsFromAssemblyContaining<BoundedContexts.UserNotifications.Application.Validators.AdminRetryEmailCommandValidator>(
            includeInternalTypes: true);

        // Register validators from UserLibrary bounded context
        services.AddValidatorsFromAssemblyContaining<BoundedContexts.UserLibrary.Application.Validators.AddGameToLibraryCommandValidator>(
            includeInternalTypes: true);

        // Register validators from AgentMemory bounded context
        services.AddValidatorsFromAssemblyContaining<BoundedContexts.AgentMemory.Application.Validators.AddHouseRuleCommandValidator>(
            includeInternalTypes: true);

        return services;
    }
}
