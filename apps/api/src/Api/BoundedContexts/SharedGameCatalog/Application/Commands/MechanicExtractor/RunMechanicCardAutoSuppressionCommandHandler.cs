using System.Text.Json;

using Api.BoundedContexts.SharedGameCatalog.Domain.Aggregates;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Domain.Enums;
using Api.BoundedContexts.SharedGameCatalog.Domain.Repositories;
using Api.Infrastructure;
using Api.Services;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.SharedGameCatalog.Application.Commands.MechanicExtractor;

/// <summary>
/// Aggregates raw <c>mechanic_card_feedback</c> rows (#533) into per-card counters and auto-suppresses
/// active cards breaching the admin-tunable thresholds (#534 ME-M3.2). Reprocess-with-bumped-prompt is
/// deferred (no v2 prompt exists) — the raised <c>MechanicCardSuppressedEvent</c> signals manual review.
/// </summary>
/// <remarks>
/// #5515: the suppression is the system's, so its actor is <c>null</c>, on the card and on the audit row. There is no
/// system user: the old constant (<c>00000000-…-001</c>) was no user at all, and with the key to <c>users</c> it would
/// stop the run. Suppressed cards are recounted too, because their feedback may have gone with a deleted account, but
/// only their counters change: the threshold is not evaluated and nothing lifts the suppression, which stays until an
/// admin republishes the card.
/// </remarks>
internal sealed class RunMechanicCardAutoSuppressionCommandHandler
    : ICommandHandler<RunMechanicCardAutoSuppressionCommand, AutoSuppressionResult>
{
    private readonly IMechanicCardRepository _cardRepository;
    private readonly IConfigurationService _configuration;
    private readonly IUnitOfWork _unitOfWork;
    private readonly MeepleAiDbContext _dbContext;
    private readonly IDomainEventCollector _eventCollector;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<RunMechanicCardAutoSuppressionCommandHandler> _logger;

    public RunMechanicCardAutoSuppressionCommandHandler(
        IMechanicCardRepository cardRepository,
        IConfigurationService configuration,
        IUnitOfWork unitOfWork,
        MeepleAiDbContext dbContext,
        IDomainEventCollector eventCollector,
        TimeProvider timeProvider,
        ILogger<RunMechanicCardAutoSuppressionCommandHandler> logger)
    {
        _cardRepository = cardRepository;
        _configuration = configuration;
        _unitOfWork = unitOfWork;
        _dbContext = dbContext;
        _eventCollector = eventCollector;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<AutoSuppressionResult> Handle(
        RunMechanicCardAutoSuppressionCommand request, CancellationToken cancellationToken)
    {
        var enabled = await _configuration
            .GetValueAsync("MechanicCard:AutoSuppressionEnabled", true)
            .ConfigureAwait(false);
        if (!enabled)
        {
            _logger.LogInformation("Mechanic-card auto-suppression disabled via config; skipping run.");
            return new AutoSuppressionResult(0, 0);
        }

        var errorThreshold = await _configuration
            .GetValueAsync("MechanicCard:ErrorReportsThreshold", 5)
            .ConfigureAwait(false);
        var scoreThreshold = await _configuration
            .GetValueAsync("MechanicCard:FeedbackScoreThreshold", 0.5m)
            .ConfigureAwait(false);

        var aggregates = await _cardRepository
            .GetCardFeedbackAggregatesAsync(cancellationToken)
            .ConfigureAwait(false);
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var evaluated = 0;
        var suppressed = 0;
        var recounted = 0;

        foreach (var agg in aggregates)
        {
            // Each card is its own unit of work sharing one scoped DbContext + event collector. Reset both
            // at the top of every iteration so a prior card's failed SaveChanges (a swallowed concurrency
            // conflict below) can't leave a stale Modified entity or an uncleared domain event that the
            // next card's save would replay — the loop-per-item + shared-context convention used across
            // the seeders / outbox processors in this codebase.
            _dbContext.ChangeTracker.Clear();
            _eventCollector.Clear();

            var total = agg.NegativeCount + agg.PositiveCount;
            decimal? score = total > 0 ? (decimal)agg.PositiveCount / total : null;

            var card = await _cardRepository
                .GetByIdIgnoringFiltersAsync(agg.CardId, cancellationToken)
                .ConfigureAwait(false);
            if (card is null)
            {
                continue;
            }

            if (card.IsSuppressed)
            {
                // #5515: only the counters of a suppressed card change, and only when they do (feedback_score is
                // numeric(4,2): the stored value is the rounded one). Also the race where the card was suppressed
                // between the aggregate scan and this load lands here.
                var storedScore = score is { } s ? Math.Round(s, 2, MidpointRounding.AwayFromZero) : (decimal?)null;
                if (card.ErrorReportsCount == agg.NegativeCount && card.FeedbackScore == storedScore)
                {
                    continue;
                }

                card.ApplyFeedbackAggregates(agg.NegativeCount, score, utcNow);
                if (await TrySaveAsync(card, cancellationToken).ConfigureAwait(false))
                {
                    recounted++;
                }

                continue;
            }

            evaluated++;
            card.ApplyFeedbackAggregates(agg.NegativeCount, score, utcNow);

            var breach = agg.NegativeCount >= errorThreshold
                && score.HasValue
                && score.Value < scoreThreshold;
            if (breach)
            {
                var reason =
                    $"auto_feedback: {agg.NegativeCount} error reports, feedback score {score!.Value:0.00} below {scoreThreshold:0.00} threshold";
                card.Suppress(actorId: null, reason, utcNow);

                var metadata = JsonSerializer.Serialize(new
                {
                    source = "auto_feedback",
                    errorReports = agg.NegativeCount,
                    feedbackScore = score.Value,
                    errorThreshold,
                    scoreThreshold
                });
                _cardRepository.AddAuditLog(
                    MechanicCardAuditLog.Create(card.Id, MechanicCardAuditAction.Suppressed, actorId: null, utcNow, metadata));
                suppressed++;
            }

            await TrySaveAsync(card, cancellationToken).ConfigureAwait(false);
        }

        _logger.LogInformation(
            "Mechanic-card auto-suppression complete: evaluated={Evaluated}, suppressed={Suppressed}, recounted suppressed={Recounted}.",
            evaluated, suppressed, recounted);
        return new AutoSuppressionResult(evaluated, suppressed);
    }

    /// <summary>Saves one card; a concurrency conflict skips it (the next run sees it again).</summary>
    private async Task<bool> TrySaveAsync(MechanicCard card, CancellationToken cancellationToken)
    {
        _cardRepository.Update(card);
        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateConcurrencyException ex)
        {
            _logger.LogWarning(
                ex, "Concurrency conflict auto-processing mechanic card {CardId}; skipping.", card.Id);
            return false;
        }
    }
}
