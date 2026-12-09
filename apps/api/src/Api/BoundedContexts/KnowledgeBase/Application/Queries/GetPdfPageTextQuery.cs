using Api.BoundedContexts.KnowledgeBase.Application.DTOs;
using MediatR;

namespace Api.BoundedContexts.KnowledgeBase.Application.Queries;

/// <param name="PdfId">The PDF.</param>
/// <param name="PageNumber">The 1-based page.</param>
/// <param name="UserId">Who asks.</param>
/// <param name="IsAdmin">Whether they are an admin: reading a page is reading the file, which an admin may (#5281).</param>
public sealed record GetPdfPageTextQuery(
    Guid PdfId,
    int PageNumber,
    Guid UserId,
    bool IsAdmin
) : IRequest<PdfPageTextDto>;
