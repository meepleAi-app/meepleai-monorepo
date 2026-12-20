using Api.BoundedContexts.DocumentProcessing.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;
using Api.SharedKernel.Domain.ValueObjects;

namespace Api.Tests.TestHelpers;

/// <summary>
/// <see cref="DocumentReadiness.OfFacts"/> on whole PDFs, for the tests that build them. The answering paths read only
/// the facts of the rule since #5398 (<c>GetReadinessRowsAsync</c>), so production has no use for this adapter.
/// </summary>
internal static class PdfReadiness
{
    /// <param name="documents">The PDFs of the game, or those the question names.</param>
    /// <param name="viewer">Who asks.</param>
    /// <param name="searchablyIndexed">The ids of those PDFs that have a searchable index (#5288).</param>
    public static DocumentReadiness Of(
        IReadOnlyCollection<PdfDocument>? documents, PdfViewer viewer, IReadOnlySet<Guid>? searchablyIndexed = null) =>
        DocumentReadiness.OfFacts(
            documents?
                .Select(d => new PdfReadinessFacts(
                    d.IsPublic, d.UploadedByUserId, d.ProcessingState, d.IsActiveForRag,
                    HasSearchableIndex: searchablyIndexed?.Contains(d.Id) == true))
                .ToList(),
            viewer);
}
