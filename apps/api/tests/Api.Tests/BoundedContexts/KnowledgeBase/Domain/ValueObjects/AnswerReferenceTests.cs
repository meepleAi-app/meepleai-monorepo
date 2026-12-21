using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.SharedKernel.Domain.Exceptions;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Domain.ValueObjects;

/// <summary>
/// #5367 (D2): what a saved answer keeps of the manual is a PDF and a page, never a piece of its text.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
public sealed class AnswerReferenceTests
{
    private static readonly Guid PdfA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    [Fact]
    public void AnEmptyPdfId_IsRefused()
    {
        var act = () => new AnswerReference(Guid.Empty, 3);

        act.Should().Throw<ValidationException>();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void APageBelowOne_IsNoPage(int page)
    {
        var reference = new AnswerReference(PdfA, page);

        reference.Page.Should().BeNull("a page below one points nowhere in the PDF");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(14)]
    public void APageOfOneOrMore_IsKept(int page)
    {
        var reference = new AnswerReference(PdfA, page);

        reference.Page.Should().Be(page);
    }

    [Fact]
    public void TheSamePdfAndPage_AreTheSameReference()
    {
        new AnswerReference(PdfA, 14).Should().Be(new AnswerReference(PdfA, 14));
    }
}
