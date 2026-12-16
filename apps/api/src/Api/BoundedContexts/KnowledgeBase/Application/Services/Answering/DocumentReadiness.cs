using Api.BoundedContexts.DocumentProcessing.Domain.Entities;
using Api.BoundedContexts.DocumentProcessing.Domain.Enums;
using Api.Infrastructure.Persistence;
using Api.SharedKernel.Domain.ValueObjects;

namespace Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;

/// <summary>
/// Whether a question can be answered from the PDFs of a game, by the state of their processing.
/// </summary>
/// <remarks>
/// <para>
/// #4408: the check counted every PDF that was not <c>Ready</c> as still being processed,
/// <c>Failed</c> ones included. A single failed PDF blocked every question on the game with
/// "N of M documents are still being processed" until an admin deleted it — and the message was
/// false. A failed PDF is finished: the question is answered from the PDFs that are ready.
/// </para>
/// <para>
/// One rule for the three places that ask it (<c>AnswerPipeline</c>, <c>AskQuestionQueryHandler</c>,
/// <c>StreamDebugQaQueryHandler</c>): they were three copies of the same count, and a fix to one of
/// them would have left the others answering differently.
/// </para>
/// <para>
/// #5281: only the PDFs the asker may read are counted (<c>PdfVisibility</c>: the public ones and their own).
/// Another user's private PDF on a catalog game, still processing or failed, blocked or flagged everyone's answers,
/// although the retrieval would never read it for them.
/// </para>
/// </remarks>
internal sealed record DocumentReadiness(int Total, int InProgress, int Failed)
{
    /// <summary>A PDF is still being processed: answering now would use part of the game's content.</summary>
    public const string ProcessingErrorCode = "DOCUMENT_PROCESSING";

    /// <summary>Every PDF of the game failed: there is nothing to answer from.</summary>
    public const string FailedErrorCode = "DOCUMENTS_FAILED";

    /// <summary>The readiness of the PDFs of a game that <paramref name="viewer"/> may read.</summary>
    /// <param name="documents">The PDFs of the game, or those the question names.</param>
    /// <param name="viewer">Who asks: the same viewer the retrieval reads for, <see cref="PdfViewer.PublicOnly"/> when nobody does.</param>
    /// <param name="searchablyIndexed">
    /// #5288: the ids of those PDFs that have a searchable index. Such a PDF is answered from whatever its state: a queued
    /// reindex puts it back to <c>Pending</c> while its completed index stays, and a failed reindex leaves it there.
    /// </param>
    public static DocumentReadiness Of(
        IReadOnlyCollection<PdfDocument>? documents, PdfViewer viewer, IReadOnlySet<Guid>? searchablyIndexed = null) =>
        OfFacts(
            documents?
                .Select(d => new PdfReadinessFacts(
                    d.IsPublic, d.UploadedByUserId, d.ProcessingState, d.IsActiveForRag,
                    HasSearchableIndex: searchablyIndexed?.Contains(d.Id) == true))
                .ToList(),
            viewer);

    /// <summary>
    /// The same rule on the three facts it reads of each PDF: for a caller that polls it and must not load whole PDF
    /// rows, extracted text included, every time (#5280, the KB status of the chat panel), and since #5398 for the three
    /// paths that answer (<see cref="GameDocuments.ReadinessOfGameAsync"/>).
    /// </summary>
    public static DocumentReadiness OfFacts(IReadOnlyCollection<PdfReadinessFacts>? documents, PdfViewer viewer)
    {
        ArgumentNullException.ThrowIfNull(viewer);

        // #5281: a PDF the asker cannot read is not part of their answer, so it neither blocks nor flags it. #5289: nor
        // does one taken out of the search.
        var visible = documents?
            .Where(d => d.IsActiveForRag && PdfVisibility.IsVisibleTo(d.IsPublic, d.UploadedByUserId, viewer))
            .ToList();
        if (visible is null or { Count: 0 })
        {
            return new DocumentReadiness(0, 0, 0);
        }

        // #5288: a PDF with a searchable index is answered from it, whatever its state: neither still to process nor failed.
        var failed = visible.Count(d => d.State == PdfProcessingState.Failed && !d.HasSearchableIndex);
        var inProgress = visible.Count(d =>
            d.State != PdfProcessingState.Ready && d.State != PdfProcessingState.Failed && !d.HasSearchableIndex);
        return new DocumentReadiness(visible.Count, inProgress, failed);
    }

    /// <summary>No PDF blocks the question. A game without PDFs is not blocked here: the retrieval says it has nothing.</summary>
    public bool CanAnswer => ErrorCode is null;

    public string? ErrorCode =>
        InProgress > 0 ? ProcessingErrorCode
        : Total > 0 && Failed == Total ? FailedErrorCode
        : null;

    public string? ErrorMessage => ErrorCode switch
    {
        ProcessingErrorCode =>
            $"{InProgress} of {Total} documents are still being processed. Please wait for processing to complete before asking questions.",
        FailedErrorCode =>
            "The processing of the documents of this game failed, so there is nothing to answer from. Upload them again, or ask an admin to reindex them.",
        _ => null,
    };
}

/// <summary>
/// What <see cref="DocumentReadiness"/> reads of one PDF: who may read it, where its processing is, whether the search
/// reads it at all (#5289), and whether it has a searchable index already (#5288).
/// </summary>
internal sealed record PdfReadinessFacts(
    bool IsPublic, Guid UploadedByUserId, PdfProcessingState State, bool IsActiveForRag = true, bool HasSearchableIndex = false);
