using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.BoundedContexts.GameToolkit.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.Infrastructure.Persistence;
using Api.Services;
using Api.Middleware.Exceptions;
using Api.Observability;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.DocumentProcessing.Application.Commands;

/// <summary>
/// Handler for setting PDF visibility in the public library.
/// </summary>
internal class SetPdfVisibilityCommandHandler : ICommandHandler<SetPdfVisibilityCommand, SetPdfVisibilityResult>
{
    private readonly IPdfDocumentRepository _pdfRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAiResponseCacheService _answerCache;
    private readonly ISemanticResponseCache _semanticCache;
    private readonly IAiToolkitSuggestionCacheRepository _toolkitSuggestions;
    private readonly IHybridCacheService _cache;
    private readonly ICatalogKbFlagProjection _kbFlag;
    private readonly ILogger<SetPdfVisibilityCommandHandler> _logger;

    public SetPdfVisibilityCommandHandler(
        IPdfDocumentRepository pdfRepository,
        IUnitOfWork unitOfWork,
        IAiResponseCacheService answerCache,
        ISemanticResponseCache semanticCache,
        IAiToolkitSuggestionCacheRepository toolkitSuggestions,
        IHybridCacheService cache,
        ICatalogKbFlagProjection kbFlag,
        ILogger<SetPdfVisibilityCommandHandler> logger)
    {
        _pdfRepository = pdfRepository ?? throw new ArgumentNullException(nameof(pdfRepository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _answerCache = answerCache ?? throw new ArgumentNullException(nameof(answerCache));
        _semanticCache = semanticCache ?? throw new ArgumentNullException(nameof(semanticCache));
        _toolkitSuggestions = toolkitSuggestions ?? throw new ArgumentNullException(nameof(toolkitSuggestions));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _kbFlag = kbFlag ?? throw new ArgumentNullException(nameof(kbFlag));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<SetPdfVisibilityResult> Handle(SetPdfVisibilityCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var pdf = await _pdfRepository.GetByIdAsync(command.PdfId, cancellationToken).ConfigureAwait(false);

        if (pdf is null)
        {
            _logger.LogWarning("PDF {PdfId} not found when setting visibility", command.PdfId);
            return new SetPdfVisibilityResult(false, "PDF not found", null);
        }

        if (command.IsPublic && !PdfVisibility.MayMakePublic(command.CallerRole, pdf.SharedGameId, pdf.PrivateGameId))
        {
            // #5281: on a catalog game a public PDF answers every user. Only an editor or above may publish one; a
            // user contributes it through a share request.
            throw new AccessDeniedException("Only an editor or an admin can make a PDF of a catalog game public");
        }

        if (!command.IsPublic && !PdfVisibility.MayMakePrivate(command.CallerRole, pdf.ContributorId))
        {
            // An approved contribution belongs to the catalog: its contributor could take it out and not put it back.
            throw new AccessDeniedException("Only an editor or an admin can make an approved contribution private");
        }

        if (command.IsPublic)
        {
            pdf.MakePublic();
            _logger.LogInformation("PDF {PdfId} marked as public", command.PdfId);
        }
        else
        {
            pdf.MakePrivate();
            _logger.LogInformation("PDF {PdfId} marked as private", command.PdfId);
        }

        await _pdfRepository.UpdateAsync(pdf, cancellationToken).ConfigureAwait(false);
        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            MeepleAiMetrics.RecordPdfConcurrencyConflict(
                nameof(SetPdfVisibilityCommandHandler),
                MeepleAiMetrics.PdfConcurrencyCategories.A);
            _logger.LogWarning(ex,
                "Concurrency conflict on PdfDocument {PdfId} in {Handler} (Category A)",
                command.PdfId, nameof(SetPdfVisibilityCommandHandler));
            throw new ConflictException(
                $"Document {command.PdfId} was modified by another concurrent operation; please retry.");
        }

        // #5280: the catalog flag has_knowledge_base counts the public, indexed PDFs of the game. A PDF made public raises
        // it, the last one made private lowers it: recomputed now, so the catalog does not wait for KbFlagDriftAuditJob,
        // which would also report a raise as a broken event chain. It is a write, so it goes first and does not depend on
        // the request: a client that disconnects after the save would otherwise cancel it (review of #5280).
        if (pdf.SharedGameId is { } catalogGameId)
        {
            await InvalidateSafelyAsync(catalogGameId, "catalog KB flag", ct => _kbFlag.RecomputeAsync(catalogGameId, ct), CancellationToken.None)
                .ConfigureAwait(false);
        }

        // #5281: a PDF that changes visibility changes who it answers. What is cached for its game — the answers, and the
        // toolkit suggestion — was built with the old visibility: a PDF made private would keep answering everyone from
        // the cache, a PDF made public would stay missing from what was cached without it. Best effort, as the deletion
        // paths do: the change is saved.
        // Both ids when a PDF has both (#5290-style rows): its answers are cached under the game it is indexed by,
        // PrivateGameId ?? SharedGameId, and the catalog game's answers may have read it too (review of #5289).
        foreach (var gameId in new[] { pdf.SharedGameId, pdf.PrivateGameId }.OfType<Guid>().Distinct())
        {
            await InvalidateAnswersSafelyAsync(gameId, cancellationToken).ConfigureAwait(false);
        }

        // #5281: the KB views of the PDF (document, its chunks, one chunk) are cached per viewer for an hour, with the
        // access check inside the cached value: a PDF made private stayed readable to whoever had opened it, a PDF made
        // public stayed a 403. Same tags as the deletion paths (DeletedKbDocumentCaches), each on its own.
        await InvalidateSafelyAsync(command.PdfId, "KB document view", ct => _cache.RemoveByTagAsync($"kbDoc:{command.PdfId:N}", ct), cancellationToken)
            .ConfigureAwait(false);
        await InvalidateSafelyAsync(command.PdfId, "KB chunks view", ct => _cache.RemoveByTagAsync($"kbChunks:{command.PdfId:N}", ct), cancellationToken)
            .ConfigureAwait(false);
        // #5281: the Discover feed lists the public PDFs only, from one cache shared by everyone (tag of
        // GetRecentKbDocsQueryHandler): a PDF made public belongs in it, one made private must leave it.
        await InvalidateSafelyAsync(command.PdfId, "Discover recent documents", ct => _cache.RemoveByTagAsync("recentDocs", ct), cancellationToken)
            .ConfigureAwait(false);

        var statusMessage = command.IsPublic
            ? "PDF is now visible in the public library"
            : "PDF is now private";

        return new SetPdfVisibilityResult(true, statusMessage, command.PdfId);
    }

    private async Task InvalidateAnswersSafelyAsync(Guid gameId, CancellationToken cancellationToken)
    {
        // Each cache on its own: one that fails must not keep the others stale.
        await InvalidateSafelyAsync(gameId, "answers", ct => _answerCache.InvalidateGameAsync(gameId.ToString(), ct), cancellationToken)
            .ConfigureAwait(false);
        await InvalidateSafelyAsync(gameId, "semantic answers", ct => _semanticCache.InvalidateGameAsync(gameId, ct), cancellationToken)
            .ConfigureAwait(false);
        await InvalidateSafelyAsync(gameId, "toolkit suggestion", ct => _toolkitSuggestions.DeleteByGameIdAsync(gameId, ct), cancellationToken)
            .ConfigureAwait(false);
    }

    // ownerId is the game, or the PDF, whose cache it is: it only goes to the log.
    private async Task InvalidateSafelyAsync(
        Guid ownerId, string cache, Func<CancellationToken, Task> invalidate, CancellationToken cancellationToken)
    {
        try
        {
            await invalidate(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
#pragma warning disable CA1031 // Do not catch general exception types — best effort, the change is saved
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogWarning(ex, "Could not invalidate the cached {Cache} of {OwnerId} after a visibility change", cache, ownerId);
        }
    }
}
