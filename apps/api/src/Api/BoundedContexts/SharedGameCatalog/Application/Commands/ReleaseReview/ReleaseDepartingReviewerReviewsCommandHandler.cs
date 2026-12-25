using Api.BoundedContexts.SharedGameCatalog.Domain.Repositories;
using Api.SharedKernel.Application.Interfaces;
using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.SharedGameCatalog.Application.Commands;

/// <summary>
/// Handles <see cref="ReleaseDepartingReviewerReviewsCommand"/> (#5515, D2).
/// </summary>
/// <remarks>
/// Il rilascio passa da <c>ShareRequest.ReleaseReview</c> con l'id dell'admin che se ne va: è il revisore, quindi il
/// controllo di #5562 lo lascia passare, e la richiesta fa la stessa strada di un rilascio a mano, con lo stesso
/// <c>ShareRequestReviewReleasedEvent</c>. <c>modified_by</c> riceve il suo id e lo perde nello stesso salvataggio, per la
/// chiave <c>SET NULL</c>. Nessuna notifica: un rilascio non ne manda.
/// </remarks>
internal sealed class ReleaseDepartingReviewerReviewsCommandHandler
    : ICommandHandler<ReleaseDepartingReviewerReviewsCommand, int>
{
    private readonly IShareRequestRepository _repository;
    private readonly ILogger<ReleaseDepartingReviewerReviewsCommandHandler> _logger;

    public ReleaseDepartingReviewerReviewsCommandHandler(
        IShareRequestRepository repository,
        ILogger<ReleaseDepartingReviewerReviewsCommandHandler> logger)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<int> Handle(ReleaseDepartingReviewerReviewsCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var inReview = await _repository
            .GetInReviewByReviewingAdminForUpdateAsync(command.AdminId, cancellationToken)
            .ConfigureAwait(false);

        foreach (var shareRequest in inReview)
        {
            shareRequest.ReleaseReview(command.AdminId);
            _repository.Update(shareRequest);
        }

        if (inReview.Count > 0)
        {
            _logger.LogInformation(
                "Released {Count} share request reviews of the departing admin {AdminId}",
                inReview.Count, command.AdminId);
        }

        // Non salva: lo fa chi lo invia, con la cancellazione della riga dell'utente (vedi il comando).
        return inReview.Count;
    }
}
