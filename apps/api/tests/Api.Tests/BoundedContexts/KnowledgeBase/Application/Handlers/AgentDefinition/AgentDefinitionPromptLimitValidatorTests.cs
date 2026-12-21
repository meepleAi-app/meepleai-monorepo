using Api.BoundedContexts.KnowledgeBase.Application.Commands.AgentDefinition;
using Api.BoundedContexts.KnowledgeBase.Application.DTOs.AgentDefinition;
using Api.BoundedContexts.KnowledgeBase.Application.Validators.AgentDefinition;
using Api.BoundedContexts.KnowledgeBase.Domain;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.Tests.Constants;
using FluentValidation.TestHelper;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Handlers.AgentDefinition;

/// <summary>
/// #5423 — an agent's prompt and the playground's system message share one limit
/// (<see cref="PlaygroundLimits.AgentPromptMaxLength"/>): the system message replaces the agent's prompt, so a prompt
/// that saves can be copied into the playground, changed, and sent. No test read the agents' limit before.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5423")]
public sealed class AgentDefinitionPromptLimitValidatorTests
{
    private readonly CreateAgentDefinitionCommandValidator _create = new(Mock.Of<IVectorDocumentRepository>());
    private readonly UpdateAgentDefinitionCommandValidator _update = new(Mock.Of<IVectorDocumentRepository>());

    [Fact]
    public async Task OnCreate_APromptAtTheLimit_Saves()
    {
        var result = await _create.TestValidateAsync(Create(PlaygroundLimits.AgentPromptMaxLength));

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public async Task OnCreate_APromptOverTheLimit_IsRefused()
    {
        var result = await _create.TestValidateAsync(Create(PlaygroundLimits.AgentPromptMaxLength + 1));

        result.ShouldHaveValidationErrorFor("Prompts[0].Content")
            .WithErrorMessage($"Prompt content must not exceed {PlaygroundLimits.AgentPromptMaxLength} characters");
    }

    [Fact]
    public async Task OnUpdate_APromptAtTheLimit_Saves()
    {
        var result = await _update.TestValidateAsync(Update(PlaygroundLimits.AgentPromptMaxLength));

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public async Task OnUpdate_APromptOverTheLimit_IsRefused()
    {
        var result = await _update.TestValidateAsync(Update(PlaygroundLimits.AgentPromptMaxLength + 1));

        result.ShouldHaveValidationErrorFor("Prompts[0].Content")
            .WithErrorMessage($"Prompt content must not exceed {PlaygroundLimits.AgentPromptMaxLength} characters");
    }

    private static List<PromptTemplateDto> Prompts(int length) =>
        [new PromptTemplateDto { Role = "system", Content = new string('x', length) }];

    private static CreateAgentDefinitionCommand Create(int promptLength) => new(
        Name: "Referee",
        Description: "Rules referee",
        Model: "anthropic/claude-3.5-haiku",
        MaxTokens: 2048,
        Temperature: 0.7f,
        Prompts: Prompts(promptLength));

    private static UpdateAgentDefinitionCommand Update(int promptLength) => new(
        Id: Guid.NewGuid(),
        Name: "Referee",
        Description: "Rules referee",
        Model: "anthropic/claude-3.5-haiku",
        MaxTokens: 2048,
        Temperature: 0.7f,
        Prompts: Prompts(promptLength));
}
