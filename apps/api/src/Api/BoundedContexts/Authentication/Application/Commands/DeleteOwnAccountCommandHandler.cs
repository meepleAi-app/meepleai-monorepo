using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.BoundedContexts.DocumentProcessing.Application.Commands;
using Api.BoundedContexts.GameManagement.Application.Commands.GameNights;
using Api.BoundedContexts.KnowledgeBase.Application.Commands;
using Api.BoundedContexts.SessionTracking.Application.Commands;
using Api.BoundedContexts.SharedGameCatalog.Application.Commands;
using Api.BoundedContexts.UserNotifications.Application.Commands;
using Api.SharedKernel.Application.Interfaces;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Infrastructure.Persistence;
using MediatR;

namespace Api.BoundedContexts.Authentication.Application.Commands;

/// <summary>
/// Handler for self-service account deletion (GDPR Art. 17 right to erasure).
/// Cascades deletion to all user-related data across bounded contexts.
/// </summary>
internal sealed class DeleteOwnAccountCommandHandler
    : ICommandHandler<DeleteOwnAccountCommand, DeleteOwnAccountResult>
{
    private readonly IUserRepository _userRepository;
    private readonly ISessionRepository _sessionRepository;
    private readonly IMediator _mediator;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<DeleteOwnAccountCommandHandler> _logger;

    public DeleteOwnAccountCommandHandler(
        IUserRepository userRepository,
        ISessionRepository sessionRepository,
        IMediator mediator,
        IUnitOfWork unitOfWork,
        ILogger<DeleteOwnAccountCommandHandler> logger)
    {
        _userRepository = userRepository ?? throw new ArgumentNullException(nameof(userRepository));
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _mediator = mediator ?? throw new ArgumentNullException(nameof(mediator));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<DeleteOwnAccountResult> Handle(
        DeleteOwnAccountCommand command,
        CancellationToken cancellationToken)
    {
        var user = await _userRepository.GetByIdAsync(command.UserId, cancellationToken).ConfigureAwait(false);
        if (user is null)
            throw new NotFoundException("User", command.UserId.ToString());

        // Prevent deletion of the last admin
        if (user.Role.IsExactlyAdmin() || user.Role.IsSuperAdmin())
        {
            var adminCount = await _userRepository.CountAdminsAsync(cancellationToken).ConfigureAwait(false);
            if (adminCount <= 1)
                throw new ConflictException("Cannot delete the last admin account. Transfer admin role first.");
        }

        // 1. Count then revoke all active sessions
        var sessions = await _sessionRepository.GetActiveSessionsByUserIdAsync(command.UserId, cancellationToken).ConfigureAwait(false);
        var sessionsRevoked = sessions.Count;
        await _sessionRepository.RevokeAllUserSessionsAsync(command.UserId, cancellationToken).ConfigureAwait(false);

        // 2. Delete LLM data (request logs, conversation memories, Redis keys)
        var llmResult = await _mediator.Send(
            new DeleteUserLlmDataCommand(command.UserId, command.UserId, IsAdminRequest: false),
            cancellationToken).ConfigureAwait(false);

        // 3. #5369: i suoi PDF, dalla cancellazione canonica (embedding, passaggi, file, cache). Restano, senza uploader,
        //    quelli del catalogo che un altro utente usa (DeleteDepartingUserPdfsCommandHandler). Questo comando non apre
        //    una transazione: ogni PDF fa commit da solo, prima della riga dell'utente.
        await _mediator.Send(new DeleteDepartingUserPdfsCommand(command.UserId), cancellationToken).ConfigureAwait(false);

        // 4. #5515: i suoi lotti di foto, righe e file. La riga dell'utente li porterebbe via per cascata, ma i file
        //    resterebbero nello storage.
        await _mediator.Send(new DeleteDepartingUserPhotoBatchesCommand(command.UserId), cancellationToken)
            .ConfigureAwait(false);

        // 5-9. #5515: in una transazione, perché la revoca dei token Slack e la cancellazione dei file delle foto dei
        //      gamebook aspettino il commit della cancellazione, e perché le serate cambino solo se l'account se ne va.
        //      Fino a qui ogni passo ha fatto commit da solo; questi si salvano insieme alla fine
        //      (ExecuteInTransactionAsync chiama SaveChanges e fa commit).
        await _unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                // 5. #5515 (D1): le sue partite live in corso si chiudono con i punteggi fin lì, le sue serate in corso
                //    si concludono, quelle ancora da fare si annullano e gli invitati lo sanno. Dalle vie di sistema; gli
                //    avvisi partono dall'outbox dopo il commit (OutboxOnly, staging e produzione).
                await _mediator.Send(new CloseDepartingOrganizerGameNightsCommand(command.UserId), ct)
                    .ConfigureAwait(false);

                // 6. #5515: i token Slack dell'utente si leggono adesso, perché la riga dell'utente porta via i suoi
                //    collegamenti; la revoca parte dopo il commit, e non parte se la cancellazione fallisce.
                await _mediator.Send(new RevokeDepartingUserSlackTokensCommand(command.UserId), ct).ConfigureAwait(false);

                // 7. #5515: le chiavi su storage delle foto dei suoi gamebook si leggono adesso, perché la riga dell'utente
                //    porta via campagne e libri personali, e con loro le foto; i file si cancellano dopo il commit.
                await _mediator.Send(new DeleteDepartingUserGamebookPhotoFilesCommand(command.UserId), ct)
                    .ConfigureAwait(false);

                // 8. #5515 (D2): le richieste di condivisione che sta revisionando tornano allo stato di prima. Il comando
                //    non salva: le scrive il salvataggio della transazione, con la cancellazione della riga. Per questo
                //    viene per ultimo.
                await _mediator.Send(new ReleaseDepartingReviewerReviewsCommand(command.UserId), ct)
                    .ConfigureAwait(false);

                // 9. Delete the user row. #5369: every foreign key to users is CASCADE or SET NULL (gate:
                //    UserForeignKeyDeleteBehaviorArchitectureTests). What is the user's own goes with them; what the other
                //    users keep (the games they played, the comments on the rules) stays with the author set to null, and
                //    so does the trail of the admin tools (prompts, configuration, catalog jobs).
                await _userRepository.DeleteAsync(user, ct).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);

        _logger.LogWarning(
            "GDPR Art.17: User account fully deleted (self-service). UserId={UserId}, Sessions={Sessions}, LlmLogs={LlmLogs}, Memories={Memories}",
            command.UserId, sessionsRevoked, llmResult.LlmRequestLogsDeleted, llmResult.ConversationMemoriesDeleted);

        return new DeleteOwnAccountResult(
            SessionsRevoked: sessionsRevoked,
            LlmRequestLogsDeleted: llmResult.LlmRequestLogsDeleted,
            ConversationMemoriesDeleted: llmResult.ConversationMemoriesDeleted,
            RedisKeysCleared: llmResult.RedisKeysCleared,
            DeletedAt: DateTime.UtcNow);
    }
}
