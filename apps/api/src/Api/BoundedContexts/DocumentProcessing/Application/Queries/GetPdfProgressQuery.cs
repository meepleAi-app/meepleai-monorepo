using Api.Models;
using Api.SharedKernel.Application.Interfaces;

#pragma warning disable MA0048 // File name must match type name - Contains Query with Result record
namespace Api.BoundedContexts.DocumentProcessing.Application.Queries;

/// <summary>
/// Query to get PDF processing progress.
/// Includes ownership info for authorization.
/// PDF-08: Get PDF processing progress
/// </summary>
internal sealed record GetPdfProgressQuery(
    Guid PdfId
) : IQuery<PdfProgressResult?>;

/// <summary>
/// Result containing PDF progress data and ownership. #5106: <see cref="Progress"/> is never null: the recorded
/// progress, or one derived from the PDF's state when none is recorded (<see cref="PdfProgressFromState"/>).
/// </summary>
internal record PdfProgressResult(
    Guid Id,
    Guid? UploadedByUserId, // #5369: null quando l'account di chi l'ha caricato è stato cancellato
    ProcessingProgress Progress
);
