using Api.BoundedContexts.DocumentProcessing.Domain.Enums;

namespace Api.BoundedContexts.DocumentProcessing.Domain.Repositories;

/// <summary>
/// #5398: what the rule that refuses a question while a PDF is processed reads of one PDF
/// (<see cref="IPdfDocumentRepository.GetReadinessRowsAsync"/>): who may read it, where its processing is, whether the
/// search reads it at all, and whether it has a searchable index already. A read model, not the aggregate: the rule is
/// asked before every answer, and a whole row carries the extracted text.
/// </summary>
/// <param name="Id">The PDF.</param>
/// <param name="IsPublic">Whether every user may read it.</param>
/// <param name="UploadedByUserId">Who uploaded it: the one user who reads it when it is not public.</param>
/// <param name="State">Where its processing is; a stored value the domain does not know reads as <c>Pending</c>.</param>
/// <param name="IsActiveForRag">Whether the search reads it (#5289).</param>
/// <param name="HasSearchableIndex">Whether its index is searchable (<c>KbIndex</c>, #5288).</param>
internal sealed record PdfReadinessRow(
    Guid Id,
    bool IsPublic,
    Guid? UploadedByUserId,
    PdfProcessingState State,
    bool IsActiveForRag,
    bool HasSearchableIndex);
