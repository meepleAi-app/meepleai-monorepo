using Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;
using Api.Models;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Services.Answering;

/// <summary>
/// #5367 (D3): quali riferimenti al manuale porta una risposta della chat del gioco. Le corrispondenze in linea,
/// nell'ordine in cui compaiono nel testo; se non ce n'è nessuna, al più tre passaggi. Una rinuncia non ne porta,
/// e nessuno che chi chiede non possa leggere.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
public sealed class AnswerReferencesTests
{
    private static readonly Guid PdfA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid PdfB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid PdfC = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
    private static readonly Guid PdfD = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");

    private const string Answer = "Si pesca una carta a inizio turno [1] e poi si gioca [2].";

    /// <summary>Un passaggio com'è nel prompt: la fonte è «PDF:{id}».</summary>
    private static Snippet Passage(Guid pdf, int? page) =>
        new("testo del passaggio", $"PDF:{pdf}", page, 1, 0.9f);

    /// <summary>Una corrispondenza in linea com'è la emette <c>InlineCitationMatcherService</c>: l'id senza prefisso.</summary>
    private static InlineCitationMatch Inline(Guid pdf, int? page, int startOffset) =>
        new(startOffset, startOffset + 3, 0, page, pdf.ToString(), 0.9);

    private static (Guid Pdf, int? Page) Ref(Guid pdf, int? page) => (pdf, page);

    private static IReadOnlySet<Guid> Readable(params Guid[] pdfs) => new HashSet<Guid>(pdfs);

    private static IReadOnlyList<(Guid Pdf, int? Page)> Select(
        string answer,
        IReadOnlyList<InlineCitationMatch> inline,
        IReadOnlyList<Snippet> passages,
        IReadOnlySet<Guid> readable) =>
        AnswerReferences.Select(answer, inline, passages, readable)
            .Select(reference => (reference.PdfId, reference.Page))
            .ToList();

    [Fact]
    public void Select_UsesTheInlineCitations_InTheOrderTheyAppearInTheAnswer()
    {
        var inline = new[] { Inline(PdfB, 7, startOffset: 40), Inline(PdfA, 3, startOffset: 5) };

        var references = Select(Answer, inline, [], Readable(PdfA, PdfB));

        references.Should().Equal(Ref(PdfA, 3), Ref(PdfB, 7));
    }

    [Fact]
    public void Select_AnInlineCitationRepeated_IsOneReference()
    {
        var inline = new[] { Inline(PdfA, 3, startOffset: 5), Inline(PdfB, 7, startOffset: 20), Inline(PdfA, 3, startOffset: 40) };

        var references = Select(Answer, inline, [], Readable(PdfA, PdfB));

        references.Should().Equal(Ref(PdfA, 3), Ref(PdfB, 7));
    }

    [Fact]
    public void Select_WithoutInlineCitations_TakesTheFirstThreeDistinctPassages()
    {
        var passages = new[] { Passage(PdfA, 3), Passage(PdfA, 3), Passage(PdfB, 7), Passage(PdfC, 1), Passage(PdfD, 2) };

        var references = Select(Answer, [], passages, Readable(PdfA, PdfB, PdfC, PdfD));

        references.Should().Equal(Ref(PdfA, 3), Ref(PdfB, 7), Ref(PdfC, 1));
        references.Should().HaveCount(AnswerReferences.MaxPassageReferences);
    }

    [Fact]
    public void Select_ThePassageLimit_CountsOnlyWhatTheAskerCanRead()
    {
        var passages = new[] { Passage(PdfD, 9), Passage(PdfA, 3), Passage(PdfB, 7), Passage(PdfC, 1) };

        var references = Select(Answer, [], passages, Readable(PdfA, PdfB, PdfC));

        references.Should().Equal(Ref(PdfA, 3), Ref(PdfB, 7), Ref(PdfC, 1));
    }

    [Fact]
    public void Select_KeepsTwoPagesOfTheSamePdf()
    {
        var passages = new[] { Passage(PdfA, 3), Passage(PdfA, 4) };

        var references = Select(Answer, [], passages, Readable(PdfA));

        references.Should().Equal(Ref(PdfA, 3), Ref(PdfA, 4));
    }

    [Fact]
    public void Select_LeavesOutWhatTheAskerCannotRead()
    {
        var inline = new[] { Inline(PdfB, 7, startOffset: 5), Inline(PdfA, 3, startOffset: 40) };

        var references = Select(Answer, inline, [], Readable(PdfA));

        references.Should().Equal(Ref(PdfA, 3));
    }

    [Fact]
    public void Select_WhenNoInlineCitationIsReadable_FallsBackToThePassages()
    {
        var inline = new[] { Inline(PdfB, 7, startOffset: 5) };
        var passages = new[] { Passage(PdfA, 3) };

        var references = Select(Answer, inline, passages, Readable(PdfA));

        references.Should().Equal(Ref(PdfA, 3));
    }

    [Fact]
    public void Select_ForTheRefusal_IsEmpty()
    {
        var inline = new[] { Inline(PdfA, 3, startOffset: 0) };
        var passages = new[] { Passage(PdfA, 3), Passage(PdfB, 7) };

        var references = Select(RulebookRefusal.TextFor("it"), inline, passages, Readable(PdfA, PdfB));

        references.Should().BeEmpty();
    }

    [Fact]
    public void Select_ForABlankAnswer_IsEmpty()
    {
        var inline = new[] { Inline(PdfA, 3, startOffset: 0) };
        var passages = new[] { Passage(PdfA, 3), Passage(PdfB, 7) };

        var references = Select("  ", inline, passages, Readable(PdfA, PdfB));

        references.Should().BeEmpty();
    }

    [Fact]
    public void Select_ASourceThatIsNotAPdfId_IsLeftOut()
    {
        var inline = new[] { new InlineCitationMatch(0, 3, 0, 4, "not-a-guid", 0.9) };
        var passages = new[] { new Snippet("testo del passaggio", "PDF:not-a-guid", 4, 1, 0.9f) };

        var references = Select(Answer, inline, passages, Readable(PdfA));

        references.Should().BeEmpty();
    }

    [Fact]
    public void Select_APassageWithoutAPage_IsAReferenceWithoutAPage()
    {
        var passages = new[] { Passage(PdfA, null) };

        var references = Select(Answer, [], passages, Readable(PdfA));

        references.Should().Equal(Ref(PdfA, null));
    }

    [Fact]
    public void CandidatePdfIds_AreEveryPdfNamedByTheInlineCitationsAndThePassages()
    {
        var inline = new[] { Inline(PdfA, 3, startOffset: 5), new InlineCitationMatch(9, 12, 0, 1, "not-a-guid", 0.9) };
        var passages = new[] { Passage(PdfB, 7), Passage(PdfC, null), Passage(PdfA, 4) };

        var candidates = AnswerReferences.CandidatePdfIds(inline, passages);

        candidates.Should().BeEquivalentTo([PdfA, PdfB, PdfC]);
    }
}
