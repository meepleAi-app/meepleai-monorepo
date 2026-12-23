using Amazon.Runtime;
using Amazon.S3;
using Api.BoundedContexts.KnowledgeBase.Application.Commands;
using Api.BoundedContexts.KnowledgeBase.Application.Configuration;
using Api.BoundedContexts.KnowledgeBase.Application.Evaluation.Commands;
using Api.BoundedContexts.KnowledgeBase.Application.Evaluation.Queries;
using Api.BoundedContexts.KnowledgeBase.Application.Evaluation.Services;
using Api.BoundedContexts.KnowledgeBase.Application.GridSearch.Commands;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Application.Reports.Services;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.KnowledgeBase.Application.Services.Chunking;
using Api.BoundedContexts.KnowledgeBase.Application.Services.Reranking;
using Api.BoundedContexts.KnowledgeBase.Domain.Projections;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Domain.Services;
using Api.BoundedContexts.KnowledgeBase.Domain.Services.Analytics;
using Api.BoundedContexts.KnowledgeBase.Domain.Services.Caching;
using Api.BoundedContexts.KnowledgeBase.Domain.Services.ContextEngineering;
using Api.BoundedContexts.KnowledgeBase.Domain.Services.Enhancements;
using Api.BoundedContexts.KnowledgeBase.Domain.Services.LlmManagement;
using Api.BoundedContexts.KnowledgeBase.Domain.Services.QualityTracking;
using Api.BoundedContexts.KnowledgeBase.Domain.Services.Reranking;
using Api.BoundedContexts.KnowledgeBase.Domain.Services.StructuredRetrieval;
// Note: ITierStrategyAccessService is in Api.BoundedContexts.KnowledgeBase.Domain.Services namespace
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Caching;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.External.Reranking;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Persistence;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Repositories;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Persistence.Chunking;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Scheduling;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Services;
using Api.Infrastructure.Seeders.Catalog.SeedBlob;
using Api.Services;
using Api.Services.ImageProcessing;
using Api.Services.LlmClients;
using Api.SharedKernel.Infrastructure.Persistence;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Quartz;

namespace Api.BoundedContexts.KnowledgeBase.Infrastructure.DependencyInjection;

/// <summary>
/// DDD-PHASE3: Dependency injection extensions for KnowledgeBase bounded context.
/// Registers domain services, repositories, adapters, and handlers.
/// </summary>
internal static class KnowledgeBaseServiceExtensions
{
    /// <summary>
    /// #5476 D5: the key of the log pseudonyms, bound from <c>Gdpr:LogPseudonymization</c> and checked at startup by
    /// <see cref="LlmRequestLogPseudonymizationKeyPolicy"/>. The bind reads the <see cref="IConfiguration"/> of the
    /// container, not a parameter: <c>Program.cs</c> calls <see cref="AddKnowledgeBaseServices"/> without one.
    /// </summary>
    internal static IServiceCollection AddLogPseudonymizationKey(this IServiceCollection services)
    {
        services.AddOptions<LlmRequestLogPseudonymizationOptions>()
            .Configure<IConfiguration>((opts, cfg) => cfg.GetSection(LlmRequestLogPseudonymizationOptions.SectionName).Bind(opts))
            .ValidateOnStart();
        services.AddSingleton(sp => new LlmRequestLogPseudonymizationKeyPolicy(sp.GetService<IHostEnvironment>()));
        services.AddSingleton<IPostConfigureOptions<LlmRequestLogPseudonymizationOptions>>(
            sp => sp.GetRequiredService<LlmRequestLogPseudonymizationKeyPolicy>());
        services.AddSingleton<IValidateOptions<LlmRequestLogPseudonymizationOptions>>(
            sp => sp.GetRequiredService<LlmRequestLogPseudonymizationKeyPolicy>());
        return services;
    }

    public static IServiceCollection AddKnowledgeBaseServices(this IServiceCollection services, IConfiguration? configuration = null)
    {
        AddDomainServices(services);
        AddValidationServices(services);
        AddLlmServices(services);
        AddInfrastructureServices(services);
        AddApplicationServices(services);
        AddChunkingAndRerankingServices(services, configuration);
        AddCachingServices(services, configuration);
        AddBackgroundJobServices(services, configuration);

        // #447: Copyright leak guard
        var copyrightOptionsBuilder = services.AddOptions<CopyrightLeakGuardOptions>()
            .Validate(opts => opts.VerbatimRunThreshold >= 3, "Copyright:VerbatimRunThreshold must be >= 3")
            .Validate(opts => opts.ScanTimeoutMs > 0, "Copyright:ScanTimeoutMs must be > 0");
        if (configuration != null)
        {
            copyrightOptionsBuilder.Bind(configuration.GetSection("Copyright"));
        }
        copyrightOptionsBuilder.ValidateOnStart();
        services.AddSingleton<ICopyrightLeakGuard, NgramCopyrightLeakGuard>();
        services.AddSingleton<ICopyrightFallbackMessageProvider, DefaultCopyrightFallbackMessageProvider>();

        // SP5-c #2600: session-agent options (per-chunk LLM stream timeout).
        var sessionAgentOptionsBuilder = services.AddOptions<SessionAgentOptions>()
            .Validate(
                opts => opts.LlmPerChunkTimeoutSeconds > 0,
                "SessionAgent:LlmPerChunkTimeoutSeconds must be > 0");
        if (configuration != null)
        {
            sessionAgentOptionsBuilder.Bind(configuration.GetSection("SessionAgent"));
        }
        sessionAgentOptionsBuilder.ValidateOnStart();

        return services;
    }

    private static void AddDomainServices(IServiceCollection services)
    {
        // Domain Services (stateless, can be Singleton for performance)
        services.AddSingleton<VectorSearchDomainService>();
        services.AddSingleton<RrfFusionDomainService>();
        services.AddSingleton<QualityTrackingDomainService>();
        services.AddSingleton<ChatContextDomainService>(); // Issue #857: Chat history context
        services.AddSingleton<InlineCitationMatcherService>(); // Inline citation matching for QA stream
        services.AddScoped<IConversationQueryRewriter, Application.Services.ConversationQueryRewriter>(); // Issue #5258: Query rewriting for multi-turn RAG
        services.AddScoped<IConversationSummarizer, Application.Services.ConversationSummarizer>(); // Issue #5259: Progressive conversation summarization
        services.AddSingleton<ChunkingStrategySelector>(); // ISSUE-1903: ADR-016 Phase 1 - Chunking strategy selection
        services.AddScoped<IRagPromptAssemblyService, RagPromptAssemblyService>(); // Replaces AgentPromptBuilder: RAG context + chat history + token budget
        services.AddScoped<IGroundedAnswerService, GroundedAnswerService>(); // #3490 (ADR-090): shared grounded finalize (leak guard + citation map + grounding)
        services.AddScoped<ICitedPageTrust, CitedPageTrust>(); // #4819: which cited documents cannot vouch for the page of their passages
        services.AddScoped<IExpansionGameResolver, Infrastructure.Services.ExpansionGameResolver>(); // Issue #5588: Expansion priority in RAG search
        services.AddScoped<ITextChunkSearchService, Infrastructure.Services.TextChunkSearchService>(); // Phase 2: PostgreSQL FTS + adjacent chunk retrieval
        services.AddSingleton<IModelConfigurationService, ModelConfigurationService>(); // Issue #3377: Models tier endpoint
        // #4512: embedding /metrics read. Singleton on purpose: it holds no request state, and the
        // pipeline health runs it alongside sends that use the request's DbContext.
        services.AddSingleton<IEmbeddingServiceMetricsReader, EmbeddingServiceMetricsReader>();
        // Issue #3436: Tier-Strategy Access Validation Service
        // Scoped - uses ITierStrategyAccessRepository which depends on DbContext
        services.AddScoped<ITierStrategyAccessService, TierStrategyAccessService>();

        // Issue #2405: Ledger Mode Handler + State Parser
        services.AddScoped<IStateParser, NaturalLanguageStateParser>();

        // Issue #5453: Structured RAG fusion — query intent classification + structured retrieval
        services.AddSingleton<StructuredQueryIntentClassifier>();
        services.AddScoped<IStructuredRetrievalService, Infrastructure.Services.StructuredRetrievalService>();
        services.AddSingleton<StructuredRagFusionService>();

        // ISSUE-3491: Context Engineering Framework
        services.AddSingleton<ITokenEstimator, SimpleTokenEstimator>();
        services.AddSingleton<IContextRetrievalStrategy, TemporalScoringStrategy>();
        services.AddSingleton<IContextRetrievalStrategy, PositionSimilarityStrategy>();
        services.AddSingleton<IContextRetrievalStrategy, HybridSearchStrategy>();

        services.AddSingleton<IContextRetrievalStrategy, CapabilityMatchingStrategy>();
        services.AddScoped<IContextSource, ConversationMemorySource>();
        services.AddScoped<GameStateSource>();
        services.AddScoped<IContextSource, GameStateSource>(sp => sp.GetRequiredService<GameStateSource>());
        services.AddScoped<IContextSource, StrategyPatternSource>();

        // ISSUE-3492: Hybrid Search with Reranking Pipeline
        services.AddScoped<IHybridSearchEngine, HybridSearchEngine>();

        // ISSUE-3491: Context Assembler (orchestrates multi-source context assembly)
        services.AddScoped<ContextAssembler>();

        // RAG Enhancements: Adaptive query complexity classifier (heuristic + LLM fallback)
        services.AddScoped<IQueryComplexityClassifier, QueryComplexityClassifier>();

        // RAG Enhancements: CRAG retrieval relevance evaluator (heuristic + LLM fallback)
        services.AddScoped<IRetrievalRelevanceEvaluator, RetrievalRelevanceEvaluator>();

        // RAG Enhancements: FAST-model query expander for cost-optimized RAG-Fusion
        services.AddScoped<IQueryExpander, QueryExpander>();

        // RAG Enhancements: RAPTOR hierarchical indexer for multi-level document summaries
        services.AddScoped<IRaptorIndexer, RaptorIndexer>();

        // RAG Enhancements: Graph RAG entity extractor for knowledge graph construction
        services.AddScoped<IEntityExtractor, EntityExtractor>();

        // RAG Enhancements: Graph RAG retrieval service for entity context injection
        services.AddScoped<IGraphRetrievalService, GraphRetrievalService>();

        // ISSUE-4336: Multi-Agent Router (intelligent routing between Tutor/Arbitro/Decisore)
        services.AddSingleton<Domain.Services.MultiAgentRouter.IntentClassifier>();
        services.AddSingleton<Domain.Services.MultiAgentRouter.RoutingMetricsCollector>();
        services.AddSingleton<Domain.Services.MultiAgentRouter.AgentRouterService>();

        // ISSUE-4337: Agent State Coordination (shared context across agents)
        services.AddScoped<AgentStateCoordinator>();
    }

    private static void AddValidationServices(IServiceCollection services)
    {
        // ISSUE-970: BGAI-028 - Confidence Validation (threshold >= 0.70)
        services.AddSingleton<IConfidenceValidationService, ConfidenceValidationService>();

        // ISSUE-971: BGAI-029 - Citation Validation (verify source references)
        services.AddScoped<ICitationValidationService, CitationValidationService>(); // Scoped - uses DbContext

        // ISSUE-972: BGAI-030 - Hallucination Detection (forbidden keywords, multilingual)
        services.AddSingleton<IHallucinationDetectionService, HallucinationDetectionService>();

        // ISSUE-981: BGAI-039 - Validation Accuracy Baseline Measurement
        services.AddScoped<ValidationAccuracyTrackingService>();

        // ISSUE-999: BGAI-059 - Golden Dataset Accuracy Testing
        services.AddSingleton<IGoldenDatasetLoader, GoldenDatasetLoader>();
        services.AddSingleton<IRagAccuracyEvaluator, RagAccuracyEvaluator>();

        // ISSUE-977: BGAI-035 - RAG Validation Pipeline (all 5 layers integrated)
        services.AddScoped<IRagValidationPipelineService, RagValidationPipelineService>();
    }

    private static void AddLlmServices(IServiceCollection services)
    {
        // ISSUE-958: LLM Hybrid Architecture
        // Domain Services - Routing Strategy
        services.AddSingleton<ILlmRoutingStrategy, HybridAdaptiveRoutingStrategy>();

        // Issue #3435: Strategy-Model mapping service (Singleton - uses IServiceScopeFactory for DB access)
        services.AddSingleton<IStrategyModelMappingService, StrategyModelMappingService>();

        // ISSUE-1725: Analytics domain services for cost optimization
        // Use Scoped because they depend on scoped repositories (ILlmCostLogRepository)
        services.AddScoped<IQueryEfficiencyAnalyzer, QueryEfficiencyAnalyzer>();
        services.AddSingleton<IModelRecommendationService, ModelRecommendationService>();
        services.AddScoped<ICacheCorrelationAnalyzer, CacheCorrelationAnalyzer>();
        services.AddScoped<IMonthlyOptimizationReportService, MonthlyOptimizationReportService>();

        // ISSUE-960: Cost Tracking (from main)
        // Domain Services - Cost Calculator and Alerting
        // #4164 (ADR-095): il listino viene dal catalogo modelli, in un'istantanea caricata
        // all'avvio (hosted service) e ricaricata in background.
        services.AddSingleton<CatalogModelPriceList>();
        services.AddSingleton<IModelPriceList>(sp => sp.GetRequiredService<CatalogModelPriceList>());
        services.AddHostedService(sp => sp.GetRequiredService<CatalogModelPriceList>());
        services.AddSingleton<ILlmCostCalculator, LlmCostCalculator>();
        services.AddScoped<LlmCostAlertService>(); // Scoped - uses IAlertingService

        // Infrastructure - LLM Clients (Singleton - stateless HTTP clients)
        services.AddSingleton<ILlmClient, OllamaLlmClient>();
        services.AddSingleton<ILlmClient, OpenRouterLlmClient>();
        services.AddSingleton<ILlmClient, DeepSeekLlmClient>();

        // ISSUE-2391 Sprint 2: LLM Provider Factory
        services.AddSingleton<LlmProviderFactory>();

        // Issue #5487: Circuit breaker registry (Singleton - shared state across all scoped services)
        services.AddSingleton<ICircuitBreakerRegistry, CircuitBreakerRegistry>();

        // Issue #5487: Provider selector (Scoped - uses scoped IAiModelConfigurationRepository)
        services.AddScoped<ILlmProviderSelector, LlmProviderSelector>();

        // Issue #5489: Cost service (Scoped - uses scoped repositories via IServiceScopeFactory)
        services.AddScoped<ILlmCostService, LlmCostService>();

        // Issue #5505: A/B test budget isolation (Scoped - uses Redis for daily budget + rate limits)
        services.AddScoped<IAbTestBudgetService, AbTestBudgetService>();

        // Issue #27: User region detection from Accept-Language header (Scoped - uses IHttpContextAccessor)
        services.AddScoped<IUserRegionDetector, UserRegionDetector>();

        // Image preprocessing for the board photos of a session (VisionSnapshotCommandHandler). No model reads them (#5467).
        services.AddSingleton<IImagePreprocessor, SkiaImagePreprocessor>();

        // Application Services - Hybrid LLM Service (Scoped - may use request context)
        // Issue #5487/#5489: Delegates to ILlmProviderSelector, ICircuitBreakerRegistry, ILlmCostService
        // #4164 (ADR-095 fetta 1b): l'utente della richiesta, per attribuire il costo delle chiamate
        // che non passano un User. Singleton: legge IHttpContextAccessor, che è già per richiesta.
        services.AddSingleton<ILlmCallerAccessor, SessionLlmCallerAccessor>();
        // #4166 (ADR-095 fetta 3): il tetto di spesa prima di ogni chiamata. Singleton: tiene in
        // memoria le riserve delle chiamate in corso, che devono valere per tutte le richieste.
        services.AddSingleton<LlmBudgetGate>();
        services.AddSingleton<ILlmBudgetGate>(sp => sp.GetRequiredService<LlmBudgetGate>());
        services.AddSingleton<ILlmBudgetStatus>(sp => sp.GetRequiredService<LlmBudgetGate>());
        services.AddSingleton<IAgentReserveModelProvider, PublishedProfileReserveModelProvider>();
        services.AddScoped<ILlmService, HybridLlmService>();
        // ADR-097: la catena M.E.AI dell'assistente in partita, sopra il gateway.
        services.AddSessionAssistant();
        services.AddScoped<HybridLlmService>(sp => (HybridLlmService)sp.GetRequiredService<ILlmService>());

        // ISSUE-962 (BGAI-020): Provider Health Check Service (Singleton - background service)
        // #2865: register the concrete singleton FIRST, then have both the hosted-service role and
        // the injectable IProviderHealthCheckService role resolve that same instance directly. The
        // previous registration looked the instance up via the IHostedService collection and took
        // [0], which threw ArgumentOutOfRangeException wherever hosted services are stripped (the
        // integration test factory does exactly this to prevent background-service startup).
        services.AddSingleton<ProviderHealthCheckService>();
        services.AddHostedService(sp => sp.GetRequiredService<ProviderHealthCheckService>());
        services.AddSingleton<IProviderHealthCheckService>(sp => sp.GetRequiredService<ProviderHealthCheckService>());

        // ISSUE-1725: LLM budget monitoring background service
        services.AddHostedService<LlmBudgetMonitoringService>();

        // Rotating JSONL file logger for OpenRouter requests (Singleton - owns file handle). Its user_id is the keyed
        // pseudonym of #5476 D5, with the key of the database pseudonyms.
        services.AddSingleton<IOpenRouterFileLogger>(sp =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            var pseudonymizationKey = sp.GetRequiredService<IOptions<LlmRequestLogPseudonymizationOptions>>().Value.Salt;
            var logger = sp.GetRequiredService<ILogger<OpenRouterFileLogger>>();
            var configuredPath = config["OPENROUTER_LOG_PATH"];
            var fallbackDir = Path.Combine(Path.GetTempPath(), "meepleai", "openrouter");

            // Prefer configured path, otherwise fall back to system temp dir to avoid
            // permission issues when running under restricted users (e.g. non-root in containers).
            var logDir = !string.IsNullOrWhiteSpace(configuredPath) ? configuredPath : fallbackDir;

            if (TryCreateDirectory(logDir, logger))
            {
                return new OpenRouterFileLogger(logDir, pseudonymizationKey);
            }

            // Primary path failed. Try fallback only if it's different from the primary
            // to avoid retrying the same failing path.
            if (!string.Equals(Path.GetFullPath(logDir), Path.GetFullPath(fallbackDir), StringComparison.Ordinal)
                && TryCreateDirectory(fallbackDir, logger))
            {
                logger.LogWarning(
                    "OpenRouter log directory {ConfiguredDir} not writable, using fallback {FallbackDir}",
                    logDir, fallbackDir);
                return new OpenRouterFileLogger(fallbackDir, pseudonymizationKey);
            }

            // Both paths failed — degrade to no-op logger rather than poisoning DI.
            logger.LogError(
                "Unable to create OpenRouter log directory (tried {ConfiguredDir} and {FallbackDir}); "
                + "file logging disabled for this process",
                logDir, fallbackDir);
            return new NoOpOpenRouterFileLogger();
        });

        // Seed PDF bucket — readonly accessor for the meepleai-seeds bucket
        services.AddSingleton<ISeedBlobReader>(sp =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            var diLogger = sp.GetRequiredService<ILogger<NoOpSeedBlobReader>>();

            var bucket = config["SEED_BUCKET_NAME"];
            var endpoint = config["SEED_BUCKET_ENDPOINT"];
            var accessKey = config["SEED_BUCKET_ACCESS_KEY"];
            var secretKey = config["SEED_BUCKET_SECRET_KEY"];

            if (string.IsNullOrWhiteSpace(bucket)
                || string.IsNullOrWhiteSpace(endpoint)
                || string.IsNullOrWhiteSpace(accessKey)
                || string.IsNullOrWhiteSpace(secretKey))
            {
                diLogger.LogInformation(
                    "SEED_BUCKET_* env vars not fully set; using NoOpSeedBlobReader (PDF seeding disabled)");
                return new NoOpSeedBlobReader();
            }

            var s3Config = new AmazonS3Config
            {
                ServiceURL = endpoint,
                ForcePathStyle = bool.TryParse(
                    config["SEED_BUCKET_FORCE_PATH_STYLE"], out var fps) && fps,
            };

            var credentials = new BasicAWSCredentials(accessKey, secretKey);
            var client = new AmazonS3Client(credentials, s3Config);
            return new S3SeedBlobReader(client, bucket);
        });

        // Issue #5074: OpenRouter usage cache — polls /auth/key every 60s, accumulates daily spend
        // Register as concrete singleton first so IOpenRouterUsageService can be resolved directly
        // without going through GetServices<IHostedService>() which causes a circular DI deadlock
        // (OpenRouterRpmAlertBackgroundService → IOpenRouterRateLimitTracker → IOpenRouterUsageService
        //  → GetServices<IHostedService>() → OpenRouterRpmAlertBackgroundService → deadlock).
        services.AddSingleton<OpenRouterUsageService>();
        services.AddHostedService(sp => sp.GetRequiredService<OpenRouterUsageService>());
        services.AddSingleton<IOpenRouterUsageService>(sp => sp.GetRequiredService<OpenRouterUsageService>());

        // Issue #5075: RPM/TPM rate limit tracker using Redis sliding window (Singleton - stateless HTTP-independent)
        services.AddSingleton<IOpenRouterRateLimitTracker, OpenRouterRateLimitTracker>();

        // ISSUE-5084: Background service that polls OpenRouter RPM utilization and alerts admins
        services.AddHostedService<OpenRouterRpmAlertBackgroundService>();

        // ISSUE-5085: Background service that monitors daily OpenRouter budget and alerts admins at thresholds
        services.AddHostedService<OpenRouterBudgetAlertBackgroundService>();

        // Issue #5087: Free model quota tracker — Redis-backed RPD exhaustion state (Singleton - stateless)
        services.AddSingleton<IFreeModelQuotaTracker, FreeModelQuotaTracker>();

        // Issue #5476: Emergency override service — Redis-backed with IMemoryCache L1 + TTL auto-revert
        services.AddSingleton<IEmergencyOverrideService, EmergencyOverrideService>();

        // Issue #5477: Redis rate-limiting health monitor — pings Redis every 30s, alerts admins on failure
        services.AddSingleton<RedisRateLimitingHealthMonitor>();
        services.AddHostedService(sp => sp.GetRequiredService<RedisRateLimitingHealthMonitor>());
    }

    /// <summary>
    /// Attempts to create a directory, catching permission and IO exceptions so
    /// singleton factories don't poison DI when the target path is not writable.
    /// </summary>
    private static bool TryCreateDirectory(string path, ILogger logger)
    {
        try
        {
            Directory.CreateDirectory(path);
            return true;
        }
        catch (Exception ex) when (
            ex is UnauthorizedAccessException
            or IOException
            or ArgumentException
            or NotSupportedException)
        {
            logger.LogDebug(ex, "Failed to create directory {Path}", path);
            return false;
        }
    }

    /// <summary>
    /// No-op implementation used when OpenRouter file logging cannot be initialized.
    /// Degrades gracefully to avoid failing DI resolution for a non-critical logging concern.
    /// </summary>
    private sealed class NoOpOpenRouterFileLogger : IOpenRouterFileLogger
    {
        public void LogRequest(
            string requestId,
            string model,
            string provider,
            string source,
            Guid? userId,
            int promptTokens,
            int completionTokens,
            decimal costUsd,
            long latencyMs,
            bool success,
            bool isFreeModel,
            string? sessionId,
            string? errorMessage = null)
        {
            // no-op
        }

        public void LogRateLimitHit(string model, int httpStatus, int retryAfterMs, int currentRpm, int limitRpm)
        {
            // no-op
        }

        public void LogCircuitBreakerEvent(string provider, string newState, int consecutiveFailures)
        {
            // no-op
        }
    }

    private static void AddInfrastructureServices(IServiceCollection services)
    {
        // Infrastructure - Unit of Work (Scoped - tied to DbContext lifetime)
        // Issue #3177: AGT-003 - Required by AgentTypology command handlers
        services.AddScoped<IUnitOfWork, EfCoreUnitOfWork>();

        // RAG Copyright KB Cards: Cross-BC read-only projection for copyright tier resolution
        services.AddScoped<ICopyrightDataProjection, Projections.CopyrightDataProjection>();

        // Infrastructure - Repositories (Scoped - tied to DbContext lifetime)
        services.AddScoped<IVectorDocumentRepository, VectorDocumentRepository>();
        services.AddScoped<IEmbeddingRepository, EmbeddingRepository>();
        services.AddScoped<IChatThreadRepository, ChatThreadRepository>(); // Issue #924: ChatThread support
        services.AddScoped<ILlmCostLogRepository, LlmCostLogRepository>(); // ISSUE-960: Cost tracking
        services.AddScoped<ILlmRequestLogRepository, LlmRequestLogRepository>(); // ISSUE-5072: Detailed request logging with 30-day retention
        services.AddScoped<IAgentDefinitionRepository, AgentDefinitionRepository>(); // Issue #3808: AgentDefinition for AI Lab
        services.AddScoped<IKbReindexJobRepository, KbReindexJobRepository>(); // Issue #941 / ADR-057: async reindex job
        services.AddSingleton<Application.Channels.KbReindexChannel>(); // Issue #941 / ADR-057: in-process queue
        services.AddHostedService<Api.Infrastructure.BackgroundServices.KbReindexProcessorService>(); // Issue #941 / ADR-057
        services.AddScoped<IAgentSessionRepository, AgentSessionRepository>(); // Issue #3184 (AGT-010): Agent session lifecycle
        services.AddScoped<IChatSessionRepository, ChatSessionRepository>(); // Issue #3483: Chat session persistence
        services.AddScoped<IAgentTestResultRepository, AgentTestResultRepository>(); // Issue #3379: Agent test results
        services.AddScoped<IDecisoreMoveFeedbackRepository, DecisoreMoveFeedbackRepository>(); // Issue #4335: Decisore beta testing feedback
        services.AddScoped<ITierStrategyAccessRepository, TierStrategyAccessRepository>(); // Issue #3436: Tier-Strategy access
        services.AddScoped<IStrategyModelMappingRepository, StrategyModelMappingRepository>(); // Issue #3435: Strategy-Model mapping
        services.AddScoped<ICustomRagPipelineRepository, CustomRagPipelineRepository>(); // Issue #3120: Custom RAG pipeline management
        // Issue #3493: PostgreSQL Schema Extensions for Multi-Agent System
        services.AddScoped<IConversationMemoryRepository, ConversationMemoryRepository>();
        services.AddScoped<IAgentGameStateSnapshotRepository, AgentGameStateSnapshotRepository>();

        services.AddScoped<IStrategyPatternRepository, StrategyPatternRepository>();
        services.AddScoped<IPlaygroundTestScenarioRepository, PlaygroundTestScenarioRepository>(); // Issue #4396: Playground test scenarios
        services.AddScoped<IAbTestSessionRepository, AbTestSessionRepository>(); // Issue #5491: A/B test sessions
        services.AddScoped<IAgentProfileRepository, AgentProfileRepository>(); // Issue #4167 / ADR-095: versioned system agent profile
        services.AddScoped<IAgentProfileModelCatalogReader, CatalogAgentProfileModels>(); // #4169 (6c): prezzi e tool calling alla pubblicazione
        services.AddScoped<IAssistantProposalRepository, AssistantProposalRepository>(); // #4275: proposte dell'assistente in partita
        services.AddScoped<IRagExecutionRepository, RagExecutionRepository>(); // Issue #4458: RAG execution history
        services.AddScoped<IRagUserConfigRepository, RagUserConfigRepository>(); // Issue #5311: Per-user RAG config persistence
        services.AddScoped<IAdminRagStrategyRepository, AdminRagStrategyRepository>(); // Issue #5314: Admin strategy CRUD
        services.AddScoped<IModelCompatibilityRepository, ModelCompatibilityRepository>(); // Issue #5496: Model compatibility matrix + change log
        services.AddScoped<IKbUserFeedbackRepository, KbUserFeedbackRepository>(); // KB-06: User feedback on KB chat responses
        services.AddScoped<IReferenceQuestionRepository, ReferenceQuestionRepository>(); // #4470: domande di riferimento

        // Infrastructure - Adapters (Scoped - uses MeepleAiDbContext for pgvector operations)
        services.AddScoped<IVectorStoreAdapter, PgVectorStoreAdapter>();
        // Infrastructure - In-Memory Repository (Singleton - shared in-memory store)
        services.AddSingleton<IChunkRepository, InMemoryChunkRepository>();
    }

    private static void AddApplicationServices(IServiceCollection services)
    {
        // Application - Handlers (Scoped - uses Scoped dependencies)
        services.AddScoped<SearchQueryHandler>();
        // #4168 (ADR-095 D3): la pipeline di risposta unica e la versione pubblicata del profilo,
        // letta una volta per richiesta.
        services.AddScoped<Api.BoundedContexts.KnowledgeBase.Application.Services.Answering.IPublishedAgentProfileReader,
            Api.BoundedContexts.KnowledgeBase.Application.Services.Answering.PublishedAgentProfileReader>();
        services.AddScoped<Api.BoundedContexts.KnowledgeBase.Application.Services.Answering.AnswerRetrieval>();
        // #4410 (E1): recupero e citazioni con tier, per la pipeline e per cerca_regole dell'assistente.
        services.AddScoped<Api.BoundedContexts.KnowledgeBase.Application.Services.Answering.ITieredPassageSearch,
            Api.BoundedContexts.KnowledgeBase.Application.Services.Answering.TieredPassageSearch>();
        // #4168 (5g-a): accesso — e, con la 5g-b, quota — in un passo solo per i tre percorsi di risposta.
        services.AddScoped<Api.BoundedContexts.KnowledgeBase.Application.Services.Answering.IAnswerPreconditions,
            Api.BoundedContexts.KnowledgeBase.Application.Services.Answering.AnswerPreconditions>();
        services.AddScoped<Api.BoundedContexts.KnowledgeBase.Application.Services.Answering.ICrossGameAnswerFlow,
            Api.BoundedContexts.KnowledgeBase.Application.Services.Answering.CrossGameAnswerFlow>();
        services.AddScoped<Api.BoundedContexts.KnowledgeBase.Application.Services.Answering.IAnswerPipeline,
            Api.BoundedContexts.KnowledgeBase.Application.Services.Answering.AnswerPipeline>();
        // #5367 (D1): il registro che salva domanda e risposta nel thread della chat del gioco, per la pipeline.
        services.AddScoped<Api.BoundedContexts.KnowledgeBase.Application.Services.Answering.IChatAnswerRecorder,
            Api.BoundedContexts.KnowledgeBase.Application.Services.Answering.ChatAnswerRecorder>();
        // #4389: il gettone di «Continua», su Redis. Singleton come il multiplexer che usa.
        services.AddSingleton<Api.BoundedContexts.KnowledgeBase.Application.Services.Answering.IContinuationTokenStore,
            Api.BoundedContexts.KnowledgeBase.Application.Services.Answering.RedisContinuationTokenStore>();
        services.AddScoped<AskQuestionQueryHandler>();

        // ISSUE-2473: Game state parsing for Player Mode AI suggestions
        services.AddScoped<IGameStateParser, GameStateParser>();
        services.AddScoped<GetLlmCostReportQueryHandler>(); // ISSUE-960: Cost reporting
        services.AddScoped<GetQueryEfficiencyReportQueryHandler>(); // ISSUE-1725: Efficiency reporting
        services.AddScoped<GetMonthlyOptimizationReportQueryHandler>(); // ISSUE-1725: Monthly optimization

        services.AddScoped<RunEvaluationCommandHandler>();
        services.AddScoped<LoadDatasetCommandHandler>();
        services.AddScoped<GetEvaluationResultsQueryHandler>();
        services.AddScoped<GetBaselineMetricsQueryHandler>();

        // ISSUE-1907: ADR-016 Phase 5 - Grid Search and Benchmark Reports
        services.AddScoped<RunGridSearchHandler>();
        services.AddSingleton<IReportGeneratorService, ReportGeneratorService>();

        // Issue #5513: AI consent check service (cross-cutting from Administration BC)
        services.AddScoped<IUserAiConsentCheckService, UserAiConsentCheckService>();

        // PII detection and redaction for the prompts that leave for an external provider (bdf3a30f42, «#5510»).
        // #5471: the options are NOT bound to a section on purpose, so no setting can switch the redaction off.
        services.AddOptions<PiiDetectorOptions>();
        services.AddSingleton<IPiiDetector, PiiDetector>();

        // Ownership/RAG access: cascading access check (admin → public → ownership)
        services.AddScoped<IRagAccessService, RagAccessService>();

        // PDF indexing pipeline (#2244 / epic #2242): single write path for marking
        // a PDF "indexed in the vector store". Replaces 5 EF-direct call sites in
        // DocumentProcessing handlers so VectorDocumentIndexedEvent fires structurally
        // and has_knowledge_base no longer drifts to false.
        services.AddScoped<IPdfIndexingPipeline, PdfIndexingPipeline>();

        // Issue #1661: cross-game hybrid search — parallel orchestration wrapper
        // Scoped because IHybridSearchService (its dependency) is Scoped.
        services.AddScoped<IMultiGameHybridSearchService, MultiGameHybridSearchService>();

        // RAG enhancements orchestrator — feature flag integration for advanced RAG features
        services.AddScoped<IRagEnhancementService, RagEnhancementService>();

        // R1 (issue #3416, ADR-088): read-time provider for approved mechanic-card claim injection into RAG.
        services.AddScoped<
            Application.Services.MechanicClaimInjection.IMechanicCardProvider,
            Application.Services.MechanicClaimInjection.MechanicCardProvider>();

        // RAG Copyright KB Cards: per-chunk copyright tier resolution
        services.AddScoped<ICopyrightTierResolver, CopyrightTierResolver>();

        // RAG Pipeline Hardening P1-2: per-query metrics logging to rag_quality_logs table
        services.AddScoped<IRagQualityTracker, RagQualityTracker>();

        // RAG Pipeline Hardening P1-4: heuristic query complexity analyzer for LLM model routing
        services.AddSingleton<QueryComplexityAnalyzer>();

        // Phase 2 Task 2.5: House rule matcher — cross-BC read from AgentMemory, heuristic word-overlap
        services.AddScoped<IHouseRuleMatcher, HeuristicHouseRuleMatcher>();

        // Phase D (2026-05-19 multi-book gamebook plan): rule-based + LLM-fallback
        // role classifier for ingestion-time text_chunks.role_tags population.
        services.AddScoped<IRoleClassifierService, RoleClassifierService>();

        // Phase D5 (2026-05-19 multi-book gamebook plan): query-time intent classifier
        // (regex-only, no LLM). Consumed by D6 retrieval boost.
        services.AddScoped<IIntentClassifierService, IntentClassifierService>();
    }

    private static void AddChunkingAndRerankingServices(IServiceCollection services, IConfiguration? configuration)
    {
        // ISSUE-1903: ADR-016 Phase 1 - Advanced Chunking
        // Application Service (Scoped - uses ITextChunkingService)
        services.AddScoped<IAdvancedChunkingService, AdvancedChunkingService>();

        // ISSUE-1902: ADR-016 Phase 0 - Dataset Evaluation Service
        // Named IDatasetEvaluationService to avoid conflict with Api.Services.IRagEvaluationService
        services.AddScoped<IDatasetEvaluationService, DatasetEvaluationService>();

        // ISSUE-1906: ADR-016 Phase 4 - Cross-Encoder Reranking Pipeline
        // Domain Services
        services.AddScoped<IParentChunkResolver, ParentChunkResolver>();

        // Infrastructure - HTTP Client for Reranker Service
        services.AddHttpClient<ICrossEncoderReranker, CrossEncoderRerankerClient>((sp, client) =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            client.BaseAddress = new Uri(ResolveRerankerBaseUrl(config));
            // Timeout is governed per-request by RerankerClientOptions.TimeoutMs (each call in
            // CrossEncoderRerankerClient wraps a CancellationTokenSource.CancelAfter(TimeoutMs);
            // IsHealthyAsync uses its own 5s CTS). The previous hardcoded 10s HttpClient.Timeout
            // silently capped that option — raising Reranking:TimeoutMs above 10s had no effect —
            // so defer entirely to the per-request token.
            client.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
        });

        // Options configuration - use provided configuration or defer to runtime resolution
        if (configuration != null)
        {
            services.Configure<RerankerClientOptions>(configuration.GetSection("Reranking"));
            services.Configure<ResilientRetrievalOptions>(configuration.GetSection("ResilientRetrieval"));
        }
        else
        {
            // Fallback: configure with defaults via lambda (resolved at runtime)
            services.AddOptions<RerankerClientOptions>()
                .Configure<IConfiguration>((opts, cfg) => cfg.GetSection("Reranking").Bind(opts));
            services.AddOptions<ResilientRetrievalOptions>()
                .Configure<IConfiguration>((opts, cfg) => cfg.GetSection("ResilientRetrieval").Bind(opts));
        }

        // Application Services - Resilient Retrieval with Reranking
        services.AddScoped<IRerankedRetrievalService, ResilientRetrievalService>();
    }

    /// <summary>
    /// Resolves the reranker service base URL. Prefers an explicit <c>Reranking:BaseUrl</c> config key,
    /// then falls back to the <c>RERANKER_URL</c> env var that every compose file sets
    /// (compose.{dev,staging,prod}.yml), and finally to localhost for local <c>dotnet run</c>.
    /// <para>
    /// Before the <c>RERANKER_URL</c> fallback existed the client targeted <c>localhost:8003</c> in
    /// every deployed environment (which set <c>RERANKER_URL</c>, not <c>Reranking:BaseUrl</c>), so
    /// cross-encoder reranking silently failed and every RAG query degraded to the vector-dominated
    /// fusion fallback. NOTE: for the <c>RERANKER_URL</c> fallback to fire, <c>appsettings.json</c>
    /// MUST NOT define a <c>Reranking:BaseUrl</c> default — a non-empty default there would shadow the
    /// env var in every environment (issue #3334). Empty/whitespace values are treated as absent so a
    /// blank override (<c>RERANKER_URL=</c> or <c>Reranking__BaseUrl=</c>) falls through instead of
    /// producing <c>new Uri("")</c>.
    /// </para>
    /// </summary>
    internal static string ResolveRerankerBaseUrl(IConfiguration config)
    {
        var explicitBaseUrl = config["Reranking:BaseUrl"];
        if (!string.IsNullOrWhiteSpace(explicitBaseUrl))
        {
            return explicitBaseUrl;
        }

        var rerankerUrl = config["RERANKER_URL"];
        if (!string.IsNullOrWhiteSpace(rerankerUrl))
        {
            return rerankerUrl;
        }

        return "http://localhost:8003";
    }

    private static void AddCachingServices(IServiceCollection services, IConfiguration? configuration)
    {
        // ISSUE-3494: Multi-Tier Cache Configuration
        if (configuration != null)
        {
            services.Configure<MultiTierCacheConfiguration>(
                configuration.GetSection(MultiTierCacheConfiguration.SectionName));
        }
        else
        {
            // Fallback: configure with defaults via lambda (resolved at runtime)
            services.AddOptions<MultiTierCacheConfiguration>()
                .Configure<IConfiguration>((opts, cfg) =>
                    cfg.GetSection(MultiTierCacheConfiguration.SectionName).Bind(opts));
        }

        // ISSUE-3494: Multi-Tier Cache Service (Singleton for L1 in-memory cache consistency)
        services.AddSingleton<IMultiTierCache, MultiTierCache>();

        // P1-5: Semantic response cache — Redis-backed cosine-similarity cache (24h TTL, 0.95 threshold)
        services.AddSingleton<ISemanticResponseCache, SemanticResponseCache>();
    }

    private static void AddBackgroundJobServices(IServiceCollection services, IConfiguration? configuration)
    {
        // Issue #3498: Conversation Memory Cleanup Configuration
        if (configuration != null)
        {
            services.Configure<ConversationMemoryCleanupOptions>(
                configuration.GetSection(ConversationMemoryCleanupOptions.SectionKey));
        }
        else
        {
            // Fallback: configure with defaults via lambda (resolved at runtime)
            services.AddOptions<ConversationMemoryCleanupOptions>()
                .Configure<IConfiguration>((opts, cfg) =>
                    cfg.GetSection(ConversationMemoryCleanupOptions.SectionKey).Bind(opts));
        }

        // Issue #3498: Quartz.NET job registration for GDPR-compliant conversation memory cleanup
        // Note: Quartz scheduler is configured globally in Administration context.
        // Only register job definition here - do NOT call AddQuartzHostedService (would duplicate).
        services.AddQuartz(q =>
        {
            // Register conversation memory cleanup job
            q.AddJob<ConversationMemoryCleanupJob>(opts => opts
                .WithIdentity("conversation-memory-cleanup-job", "knowledge-base")
                .StoreDurably(true));

            // Trigger: Run daily at 3:00 AM UTC (low-traffic period)
            q.AddTrigger(opts => opts
                .ForJob("conversation-memory-cleanup-job", "knowledge-base")
                .WithIdentity("conversation-memory-cleanup-trigger", "knowledge-base")
                .WithCronSchedule("0 0 3 * * ?")
                .WithDescription("Runs daily at 3 AM UTC to clean up conversation memories older than 90 days for GDPR compliance"));
        });

        // Issue #5072: Daily cleanup of expired LLM request logs (30-day retention)
        // Only register job definition here - do NOT call AddQuartzHostedService (would duplicate).
        services.AddQuartz(q =>
        {
            q.AddJob<LlmRequestLogCleanupJob>(opts => opts
                .WithIdentity("llm-request-log-cleanup-job", "knowledge-base")
                .StoreDurably(true));

            q.AddTrigger(opts => opts
                .ForJob("llm-request-log-cleanup-job", "knowledge-base")
                .WithIdentity("llm-request-log-cleanup-trigger", "knowledge-base")
                .WithCronSchedule("0 0 4 * * ?")
                .WithDescription("Runs daily at 4 AM UTC to delete LLM request logs older than 30 days"));
        });

        // ISSUE-5085: Daily OpenRouter usage digest sent to all admins at 08:00 UTC
        services.AddQuartz(q =>
        {
            q.AddJob<OpenRouterDailySummaryJob>(opts => opts
                .WithIdentity("openrouter-daily-summary-job", "knowledge-base")
                .StoreDurably(true));

            q.AddTrigger(opts => opts
                .ForJob("openrouter-daily-summary-job", "knowledge-base")
                .WithIdentity("openrouter-daily-summary-trigger", "knowledge-base")
                .WithCronSchedule("0 0 8 * * ?")
                .WithDescription("Runs daily at 8 AM UTC to send yesterday's OpenRouter usage digest to all admins"));
        });

        // Pseudonymization of UserId in LLM request logs after 7 days, keyed by a secret since #5476 D5.
        services.AddLogPseudonymizationKey();
        services.AddQuartz(q =>
        {
            q.AddJob<LlmRequestLogPseudonymizationJob>(opts => opts
                .WithIdentity("llm-log-pseudonymization-job", "knowledge-base")
                .StoreDurably(true));

            q.AddTrigger(opts => opts
                .ForJob("llm-log-pseudonymization-job", "knowledge-base")
                .WithIdentity("llm-log-pseudonymization-trigger", "knowledge-base")
                .WithCronSchedule("0 0 2 * * ?")
                .WithDescription("Runs daily at 2 AM UTC to pseudonymize UserId in logs older than 7 days"));
        });

        // Issue #4634: Daily expiry of the texts of rag_executions (the playground question and trace previews).
        // The rows stay: the RAG dashboard and the per-agent statistics work on the numeric columns.
        services.AddOptions<RagExecutionTextRetentionOptions>()
            .Configure<IConfiguration>((opts, cfg) =>
                cfg.GetSection(RagExecutionTextRetentionOptions.SectionKey).Bind(opts));
        services.AddQuartz(q =>
        {
            q.AddJob<RagExecutionTextRetentionJob>(opts => opts
                .WithIdentity("rag-execution-text-retention-job", "knowledge-base")
                .StoreDurably(true));

            q.AddTrigger(opts => opts
                .ForJob("rag-execution-text-retention-job", "knowledge-base")
                .WithIdentity("rag-execution-text-retention-trigger", "knowledge-base")
                .WithCronSchedule("0 0 5 * * ?")
                .WithDescription("Runs daily at 5 AM UTC to blank the question and trace of rag_executions rows older than the retention (90 days by default)"));
        });

        // Issue #5493: Model availability verification — checks OpenRouter models every 6 hours
        services.AddQuartz(q =>
        {
            q.AddJob<ModelAvailabilityCheckJob>(opts => opts
                .WithIdentity("model-availability-check-job", "knowledge-base")
                .StoreDurably(true));

            q.AddTrigger(opts => opts
                .ForJob("model-availability-check-job", "knowledge-base")
                .WithIdentity("model-availability-check-trigger", "knowledge-base")
                .WithCronSchedule("0 0 */6 * * ?")
                .WithDescription("Runs every 6 hours to verify configured LLM models are still available on OpenRouter"));
        });

        // KB-05: Daily KB coverage score computation for all shared games
        services.AddQuartz(q =>
        {
            q.AddJob<KbCoverageComputeJob>(opts => opts
                .WithIdentity("kb-coverage-compute-job", "knowledge-base")
                .StoreDurably(true));

            q.AddTrigger(opts => opts
                .ForJob("kb-coverage-compute-job", "knowledge-base")
                .WithIdentity("kb-coverage-compute-trigger", "knowledge-base")
                .WithCronSchedule("0 0 2 * * ?")
                .WithDescription("Calcola daily il coverage score KB per ogni gioco"));
        });

        // KB-09: Daily pre-calculation of suggested questions for all shared games with completed KB
        services.AddQuartz(q =>
        {
            q.AddJob<KbSuggestedQuestionsJob>(opts => opts
                .WithIdentity("kb-suggested-questions-job", "knowledge-base")
                .StoreDurably(true));

            q.AddTrigger(opts => opts
                .ForJob("kb-suggested-questions-job", "knowledge-base")
                .WithIdentity("kb-suggested-questions-trigger", "knowledge-base")
                .WithCronSchedule("0 30 3 * * ?")
                .WithDescription("Genera daily le domande suggerite per ogni gioco con KB completata"));
        });
    }
}
