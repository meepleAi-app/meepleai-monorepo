using Api.BoundedContexts.DocumentProcessing.Domain.Events;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Domain.Repositories;
using Api.Infrastructure;
using Api.Infrastructure.Persistence;
using Api.Services;
using Api.SharedKernel.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.SharedGameCatalog.Application.EventHandlers;

/// <summary>
/// Issue #1852 (Gap A): propagates the PDF-extracted cover key from the
/// DocumentProcessing BC onto the corresponding SharedGame so library queries
/// can compute a presigned R2 URL without a cross-BC join at query time.
/// </summary>
/// <remarks>
/// #5281: only a public PDF of the catalog game becomes its cover (<see cref="PdfVisibility.MayBecomeTheCatalogCover"/>).
/// This is the one place that promotes a PDF page to the game, for every producer of the event: the processing
/// pipeline, <c>BackfillPdfCoversJob</c> and <c>MaterializePdfCoverCommand</c>. The PDF keeps its own cover either way.
/// </remarks>
internal sealed class PdfCoverGeneratedEventHandler : INotificationHandler<PdfCoverGeneratedEvent>
{
    private readonly MeepleAiDbContext _db;
    private readonly ISharedGameRepository _repository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IHybridCacheService _cache;
    private readonly ICacheInvalidationRetryPolicy _cacheRetryPolicy;
    private readonly ILogger<PdfCoverGeneratedEventHandler> _logger;

    public PdfCoverGeneratedEventHandler(
        MeepleAiDbContext db,
        ISharedGameRepository repository,
        IUnitOfWork unitOfWork,
        IHybridCacheService cache,
        ICacheInvalidationRetryPolicy cacheRetryPolicy,
        ILogger<PdfCoverGeneratedEventHandler> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _cacheRetryPolicy = cacheRetryPolicy ?? throw new ArgumentNullException(nameof(cacheRetryPolicy));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task Handle(PdfCoverGeneratedEvent notification, CancellationToken cancellationToken)
    {
        if (notification.SharedGameId is null)
        {
            _logger.LogDebug(
                "PdfCoverGenerated event for PDF {PdfDocumentId} has no SharedGameId, skipping.",
                notification.PdfDocumentId);
            return;
        }

        // #5281: the catalog cover is shown to everyone, and CoverUrlResolver ranks it above the BGG one: a page of a
        // user's own upload on a catalog game became it, published to all. Read when the event is handled, not when it
        // was raised, so a PDF made private in between does not publish its page either.
        var pdf = await _db.PdfDocuments
            .AsNoTracking()
            .Where(p => p.Id == notification.PdfDocumentId)
            .Select(p => new { p.IsPublic, p.SharedGameId, p.PrivateGameId })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (pdf is null || !PdfVisibility.MayBecomeTheCatalogCover(pdf.IsPublic, pdf.SharedGameId, pdf.PrivateGameId))
        {
            _logger.LogInformation(
                "PDF {PdfDocumentId} is not a public PDF of a catalog game: its cover does not become SharedGame {SharedGameId}'s.",
                notification.PdfDocumentId, notification.SharedGameId);
            return;
        }

        var sharedGameId = notification.SharedGameId.Value;
        var game = await _repository.GetByIdAsync(sharedGameId, cancellationToken).ConfigureAwait(false);

        if (game is null)
        {
            _logger.LogWarning(
                "SharedGame {SharedGameId} not found for PdfCoverGenerated event (PDF {PdfDocumentId}); game may have been deleted.",
                sharedGameId, notification.PdfDocumentId);
            return;
        }

        if (string.Equals(game.PdfCoverR2Key, notification.CoverR2Key, StringComparison.Ordinal))
        {
            _logger.LogDebug(
                "SharedGame {SharedGameId} already has PdfCoverR2Key={CoverR2Key}; skipping save.",
                sharedGameId, notification.CoverR2Key);
            return;
        }

        game.SetPdfCoverR2Key(notification.CoverR2Key);
        _repository.Update(game);
        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // #3615: the base image just changed, so any Social crop rendered from the PDF cover now
        // shows the OLD picture — nothing regenerates it. Clearing the key makes the resolver fall
        // back to the new base cover.
        //
        // A targeted UPDATE, not a reconcile: reconciliation treats the in-memory collection as the
        // desired state, so a caller that loaded the aggregate without its assignments would delete
        // every row. AFTER the save, because ExecuteUpdate runs immediately: invalidating first and
        // then failing to persist the cover would drop a crop that is still perfectly valid.
        // Reached only after the real key change (the early returns above are no-ops).
        await _repository
            .InvalidateGeneratedCropsAsync(sharedGameId, CoverAssignmentSource.Pdf, cancellationToken)
            .ConfigureAwait(false);

        // Issue #3143: the PDF-extracted cover (which OUTRANKS the Wikidata cover in
        // CoverUrlResolver precedence) changed on an existing game — evict the catalog
        // read-model caches so /shared-games and /shared-games/{id} reflect the new
        // coverUrl immediately instead of waiting for the 15min/1h TTL. Cross-replica
        // L1+L2 eviction via Redis Pub/Sub, mirroring #3138 / VectorDocumentIndexedForKbFlagHandler
        // (ADR-062). Only reached after the real key change (the early returns above are no-ops).
        //
        // #4659: best effort (TryExecuteAsync). The cover key is already saved: a step that gives up after the
        // retries is logged and the other one still runs, instead of failing the handler.
        await _cacheRetryPolicy.TryExecuteAsync(
            token => new ValueTask(_cache.RemoveByTagAcrossReplicasAsync("search-games", token)),
            "shared-games.list",
            "search-games",
            _logger,
            CancellationToken.None).ConfigureAwait(false);

        await _cacheRetryPolicy.TryExecuteAsync(
            token => new ValueTask(_cache.RemoveByTagAcrossReplicasAsync($"shared-game:{sharedGameId}", token)),
            "shared-games.detail",
            $"shared-game:{sharedGameId}",
            _logger,
            CancellationToken.None).ConfigureAwait(false);

        _logger.LogInformation(
            "Propagated cover key to SharedGame {SharedGameId} from PDF {PdfDocumentId}.",
            sharedGameId, notification.PdfDocumentId);
    }
}
