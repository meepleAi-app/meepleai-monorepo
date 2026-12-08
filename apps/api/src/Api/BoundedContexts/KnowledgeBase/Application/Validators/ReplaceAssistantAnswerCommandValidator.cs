using Api.BoundedContexts.KnowledgeBase.Application.Commands;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using FluentValidation;

namespace Api.BoundedContexts.KnowledgeBase.Application.Validators;

/// <summary>
/// #5231: the answer after «Continua» takes the limit of an answer of the assistant, the one of #5265.
/// </summary>
internal sealed class ReplaceAssistantAnswerCommandValidator : AbstractValidator<ReplaceAssistantAnswerCommand>
{
    public ReplaceAssistantAnswerCommandValidator()
    {
        RuleFor(x => x.ThreadId)
            .NotEmpty()
            .WithMessage("ThreadId is required");

        RuleFor(x => x.MessageId)
            .NotEmpty()
            .WithMessage("MessageId is required");

        RuleFor(x => x.Content)
            .NotEmpty()
            .WithMessage("Content is required")
            .MaximumLength(ChatMessage.MaxAssistantContentLength)
            .WithMessage($"Content cannot exceed {ChatMessage.MaxAssistantContentLength} characters");

        RuleFor(x => x.UserId)
            .NotEmpty()
            .WithMessage("UserId is required");
    }
}
