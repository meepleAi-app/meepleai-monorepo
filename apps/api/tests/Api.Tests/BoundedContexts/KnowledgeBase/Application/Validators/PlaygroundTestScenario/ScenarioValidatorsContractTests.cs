using Api.BoundedContexts.KnowledgeBase.Application.Commands.PlaygroundTestScenario;
using Api.BoundedContexts.KnowledgeBase.Application.Validators.PlaygroundTestScenario;
using Api.BoundedContexts.KnowledgeBase.Domain;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.Tests.Constants;
using FluentAssertions;
using FluentValidation.TestHelper;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Validators.PlaygroundTestScenario;

/// <summary>
/// #5387 — what create and update refuse with a 422, the same rules on both (the message rules are one validator now).
/// A missing category or list reaches the validator instead of binding to <c>Greeting</c> or throwing in the endpoint;
/// a null message is refused instead of a 500; a user message has the chat's limit, so a scenario that saves can run.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5387")]
public sealed class ScenarioValidatorsContractTests
{
    private readonly CreatePlaygroundTestScenarioCommandValidator _create = new();
    private readonly UpdatePlaygroundTestScenarioCommandValidator _update = new();

    [Fact]
    public void AMissingCategory_IsRefused_OnCreateAndUpdate()
    {
        _create.TestValidate(Create(category: null)).ShouldHaveValidationErrorFor(x => x.Category);
        _update.TestValidate(Update(category: null)).ShouldHaveValidationErrorFor(x => x.Category);
    }

    [Fact]
    public void AMissingList_IsRefused_OnCreateAndUpdate()
    {
        _create.TestValidate(Create(withoutMessages: true)).ShouldHaveValidationErrorFor(x => x.Messages);
        _update.TestValidate(Update(withoutMessages: true)).ShouldHaveValidationErrorFor(x => x.Messages);
    }

    [Fact]
    public void ANullMessage_IsRefused_NotAnException()
    {
        var withNull = new List<ScenarioMessage> { new() { Role = "user", Content = "Hi" }, null! };

        _create.Invoking(v => v.TestValidate(Create(messages: withNull))).Should().NotThrow()
            .Which.ShouldHaveValidationErrorFor("Messages[1]");
        _update.TestValidate(Update(messages: withNull)).ShouldHaveValidationErrorFor("Messages[1]");
    }

    [Fact]
    public void AUserMessage_HasTheChatsLimit()
    {
        var atTheLimit = Message("user", PlaygroundLimits.ChatMessageMaxLength);
        var overTheLimit = Message("User", PlaygroundLimits.ChatMessageMaxLength + 1);

        _create.TestValidate(Create(messages: [atTheLimit])).ShouldNotHaveAnyValidationErrors();
        _create.TestValidate(Create(messages: [overTheLimit])).ShouldHaveValidationErrorFor("Messages[0].Content");
        _update.TestValidate(Update(messages: [overTheLimit])).ShouldHaveValidationErrorFor("Messages[0].Content");
    }

    [Fact]
    public void ASystemOrAssistantMessage_KeepsTheScenarioLimit()
    {
        var longSystem = Message("system", PlaygroundLimits.ChatMessageMaxLength + 1);
        var tooLongAssistant = Message("assistant", PlaygroundLimits.ScenarioMessageMaxLength + 1);
        var user = Message("user", 10);

        _create.TestValidate(Create(messages: [longSystem, user])).ShouldNotHaveAnyValidationErrors();
        _create.TestValidate(Create(messages: [user, tooLongAssistant])).ShouldHaveValidationErrorFor("Messages[1].Content");
    }

    [Fact]
    public void AScenarioWithoutAUserMessage_IsRefused_ItCouldNeverRun()
    {
        List<ScenarioMessage> noUser = [new() { Role = "system", Content = "Answer briefly" }];
        List<ScenarioMessage> upperCaseUser = [new() { Role = "system", Content = "Answer briefly" }, new() { Role = "User", Content = "Hi" }];

        _create.TestValidate(Create(messages: noUser)).ShouldHaveValidationErrorFor(x => x.Messages);
        _update.TestValidate(Update(messages: noUser)).ShouldHaveValidationErrorFor(x => x.Messages);
        _create.TestValidate(Create(messages: upperCaseUser)).ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void ANullTag_IsRefused_OnCreateAndUpdate()
    {
        var create = Create() with { Tags = ["rules", null!] };
        var update = Update() with { Tags = ["rules", null!] };

        _create.TestValidate(create).ShouldHaveValidationErrorFor("Tags[1]");
        _update.TestValidate(update).ShouldHaveValidationErrorFor("Tags[1]");
    }

    private static ScenarioMessage Message(string role, int length) => new() { Role = role, Content = new string('m', length) };

    private static List<ScenarioMessage>? MessagesOrDefault(List<ScenarioMessage>? messages, bool withoutMessages) =>
        withoutMessages ? null : messages ?? [new ScenarioMessage { Role = "user", Content = "Hi" }];

    private static CreatePlaygroundTestScenarioCommand Create(
        ScenarioCategory? category = ScenarioCategory.Custom, List<ScenarioMessage>? messages = null, bool withoutMessages = false) =>
        new(
            Name: "Catan setup",
            Description: "How the board is set up",
            Category: category,
            Messages: MessagesOrDefault(messages, withoutMessages),
            CreatedBy: Guid.NewGuid());

    private static UpdatePlaygroundTestScenarioCommand Update(
        ScenarioCategory? category = ScenarioCategory.Custom, List<ScenarioMessage>? messages = null, bool withoutMessages = false) =>
        new(
            Id: Guid.NewGuid(),
            Name: "Catan setup",
            Description: "How the board is set up",
            Category: category,
            Messages: MessagesOrDefault(messages, withoutMessages));
}
