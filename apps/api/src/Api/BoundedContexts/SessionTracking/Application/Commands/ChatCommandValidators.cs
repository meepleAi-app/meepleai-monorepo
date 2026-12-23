using FluentValidation;

namespace Api.BoundedContexts.SessionTracking.Application.Commands;

public class SendSessionChatMessageCommandValidator : AbstractValidator<SendSessionChatMessageCommand>
{
    public SendSessionChatMessageCommandValidator()
    {
        RuleFor(x => x.SessionId).NotEmpty().WithMessage("Session ID is required.");
        RuleFor(x => x.SenderId).NotEmpty().WithMessage("Sender ID is required.");
        RuleFor(x => x.Content).NotEmpty().MaximumLength(5000)
            .WithMessage("Message content must be 1-5000 characters.");
    }
}

public class SendSystemEventCommandValidator : AbstractValidator<SendSystemEventCommand>
{
    public SendSystemEventCommandValidator()
    {
        RuleFor(x => x.SessionId).NotEmpty();
        RuleFor(x => x.Content).NotEmpty().MaximumLength(1000);
    }
}

public class AskSessionAgentCommandValidator : AbstractValidator<AskSessionAgentCommand>
{
    public AskSessionAgentCommandValidator()
    {
        RuleFor(x => x.SessionId).NotEmpty().WithMessage("Session ID is required.");
        RuleFor(x => x.SenderId).NotEmpty().WithMessage("Sender ID is required.");
        RuleFor(x => x.Question)
            .Must(q => !string.IsNullOrWhiteSpace(q)).WithMessage("A question is required.")
            .MaximumLength(2000).WithMessage("Question must be at most 2000 characters.");
        // #5467: the agent no longer reads photos. A request that carries one is refused, never answered without it.
        RuleFor(x => x.Images)
            .Must(images => images is null || images.Count == 0)
            .WithMessage("L'agente non legge più le foto: scrivi la domanda a parole.");
    }
}

public class DeleteChatMessageCommandValidator : AbstractValidator<DeleteChatMessageCommand>
{
    public DeleteChatMessageCommandValidator()
    {
        RuleFor(x => x.MessageId).NotEmpty();
        RuleFor(x => x.RequesterUserId).NotEmpty();
    }
}
