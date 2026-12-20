using Api.BoundedContexts.Administration.Application.Configuration;
using Api.Observability;
using Api.BoundedContexts.Administration.Application.Interfaces;
using Api.BoundedContexts.Administration.Application.Services;
using Api.BoundedContexts.Administration.Domain.Repositories;
using Api.BoundedContexts.Administration.Domain.Services;
using Api.BoundedContexts.Administration.Infrastructure.BackgroundJobs;
using Api.BoundedContexts.Administration.Infrastructure.External;
using Api.BoundedContexts.Administration.Infrastructure.Persistence;
using Api.BoundedContexts.Administration.Infrastructure.Repositories;
using Api.BoundedContexts.Administration.Infrastructure.Scheduling;
using Api.BoundedContexts.Administration.Infrastructure.Services;
using Api.Infrastructure.BackgroundServices;
using Api.Infrastructure.Configuration;
using Api.Infrastructure.Seeders;
using Api.Infrastructure.Seeders.Catalog;
using Api.Infrastructure.Seeders.Cleanup;
using Api.Infrastructure.Seeders.Core;
using Api.Infrastructure.Seeders.LivedIn;
using Api.Infrastructure.Seeders.MechanicValidation;
using Api.SharedKernel.Infrastructure.Http;
using Api.SharedKernel.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Polly;
using Polly.CircuitBreaker;
using Polly.Extensions.Http;
using Polly.Retry;
using Quartz;

namespace Api.BoundedContexts.Administration.Infrastructure.DependencyInjection;

internal static class AdministrationServiceExtensions
{
    public static IServiceCollection AddAdministrationContext(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // Repositories
        services.AddScoped<IUserProfileRepository, UserProfileRepository>();
        services.AddScoped<IAlertRepository, AlertRepository>();
        services.AddScoped<IAlertConfigurationRepository, AlertConfigurationRepository>();  // Issue #2112: Missing DI registration
        services.AddScoped<IAlertRuleRepository, AlertRuleRepository>();  // Issue #2112: Missing DI registration
        services.AddScoped<IAlertChannelRepository, AlertChannelRepository>();  // Issue #1840 SP5 F4-C7: Per-channel alert config
        services.AddScoped<IAuditLogRepository, AuditLogRepository>();
        services.AddScoped<IStagingAllowlistRepository, StagingAllowlistRepository>();  // #845: DevOps Wave 1
        services.AddScoped<IContactMessageRepository, ContactMessageRepository>();  // #5266: contact form messages
        services.AddScoped<IUnitOfWork, EfCoreUnitOfWork>();

        // ISSUE-916: Reporting repositories
        services.AddScoped<IAdminReportRepository, AdminReportRepository>();
        services.AddScoped<IReportExecutionRepository, ReportExecutionRepository>();

        // Issue #3464: RAG pipeline strategy repository
        services.AddScoped<IRagPipelineStrategyRepository, RagPipelineStrategyRepository>();

        // Issue #4459: RAG execution replay repository
        services.AddScoped<IRagExecutionRepository, RagExecutionRepository>();

        // Issue #5512: GDPR AI consent tracking
        services.AddScoped<IUserAiConsentRepository, UserAiConsentRepository>();

        // Service call logging repository
        services.AddScoped<IServiceCallLogRepository, ServiceCallLogRepository>();

        // OpenRouter API. Issue #4212: the token-tier repositories and tracking service that
        // stood here are retired; they fed a per-user plan that never blocked a request.
        services.AddHttpClient<IOpenRouterService, OpenRouterService>()
            .AddPolicyHandler(GetRetryPolicy())
            .AddPolicyHandler((sp, _) => GetCircuitBreakerPolicy(
                "OpenRouter", sp.GetService<ICircuitBreakerStateTracker>()));

        // Budget display: OpenRouter balance and cost logs for the admin.
        services.AddScoped<IAdminBudgetService, AdminBudgetService>();

        // Issue #3693: Batch Job System repositories
        services.AddScoped<IBatchJobRepository, BatchJobRepository>();

        // RAG Backup services (Task 10: export, import, snapshot storage)
        services.AddScoped<IRagBackupStorageService, RagBackupStorageService>();
        services.AddScoped<IRagExportService, RagExportService>();

        // MVP Stack Optimization: Vector re-embedding service (e5-large → mxbai-embed-large migration)
        services.AddScoped<VectorReembeddingService>();

        // ISSUE-2528: Orphaned task cleanup configuration and service
        services.Configure<OrphanedTaskCleanupOptions>(
            configuration.GetSection(OrphanedTaskCleanupOptions.SectionKey));
        services.AddScoped<IOrphanedTaskCleanupService, OrphanedTaskCleanupService>();

        // Issue #138: Docker Socket Proxy service for admin container management
        services.AddHttpClient<IDockerProxyService, DockerProxyService>(client =>
        {
            var host = Environment.GetEnvironmentVariable("DOCKER_PROXY_HOST") ?? "docker-socket-proxy";
            var port = Environment.GetEnvironmentVariable("DOCKER_PROXY_PORT") ?? "2375";
            client.BaseAddress = new Uri($"http://{host}:{port}");
            client.Timeout = TimeSpan.FromSeconds(10);
        });

        // Seq structured log query client
        services.Configure<SeqOptions>(configuration.GetSection(SeqOptions.SectionName));
        services.AddHttpClient<ISeqQueryClient, SeqQueryClient>((sp, client) =>
        {
            var options = sp.GetRequiredService<IOptions<SeqOptions>>().Value;
            client.BaseAddress = new Uri(options.QueryUrl);
            if (!string.IsNullOrEmpty(options.ApiKey))
                client.DefaultRequestHeaders.Add("X-Seq-ApiKey", options.ApiKey);
            client.Timeout = TimeSpan.FromSeconds(15);
        });

        // Infrastructure Dashboard - Cooldown Registry
        services.AddSingleton<IServiceCooldownRegistry, ServiceCooldownRegistry>();

        // Infrastructure Dashboard - HttpClients for AI services
        services.AddHttpClient("ai-embedding", client =>
        {
            var host = Environment.GetEnvironmentVariable("EMBEDDING_SERVICE_HOST") ?? "embedding-service";
            client.BaseAddress = new Uri($"http://{host}:8000");
            client.Timeout = TimeSpan.FromSeconds(10);
        });
        services.AddHttpClient("ai-reranker", client =>
        {
            var host = Environment.GetEnvironmentVariable("RERANKER_SERVICE_HOST") ?? "reranker-service";
            client.BaseAddress = new Uri($"http://{host}:8003");
            client.Timeout = TimeSpan.FromSeconds(10);
        });
        services.AddHttpClient("ai-unstructured", client =>
        {
            var host = Environment.GetEnvironmentVariable("UNSTRUCTURED_SERVICE_HOST") ?? "unstructured-service";
            client.BaseAddress = new Uri($"http://{host}:8001");
            client.Timeout = TimeSpan.FromSeconds(10);
        });
        services.AddHttpClient("ai-orchestrator", client =>
        {
            var host = Environment.GetEnvironmentVariable("ORCHESTRATOR_SERVICE_HOST") ?? "orchestration-service";
            client.BaseAddress = new Uri($"http://{host}:8004");
            client.Timeout = TimeSpan.FromSeconds(10);
        });
        services.AddHttpClient("ai-ollama", client =>
        {
            var host = Environment.GetEnvironmentVariable("OLLAMA_HOST") ?? "ollama";
            client.BaseAddress = new Uri($"http://{host}:11434");
            client.Timeout = TimeSpan.FromSeconds(15);
        });

        // Issue #891: Infrastructure health monitoring service
        services.AddScoped<IInfrastructureHealthService, InfrastructureHealthService>();

        // Issue #448: Service health monitoring background service with hysteresis
        services.Configure<HealthMonitorOptions>(configuration.GetSection(HealthMonitorOptions.SectionName));
        services.AddHostedService<InfrastructureHealthMonitorService>();

        // #4311: texts of ai_request_logs (query, response snippet, retrieved passages) expire after
        // Administration:AiRequestLogRetentionDays (90); the metrics stay.
        services.AddHostedService<AiRequestLogRetentionService>();

        // Issue #893: Prometheus HTTP client with Polly retry policy
        services.AddHttpClient<IPrometheusQueryService, PrometheusHttpClient>()
            .AddPolicyHandler(GetRetryPolicy())
            .AddPolicyHandler((sp, _) => GetCircuitBreakerPolicy(
                "Prometheus", sp.GetService<ICircuitBreakerStateTracker>()));

        // #3495 fix 3/N: DNS-resolution seam for the SSRF connect pin. TryAdd — SharedGameCatalog
        // registers the same singleton; whichever context initializes first wins and both share
        // the one SystemDnsResolver.
        services.TryAddSingleton<IDnsResolver, SystemDnsResolver>();

        // Issue #1840 SP5 F4-C7: Slack webhook client for per-channel alert dispatch.
        // Separate from the legacy IAlertChannel-based SlackAlertChannel (OPS-07) — this
        // client accepts the webhook URL as an argument so configuration can come from
        // the AlertChannel aggregate rather than appsettings.json. Retry/CB policies
        // mirror the Prometheus client.
        // #3495 fix 3/N: the webhook URL is admin-controlled config, so the egress is SSRF-pinned
        // (ConfigureSsrfPin, factored into AddSlackWebhookClient so the prod pipeline and the DI
        // test seam share the EXACT pin wiring). Retry/CB policies wrap the pinned primary handler.
        AddSlackWebhookClient(services)
            .AddPolicyHandler(GetRetryPolicy())
            .AddPolicyHandler((sp, _) => GetCircuitBreakerPolicy(
                "SlackWebhook", sp.GetService<ICircuitBreakerStateTracker>()));

        // Issue #1840 SP5 F4-C7: Prometheus labels passthrough — separate HttpClient
        // from PrometheusHttpClient because the labels endpoint uses different cache
        // semantics (60s static list vs per-query window for PromQL).
        services.AddHttpClient<IPrometheusLabelsClient, PrometheusLabelsClient>()
            .AddPolicyHandler(GetRetryPolicy())
            .AddPolicyHandler((sp, _) => GetCircuitBreakerPolicy(
                "PrometheusLabels", sp.GetService<ICircuitBreakerStateTracker>()));

        // Issue #894: Infrastructure details orchestration service
        services.AddScoped<IInfrastructureDetailsService, InfrastructureDetailsService>();

        // Issue #2139: Testing metrics services
        services.AddScoped<IPrometheusClientService, PrometheusClientService>();
        services.AddScoped<ILighthouseReportParserService, LighthouseReportParserService>();
        services.AddScoped<IPlaywrightReportParserService, PlaywrightReportParserService>();

        // ISSUE-2512: AutoConfigurationService removed — replaced by SeedOrchestrator (Epic #318)

        // Epic #318: Layered seeding system
        services.AddScoped<ISeedLayer, CoreSeedLayer>();
        // #4244 (C2): i giochi privati cancellati che hanno ancora del contenuto. Non dipende dal catalogo.
        services.AddScoped<ISeedLayer, DeletedPrivateGameContentCleanupLayer>();
        services.AddScoped<ISeedLayer, CatalogSeedLayer>();
        services.AddScoped<ISeedLayer, LivedInSeedLayer>();
        // #5452 (ADR-059 §7.6): le copertine BGG dal pacchetto locale. Solo Dev: FilterLayers ordina per
        // profilo in modo stabile, quindi gira dopo CatalogSeedLayer, che crea i giochi.
        services.AddScoped<ISeedLayer, Api.Infrastructure.Seeders.Catalog.BggCoverPackage.BggCoverPackageSeedLayer>();
        // ADR-051 Sprint 1 / Task 40: MechanicValidation golden seed (Catan ~40 claims + ~15 BGG tags)
        services.AddScoped<ISeedLayer, MechanicGoldenSeedLayer>();
        // ADR-051 Sprint 2 / Task 3: Puerto Rico golden claims (75 claims) — BGG tags follow in Task 4.
        services.AddScoped<ISeedLayer, BoundedContexts.SharedGameCatalog.Infrastructure.Seeding.PuertoRicoGoldenSeeder>();
        // #4470 (ADR-095 fetta 7b): domande di riferimento dell'agente. Staging come il catalogo, e registrata
        // dopo: FilterLayers ordina per profilo in modo stabile, quindi gira dopo CatalogSeedLayer.
        services.AddScoped<ISeedLayer, Api.Infrastructure.Seeders.ReferenceQuestions.ReferenceQuestionsSeedLayer>();
        // Gamebook multi-book generalization (2026-05-19) Phase F: seeder for Nanolith + FF + Maracaibo.
        // Registered as itself (no ISeedLayer interface) because orchestrator wiring is deferred —
        // resolved on-demand from admin endpoints / E2E test fixtures that already know the
        // SharedGameId + PdfDocument id mappings.
        services.AddScoped<GameBookSeeder>();
        services.AddScoped<SeedOrchestrator>();

        // Issue #3916: AI insights service for personalized dashboard recommendations
        services.AddScoped<IAiInsightsService, AiInsightsService>();

        // Issue #4308: Domain analyzers for AI insights (RAG upgrade)
        services.AddScoped<IUserInsightsService, UserInsightsService>();
        services.AddScoped<IBacklogAnalyzer, BacklogAnalyzer>();
        services.AddScoped<IRulesAnalyzer, RulesAnalyzer>();
        services.AddScoped<IRAGRecommender, RAGRecommender>();
        services.AddScoped<IStreakAnalyzer, StreakAnalyzer>();

        // Circuit breaker state tracker — singleton, holds in-memory state across requests
        services.AddSingleton<ICircuitBreakerStateTracker, CircuitBreakerStateTracker>();
        services.AddHostedService<CircuitBreakerRegistrationService>();

        // Issue #3324: SSE real-time dashboard streaming service
        // Singleton because it holds Channel-based subscriber state across requests
        services.AddSingleton<IDashboardStreamService, DashboardStreamService>();

        // Issue #2139: HttpClient for Prometheus queries
        services.AddHttpClient<PrometheusClientService>()
            .AddPolicyHandler(GetRetryPolicy())
            .AddPolicyHandler((sp, _) => GetCircuitBreakerPolicy(
                "PrometheusClient", sp.GetService<ICircuitBreakerStateTracker>()));

        // ISSUE-916: Report generation and scheduling services
        services.AddScoped<IReportGeneratorService, ReportGeneratorService>();
        services.AddScoped<IReportSchedulerService, QuartzReportSchedulerService>();

        // ISSUE-916: Quartz.NET configuration for report scheduling
        services.AddQuartz(q =>
        {
#pragma warning disable CS0618 // UseMicrosoftDependencyInjectionJobFactory is obsolete but still functional
            q.UseMicrosoftDependencyInjectionJobFactory();
#pragma warning restore CS0618
            q.UseInMemoryStore(); // Use in-memory for alpha; can switch to DB persistence later

            // Register report generation job
            // Issue #2112: Job must be durable if defined without triggers
            q.AddJob<GenerateReportJob>(opts => opts
                .WithIdentity("report-job-template", "reports")
                .StoreDurably(true));  // Must be true - job has no default trigger

            // ISSUE-2528: Register orphaned task cleanup job with hourly cron trigger
            q.AddJob<OrphanedTaskCleanupJob>(opts => opts
                .WithIdentity("orphaned-task-cleanup-job", "maintenance")
                .StoreDurably(true));

            q.AddTrigger(opts => opts
                .ForJob("orphaned-task-cleanup-job", "maintenance")
                .WithIdentity("orphaned-task-cleanup-trigger", "maintenance")
                .WithCronSchedule("0 0 * * * ?")  // Every hour at minute 0
                .WithDescription("Runs hourly to clean up orphaned analysis tasks older than retention period"));

            // Issue #3691: Audit log retention cleanup job (daily at 3 AM UTC)
            q.AddJob<AuditLogRetentionJob>(opts => opts
                .WithIdentity("audit-log-retention-job", "maintenance")
                .StoreDurably(true));

            q.AddTrigger(opts => opts
                .ForJob("audit-log-retention-job", "maintenance")
                .WithIdentity("audit-log-retention-trigger", "maintenance")
                .WithCronSchedule("0 0 3 * * ?")  // Daily at 3:00 AM UTC
                .WithDescription("Runs daily to clean up audit logs older than 90 days"));

            // #5266: contact form messages are kept 90 days (daily at 3:15 AM UTC)
            q.AddJob<ContactMessageRetentionJob>(opts => opts
                .WithIdentity("contact-message-retention-job", "maintenance")
                .StoreDurably(true));

            q.AddTrigger(opts => opts
                .ForJob("contact-message-retention-job", "maintenance")
                .WithIdentity("contact-message-retention-trigger", "maintenance")
                .WithCronSchedule("0 15 3 * * ?")  // Daily at 3:15 AM UTC
                .WithDescription("Runs daily to delete contact form messages older than 90 days"));

            // Issue #3693 Task 2: Batch job processor (every 30 seconds)
            q.AddJob<BatchJobProcessorJob>(opts => opts
                .WithIdentity("batch-job-processor", "background")
                .StoreDurably(true));

            q.AddTrigger(opts => opts
                .ForJob("batch-job-processor", "background")
                .WithIdentity("batch-job-processor-trigger", "background")
                .WithSimpleSchedule(x => x.WithIntervalInSeconds(30).RepeatForever())
                .WithDescription("Processes queued batch jobs every 30 seconds"));

            // Service call log retention: daily at 4 AM UTC, keeps 7 days
            q.AddJob<ServiceCallLogRetentionJob>(opts => opts
                .WithIdentity("service-call-log-retention-job", "maintenance")
                .StoreDurably(true));

            q.AddTrigger(opts => opts
                .ForJob("service-call-log-retention-job", "maintenance")
                .WithIdentity("service-call-log-retention-trigger", "maintenance")
                .WithCronSchedule("0 0 4 * * ?")
                .WithDescription("Runs daily to clean up service call logs older than 7 days"));
        });

        services.AddQuartzHostedService(options =>
        {
            options.WaitForJobsToComplete = true;
        });

        return services;
    }

    /// <summary>
    /// Issue #3495 fix 3/N — registers the Slack webhook typed <see cref="HttpClient"/> with the
    /// SSRF connect-pin (<c>ConfigureSsrfPin</c>) as its primary handler. Extracted so the prod
    /// pipeline (which additionally wraps it in Polly retry/CB) and the DI test seam
    /// (<see cref="AddSlackWebhookClientForTests"/>) share the exact same pin wiring — if the pin
    /// is ever dropped here, both prod and the fail-closed test lose it together.
    /// </summary>
    private static IHttpClientBuilder AddSlackWebhookClient(IServiceCollection services) =>
        services.AddHttpClient<ISlackWebhookClient, SlackWebhookClient>(client =>
            {
                client.Timeout = TimeSpan.FromSeconds(10);
            })
            .ConfigureSsrfPin(MeepleAiMetrics.EgressSinks.Slack);

    /// <summary>
    /// Test seam (issue #3495 fix 3/N): registers ONLY the SSRF-pinned Slack webhook client so a
    /// DI-resolution test can prove a private-resolving webhook fails closed at the connect-pin.
    /// Omits the Polly retry/CB handlers on purpose — retrying a fail-closed pin would add the
    /// 2+4+8s backoff to the test for no added coverage (Polly is exercised separately). The caller
    /// MUST register an <see cref="IDnsResolver"/> on the same collection before resolving the client.
    /// </summary>
    internal static void AddSlackWebhookClientForTests(IServiceCollection services)
    {
        services.AddLogging();
        services.TryAddSingleton<IDnsResolver, SystemDnsResolver>();
        AddSlackWebhookClient(services);
    }

    private static AsyncRetryPolicy<HttpResponseMessage> GetRetryPolicy()
    {
        return HttpPolicyExtensions
            .HandleTransientHttpError()
            .WaitAndRetryAsync(
                retryCount: 3,
                sleepDurationProvider: retryAttempt => TimeSpan.FromSeconds(Math.Pow(2, retryAttempt)),
                onRetry: (outcome, timespan, retryAttempt, context) =>
                {
                    // Logging handled by HttpClient logging
                });
    }

    private static AsyncCircuitBreakerPolicy<HttpResponseMessage> GetCircuitBreakerPolicy(
        string? serviceName = null, ICircuitBreakerStateTracker? tracker = null)
    {
        return HttpPolicyExtensions
            .HandleTransientHttpError()
            .CircuitBreakerAsync(
                handledEventsAllowedBeforeBreaking: 5,
                durationOfBreak: TimeSpan.FromSeconds(30),
                onBreak: (outcome, _) =>
                {
                    tracker?.RecordBreak(serviceName ?? "Unknown",
                        outcome.Exception?.Message ?? outcome.Result?.ReasonPhrase);
                },
                onReset: () => tracker?.RecordReset(serviceName ?? "Unknown"),
                onHalfOpen: () => tracker?.RecordHalfOpen(serviceName ?? "Unknown"));
    }
}
