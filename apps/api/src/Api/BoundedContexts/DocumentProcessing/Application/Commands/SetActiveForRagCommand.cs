using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.DocumentProcessing.Application.Commands;

/// <summary>
/// Command to toggle the IsActiveForRag flag on a PDF document.
/// Issue #5446: Deactivated docs remain in pgvector but excluded from search (applied by every search since #5289).
/// </summary>
/// <param name="PdfId">The PDF to change.</param>
/// <param name="IsActive">Whether the searches read it.</param>
/// <param name="CallerRole">The caller's role, from the session: a public catalog PDF, or an approved contribution, is
/// taken out of the search, or put back, only by an editor or above (#5289).</param>
internal record SetActiveForRagCommand(Guid PdfId, bool IsActive, string? CallerRole) : ICommand<SetActiveForRagResult>;

/// <summary>
/// Result of setting the RAG active flag.
/// </summary>
internal record SetActiveForRagResult(bool Success, string Message, Guid? PdfId);
