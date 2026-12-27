using Api.BoundedContexts.SharedGameCatalog.Application.Commands;
using Api.BoundedContexts.SharedGameCatalog.Domain.Aggregates;
using Api.BoundedContexts.SharedGameCatalog.Domain.Enums;
using Api.BoundedContexts.SharedGameCatalog.Domain.Repositories;
using Api.BoundedContexts.SharedGameCatalog.Infrastructure.Services;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Services;
using Api.Models;
using Api.Services;
using Api.SharedKernel.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Api.Infrastructure.BackgroundServices;

/// <summary>
/// Background service that processes the BGG import queue at 1 request/second.
/// Issue #3541: BGG Import Queue Service with rate limiting and retry logic.
///
/// Features:
/// - Singleton global queue (all users share)
/// - 1 request/second rate limiting (BGG API constraint)
/// - Exponential backoff retry logic (max 3 attempts)
/// - Auto-cleanup of old completed/failed jobs
/// - Comprehensive logging and error handling
/// </summary>
internal sealed class BggImportQueueBackgroundService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<BggImportQueueBackgroundService> _logger;
    private readonly BggImportQueueConfiguration _config;

    private static readonly TimeSpan StaleThreshold = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan StaleRecoveryInterval = TimeSpan.FromMinutes(5);

    public BggImportQueueBackgroundService(
        IServiceScopeFactory scopeFactory,
        ILogger<BggImportQueueBackgroundService> logger,
        IOptions<BggImportQueueConfiguration> config)
    {
        ArgumentNullException.ThrowIfNull(scopeFactory);
        _scopeFactory = scopeFactory;
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
        ArgumentNullException.ThrowIfNull(config);
        _config = config.Value;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Check if service is enabled
        if (!_config.Enabled)
        {
            _logger.LogInformation(
                "BGG import queue service is disabled via configuration. Set BggImportQueue:Enabled=true to enable.");
            return;
        }

        // Validate configuration
        if (_config.ProcessingIntervalSeconds <= 0)
        {
            _logger.LogWarning(
                "BGG import queue processing interval is {Seconds} seconds (invalid). Service is disabled.",
                _config.ProcessingIntervalSeconds);
            return;
        }

        _logger.LogInformation(
            "BGG import queue service started. Processing interval: {Seconds}s, Max retries: {MaxRetries}",
            _config.ProcessingIntervalSeconds,
            _config.MaxRetryAttempts);

        // Wait before first run to allow application to fully start
        var initialDelay = TimeSpan.FromMinutes(Math.Max(0, _config.InitialDelayMinutes));
        if (initialDelay > TimeSpan.Zero)
        {
            _logger.LogInformation("Waiting {Minutes} minutes before starting queue processing", _config.InitialDelayMinutes);
            await Task.Delay(initialDelay, stoppingToken).ConfigureAwait(false);
        }

        // Recover stale items on startup
        await RecoverStaleItemsAsync(stoppingToken).ConfigureAwait(false);
        var lastStaleRecovery = DateTime.UtcNow;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessNextQueueItemAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (stoppingToken.IsCancellationRequested)
            {
                _logger.LogInformation(ex, "BGG import queue processing cancelled (application shutting down)");
                break;
            }
#pragma warning disable CA1031 // Do not catch general exception types
            // BACKGROUND SERVICE: Background service boundary - prevents service crash
            // Generic catch prevents service from crashing host process
            // Processing failure logged but service continues queue processing
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing BGG import queue item");
                // Continue to next iteration despite error
            }
#pragma warning restore CA1031

            // Periodic stale recovery
            if (DateTime.UtcNow - lastStaleRecovery > StaleRecoveryInterval)
            {
                await RecoverStaleItemsAsync(stoppingToken).ConfigureAwait(false);
                lastStaleRecovery = DateTime.UtcNow;
            }

            // Rate limiting: Wait for configured interval (default 1 second for BGG API)
            var interval = TimeSpan.FromSeconds(_config.ProcessingIntervalSeconds);
            await Task.Delay(interval, stoppingToken).ConfigureAwait(false);
        }

        _logger.LogInformation("BGG import queue service stopped");
    }

    /// <summary>
    /// Process the next queued item (lowest position).
    /// Uses separate DI scopes for queue operations vs MediatR command execution
    /// to prevent the handler's DbContext mutations from polluting queue state.
    /// </summary>
    private async Task ProcessNextQueueItemAsync(CancellationToken cancellationToken)
    {
        // Scope 1: Read next queued item (isolated from handler's DbContext)
        Guid queueItemId;
        int? bggId;
        int retryCount;
        Guid? requestedByUserId;
        BggQueueJobType jobType;
        Guid? sharedGameId;
        string? gameName;
        bool autoPublish;
        {
            using var readScope = _scopeFactory.CreateScope();
            var readQueueService = readScope.ServiceProvider.GetRequiredService<IBggImportQueueService>();

            var queueItem = await readQueueService.GetNextQueuedItemAsync(cancellationToken).ConfigureAwait(false);
            if (queueItem == null)
            {
                if (_config.AutoCleanupDays > 0)
                {
                    await PerformCleanupAsync(readQueueService, cancellationToken).ConfigureAwait(false);
                }
                return;
            }

            queueItemId = queueItem.Id;
            bggId = queueItem.BggId;
            retryCount = queueItem.RetryCount;
            requestedByUserId = queueItem.RequestedByUserId;
            jobType = queueItem.JobType;
            sharedGameId = queueItem.SharedGameId;
            gameName = queueItem.GameName;
            autoPublish = queueItem.AutoPublish;

            _logger.LogInformation(
                "Processing BGG import: Id={Id}, BggId={BggId}, Position={Position}, Attempt={Attempt}",
                queueItem.Id, queueItem.BggId, queueItem.Position, retryCount + 1);

            // Mark as processing in the same scope that loaded it
            await readQueueService.MarkAsProcessingAsync(queueItemId, cancellationToken).ConfigureAwait(false);
        }

        // Scope 2: Execute MediatR command (separate DbContext)
        Guid? createdGameId = null;
        Exception? importException = null;
        try
        {
            using var commandScope = _scopeFactory.CreateScope();
            var mediator = commandScope.ServiceProvider.GetRequiredService<IMediator>();

            if (jobType == BggQueueJobType.Import && bggId.HasValue)
            {
                // #5515: un elemento in coda senza chi l'ha chiesto (l'admin ha cancellato l'account, la chiave è SET
                // NULL) procede, e il gioco ha created_by NULL come ogni gioco messo dal sistema. Prima passava
                // Guid.Empty, il validatore lo rifiutava e il job finiva Failed.
                var command = new ImportGameFromBggCommand(bggId.Value, requestedByUserId, autoPublish);
                createdGameId = await mediator.Send(command, cancellationToken).ConfigureAwait(false);
            }
            else if (jobType == BggQueueJobType.Enrichment && sharedGameId.HasValue)
            {
                createdGameId = await ProcessEnrichmentItemAsync(
                    commandScope.ServiceProvider, sharedGameId.Value, bggId, gameName,
                    cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            importException = ex;
        }

        // Scope 3: Update queue status (fresh DbContext, no pollution from handler)
        {
            using var updateScope = _scopeFactory.CreateScope();
            var updateQueueService = updateScope.ServiceProvider.GetRequiredService<IBggImportQueueService>();

            if (importException == null && createdGameId.HasValue)
            {
                // Success path
                await updateQueueService.MarkAsCompletedAsync(queueItemId, createdGameId.Value, cancellationToken).ConfigureAwait(false);

                _logger.LogInformation(
                    "Successfully imported BGG game: QueueId={QueueId}, BggId={BggId}, CreatedGameId={CreatedGameId}",
                    queueItemId, bggId, createdGameId.Value);

                // #1907 — Persist EnrichmentAttempt row + cascade MarkProcessed on any pending
                // EnrichmentQueueEntry for the same shared game. Only for enrichment jobs;
                // import jobs (new game creation) don't have a paired EnrichmentQueueEntry row.
                if (jobType == BggQueueJobType.Enrichment && sharedGameId.HasValue)
                {
                    await RecordEnrichmentOutcomeAsync(
                        updateScope.ServiceProvider,
                        sharedGameId.Value,
                        catalogSyncRunId: null,
                        retryCount: retryCount,
                        success: true,
                        errorCode: null,
                        errorDetail: null,
                        cancellationToken).ConfigureAwait(false);
                }
            }
            else if (importException is InvalidOperationException { Message: var msg } && msg.Contains("already exists"))
            {
                // Game was already imported — look up existing and mark completed
                var updateDbContext = updateScope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
                var existingGame = await updateDbContext.Set<Api.Infrastructure.Entities.SharedGameCatalog.SharedGameEntity>()
                    .AsNoTracking()
                    .FirstOrDefaultAsync(g => g.BggId == bggId, cancellationToken)
                    .ConfigureAwait(false);

                var existingGameId = existingGame?.Id ?? Guid.Empty;
                await updateQueueService.MarkAsCompletedAsync(queueItemId, existingGameId, cancellationToken).ConfigureAwait(false);

                _logger.LogInformation(
                    importException,
                    "BGG game already exists, marked as completed: QueueId={QueueId}, BggId={BggId}, ExistingGameId={GameId}",
                    queueItemId, bggId, existingGameId);
            }
            else if (importException != null)
            {
                // General failure — mark as failed with retry logic
                var errorMessage = $"{importException.GetType().Name}: {importException.Message}";
                await updateQueueService.MarkAsFailedAsync(
                    queueItemId,
                    errorMessage,
                    _config.MaxRetryAttempts,
                    cancellationToken).ConfigureAwait(false);

                _logger.LogError(
                    importException,
                    "Failed to import BGG game: QueueId={QueueId}, BggId={BggId}, Attempt={Attempt}/{MaxAttempts}",
                    queueItemId, bggId, retryCount + 1, _config.MaxRetryAttempts);

                // #1907 — Persist EnrichmentAttempt failure row only on the terminal attempt
                // (intermediate retries don't produce admin-visible rows; the next retry will
                // either succeed or hit the terminal path itself). Cascade MarkProcessed too.
                var isTerminalFailure = retryCount + 1 >= _config.MaxRetryAttempts;
                if (isTerminalFailure
                    && jobType == BggQueueJobType.Enrichment
                    && sharedGameId.HasValue)
                {
                    var classifiedCode = ErrorCodeClassifier.Classify(importException);
                    var detail = importException.Message;
                    if (detail.Length > 500)
                    {
                        detail = detail.Substring(0, 500);
                    }

                    await RecordEnrichmentOutcomeAsync(
                        updateScope.ServiceProvider,
                        sharedGameId.Value,
                        catalogSyncRunId: null,
                        retryCount: retryCount,
                        success: false,
                        errorCode: classifiedCode,
                        errorDetail: detail,
                        cancellationToken).ConfigureAwait(false);
                }

                if (retryCount + 1 < _config.MaxRetryAttempts)
                {
                    var backoffDelay = TimeSpan.FromSeconds(
                        _config.BaseRetryDelaySeconds * Math.Pow(2, retryCount));

                    _logger.LogInformation(
                        "Retry scheduled with exponential backoff: {Delay} seconds",
                        backoffDelay.TotalSeconds);

                    await Task.Delay(backoffDelay, cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }

    /// <summary>
    /// Persists an <see cref="EnrichmentAttempt"/> row plus cascades <c>MarkProcessed</c> on every
    /// pending <see cref="EnrichmentQueueEntry"/> for the same shared game (#1907). Called on
    /// both terminal outcomes (success or max-retry failure) of an enrichment iteration.
    /// </summary>
    /// <remarks>
    /// Failures here are swallowed deliberately — the attempt log is best-effort observability
    /// for the admin Failed Items panel, not on the critical path. The outer scope already
    /// recorded the queue outcome via <c>MarkAsCompletedAsync</c> / <c>MarkAsFailedAsync</c>,
    /// so any persistence problem here cannot retroactively roll the queue back.
    /// </remarks>
    private async Task RecordEnrichmentOutcomeAsync(
        IServiceProvider serviceProvider,
        Guid sharedGameId,
        Guid? catalogSyncRunId,
        int retryCount,
        bool success,
        string? errorCode,
        string? errorDetail,
        CancellationToken cancellationToken)
    {
        try
        {
            var attemptRepo = serviceProvider.GetRequiredService<IEnrichmentAttemptRepository>();
            var queueRepo = serviceProvider.GetRequiredService<IEnrichmentQueueRepository>();
            var unitOfWork = serviceProvider.GetRequiredService<IUnitOfWork>();

            var attempt = success
                ? EnrichmentAttempt.RecordSuccess(sharedGameId, catalogSyncRunId, retryCount)
                : EnrichmentAttempt.RecordFailure(sharedGameId, catalogSyncRunId, errorCode!, errorDetail!, retryCount);

            await attemptRepo.AddAsync(attempt, cancellationToken).ConfigureAwait(false);

            // Cascade MarkProcessed onto every pending EnrichmentQueueEntry for this game.
            // Multiple entries can coexist (admin Normal-priority + skeleton-sweep Stale-priority);
            // a terminal outcome collapses all of them so the queue doesn't keep re-firing.
            var pending = await queueRepo.GetPendingForGameAsync(sharedGameId, cancellationToken).ConfigureAwait(false);
            foreach (var entry in pending)
            {
                entry.MarkProcessed();
                await queueRepo.UpdateAsync(entry, cancellationToken).ConfigureAwait(false);
            }

            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            _logger.LogInformation(
                "Recorded EnrichmentAttempt {AttemptId} for SharedGameId={SharedGameId} (Success={Success}, RetryCount={RetryCount}) + collapsed {PendingCount} queue entries",
                attempt.Id, sharedGameId, success, retryCount, pending.Count);
        }
#pragma warning disable CA1031 // Do not catch general exception types
        catch (Exception ex)
        {
            // Best-effort observability — never fail the queue iteration because of attempt-log persistence.
            _logger.LogError(
                ex,
                "Failed to persist EnrichmentAttempt for SharedGameId={SharedGameId} (Success={Success}). " +
                "Queue outcome already recorded; admin Failed Items panel may be missing this row.",
                sharedGameId, success);
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// Process an enrichment queue item: fetch BGG details and update the existing SharedGame.
    /// If BggId is null, auto-match by searching BGG with the game name.
    /// </summary>
    private async Task<Guid?> ProcessEnrichmentItemAsync(
        IServiceProvider serviceProvider,
        Guid sharedGameId,
        int? bggId,
        string? gameName,
        CancellationToken cancellationToken)
    {
        var repository = serviceProvider.GetRequiredService<ISharedGameRepository>();
        var bggService = serviceProvider.GetRequiredService<IBggApiService>();
        var unitOfWork = serviceProvider.GetRequiredService<IUnitOfWork>();

        var game = await repository.GetByIdAsync(sharedGameId, cancellationToken).ConfigureAwait(false);
        if (game is null)
        {
            throw new InvalidOperationException($"SharedGame {sharedGameId} not found for enrichment");
        }

        // Transition to Enriching state
        game.TransitionDataStatusTo(GameDataStatus.Enriching);

        // Auto-match if BggId is unknown
        var resolvedBggId = bggId;
        if (!resolvedBggId.HasValue && !string.IsNullOrWhiteSpace(gameName))
        {
            var searchResults = await bggService.SearchGamesAsync(gameName, exact: true, ct: cancellationToken)
                .ConfigureAwait(false);

            if (searchResults.Count == 0)
            {
                // Retry with non-exact search
                searchResults = await bggService.SearchGamesAsync(gameName, exact: false, ct: cancellationToken)
                    .ConfigureAwait(false);
            }

            if (searchResults.Count == 0)
            {
                game.TransitionDataStatusTo(GameDataStatus.Failed);
                await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                throw new InvalidOperationException($"No BGG match found for '{gameName}'");
            }

            if (searchResults.Count > 5)
            {
                game.TransitionDataStatusTo(GameDataStatus.Failed);
                await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                throw new InvalidOperationException(
                    $"Ambiguous BGG match for '{gameName}': {searchResults.Count} results. Provide BggId manually.");
            }

            resolvedBggId = searchResults[0].BggId;
            _logger.LogInformation(
                "Auto-matched '{GameName}' to BggId={BggId} ({MatchName})",
                gameName, resolvedBggId, searchResults[0].Name);
        }

        if (!resolvedBggId.HasValue)
        {
            game.TransitionDataStatusTo(GameDataStatus.Failed);
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException(
                $"Cannot enrich SharedGame {sharedGameId}: no BggId and no GameName for auto-match");
        }

        // Fetch full details from BGG
        var details = await bggService.GetGameDetailsAsync(resolvedBggId.Value, ct: cancellationToken)
            .ConfigureAwait(false);

        if (details is null)
        {
            game.TransitionDataStatusTo(GameDataStatus.Failed);
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException($"BGG game {resolvedBggId} not found");
        }

        // Map and enrich
        var complexityRating = details.AverageWeight.HasValue
            ? (decimal?)Math.Round((decimal)details.AverageWeight.Value, 2)
            : null;
        var averageRating = details.AverageRating.HasValue
            ? (decimal?)Math.Round((decimal)details.AverageRating.Value, 2)
            : null;

#pragma warning disable S1075 // URIs should not be hardcoded - Default/Fallback placeholder for games without BGG images
        var imageUrl = details.ImageUrl ?? "https://placehold.co/300x300?text=No+Image";
#pragma warning restore S1075
        var thumbnailUrl = details.ThumbnailUrl ?? imageUrl;

        game.EnrichFromBgg(
            description: details.Description ?? "Imported from BoardGameGeek",
            yearPublished: details.YearPublished ?? DateTime.UtcNow.Year,
            minPlayers: details.MinPlayers ?? 1,
            maxPlayers: details.MaxPlayers ?? 4,
            playingTimeMinutes: details.PlayingTime ?? details.MinPlayTime ?? 60,
            minAge: details.MinAge ?? 8,
            complexityRating: complexityRating,
            averageRating: averageRating,
            imageUrl: imageUrl,
            thumbnailUrl: thumbnailUrl,
            rulebookUrl: null,
            bggId: resolvedBggId.Value);

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Enriched SharedGame {SharedGameId} from BGG {BggId} ({Title})",
            sharedGameId, resolvedBggId.Value, details.Name);

        return sharedGameId;
    }

    /// <summary>
    /// Recover items stuck in Processing state for longer than the threshold.
    /// </summary>
    private async Task RecoverStaleItemsAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var queueService = scope.ServiceProvider.GetRequiredService<IBggImportQueueService>();

            var recovered = await queueService.RecoverStaleItemsAsync(StaleThreshold, cancellationToken)
                .ConfigureAwait(false);

            if (recovered > 0)
            {
                _logger.LogWarning(
                    "Recovered {Count} stale BGG import items (stuck in Processing > {Minutes}min)",
                    recovered, StaleThreshold.TotalMinutes);
            }
        }
#pragma warning disable CA1031 // Do not catch general exception types
        // BACKGROUND SERVICE: Stale recovery failure should not crash the service
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during stale item recovery");
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// Perform cleanup of old completed/failed jobs (runs when queue is empty).
    /// </summary>
    private async Task PerformCleanupAsync(
        IBggImportQueueService queueService,
        CancellationToken cancellationToken)
    {
        try
        {
            var deletedCount = await queueService.CleanupOldJobsAsync(
                _config.AutoCleanupDays,
                cancellationToken).ConfigureAwait(false);

            if (deletedCount > 0)
            {
                _logger.LogInformation(
                    "Auto-cleanup removed {Count} old BGG import jobs",
                    deletedCount);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during auto-cleanup of old BGG import jobs");
        }
    }
}
