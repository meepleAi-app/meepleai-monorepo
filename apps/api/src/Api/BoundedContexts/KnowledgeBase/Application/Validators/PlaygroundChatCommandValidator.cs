using Api.BoundedContexts.KnowledgeBase.Application.Commands;
using Api.BoundedContexts.KnowledgeBase.Domain;
using FluentValidation;

namespace Api.BoundedContexts.KnowledgeBase.Application.Validators;

/// <summary>
/// Validator for PlaygroundChatCommand.
/// </summary>
internal sealed class PlaygroundChatCommandValidator : AbstractValidator<PlaygroundChatCommand>
{
    public PlaygroundChatCommandValidator()
    {
        RuleFor(x => x.AgentDefinitionId)
            .NotEmpty()
            .WithMessage("AgentDefinitionId is required");

        RuleFor(x => x.Message)
            .NotEmpty()
            .WithMessage("Message is required")
            .MaximumLength(PlaygroundLimits.ChatMessageMaxLength)
            .WithMessage($"Message cannot exceed {PlaygroundLimits.ChatMessageMaxLength} characters");

        RuleFor(x => x.Strategy)
            .MaximumLength(200)
            .When(x => x.Strategy != null)
            .WithMessage("Strategy cannot exceed 200 characters");

        RuleFor(x => x.ModelOverride)
            .MaximumLength(200)
            .When(x => x.ModelOverride != null)
            .WithMessage("ModelOverride cannot exceed 200 characters");

        // #5423: it replaces the agent's prompt, so it has an agent prompt's limit. Blank means none, as in the
        // handler, so a blank one is not held to it.
        RuleFor(x => x.SystemMessage)
            .MaximumLength(PlaygroundLimits.AgentPromptMaxLength)
            .When(x => !string.IsNullOrWhiteSpace(x.SystemMessage))
            .WithMessage($"SystemMessage cannot exceed {PlaygroundLimits.AgentPromptMaxLength} characters");

        RuleFor(x => x.ProviderOverride)
            .MaximumLength(200)
            .When(x => x.ProviderOverride != null)
            .WithMessage("ProviderOverride cannot exceed 200 characters");
    }
}
