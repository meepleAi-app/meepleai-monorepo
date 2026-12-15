using Api.SharedKernel.Domain.Exceptions;

namespace Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;

/// <summary>
/// #5367 (D2): where in a manual an answer of the game chat comes from, a PDF and, when known, a page. It is all a
/// saved answer keeps of the manual: never a piece of its text, so what the thread stores stays a pointer.
/// </summary>
/// <remarks>
/// A page below one points nowhere in the PDF, so it is read as no page. Two references to the same PDF and page are
/// the same reference (record equality), which is how a message keeps one of each.
/// </remarks>
/// <param name="PdfId">The PDF the answer refers to.</param>
/// <param name="Page">The 1-based page, or null when the passage has no known page.</param>
internal sealed record AnswerReference(Guid PdfId, int? Page)
{
    /// <summary>The PDF the answer refers to. It cannot be empty.</summary>
    public Guid PdfId { get; } = PdfId != Guid.Empty
        ? PdfId
        : throw new ValidationException("A reference to the manual needs the PDF");

    /// <summary>The 1-based page, or null when the passage has no known page.</summary>
    public int? Page { get; } = Page is >= 1 ? Page : null;
}
