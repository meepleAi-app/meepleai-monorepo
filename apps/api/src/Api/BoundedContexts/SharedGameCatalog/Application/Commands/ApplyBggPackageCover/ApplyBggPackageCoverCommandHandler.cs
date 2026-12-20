using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.Covers;
using Api.SharedKernel.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.SharedGameCatalog.Application.Commands.ApplyBggPackageCover;

/// <summary>
/// #5452 — gestore di <see cref="ApplyBggPackageCoverCommand"/>. Passa dall'aggregato come il comando
/// admin delle assegnazioni (<see cref="AssignCoverCommandHandler"/>), ma non tocca ciò che c'è già: una
/// chiave BGG presente l'ha scritta una ri-ospitatura admin, un contesto assegnato l'ha scelto un admin.
/// </summary>
/// <remarks>
/// L'aggregato si carica con <see cref="ISharedGameRepository.GetByIdAsync"/>, che include le
/// assegnazioni. <see cref="ISharedGameRepository.GetByBggIdAsync"/> non le include, e il reconcile, che
/// tratta la collezione in memoria come lo stato voluto, le cancellerebbe tutte.
/// </remarks>
internal sealed class ApplyBggPackageCoverCommandHandler(
    ISharedGameRepository repository,
    IUnitOfWork unitOfWork,
    ISharedGameCacheInvalidator cacheInvalidator,
    ILogger<ApplyBggPackageCoverCommandHandler> logger)
    : ICommandHandler<ApplyBggPackageCoverCommand, ApplyBggPackageCoverResult>
{
    public async Task<ApplyBggPackageCoverResult> Handle(
        ApplyBggPackageCoverCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var game = await repository.GetByIdAsync(command.GameId, cancellationToken).ConfigureAwait(false)
            ?? throw new NotFoundException("SharedGame", command.GameId.ToString());

        var keySet = false;
        if (string.IsNullOrWhiteSpace(game.BggCoverR2Key))
        {
            game.SetBggCover(command.BggCoverKey);
            keySet = true;
        }

        var assigned = new List<CoverContext>();
        foreach (var context in ApplyBggPackageCoverCommand.Contexts)
        {
            if (game.CoverAssignments.Any(a => a.Context == context))
                continue;

            game.AssignCover(context, CoverAssignmentSource.Bgg, command.AdminId);
            assigned.Add(context);
        }

        if (!keySet && assigned.Count == 0)
            return new ApplyBggPackageCoverResult(false, []);

        // Update porta le colonne della radice, il reconcile le assegnazioni: insiemi disgiunti, come in
        // RevokeManualCoverCommandHandler.
        if (keySet)
            repository.Update(game);
        if (assigned.Count > 0)
            await repository.ReconcileCoverAssignmentsAsync(game, cancellationToken).ConfigureAwait(false);

        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // Le colonne che il read-model risolve sono cambiate: senza svuotare lista e dettaglio, la scheda
        // mostrerebbe il segnaposto fino alla scadenza della cache, che sopravvive al riavvio dell'API.
        await cacheInvalidator.EvictDetailAndListAsync(game.Id, cancellationToken).ConfigureAwait(false);

        logger.LogInformation(
            "BGG package cover applied to game {GameId}: key set {KeySet}, contexts assigned {Contexts}",
            game.Id, keySet, string.Join(", ", assigned));

        return new ApplyBggPackageCoverResult(keySet, assigned);
    }
}
