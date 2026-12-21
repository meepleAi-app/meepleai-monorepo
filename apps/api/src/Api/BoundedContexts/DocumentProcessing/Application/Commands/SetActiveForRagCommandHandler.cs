using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.BoundedContexts.GameToolkit.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.Infrastructure.Persistence;
using Api.Middleware.Exceptions;
using Api.Services;
using Api.Observability;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.DocumentProcessing.Application.Commands;

/// <summary>
/// Handler for toggling the RAG active flag on a PDF document.
/// Issue #5446: Controls whether document vectors are included in RAG search.
/// </summary>
/// <remarks>
/// #5289: until then no search read the flag, so this command changed nothing anyone could see. The searches now leave
/// out a PDF that is not active (<see cref="PdfVisibility.SqlPredicate"/>, <see cref="PdfVisibility.VisiblePdfIds"/>),
/// and so does every «has a KB» that counts indexes (<see cref="KbIndex"/>). Making it work made it a power: a contributor
/// is the uploader of their approved contribution, and could take a catalog PDF out of everyone's answers, or put back
/// one the staff took out. Only an editor or above changes a public catalog PDF, or an approved contribution, either way
/// (<see cref="PdfVisibility.MayChangeWhetherItAnswers"/>).
/// </remarks>
internal class SetActiveForRagCommandHandler : ICommandHandler<SetActiveForRagCommand, SetActiveForRagResult>
{
    private readonly IPdfDocumentRepository _pdfRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAiResponseCacheService _answerCache;
    private readonly ISemanticResponseCache _semanticCache;
    private readonly IAiToolkitSuggestionCacheRepository _toolkitSuggestions;
    private readonly ICatalogKbFlagProjection _kbFlag;
    private readonly IHybridCacheService _cache;
    private readonly ILogger<SetActiveForRagCommandHandler> _logger;

    public SetActiveForRagCommandHandler(
        IPdfDocumentRepository pdfRepository,
        IUnitOfWork unitOfWork,
        IAiResponseCacheService answerCache,
        ISemanticResponseCache semanticCache,
        IAiToolkitSuggestionCacheRepository toolkitSuggestions,
        ICatalogKbFlagProjection kbFlag,
        IHybridCacheService cache,
        ILogger<SetActiveForRagCommandHandler> logger)
    {
        _pdfRepository = pdfRepository ?? throw new ArgumentNullException(nameof(pdfRepository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _answerCache = answerCache ?? throw new ArgumentNullException(nameof(answerCache));
        _semanticCache = semanticCache ?? throw new ArgumentNullException(nameof(semanticCache));
        _toolkitSuggestions = toolkitSuggestions ?? throw new ArgumentNullException(nameof(toolkitSuggestions));
        _kbFlag = kbFlag ?? throw new ArgumentNullException(nameof(kbFlag));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<SetActiveForRagResult> Handle(SetActiveForRagCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var pdf = await _pdfRepository.GetByIdAsync(command.PdfId, cancellationToken).ConfigureAwait(false);

        if (pdf is null)
        {
            _logger.LogWarning("PDF {PdfId} not found when setting RAG active flag", command.PdfId);
            return new SetActiveForRagResult(false, "PDF not found", null);
        }

        if (!PdfVisibility.MayChangeWhetherItAnswers(
                command.CallerRole, pdf.IsPublic, pdf.SharedGameId, pdf.PrivateGameId, pdf.ContributorId))
        {
            throw new AccessDeniedException(
                "Only an editor or an admin can take a public catalog PDF, or an approved contribution, out of the search or put it back");
        }

        if (pdf.IsActiveForRag == command.IsActive)
        {
            return new SetActiveForRagResult(true, StatusMessage(command.IsActive), command.PdfId);
        }

        pdf.SetActiveForRag(command.IsActive);

        await _pdfRepository.UpdateAsync(pdf, cancellationToken).ConfigureAwait(false);
        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            MeepleAiMetrics.RecordPdfConcurrencyConflict(
                nameof(SetActiveForRagCommandHandler),
                MeepleAiMetrics.PdfConcurrencyCategories.A);
            _logger.LogWarning(ex,
                "Concurrency conflict on PdfDocument {PdfId} in {Handler} (Category A)",
                command.PdfId, nameof(SetActiveForRagCommandHandler));
            throw new ConflictException(
                $"Document {command.PdfId} was modified by another concurrent operation; please retry.");
        }

        _logger.LogInformation("PDF {PdfId} RAG active flag set to {IsActive}", command.PdfId, command.IsActive);

        // #5289: the PDF entered or left the answers. The catalog flag counts the indexes the search reads (a write, so
        // first and not tied to the request), and what is cached for the game was built with or without it. Best effort,
        // as the visibility change does: the change is saved.
        if (pdf.SharedGameId is { } catalogGameId)
        {
            await SafelyAsync(catalogGameId, "catalog KB flag", ct => _kbFlag.RecomputeAsync(catalogGameId, ct), CancellationToken.None)
                .ConfigureAwait(false);
        }

        // Both ids when a PDF has both: its answers are cached under the game it is indexed by, PrivateGameId ??
        // SharedGameId, and the catalog game's answers may have read it too.
        foreach (var gameId in new[] { pdf.SharedGameId, pdf.PrivateGameId }.OfType<Guid>().Distinct())
        {
            await SafelyAsync(gameId, "answers", ct => _answerCache.InvalidateGameAsync(gameId.ToString(), ct), cancellationToken)
                .ConfigureAwait(false);
            await SafelyAsync(gameId, "semantic answers", ct => _semanticCache.InvalidateGameAsync(gameId, ct), cancellationToken)
                .ConfigureAwait(false);
            await SafelyAsync(gameId, "toolkit suggestion", ct => _toolkitSuggestions.DeleteByGameIdAsync(gameId, ct), cancellationToken)
                .ConfigureAwait(false);
        }

        // #5288: the Discover feed lists the searchable indexes (KbIndex), from one cache shared by everyone (tag of
        // GetRecentKbDocsQueryHandler): a PDF taken out of the search leaves it, one put back returns to it.
        await SafelyAsync(command.PdfId, "Discover recent documents", ct => _cache.RemoveByTagAsync("recentDocs", ct), cancellationToken)
            .ConfigureAwait(false);

        return new SetActiveForRagResult(true, StatusMessage(command.IsActive), command.PdfId);
    }

    private static string StatusMessage(bool isActive) => isActive
        ? "Document is now active for RAG search"
        : "Document is now excluded from RAG search";

    // ownerId is the game, or the PDF, whose cache it is: it only goes to the log.
    private async Task SafelyAsync(
        Guid ownerId, string cache, Func<CancellationToken, Task> step, CancellationToken cancellationToken)
    {
        try
        {
            await step(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
#pragma warning disable CA1031 // Do not catch general exception types — best effort, the change is saved
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogWarning(ex, "Could not refresh the {Cache} of {OwnerId} after a RAG active change", cache, ownerId);
        }
    }
}
