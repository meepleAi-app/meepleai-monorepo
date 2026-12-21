using Api.BoundedContexts.GameManagement.Application.Commands;
using Api.BoundedContexts.GameManagement.Application.Services;
using Api.BoundedContexts.GameManagement.Domain.Entities.SessionAttachment;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.GameManagement.Application.Commands;

/// <summary>
/// Handles soft-deleting a session attachment with authorization.
/// Issue #5364 - Delete session attachment command.
/// </summary>
internal sealed class DeleteSessionAttachmentCommandHandler
    : ICommandHandler<DeleteSessionAttachmentCommand>
{
    private readonly ILiveSessionRepository _sessionRepository;
    private readonly ISessionAttachmentRepository _attachmentRepository;
    private readonly ISessionAttachmentService _attachmentService;
    private readonly ILogger<DeleteSessionAttachmentCommandHandler> _logger;

    public DeleteSessionAttachmentCommandHandler(
        ILiveSessionRepository sessionRepository,
        ISessionAttachmentRepository attachmentRepository,
        ISessionAttachmentService attachmentService,
        ILogger<DeleteSessionAttachmentCommandHandler> logger)
    {
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _attachmentRepository = attachmentRepository ?? throw new ArgumentNullException(nameof(attachmentRepository));
        _attachmentService = attachmentService ?? throw new ArgumentNullException(nameof(attachmentService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task Handle(
        DeleteSessionAttachmentCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        // 1. Verify session exists
        var session = await _sessionRepository.GetByIdAsync(command.SessionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new NotFoundException("LiveGameSession", command.SessionId.ToString());

        // 2. Verify attachment exists and belongs to session
        var attachment = await _attachmentRepository.GetByIdAsync(command.AttachmentId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new NotFoundException("SessionAttachment", command.AttachmentId.ToString());

        if (attachment.SessionId != command.SessionId)
            throw new NotFoundException("SessionAttachment", command.AttachmentId.ToString());

        // 3. #5485 (E3): the author, that is the player whose seat the photo belongs to, or the session creator. Both
        // are read from the caller's user id. Before, both compared a seat id the client passed in the query string,
        // and the Host role counted: whoever read the open attachment list could delete any photo.
        // An empty caller is refused outright: a seat may carry Guid.Empty as its user id, and would match it.
        var caller = command.RequestedBy;
        var isAuthor = session.Players.Any(p => p.Id == attachment.PlayerId && p.UserId == caller);
        var isCreator = session.CreatedByUserId == caller;

        if (caller == Guid.Empty || (!isAuthor && !isCreator))
        {
            throw new AccessDeniedException(
                $"User {command.RequestedBy} may not delete attachment {command.AttachmentId} of session {command.SessionId}.");
        }

        // 4. Soft delete via repository (entities are read with AsNoTracking)
        await _attachmentRepository.SoftDeleteAsync(command.AttachmentId, cancellationToken)
            .ConfigureAwait(false);
        await _attachmentRepository.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Soft-deleted attachment {AttachmentId} from session {SessionId} by user {UserId}",
            command.AttachmentId, command.SessionId, command.RequestedBy);

        // 5. Queue S3 blob cleanup (fire-and-forget, don't block response)
        _ = Task.Run(async () =>
        {
            try
            {
                await _attachmentService.DeleteBlobsAsync(
                    attachment.BlobUrl, attachment.ThumbnailUrl).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Fire-and-forget cleanup — log but don't throw
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Failed to delete blobs for attachment {AttachmentId}. Will be cleaned up by retention job.",
                    command.AttachmentId);
            }
#pragma warning restore CA1031
        }, CancellationToken.None);
    }
}
