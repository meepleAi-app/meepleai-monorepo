using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Events;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.Middleware.Exceptions;
using FluentAssertions;
using Xunit;
using DomainValidationException = Api.SharedKernel.Domain.Exceptions.ValidationException;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Domain.Entities;

/// <summary>
/// #5231: after «Continua» the answer of the assistant is saved again, whole, in the same message.
/// </summary>
/// <remarks>
/// The edit of a question is not the right operation: it refuses an answer of the assistant, and it invalidates every
/// answer after the message. Replacing the answer keeps its id, its place and every message after it, and replacing it
/// twice with the same text gives the same thread: a retried request does not double the continuation.
/// </remarks>
[Trait("Category", "Unit")]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5231")]
public sealed class ChatThreadReplaceAnswerTests
{
    private const string Cut = "Punteggio finale:\n- **10 punti";
    private const string Whole = "Punteggio finale:\n- **10 punti** per ogni colore completo.";

    private static ChatThread ThreadWithAnAnswerAndALaterTurn(out ChatMessage answer, out ChatMessage laterAnswer)
    {
        var thread = new ChatThread(Guid.NewGuid(), Guid.NewGuid());
        thread.AddUserMessage("Come si conta il punteggio?");
        thread.AddAssistantMessage(Cut);
        thread.AddUserMessage("E alla fine?");
        thread.AddAssistantMessage("Vince chi ha più punti.");
        answer = thread.Messages[1];
        laterAnswer = thread.Messages[3];
        return thread;
    }

    [Fact]
    public void ReplaceAssistantAnswer_KeepsIdAndPlace_AndLeavesTheLaterTurnsAsTheyWere()
    {
        var thread = ThreadWithAnAnswerAndALaterTurn(out var answer, out var laterAnswer);
        var id = answer.Id;

        thread.ReplaceAssistantAnswer(id, Whole);

        thread.Messages.Should().HaveCount(4);
        thread.Messages[1].Id.Should().Be(id);
        thread.Messages[1].SequenceNumber.Should().Be(1);
        thread.Messages[1].Content.Should().Be(Whole);
        thread.Messages[1].UpdatedAt.Should().NotBeNull();
        laterAnswer.IsInvalidated.Should().BeFalse("a continuation is not the edit of a question");
        laterAnswer.Content.Should().Be("Vince chi ha più punti.");
    }

    [Fact]
    public void ReplaceAssistantAnswer_KeepsTheProvenanceOfTheAnswer_AndRaisesTheEventOfAChangedMessage()
    {
        var thread = new ChatThread(Guid.NewGuid(), Guid.NewGuid());
        thread.AddUserMessage("Come si conta il punteggio?");
        var profileVersionId = Guid.NewGuid();
        thread.AddAssistantMessage(Cut, profileVersionId, "it");
        var answer = thread.Messages[1];
        thread.ClearDomainEvents();

        thread.ReplaceAssistantAnswer(answer.Id, Whole);

        answer.ProfileVersionId.Should().Be(profileVersionId, "the feedback refers to the version that answered (#4168)");
        answer.Language.Should().Be("it");
        var changed = thread.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<MessageUpdatedEvent>().Subject;
        changed.MessageId.Should().Be(answer.Id);
        changed.NewContentLength.Should().Be(Whole.Length);
    }

    [Fact]
    public void ReplaceAssistantAnswer_TwiceWithTheSameText_GivesTheSameAnswer()
    {
        var thread = ThreadWithAnAnswerAndALaterTurn(out var answer, out _);

        thread.ReplaceAssistantAnswer(answer.Id, Whole);
        thread.ReplaceAssistantAnswer(answer.Id, Whole);

        answer.Content.Should().Be(Whole, "a retried request does not double the continuation");
    }

    [Fact]
    public void ReplaceAssistantAnswer_TakesAnAnswerAsLongAsTheDomainAllows_AndRefusesALongerOne()
    {
        var thread = ThreadWithAnAnswerAndALaterTurn(out var answer, out _);
        var longest = new string('r', ChatMessage.MaxAssistantContentLength);

        thread.ReplaceAssistantAnswer(answer.Id, longest);
        answer.Content.Should().Be(longest);

        var tooLong = () => thread.ReplaceAssistantAnswer(answer.Id, longest + "r");
        tooLong.Should().Throw<DomainValidationException>();
        answer.Content.Should().Be(longest, "a refused text leaves the answer as it was");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ReplaceAssistantAnswer_WithAnEmptyText_IsRefused(string text)
    {
        var thread = ThreadWithAnAnswerAndALaterTurn(out var answer, out _);

        var act = () => thread.ReplaceAssistantAnswer(answer.Id, text);

        act.Should().Throw<DomainValidationException>();
        answer.Content.Should().Be(Cut);
    }

    [Fact]
    public void ReplaceAssistantAnswer_OfAQuestion_IsAConflict()
    {
        var thread = ThreadWithAnAnswerAndALaterTurn(out _, out _);
        var question = thread.Messages[0];

        var act = () => thread.ReplaceAssistantAnswer(question.Id, Whole);

        act.Should().Throw<ConflictException>();
        question.Content.Should().Be("Come si conta il punteggio?");
    }

    [Fact]
    public void ReplaceAssistantAnswer_OfADeletedAnswer_IsAConflict()
    {
        var thread = ThreadWithAnAnswerAndALaterTurn(out var answer, out _);
        thread.DeleteMessage(answer.Id, thread.UserId);

        var act = () => thread.ReplaceAssistantAnswer(answer.Id, Whole);

        act.Should().Throw<ConflictException>();
        answer.Content.Should().Be(Cut);
    }

    [Fact]
    public void ReplaceAssistantAnswer_OfAnInvalidatedAnswer_IsAConflict()
    {
        var thread = ThreadWithAnAnswerAndALaterTurn(out var answer, out _);
        thread.UpdateMessage(thread.Messages[0].Id, "Come si contano i punti?", thread.UserId);
        answer.IsInvalidated.Should().BeTrue("editing the question invalidates the answer after it");

        var act = () => thread.ReplaceAssistantAnswer(answer.Id, Whole);

        act.Should().Throw<ConflictException>();
        answer.Content.Should().Be(Cut);
    }

    [Fact]
    public void ReplaceAssistantAnswer_InAClosedThread_IsAConflict()
    {
        var thread = ThreadWithAnAnswerAndALaterTurn(out var answer, out _);
        thread.CloseThread();

        var act = () => thread.ReplaceAssistantAnswer(answer.Id, Whole);

        act.Should().Throw<ConflictException>();
        answer.Content.Should().Be(Cut);
    }

    [Fact]
    public void ReplaceAssistantAnswer_OfAMessageNotInTheThread_IsNotFound()
    {
        var thread = ThreadWithAnAnswerAndALaterTurn(out _, out _);

        var act = () => thread.ReplaceAssistantAnswer(Guid.NewGuid(), Whole);

        act.Should().Throw<NotFoundException>();
    }
}
