namespace Api.BoundedContexts.UserLibrary.Domain.Repositories;

/// <summary>
/// The processing states in which a PDF has left the pipeline without failing. The library counts
/// the PDFs still in the pipeline with it (<c>KbProcessingCount</c>). Whether a game has a KB is a
/// different question, answered by the index, not by this state: see
/// <c>LibraryKbIndex</c> (#5267).
/// </summary>
internal static class LibraryKbStates
{
    /// <summary>
    /// Finished processing states, lower-case. <c>ProcessingState</c> is stored as the enum
    /// member name (<c>Ready</c>); legacy rows carry <c>Indexed</c> or <c>completed</c>.
    /// </summary>
    private static readonly string[] FinishedLowerCase = ["ready", "indexed", "completed"];

    public static bool IsFinished(string? state) =>
        state is not null && FinishedLowerCase.Contains(state, StringComparer.OrdinalIgnoreCase);
}
