using Api.BoundedContexts.Administration.Application.Commands;
using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.BoundedContexts.DocumentProcessing.Application.Commands;
using Api.BoundedContexts.GameManagement.Application.Commands.GameNights;
using Api.BoundedContexts.KnowledgeBase.Application.Commands;
using Api.BoundedContexts.SessionTracking.Application.Commands;
using Api.BoundedContexts.SharedGameCatalog.Application.Commands;
using Api.BoundedContexts.UserNotifications.Application.Commands;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.Exceptions;
using Api.SharedKernel.Guards;
using Api.SharedKernel.Infrastructure.Persistence;
using MediatR;

namespace Api.BoundedContexts.Administration.Application.Commands;

/// <summary>
/// Handler for DeleteUserCommand.
/// Prevents self-deletion and deletion of the last admin.
/// </summary>
internal class DeleteUserCommandHandler : ICommandHandler<DeleteUserCommand>
{
    private readonly IUserRepository _userRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IMediator _mediator;

    public DeleteUserCommandHandler(
        IUserRepository userRepository,
        IUnitOfWork unitOfWork,
        IMediator mediator)
    {
        _userRepository = userRepository ?? throw new ArgumentNullException(nameof(userRepository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _mediator = mediator ?? throw new ArgumentNullException(nameof(mediator));
    }

    public async Task Handle(DeleteUserCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        // Validate input before domain operations
        Guard.AgainstNullOrWhiteSpace(command.UserId, nameof(command.UserId));
        Guard.AgainstNullOrWhiteSpace(command.RequestingUserId, nameof(command.RequestingUserId));
        if (!Guid.TryParse(command.UserId, out var userId))
            throw new ValidationException($"Invalid UserId format: {command.UserId}");
        if (!Guid.TryParse(command.RequestingUserId, out var requestingUserId))
            throw new ValidationException($"Invalid RequestingUserId format: {command.RequestingUserId}");

        // Prevent self-deletion
        if (string.Equals(command.UserId, command.RequestingUserId, StringComparison.Ordinal))
            throw new DomainException("Cannot delete your own account");

        // Find user
        var user = await _userRepository.GetByIdAsync(userId, cancellationToken).ConfigureAwait(false);
        if (user == null)
            throw new DomainException($"User {command.UserId} not found");

        // Prevent deletion of last admin
        if (user.Role.IsExactlyAdmin() || user.Role.IsSuperAdmin())
        {
            var adminCount = await _userRepository.CountAdminsAsync(cancellationToken).ConfigureAwait(false);
            if (adminCount <= 1)
                throw new DomainException("Cannot delete the last admin user");
        }

        // #5515: i suoi dati LLM (log delle richieste, memorie delle conversazioni, chiavi Redis), come dalla cancellazione
        // del proprio account. llm_request_logs.user_id non ha una chiave verso users: senza questo passo le righe
        // restavano con l'id di un utente che non c'è più. Per primo, prima di ogni modifica tracciata: il suo audit,
        // best-effort, salva il contesto, ed entra in questa transazione.
        await _mediator.Send(
            new DeleteUserLlmDataCommand(userId, requestingUserId, IsAdminRequest: true),
            cancellationToken).ConfigureAwait(false);

        // #5369: i suoi PDF, dalla cancellazione canonica; restano, senza uploader, quelli del catalogo che un altro utente
        // usa (DeleteDepartingUserPdfsCommandHandler). Il comando è [AtomicAudit]: tutto sta nella sua transazione, e i
        // file si cancellano dopo il commit.
        await _mediator.Send(new DeleteDepartingUserPdfsCommand(userId), cancellationToken).ConfigureAwait(false);

        // #5515: i suoi lotti di foto; i file, dopo il commit.
        await _mediator.Send(new DeleteDepartingUserPhotoBatchesCommand(userId), cancellationToken).ConfigureAwait(false);

        // #5515 (D1): le sue partite live in corso si chiudono con i punteggi fin lì, le sue serate in corso si
        // concludono, quelle ancora da fare si annullano e gli invitati lo sanno. Dalle vie di sistema, nella transazione
        // [AtomicAudit]: se la cancellazione fallisce nessuna serata cambia, e in OutboxOnly nessun avviso parte.
        await _mediator.Send(new CloseDepartingOrganizerGameNightsCommand(userId), cancellationToken).ConfigureAwait(false);

        // #5515: i suoi token Slack, letti adesso perché la riga dell'utente porta via i collegamenti. La revoca aspetta il
        // commit della transazione [AtomicAudit], e non parte se la cancellazione fallisce.
        await _mediator.Send(new RevokeDepartingUserSlackTokensCommand(userId), cancellationToken).ConfigureAwait(false);

        // #5515: i file su storage delle foto dei suoi gamebook, lette adesso perché la riga dell'utente porta via campagne
        // e libri personali, e con loro le foto. I file si cancellano dopo il commit della transazione [AtomicAudit].
        await _mediator.Send(new DeleteDepartingUserGamebookPhotoFilesCommand(userId), cancellationToken)
            .ConfigureAwait(false);

        // #5515 (D2): le richieste di condivisione che sta revisionando tornano allo stato di prima. Il comando non salva:
        // le scrive il SaveChangesAsync qui sotto, con la cancellazione della riga. Per questo viene per ultimo.
        await _mediator.Send(new ReleaseDepartingReviewerReviewsCommand(userId), cancellationToken).ConfigureAwait(false);

        // Delete user. #5369: every foreign key to users is CASCADE or SET NULL (gate:
        // UserForeignKeyDeleteBehaviorArchitectureTests).
        await _userRepository.DeleteAsync(user, cancellationToken).ConfigureAwait(false);
        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
