using Api.BoundedContexts.SessionTracking.Application.Commands;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.SessionTracking.Application.Validators;

/// <summary>
/// Unit tests for SessionChat command validators.
/// Issue #4760
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SessionTracking")]
public class SendSessionChatMessageCommandValidatorTests
{
    private readonly SendSessionChatMessageCommandValidator _validator = new();

    private static SendSessionChatMessageCommand ValidCommand() => new(
        SessionId: Guid.NewGuid(),
        SenderId: Guid.NewGuid(),
        Content: "Hello team!",
        TurnNumber: 1,
        MentionsJson: null);

    [Fact]
    public void Validate_ValidCommand_ShouldPass()
    {
        var result = _validator.Validate(ValidCommand());
        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void Validate_EmptySessionId_ShouldFail()
    {
        var cmd = ValidCommand() with { SessionId = Guid.Empty };
        var result = _validator.Validate(cmd);
        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void Validate_EmptySenderId_ShouldFail()
    {
        var cmd = ValidCommand() with { SenderId = Guid.Empty };
        var result = _validator.Validate(cmd);
        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void Validate_EmptyContent_ShouldFail()
    {
        var cmd = ValidCommand() with { Content = "" };
        var result = _validator.Validate(cmd);
        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void Validate_ContentTooLong_ShouldFail()
    {
        var cmd = ValidCommand() with { Content = new string('A', 5001) };
        var result = _validator.Validate(cmd);
        result.IsValid.Should().BeFalse();
    }
}

[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SessionTracking")]
public class AskSessionAgentCommandValidatorTests
{
    private readonly AskSessionAgentCommandValidator _validator = new();

    [Fact]
    public void Validate_ValidCommand_ShouldPass()
    {
        var cmd = new AskSessionAgentCommand(Guid.NewGuid(), Guid.NewGuid(), "What are the rules?", 1);
        var result = _validator.Validate(cmd);
        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void Validate_EmptySessionId_ShouldFail()
    {
        var cmd = new AskSessionAgentCommand(Guid.Empty, Guid.NewGuid(), "Question", 1);
        var result = _validator.Validate(cmd);
        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void Validate_EmptySenderId_ShouldFail()
    {
        var cmd = new AskSessionAgentCommand(Guid.NewGuid(), Guid.Empty, "Question", 1);
        var result = _validator.Validate(cmd);
        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void Validate_EmptyQuestion_ShouldFail()
    {
        // Text-only turn (no image) still requires a question.
        var cmd = new AskSessionAgentCommand(Guid.NewGuid(), Guid.NewGuid(), "", 1);
        var result = _validator.Validate(cmd);
        result.IsValid.Should().BeFalse();
    }

    // #5467: the agent no longer reads photos. A request that carries one is refused, never answered without it.
    private static List<ChatImageAttachment> APhoto() => [new(new byte[] { 1, 2, 3 }, "image/jpeg", "board.jpg")];

    [Fact]
    public void Validate_AQuestionWithAPhoto_IsRefusedOnThePhotos()
    {
        var cmd = new AskSessionAgentCommand(Guid.NewGuid(), Guid.NewGuid(), "What are the rules?", 1, APhoto());

        var result = _validator.Validate(cmd);

        result.Errors.Should().ContainSingle().Which.PropertyName.Should().Be(nameof(AskSessionAgentCommand.Images));
    }

    [Fact]
    public void Validate_AnEmptyQuestionWithAPhoto_IsRefusedOnTheQuestionToo()
    {
        // The photo no longer stands in for the question: the empty one is an error of its own.
        var cmd = new AskSessionAgentCommand(Guid.NewGuid(), Guid.NewGuid(), "", 1, APhoto());

        var result = _validator.Validate(cmd);

        result.Errors.Select(e => e.PropertyName).Should().Contain(nameof(AskSessionAgentCommand.Question));
    }
}

[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SessionTracking")]
public class DeleteChatMessageCommandValidatorTests
{
    private readonly DeleteChatMessageCommandValidator _validator = new();

    [Fact]
    public void Validate_ValidCommand_ShouldPass()
    {
        var cmd = new DeleteChatMessageCommand(Guid.NewGuid(), Guid.NewGuid());
        var result = _validator.Validate(cmd);
        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void Validate_EmptyMessageId_ShouldFail()
    {
        var cmd = new DeleteChatMessageCommand(Guid.Empty, Guid.NewGuid());
        var result = _validator.Validate(cmd);
        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void Validate_EmptyRequesterUserId_ShouldFail()
    {
        var cmd = new DeleteChatMessageCommand(Guid.NewGuid(), Guid.Empty);
        var result = _validator.Validate(cmd);
        result.IsValid.Should().BeFalse();
    }
}
