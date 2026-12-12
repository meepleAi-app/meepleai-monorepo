namespace Api.BoundedContexts.GameManagement.Application.DTOs;

/// <summary>
/// A game in the user's library that has at least one KB-linked rulebook (EntityLink Game→KbCard).
/// Used by the chat selection screen to show which games are ready for AI chat. <c>OverallKbStatus</c> is "ready" when
/// any rulebook is ready, else "processing" when any is pending or processing, else "failed".
/// </summary>
internal sealed record GameWithKbDto(
    Guid GameId,
    string Title,
    string? ImageUrl,
    string OverallKbStatus,
    IReadOnlyList<RulebookDto> Rulebooks);

/// <summary>
/// A single PDF rulebook linked to a game via EntityLink, with its KB status. #5288: <c>KbStatus</c> is "ready" when the
/// PDF's index is searchable, whatever its processing state; otherwise "pending", "processing", "failed" or "unknown",
/// from the state. A Ready PDF is "processing" while its index is being written, and "failed" with no index, an empty
/// one, a failed one or a legacy pending one. <c>IndexedAt</c> is the date of the index the answers read, for a ready
/// rulebook only.
/// </summary>
internal sealed record RulebookDto(
    Guid PdfDocumentId,
    string FileName,
    string KbStatus,
    DateTime? IndexedAt);
