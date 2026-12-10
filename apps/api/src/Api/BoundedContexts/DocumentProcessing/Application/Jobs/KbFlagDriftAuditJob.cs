using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.Observability;
using Microsoft.Extensions.Logging;
using Quartz;

namespace Api.BoundedContexts.DocumentProcessing.Application.Jobs;

/// <summary>
/// Issue #2248 (epic #2242, Sub #6 Block B): periodic guard against the silent-failure
/// mode that #2243 Block A fixed at the publish-event level.
///
/// The invariant (#5280): a catalog game has <c>HasKnowledgeBase == true</c> exactly when one of its public PDFs,
/// not tied to a private game, has a searchable index (<see cref="ICatalogKbFlagProjection"/>).
///
/// Every 10 minutes the job reconciles the flag with that source, in both directions, and evicts the catalog caches
/// of the games it changed:
/// <list type="bullet">
///   <item>
///     A game it has to <b>raise</b> is a bug: the inline VectorDocumentIndexedEvent projection did not run (a
///     regression, a new ingestion path that does not publish, a swallowed exception, a null SharedGameId on the
///     event). It increments <see cref="MeepleAiMetrics.PdfIndexedNoKbFlagTotal"/> and logs at Error: SLO = 0.
///   </item>
///   <item>
///     A game it has to <b>lower</b> is expected: its last public index was deleted, made private or put back to
///     processing by a reindex, and nothing lowers the flag inline. It increments
///     <see cref="MeepleAiMetrics.CatalogKbFlagLoweredTotal"/> and logs at Information.
///   </item>
/// </list>
///
/// Idempotent and best effort. Bounded to 100 games per direction per run — if drift is
/// widespread the counter climbs across runs and the operator triages from the
/// audit log while the backlog drains.
/// </summary>
[DisallowConcurrentExecution]
internal sealed class KbFlagDriftAuditJob : IJob
{
    private const int MaxGamesPerRun = 100;

    private readonly ICatalogKbFlagProjection _kbFlag;
    private readonly ILogger<KbFlagDriftAuditJob> _logger;

    public KbFlagDriftAuditJob(ICatalogKbFlagProjection kbFlag, ILogger<KbFlagDriftAuditJob> logger)
    {
        _kbFlag = kbFlag ?? throw new ArgumentNullException(nameof(kbFlag));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task Execute(IJobExecutionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        try
        {
            var result = await _kbFlag.ReconcileAsync(MaxGamesPerRun, context.CancellationToken).ConfigureAwait(false);

            if (result.Raised > 0)
            {
                MeepleAiMetrics.RecordPdfIndexedNoKbFlagDrift(result.Raised);
                _logger.LogError(
                    "KbFlagDriftAuditJob: raised HasKnowledgeBase on {Count} games with a public, indexed PDF " +
                    "(found: {SharedGameIds}) — SLO=0 violated. The inline VectorDocumentIndexedEvent projection did not run " +
                    "for them: investigate the publish-event chain in UploadPdfCommandHandler.FinalizeProcessingAsync, " +
                    "PdfIndexingPipeline and IndexPdfCommandHandler.",
                    result.Raised,
                    result.RaisedGameIds);
            }

            if (result.Lowered > 0)
            {
                MeepleAiMetrics.RecordCatalogKbFlagLowered(result.Lowered);
                _logger.LogInformation(
                    "KbFlagDriftAuditJob: lowered HasKnowledgeBase on {Count} games with no public, indexed PDF left " +
                    "(found: {SharedGameIds}).",
                    result.Lowered,
                    result.LoweredGameIds);
            }

            if (result.Raised == 0 && result.Lowered == 0)
            {
                _logger.LogDebug(
                    "KbFlagDriftAuditJob: no drifted games (FireTime={FireTime})",
                    context.FireTimeUtc);
            }

            context.Result = new { RepairedGames = result.Raised, LoweredGames = result.Lowered };
        }
#pragma warning disable CA1031 // Do not catch general exception types
        // Background job — must not throw or Quartz suspends the trigger.
        catch (Exception ex)
        {
            _logger.LogError(ex, "KbFlagDriftAuditJob: unexpected error during reconcile");
            context.Result = new { Error = ex.Message };
        }
#pragma warning restore CA1031
    }
}
