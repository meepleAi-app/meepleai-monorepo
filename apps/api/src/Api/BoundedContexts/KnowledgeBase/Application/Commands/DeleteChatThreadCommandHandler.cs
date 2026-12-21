using Api.BoundedContexts.KnowledgeBase.Application.Commands;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Infrastructure.Persistence;

namespace Api.BoundedContexts.KnowledgeBase.Application.Commands;

/// <summary>
/// Handler for DeleteChatThreadCommand.
/// Deletes a chat thread after verifying user ownership.
/// </summary>
internal class DeleteChatThreadCommandHandler : ICommandHandler<DeleteChatThreadCommand, bool>
{
    private readonly IChatThreadRepository _threadRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<DeleteChatThreadCommandHandler> _logger;

    public DeleteChatThreadCommandHandler(
        IChatThreadRepository threadRepository,
        IUnitOfWork unitOfWork,
        ILogger<DeleteChatThreadCommandHandler> logger)
    {
        _threadRepository = threadRepository ?? throw new ArgumentNullException(nameof(threadRepository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<bool> Handle(DeleteChatThreadCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        // Load thread
        var thread = await _threadRepository.GetByIdAsync(request.ThreadId, cancellationToken).ConfigureAwait(false);
        if (thread == null)
        {
            // #5401: the deletion is idempotent. A thread that is not there is not an error, and the endpoint answers
            // 204 either way: the second of two tabs that delete the same conversation gets what it asked for. This is
            // why it returns false and does not throw a NotFoundException, as the other thread handlers do.
            return false;
        }

        // Verify ownership
        if (thread.UserId != request.UserId)
        {
            throw new AccessDeniedException(
                $"User {request.UserId} does not have permission to delete thread {request.ThreadId}");
        }

        // Delete
        await _threadRepository.DeleteAsync(thread, cancellationToken).ConfigureAwait(false);
        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Deleted chat thread {ThreadId} for user {UserId}",
            request.ThreadId, request.UserId);

        return true;
    }
}
