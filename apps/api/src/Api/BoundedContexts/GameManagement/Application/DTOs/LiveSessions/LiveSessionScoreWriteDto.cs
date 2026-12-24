namespace Api.BoundedContexts.GameManagement.Application.DTOs.LiveSessions;

/// <summary>
/// The answer to a score write (#4728): the value written and the one it replaced.
/// </summary>
/// <remarks>
/// Writing a score replaces the cell (player, round, dimension), as ADR-089 wants, so whoever writes needs to
/// know what was there. <see cref="PreviousValue"/> is what the cell held when this write reached the session,
/// and <c>null</c> when the cell was empty. A cell that held 0 answers 0: it was written.
/// </remarks>
internal sealed record LiveSessionScoreWriteDto(int Value, int? PreviousValue);
