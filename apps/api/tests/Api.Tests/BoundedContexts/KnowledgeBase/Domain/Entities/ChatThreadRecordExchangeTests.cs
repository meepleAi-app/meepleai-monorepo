using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.Middleware.Exceptions;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;
using DomainValidationException = Api.SharedKernel.Domain.Exceptions.ValidationException;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Domain.Entities;

/// <summary>
/// #5367 (D1, D2): the server saves the question and the answer of the game chat in one step, and the answer
/// carries where in the manual it comes from.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
public sealed class ChatThreadRecordExchangeTests
{
    private static readonly Guid PdfA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid PdfB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid VersionId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
    private static readonly DateTime Asked = new(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Answered = new(2026, 12, 14, 10, 0, 7, DateTimeKind.Utc);

    private static ChatThread NewThread() => new(Guid.NewGuid(), Guid.NewGuid());

    private static AnswerReference Ref(Guid pdfId, int? page) => new(pdfId, page);

    [Fact]
    public void RecordExchange_AddsTheQuestionThenTheAnswer()
    {
        var thread = NewThread();

        var answer = thread.RecordExchange(
            "Il faro si attiva subito?", Asked, "No, dal turno dopo.", Answered, [Ref(PdfA, 14)], VersionId, "it");

        thread.Messages.Should().HaveCount(2);
        var question = thread.Messages[0];
        question.Role.Should().Be(ChatMessage.UserRole);
        question.Content.Should().Be("Il faro si attiva subito?");
        question.Timestamp.Should().Be(Asked);
        question.References.Should().BeEmpty("a question points at nothing");
        answer.Should().BeSameAs(thread.Messages[1]);
        answer.Role.Should().Be(ChatMessage.AssistantRole);
        answer.Content.Should().Be("No, dal turno dopo.");
        answer.Timestamp.Should().Be(Answered);
        answer.References.Should().Equal(Ref(PdfA, 14));
        answer.ProfileVersionId.Should().Be(VersionId);
        answer.Language.Should().Be("it");
        thread.LastMessageAt.Should().Be(Answered);
    }

    [Fact]
    public void RecordExchange_NumbersTheTwoMessagesAfterTheOnesAlreadyThere()
    {
        var thread = NewThread();
        thread.AddUserMessage("Come si conta il punteggio?");
        thread.AddAssistantMessage("Si contano i punti dei colori completi.");

        thread.RecordExchange("E alla fine?", Asked, "Vince chi ha più punti.", Answered, [], null, null);

        thread.Messages.Select(m => m.SequenceNumber).Should().Equal(0, 1, 2, 3);
    }

    [Fact]
    public void RecordExchange_OnAClosedThread_IsAConflict_AndAddsNothing()
    {
        var thread = NewThread();
        thread.CloseThread();

        var act = () => thread.RecordExchange(
            "Il faro si attiva subito?", Asked, "No, dal turno dopo.", Answered, [Ref(PdfA, 14)], VersionId, "it");

        act.Should().Throw<ConflictException>();
        thread.Messages.Should().BeEmpty();
    }

    [Fact]
    public void RecordExchange_WithAnAnswerTheDomainRefuses_AddsNeitherMessage()
    {
        var thread = NewThread();

        var act = () => thread.RecordExchange(
            "Il faro si attiva subito?", Asked, "   ", Answered, [], VersionId, "it");

        act.Should().Throw<DomainValidationException>();
        thread.Messages.Should().BeEmpty("a question without its answer would be left in the thread");
    }

    [Fact]
    public void SetReferences_KeepsOneOfEachPdfAndPage_InTheirOrder()
    {
        var answer = new ChatMessage("No, dal turno dopo.", ChatMessage.AssistantRole, 1);

        answer.SetReferences([Ref(PdfA, 14), Ref(PdfB, null), Ref(PdfA, 14), Ref(PdfA, 15)]);

        answer.References.Should().Equal(Ref(PdfA, 14), Ref(PdfB, null), Ref(PdfA, 15));
    }

    [Fact]
    public void SetReferences_ReplacesWhatWasThere()
    {
        var answer = new ChatMessage("No, dal turno dopo.", ChatMessage.AssistantRole, 1);
        answer.SetReferences([Ref(PdfA, 14)]);

        answer.SetReferences([Ref(PdfB, 2)]);

        answer.References.Should().Equal(Ref(PdfB, 2));
    }

    [Fact]
    public void ANewMessage_HasNoReferences()
    {
        new ChatMessage("No, dal turno dopo.", ChatMessage.AssistantRole, 1).References.Should().BeEmpty();
    }

    [Fact]
    public void SetReferences_OnAQuestion_IsRefused()
    {
        var question = new ChatMessage("Il faro si attiva subito?", ChatMessage.UserRole, 0);

        var act = () => question.SetReferences([Ref(PdfA, 14)]);

        act.Should().Throw<InvalidOperationException>();
        question.References.Should().BeEmpty();
    }

    [Fact]
    public void ContinueAnswer_ReplacesTheText_AndAddsOnlyTheNewReferences()
    {
        var thread = NewThread();
        var answer = thread.RecordExchange(
            "Il faro si attiva subito?", Asked, "No, dal turno dopo.", Answered, [Ref(PdfA, 14)], VersionId, "it");
        var id = answer.Id;

        var continued = thread.ContinueAnswer(
            id, "No, dal turno dopo, poi una volta per round.", [Ref(PdfA, 14), Ref(PdfA, 15)]);

        continued.Should().BeSameAs(answer);
        continued.Id.Should().Be(id);
        continued.Content.Should().Be("No, dal turno dopo, poi una volta per round.");
        continued.References.Should().Equal(Ref(PdfA, 14), Ref(PdfA, 15));
        thread.Messages.Should().HaveCount(2);
        continued.ProfileVersionId.Should().Be(VersionId, "the feedback still refers to the version that answered");
    }

    [Fact]
    public void ContinueAnswer_KeepsTheReferencesTheAnswerHad_WhenTheContinuationBringsOnlyNewOnes()
    {
        var thread = NewThread();
        var answer = thread.RecordExchange(
            "Il faro si attiva subito?", Asked, "No, dal turno dopo.", Answered, [Ref(PdfA, 14)], VersionId, "it");

        thread.ContinueAnswer(answer.Id, "No, dal turno dopo, poi una volta per round.", [Ref(PdfB, 2)]);

        answer.References.Should().Equal(Ref(PdfA, 14), Ref(PdfB, 2));
    }

    [Fact]
    public void ContinueAnswer_OfAMessageNotInTheThread_IsNotFound()
    {
        var thread = NewThread();
        thread.RecordExchange("Il faro si attiva subito?", Asked, "No, dal turno dopo.", Answered, [], null, null);

        var act = () => thread.ContinueAnswer(Guid.NewGuid(), "No, dal turno dopo, poi ancora.", [Ref(PdfA, 15)]);

        act.Should().Throw<NotFoundException>();
    }
}
