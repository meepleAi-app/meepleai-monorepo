using Api.BoundedContexts.KnowledgeBase.Application.DTOs;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.DTOs;

/// <summary>
/// #5367 (D2): the message of a thread says where in the manual an answer comes from, in every read and in every
/// write that gives the thread back, because they all map through <see cref="ChatMessageDtoMapping"/>.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5367")]
public sealed class ChatMessageDtoMappingTests
{
    private static readonly Guid PdfA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid PdfB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    [Fact]
    public void ToDto_CarriesTheReferencesOfAnAnswer()
    {
        var answer = new ChatMessage("No, dal turno dopo.", ChatMessage.AssistantRole, 1);
        answer.SetReferences([new AnswerReference(PdfA, 14), new AnswerReference(PdfB, null)]);

        var dto = ChatMessageDtoMapping.ToDto(answer);

        dto.References.Should().Equal(new ChatMessageReferenceDto(PdfA, 14), new ChatMessageReferenceDto(PdfB, null));
    }

    [Fact]
    public void ToDto_OfAQuestion_HasAnEmptyList()
    {
        var question = new ChatMessage("Il faro si attiva subito?", ChatMessage.UserRole, 0);

        var dto = ChatMessageDtoMapping.ToDto(question);

        dto.References.Should().NotBeNull().And.BeEmpty();
    }
}
