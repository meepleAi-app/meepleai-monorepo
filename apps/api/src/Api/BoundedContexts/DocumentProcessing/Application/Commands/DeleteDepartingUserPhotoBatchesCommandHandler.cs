using Api.BoundedContexts.DocumentProcessing.Application.Services;
using Api.Infrastructure;
using Api.Services.Pdf;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Application.Services;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.DocumentProcessing.Application.Commands;

/// <summary>
/// Handles <see cref="DeleteDepartingUserPhotoBatchesCommand"/> (#5515).
/// </summary>
/// <remarks>
/// <para>
/// Prima le righe, anche dei lotti cancellati logicamente, poi i file, dopo il commit: un rollback lascia righe e file
/// insieme, e un file cancellato non torna. Dalla cancellazione del proprio account, che non apre una transazione, le
/// righe si cancellano subito e i file subito dopo; se poi la riga dell'utente non se ne va, i lotti sono comunque
/// spariti tutti e due, e ripetere la richiesta non trova niente.
/// </para>
/// <para>
/// I file si ritrovano per nome (<see cref="PhotoBatchFileName"/>), non per l'id che lo storage mette davanti al nome:
/// da #5543 le pagine lo salvano, ma i lotti caricati prima non hanno righe di pagina, e il nome è l'unica cosa che li
/// ritrova tutti. La loro cancellazione è best-effort: un errore dello storage si registra e non annulla la
/// cancellazione dell'account.
/// </para>
/// </remarks>
internal sealed class DeleteDepartingUserPhotoBatchesCommandHandler
    : ICommandHandler<DeleteDepartingUserPhotoBatchesCommand, int>
{
    private readonly MeepleAiDbContext _db;
    private readonly IAfterCommitWork _afterCommit;
    private readonly ILogger<DeleteDepartingUserPhotoBatchesCommandHandler> _logger;

    public DeleteDepartingUserPhotoBatchesCommandHandler(
        MeepleAiDbContext db,
        IAfterCommitWork afterCommit,
        ILogger<DeleteDepartingUserPhotoBatchesCommandHandler> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _afterCommit = afterCommit ?? throw new ArgumentNullException(nameof(afterCommit));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<int> Handle(DeleteDepartingUserPhotoBatchesCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var userId = command.UserId;

        var batches = await _db.PhotoBatchUploads
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(b => b.UserId == userId)
            .Select(b => new { b.Id, b.GameId })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (batches.Count == 0)
        {
            return 0;
        }

        // Le pagine se ne vanno per la chiave esterna verso il lotto (CASCADE). Per id, non per utente: si cancellano solo
        // le righe di cui qui si cercano i file. Un lotto caricato in corsa, dopo la lettura, lo toglie la cascata da
        // users, e i suoi file restano.
        var batchIds = batches.Select(b => b.Id).ToList();
        await _db.PhotoBatchUploads
            .IgnoreQueryFilters()
            .Where(b => batchIds.Contains(b.Id))
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);

        await _afterCommit.RunAfterCommitAsync(async (services, ct) =>
        {
            var storage = services.GetRequiredService<IBlobStorageService>();
            foreach (var batch in batches)
            {
                await DeleteFilesAsync(storage, batch.Id, batch.GameId, ct).ConfigureAwait(false);
            }
        }, cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("Departing user {UserId}: {Count} photo batches deleted", userId, batches.Count);
        return batches.Count;
    }

    private async Task DeleteFilesAsync(IBlobStorageService storage, Guid batchId, Guid gameId, CancellationToken ct)
    {
        try
        {
            var deleted = await storage
                .DeleteByNamePrefixAsync(
                    BlobCategory.PhotoBatch, gameId.ToString(), PhotoBatchFileName.PagePrefix(batchId), ct)
                .ConfigureAwait(false);
            _logger.LogInformation("Deleted {Count} files of photo batch {BatchId}", deleted, batchId);
        }
#pragma warning disable CA1031 // Do not catch general exception types
        // Best-effort: the rows are gone, and a file left behind must not turn the account deletion into an error.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            _logger.LogWarning(ex, "Error deleting the files of photo batch {BatchId}", batchId);
        }
    }
}
