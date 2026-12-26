using Api.BoundedContexts.SessionTracking.Infrastructure.Services;
using Api.Infrastructure;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Application.Services;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.SessionTracking.Application.Commands;

/// <summary>
/// Handles <see cref="DeleteDepartingUserGamebookPhotoFilesCommand"/> (#5515, gruppo I).
/// </summary>
/// <remarks>
/// <para>
/// Le foto sono quelle che la cascata da <c>users</c> raggiunge: delle campagne di cui l'utente è proprietario, autore o
/// ultimo a modificarle (le tre chiavi di <c>gamebook_campaign_sessions</c> sono <c>CASCADE</c>), e dei suoi libri
/// personali (<c>game_books.owner_user_id</c> è <c>CASCADE</c>). Anche le campagne e i libri cancellati logicamente: le
/// loro righe restano, e la cascata le porta via con l'account.
/// </para>
/// <para>
/// La cancellazione dei file è best-effort, un file alla volta: un errore dello storage si scrive nel log e non tocca la
/// cancellazione dell'account, che a quel punto è già avvenuta, né i file che seguono. Una foto caricata dopo la lettura
/// e prima del commit se ne va con la cascata, e il suo file resta.
/// </para>
/// </remarks>
internal sealed class DeleteDepartingUserGamebookPhotoFilesCommandHandler
    : ICommandHandler<DeleteDepartingUserGamebookPhotoFilesCommand, int>
{
    private readonly MeepleAiDbContext _db;
    private readonly IAfterCommitWork _afterCommit;
    private readonly ILogger<DeleteDepartingUserGamebookPhotoFilesCommandHandler> _logger;

    public DeleteDepartingUserGamebookPhotoFilesCommandHandler(
        MeepleAiDbContext db,
        IAfterCommitWork afterCommit,
        ILogger<DeleteDepartingUserGamebookPhotoFilesCommandHandler> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _afterCommit = afterCommit ?? throw new ArgumentNullException(nameof(afterCommit));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<int> Handle(DeleteDepartingUserGamebookPhotoFilesCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var userId = command.UserId;

        var photos = await _db.GamebookPhotoArtifacts
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p =>
                _db.GamebookCampaignSessions.IgnoreQueryFilters().Any(c => c.Id == p.CampaignId
                    && (c.OwnerUserId == userId || c.CreatedBy == userId || c.UpdatedBy == userId))
                || _db.GameBooks.IgnoreQueryFilters().Any(b => b.Id == p.GameBookId && b.OwnerUserId == userId))
            .Select(p => new { p.Id, p.S3Key })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (photos.Count == 0)
        {
            return 0;
        }

        await _afterCommit.RunAfterCommitAsync(
            async (services, ct) =>
            {
                var storage = services.GetRequiredService<IGamebookPhotoStorage>();
                var failed = 0;
                foreach (var photo in photos)
                {
                    try
                    {
                        await storage.DeleteAsync(photo.S3Key, ct).ConfigureAwait(false);
                    }
#pragma warning disable CA1031 // Do not catch general exception types
                    // Best-effort: the rows are gone, and a file left behind must not turn the account deletion into an
                    // error, nor stop the files that follow. After the commit the token is None, so a cancellation here is
                    // a timeout of the storage, not the caller giving up.
                    catch (Exception ex) when (!ct.IsCancellationRequested)
#pragma warning restore CA1031
                    {
                        failed++;
                        _logger.LogWarning(
                            ex, "Account deletion: the file of gamebook photo {PhotoId} stays on storage", photo.Id);
                    }
                }

                _logger.LogInformation(
                    "Account deletion: asked the storage to delete {Count} gamebook photo file(s) of user {UserId}, {Failed} failed",
                    photos.Count, userId, failed);
            },
            cancellationToken).ConfigureAwait(false);

        return photos.Count;
    }
}
