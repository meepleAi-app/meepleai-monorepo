using Api.SharedKernel.Application.Interfaces;
using MediatR;

namespace Api.BoundedContexts.KnowledgeBase.Application.Commands;

/// <summary>
/// #5231: saves the whole answer of the assistant after «Continua», in the same message of the thread.
/// </summary>
/// <remarks>
/// The command carries the whole text on screen, not only the continuation: sending it again gives the same answer,
/// so a request retried after a 502 or a 503 does not double the continuation. It returns <see cref="Unit"/>, not
/// nothing: the validation behavior of the pipeline only runs on a request with a response.
/// </remarks>
internal record ReplaceAssistantAnswerCommand(
    Guid ThreadId,
    Guid MessageId,
    string Content,
    Guid UserId
) : ICommand<Unit>;
