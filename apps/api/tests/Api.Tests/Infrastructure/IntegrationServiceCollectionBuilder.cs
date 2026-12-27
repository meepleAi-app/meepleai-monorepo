using Api.BoundedContexts.Administration.Application.Behaviors;
using Api.BoundedContexts.SystemConfiguration.Domain.ValueObjects;
using Api.Infrastructure;
using Api.Infrastructure.Persistence;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.SharedKernel.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Pgvector.EntityFrameworkCore;

namespace Api.Tests.Infrastructure;

/// <summary>
/// Shared ServiceCollection builder for integration tests that don't need the HTTP pipeline.
/// Provides the base DI setup (DbContext, MediatR, UnitOfWork) plus stubs for services
/// that would otherwise cause DI failures when domain events are dispatched during SaveChangesAsync.
///
/// Usage:
///   var services = IntegrationServiceCollectionBuilder.CreateBase(connectionString);
///   services.AddScoped&lt;IMyRepository, MyRepository&gt;(); // test-specific
///   _serviceProvider = services.BuildServiceProvider();
///
/// <para><b>⚠ Domain event dispatch trap (#2389 audit follow-up):</b></para>
/// <para>The default <c>IOptions&lt;DomainEventOutboxOptions&gt;</c> binds
/// <c>Mode = DomainEventDispatchMode.OutboxOnly</c> (steady-state post-T9 cutover, see
/// <c>docs/superpowers/specs/2026-06-06-issue-1535-event-outbox-design.md</c>). In that
/// mode <c>MeepleAiDbContext.SaveChangesAsync</c> persists raised domain events to
/// <c>domain_event_outbox</c> and the <c>DomainEventOutboxProcessor</c> BackgroundService
/// drains them asynchronously — but that processor is NOT registered in this minimal
/// integration setup.</para>
/// <para>ITs that depend on <see cref="MediatR.INotificationHandler{T}"/> handlers firing
/// inline on SaveChangesAsync (spy handlers, broadcast handlers, side-effect handlers) MUST
/// override the options to <see cref="DomainEventDispatchMode.Hybrid"/> after calling
/// <c>CreateBase</c>:
/// <code>
/// services.AddSingleton&lt;IOptions&lt;DomainEventOutboxOptions&gt;&gt;(
///     Options.Create(new DomainEventOutboxOptions { Mode = DomainEventDispatchMode.Hybrid }));
/// </code>
/// Without this override the spy handler silently never fires and assertions read 0.
/// See <c>SessionScoresUpdatedSignalRBroadcastIntegrationTests</c> and
/// <c>FinalizeSessionSingleDispatchIntegrationTests</c> for the canonical pattern.</para>
/// </summary>
internal static class IntegrationServiceCollectionBuilder
{
    /// <summary>
    /// Creates a ServiceCollection with all base services needed for integration tests.
    /// Includes MediatR (full assembly scan) with stubs for event handler dependencies
    /// that aren't registered in the minimal test DI container.
    /// </summary>
    /// <param name="connectionString">PostgreSQL connection string for the isolated test database.</param>
    /// <param name="useHybridCachePassthrough">
    /// When true, registers <see cref="PassthroughHybridCache"/> instead of <c>Mock.Of&lt;IHybridCacheService&gt;()</c>.
    /// Required for tests that exercise read→write→read of the same cached key in a single run,
    /// because the default Moq mock returns null without invoking the factory and the read
    /// would miss the write. See issue #2162 follow-up.
    /// </param>
    /// <remarks>
    /// Issue #3866: the former <c>useNoTrackingDefault</c> parameter is gone. The parity with
    /// production is now unconditional — <c>MeepleAiDbContext</c>'s constructor defaults the
    /// ChangeTracker to <c>QueryTrackingBehavior.NoTracking</c> — so the flag was at best redundant
    /// and at worst misleading: its <c>false</c> default suggested a tracking context that callers
    /// no longer get. A fixture that genuinely needs tracking opts out on the instance:
    /// <c>db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.TrackAll;</c>
    /// </remarks>
    /// <param name="useRetryOnFailure">
    /// Quando false disattiva <c>EnableRetryOnFailure</c> sul DbContext di test (#3633).
    ///
    /// <para>
    /// La retry strategy rende ILLEGALE <c>BeginTransactionAsync</c> esplicito: EF Core lancia
    /// «The configured execution strategy 'NpgsqlRetryingExecutionStrategy' does not support
    /// user-initiated transactions». Serve quindi disattivarla nei test la cui materia È la
    /// semantica transazionale (commit, rollback, deadlock, isolamento).
    /// </para>
    /// <para>
    /// Non basta avvolgerli in <c>CreateExecutionStrategy().ExecuteAsync</c> come fa il codice di
    /// produzione (#3636 / PR #3644): la strategy può RIESEGUIRE il delegate, e un test che
    /// verifica un rollback verrebbe rieseguito dopo il rollback stesso, misurando altro.
    /// </para>
    /// </param>
    /// <returns>A ServiceCollection ready for test-specific repository registrations.</returns>
    public static ServiceCollection CreateBase(
        string connectionString,
        bool useHybridCachePassthrough = false,
        bool useRetryOnFailure = true)
    {
        var services = new ServiceCollection();

        // Logging
        services.AddLogging(builder => builder.AddConsole().SetMinimumLevel(LogLevel.Warning));

        // SP5 Admin Security S1 T3: register the audit snapshot sink + interceptor so that
        // AuditLoggingBehavior can resolve ScopedAuditSnapshotSink and the interceptor is wired
        // into the DbContext for all integration tests that exercise [AuditableAction] commands.
        services.AddScoped<ScopedAuditSnapshotSink>();
        services.AddScoped<IAuditSnapshotSink>(sp => sp.GetRequiredService<ScopedAuditSnapshotSink>());
        services.AddScoped<AuditingSaveChangesInterceptor>();
        // #5093: work that waits for the commit, wired into the DbContext like in the app.
        services.AddScoped<AfterCommitWork>();
        services.AddScoped<IAfterCommitWork>(sp => sp.GetRequiredService<AfterCommitWork>());

        // DbContext with pgvector support + audit interceptor
        services.AddDbContext<MeepleAiDbContext>((sp, options) =>
        {
            options.UseNpgsql(connectionString, o =>
            {
                o.UseVector();
                // PR2 follow-up to #1684: Testcontainers on Docker Desktop Windows produces
                // transient EndOfStreamException/Npgsql connection drops under load. Without
                // EnableRetryOnFailure, those surface as test failures instead of being retried.
                // Pattern mirrors FrontendSdkTestFactory (PR #1684).
                //
                // #3633: ora opzionale. Introdotto il 2026-05-30 (77c4709ab), rende illegale
                // BeginTransactionAsync esplicito e ha rotto i TransactionScenarioTests — invisibile
                // per due mesi e mezzo perché dal 2026-05-25 nessun gate eseguiva più i test di
                // integrazione (#3632 ci.yml vuoto, #3629 dev-async in timeout). Resta attivo per
                // default: la flakiness di connessione che cura è reale.
                if (useRetryOnFailure)
                {
                    o.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(10), errorCodesToAdd: null);
                }
            });
            options.ConfigureWarnings(w =>
                w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning));
            options.AddInterceptors(
                sp.GetRequiredService<AuditingSaveChangesInterceptor>(),
                sp.GetRequiredService<AfterCommitWork>());
        });

        // Core infrastructure
        services.AddScoped<IDomainEventCollector, DomainEventCollector>();
        services.AddScoped<IUnitOfWork, EfCoreUnitOfWork>();

        // MediatR — registers ALL handlers from the assembly including event handlers.
        // Issue #1534: the open-generic DomainEventAuditHandler<TEvent> is also auto-registered
        // by RegisterServicesFromAssembly (MediatR maps open-generic INotificationHandler<>
        // implementations directly). No explicit AddTransient line needed.
        services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(typeof(Program).Assembly));

        // Stub services for event handlers that fire during SaveChangesAsync.
        // Without these, MediatR fails to resolve handler dependencies when domain events are dispatched.
        // These are the 6 services that cause the most DI failures across the 66 test files:
        services.AddSingleton(_ =>
            Mock.Of<Api.BoundedContexts.Administration.Domain.Services.IDashboardStreamService>());
        services.AddScoped(_ =>
            Mock.Of<Api.BoundedContexts.UserNotifications.Application.Services.INotificationDispatcher>());
        services.AddScoped(_ =>
            Mock.Of<Api.BoundedContexts.GameManagement.Domain.Repositories.IGameSessionRepository>());
        if (useHybridCachePassthrough)
        {
            services.AddScoped<Api.Services.IHybridCacheService, PassthroughHybridCache>();
        }
        else
        {
            services.AddScoped(_ =>
                Mock.Of<Api.Services.IHybridCacheService>());
        }

        // #4587: anche HybridCache di Microsoft, come in produzione (InfrastructureServiceExtensions).
        // Da #4567 UserActivityCacheInvalidationEventHandler la chiede, e gestisce eventi come
        // SessionFinalizedEvent: senza, gli handler di quegli eventi non si costruiscono, la
        // pubblicazione si interrompe e il dispatch inghiotte l'eccezione. Nessun handler parte e
        // nessun test se ne accorge, salvo chi asserisce l'invocazione.
        services.AddHybridCache();
        // #5280: VectorDocumentIndexedForKbFlagHandler recomputes has_knowledge_base through the projection, which evicts
        // the catalog caches through the invalidator. A container that publishes VectorDocumentIndexedEvent registers
        // ICacheInvalidationRetryPolicy itself, as it did when the handler asked for it directly.
        services.AddScoped<Api.BoundedContexts.SharedGameCatalog.Application.Services.ISharedGameCacheInvalidator,
            Api.BoundedContexts.SharedGameCatalog.Application.Services.SharedGameCacheInvalidator>();
        services.AddScoped<Api.BoundedContexts.SharedGameCatalog.Application.Services.ICatalogKbFlagProjection,
            Api.BoundedContexts.SharedGameCatalog.Application.Services.CatalogKbFlagProjection>();
        services.AddScoped(_ =>
            Mock.Of<Api.Services.IEmbeddingService>());
        services.AddScoped(_ =>
            Mock.Of<Api.Services.IEmailService>());
        services.AddScoped(_ =>
            Mock.Of<Api.BoundedContexts.UserLibrary.Domain.Repositories.IPrivateGameRepository>());
        services.AddScoped(_ =>
            Mock.Of<Api.BoundedContexts.KnowledgeBase.Domain.Repositories.IAgentDefinitionRepository>());
        // #5369: DeleteUserCommand e la cancellazione del proprio account inviano DeleteDepartingUserPdfsCommand, che
        // cancella i PDF dell'utente per la strada canonica (KbDocumentDeletion) e ne chiede le dipendenze. Senza, il
        // gestore non si costruisce e ogni cancellazione di un utente in questi container fallisce. Chi deve vedere gli
        // embedding cancellati registra dopo questa chiamata la propria implementazione, che prevale.
        services.AddScoped(_ =>
            Mock.Of<Api.BoundedContexts.KnowledgeBase.Infrastructure.Persistence.IVectorStoreAdapter>());
        services.AddScoped(_ =>
            Mock.Of<Api.Services.IAiResponseCacheService>());
        services.AddScoped(_ =>
            Mock.Of<Api.BoundedContexts.KnowledgeBase.Application.Services.ISemanticResponseCache>());
        // #5515 (D2): le due cancellazioni dell'utente inviano anche ReleaseDepartingReviewerReviewsCommand, che rilascia
        // le revisioni in corso dell'admin che se ne va. Senza il repository il gestore non si costruisce e ogni
        // cancellazione in questi container fallisce. È quello vero: le richieste stanno nel database del test.
        services.AddScoped<Api.BoundedContexts.SharedGameCatalog.Domain.Repositories.IShareRequestRepository,
            Api.BoundedContexts.SharedGameCatalog.Infrastructure.Repositories.ShareRequestRepository>();
        // ITierEnforcementService — must be fully set up to avoid NullRef in UploadPdfCommandHandler.
        // Bare Mock.Of<>() returns false for CanPerformAsync, null for GetUsageAsync → NullRef at handler line 97.
        var tierMock = new Mock<ITierEnforcementService>();
        tierMock.Setup(t => t.CanPerformAsync(It.IsAny<Guid>(), It.IsAny<TierAction>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        tierMock.Setup(t => t.GetLimitsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(TierLimits.Unlimited);
        tierMock.Setup(t => t.GetUsageAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UsageSnapshot(0, 100, 0, 100, 0, 100, 0, 100, 0, 100, true, 0, 100));
        services.AddScoped<ITierEnforcementService>(_ => tierMock.Object);

        // TimeProvider — required by handlers like SubmitDecisoreMoveFeedbackCommandHandler
        services.AddSingleton(TimeProvider.System);

        // #4774: the one resolver of the public front-end URL, needed by the handlers that write links
        // (share links, invitations). It reads IConfiguration at call time, so a test that registers its own
        // configuration after this call is still honoured.
        services.AddPublicBaseUrl();

        // AuditService — required by handlers/workers that emit audit log entries
        // (e.g. MechanicRecalcBackgroundService.WriteCompletionAuditAsync — ADR-051 Sprint 2 / Task 12).
        // The service writes to the AuditLogs table which already exists via migrations, so the
        // real implementation is safe and gives us realistic FK/serialization coverage.
        services.AddScoped<Api.Services.AuditService>();

        return services;
    }

    /// <summary>
    /// #5515: what <c>DeleteUserLlmDataCommand</c> needs. <c>DeleteUserCommand</c> sends it, as the deletion of one's own
    /// account does: a container built on <see cref="CreateBase"/> that deletes a user calls this, or the handler is not
    /// built and the deletion fails. The repositories are the real ones; Redis is a double that answers an empty set.
    /// </summary>
    /// <remarks>
    /// Not in <see cref="CreateBase"/>: several services take an optional <see cref="StackExchange.Redis.IConnectionMultiplexer"/>
    /// and behave differently when one is registered.
    /// </remarks>
    public static IServiceCollection AddUserLlmDataErasure(IServiceCollection services)
    {
        services.AddScoped<Api.BoundedContexts.KnowledgeBase.Domain.Repositories.ILlmRequestLogRepository,
            Api.BoundedContexts.KnowledgeBase.Infrastructure.Persistence.LlmRequestLogRepository>();
        services.AddScoped<Api.BoundedContexts.KnowledgeBase.Domain.Repositories.IConversationMemoryRepository,
            Api.BoundedContexts.KnowledgeBase.Infrastructure.Persistence.ConversationMemoryRepository>();

        var database = new Mock<StackExchange.Redis.IDatabase>();
        database.Setup(d => d.SetMembersAsync(It.IsAny<StackExchange.Redis.RedisKey>(), It.IsAny<StackExchange.Redis.CommandFlags>()))
            .ReturnsAsync([]);
        var redis = new Mock<StackExchange.Redis.IConnectionMultiplexer>();
        redis.Setup(r => r.GetDatabase(It.IsAny<int>(), It.IsAny<object?>())).Returns(database.Object);
        services.AddSingleton(redis.Object);
        return services;
    }

    /// <summary>
    /// #5515: what <c>RevokeDepartingUserSlackTokensCommand</c> needs to read the departing user's Slack connections. Both
    /// deletion paths send it: a container built on <see cref="CreateBase"/> that deletes a user calls this too, or the
    /// handler is not built and the deletion fails.
    /// </summary>
    /// <remarks>
    /// The revocation itself (<c>ISlackTokenRevoker</c>) is resolved after the commit, and only when the user had an
    /// active connection: these containers seed none, so it is not registered here.
    /// </remarks>
    public static IServiceCollection AddDepartingUserSlackRevocation(IServiceCollection services)
    {
        services.AddScoped<Api.BoundedContexts.UserNotifications.Domain.Repositories.ISlackConnectionRepository,
            Api.BoundedContexts.UserNotifications.Infrastructure.Persistence.SlackConnectionRepository>();
        return services;
    }

    /// <summary>
    /// #5515: what <c>CloseDepartingOrganizerGameNightsCommand</c> needs to find the departing user's live games and open
    /// game nights. Both deletion paths send it: a container built on <see cref="CreateBase"/> that deletes a user calls
    /// this too, or the handler is not built and the deletion fails.
    /// </summary>
    /// <remarks>
    /// The commands it sends for each game and night are resolved only when the user has some: these containers seed
    /// none, so what their handlers need is not registered here.
    /// </remarks>
    public static IServiceCollection AddDepartingOrganizerGameNightClosing(IServiceCollection services)
    {
        services.AddScoped<Api.BoundedContexts.GameManagement.Domain.Repositories.ILiveSessionRepository,
            Api.BoundedContexts.GameManagement.Infrastructure.Persistence.LiveSessionRepository>();
        services.AddScoped<Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent.IGameNightEventRepository,
            Api.BoundedContexts.GameManagement.Infrastructure.Persistence.GameNightEventRepository>();
        return services;
    }
}
