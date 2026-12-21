using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.DocumentProcessing.Application.Queries;

/// <summary>
/// Query to extract a specific page from an uploaded PDF as a JPEG image.
/// Used in the import wizard step 2 cover image picker (Tab: "Estrai dal PDF").
/// </summary>
/// <param name="PdfDocumentId">ID of the uploaded PdfDocument</param>
/// <param name="PageNumber">1-based page number to extract</param>
/// <param name="RequesterUserId">
/// #5281: who asks. A page is the file's content, so it follows the file rule (<c>PdfVisibility.MayReadTheFile</c>).
/// <c>null</c> only for the server's own renders, which have no user (<c>PdfPageCoverRenderer</c>): every endpoint
/// passes the session's user.
/// </param>
/// <param name="RequesterIsAdmin">Whether the requester is an admin.</param>
public record GetPdfPageImageQuery(
    Guid PdfDocumentId,
    int PageNumber,
    Guid? RequesterUserId,
    bool RequesterIsAdmin
) : IQuery<byte[]>;
