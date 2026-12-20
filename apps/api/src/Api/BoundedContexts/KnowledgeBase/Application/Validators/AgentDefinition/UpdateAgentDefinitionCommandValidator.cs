using Api.BoundedContexts.KnowledgeBase.Application.Commands.AgentDefinition;
using Api.BoundedContexts.KnowledgeBase.Domain;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.Services.LlmClients;
using FluentValidation;

namespace Api.BoundedContexts.KnowledgeBase.Application.Validators.AgentDefinition;

/// <summary>
/// Validator for UpdateAgentDefinitionCommand.
/// Issue #3808 (Epic #3687)
/// Issue #3708: Extended with Type field validation.
/// Issue #5140: KbCardIds game-ownership validation.
/// </summary>
internal sealed class UpdateAgentDefinitionCommandValidator : AbstractValidator<UpdateAgentDefinitionCommand>
{
    private static readonly string[] s_allowedRoles = { "system", "user", "assistant", "function" };

    public UpdateAgentDefinitionCommandValidator(IVectorDocumentRepository vectorDocumentRepository)
    {
        RuleFor(x => x.Id)
            .NotEmpty().WithMessage("Id is required");

        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Name is required")
            .MaximumLength(100).WithMessage("Name must not exceed 100 characters");

        RuleFor(x => x.Description)
            .MaximumLength(1000).WithMessage("Description must not exceed 1000 characters");

        // Issue #4138: a RuleFor(x => x.Type) stood here, and its message was wrong in
        // two directions at once: it listed five of the nine values AgentType.TryParse
        // accepted, and promised "or a custom value" while AgentType.Custom() was
        // unreachable through the API because Parse threw on unknown values. The field
        // is gone, so the message goes with it. (This is the validator half of #4102.)

        RuleFor(x => x.StrategyName)
            .MaximumLength(100).WithMessage("StrategyName must not exceed 100 characters")
            .When(x => !string.IsNullOrWhiteSpace(x.StrategyName));

        RuleFor(x => x.StrategyParameters)
            .Must(p => p == null || p.Count <= 50).WithMessage("StrategyParameters cannot have more than 50 entries")
            .When(x => x.StrategyParameters != null);

        RuleFor(x => x.Model)
            .NotEmpty().WithMessage("Model is required")
            .MaximumLength(200).WithMessage("Model must not exceed 200 characters")
            .Must(m => !LlmModelRouting.IsUnroutableBareCloudId(m))
            .WithMessage("Model is not routable: a bare cloud-provider id (e.g. 'claude-haiku-4-5-...') routes to no LLM client. Use a 'provider/model' OpenRouter slug (e.g. 'anthropic/claude-3.5-haiku'), a 'deepseek-*' id, or a local Ollama model.");

        RuleFor(x => x.MaxTokens)
            .InclusiveBetween(100, 32000).WithMessage("MaxTokens must be between 100 and 32000");

        RuleFor(x => x.Temperature)
            .InclusiveBetween(0.0f, 2.0f).WithMessage("Temperature must be between 0.0 and 2.0");

        RuleFor(x => x.Prompts)
            .Must(p => p == null || p.Count <= 20).WithMessage("Cannot have more than 20 prompts");

        RuleForEach(x => x.Prompts)
            .ChildRules(prompt =>
            {
                prompt.RuleFor(p => p.Role)
                    .NotEmpty().WithMessage("Prompt role is required")
                    .Must(r => s_allowedRoles.Contains(r, StringComparer.OrdinalIgnoreCase))
                    .WithMessage("Prompt role must be one of: system, user, assistant, function");

                prompt.RuleFor(p => p.Content)
                    .NotEmpty().WithMessage("Prompt content is required")
                    .MaximumLength(PlaygroundLimits.AgentPromptMaxLength)
                    .WithMessage($"Prompt content must not exceed {PlaygroundLimits.AgentPromptMaxLength} characters");
            });

        RuleFor(x => x.Tools)
            .Must(t => t == null || t.Count <= 50).WithMessage("Cannot have more than 50 tools");

        RuleForEach(x => x.Tools)
            .ChildRules(tool =>
            {
                tool.RuleFor(t => t.Name)
                    .NotEmpty().WithMessage("Tool name is required")
                    .MaximumLength(100).WithMessage("Tool name must not exceed 100 characters");
            });

        // Issue #5140: When GameId and KbCardIds are both provided, at least 1 KbCard must belong to the game.
        When(x => x.KbCardIds != null && x.KbCardIds.Count > 0 && x.GameId.HasValue, () =>
        {
            RuleFor(x => x.KbCardIds!)
                .MustAsync(async (cmd, kbCardIds, ct) =>
                    await vectorDocumentRepository.AnyBelongsToGameAsync(kbCardIds, cmd.GameId!.Value, ct)
                        .ConfigureAwait(false))
                .WithMessage("The agent must have at least 1 KB card associated with the game.");
        });
    }
}
