using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.DocumentProcessing.Application.Commands;

/// <summary>
/// Command to set the public visibility of a PDF document.
/// When IsPublic is true, the PDF is visible in the public library to all registered users, and its passages answer
/// them (#5281). CallerRole is the role of who asks: on a catalog game only an editor or above may make a PDF public
/// (#5281, decision of 2026-12-09), because a user contributes a document through a share request, which an admin
/// approves.
/// </summary>
internal record SetPdfVisibilityCommand(Guid PdfId, bool IsPublic, string? CallerRole) : ICommand<SetPdfVisibilityResult>;

/// <summary>
/// Result of setting PDF visibility.
/// </summary>
internal record SetPdfVisibilityResult(bool Success, string Message, Guid? PdfId);
