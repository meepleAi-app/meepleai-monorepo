using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Infrastructure.Persistence;
using MediatR;

namespace Api.BoundedContexts.KnowledgeBase.Application.Commands;

/// <summary>
/// #5231: saves the whole answer of the assistant after «Continua». Only the owner of the thread continues its
/// answers, so only the owner saves them.
/// </summary>
internal sealed class ReplaceAssistantAnswerCommandHandler : ICommandHandler<ReplaceAssistantAnswerCommand, Unit>
{
    private readonly IChatThreadRepository _threadRepository;
    private readonly IUnitOfWork _unitOfWork;

    public ReplaceAssistantAnswerCommandHandler(IChatThreadRepository threadRepository, IUnitOfWork unitOfWork)
    {
        _threadRepository = threadRepository ?? throw new ArgumentNullException(nameof(threadRepository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
    }

    public async Task<Unit> Handle(ReplaceAssistantAnswerCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var thread = await _threadRepository.GetByIdAsync(request.ThreadId, cancellationToken).ConfigureAwait(false)
            ?? throw new NotFoundException("ChatThread", request.ThreadId.ToString());

        if (thread.UserId != request.UserId)
        {
            throw new AccessDeniedException("You can only save answers in your own threads");
        }

        thread.ReplaceAssistantAnswer(request.MessageId, request.Content);

        await _threadRepository.UpdateAsync(thread, cancellationToken).ConfigureAwait(false);
        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Unit.Value;
    }
}
