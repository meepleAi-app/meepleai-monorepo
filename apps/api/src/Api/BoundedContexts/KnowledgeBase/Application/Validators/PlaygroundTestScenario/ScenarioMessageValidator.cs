using Api.BoundedContexts.KnowledgeBase.Domain;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using FluentValidation;

namespace Api.BoundedContexts.KnowledgeBase.Application.Validators.PlaygroundTestScenario;

/// <summary>
/// #5387 — one message of a test scenario, the same rules for create and update (they were copied in both).
/// </summary>
/// <remarks>
/// A user message is what the playground sends to the chat when the scenario runs, so it has the chat's limit
/// (<see cref="PlaygroundLimits.ChatMessageMaxLength"/>): a scenario that saves can always run. System and assistant
/// messages keep <see cref="PlaygroundLimits.ScenarioMessageMaxLength"/>; a system message, which the run sends in place
/// of the agent's prompt since #5423, fits within <see cref="PlaygroundLimits.AgentPromptMaxLength"/>.
/// </remarks>
internal sealed class ScenarioMessageValidator : AbstractValidator<ScenarioMessage>
{
    public ScenarioMessageValidator()
    {
        RuleFor(m => m.Role)
            .NotEmpty().WithMessage("Message role is required")
            .Must(r => Domain.Entities.PlaygroundTestScenario.AllowedRoles.Contains(r?.Trim().ToLowerInvariant(), StringComparer.Ordinal))
            .WithMessage("Message role must be one of: user, assistant, system");

        RuleFor(m => m.Content)
            .NotEmpty().WithMessage("Message content is required");

        RuleFor(m => m.Content)
            .MaximumLength(PlaygroundLimits.ChatMessageMaxLength)
            .WithMessage($"A user message must not exceed {PlaygroundLimits.ChatMessageMaxLength} characters, the playground chat's limit")
            .When(m => IsUser(m.Role));

        RuleFor(m => m.Content)
            .MaximumLength(PlaygroundLimits.ScenarioMessageMaxLength)
            .WithMessage($"Message content must not exceed {PlaygroundLimits.ScenarioMessageMaxLength} characters")
            .When(m => !IsUser(m.Role));

        RuleFor(m => m.DelayMs)
            .InclusiveBetween(0, 30000)
            .When(m => m.DelayMs.HasValue)
            .WithMessage("Delay must be between 0 and 30000 milliseconds");
    }

    /// <summary>Whether <paramref name="message"/> is a user message, whatever the case of its role.</summary>
    internal static bool IsUserMessage(ScenarioMessage? message) => message is not null && IsUser(message.Role);

    private static bool IsUser(string? role) => string.Equals(role?.Trim(), "user", StringComparison.OrdinalIgnoreCase);
}
