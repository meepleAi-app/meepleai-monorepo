namespace Api.BoundedContexts.GameManagement.Application.DTOs.LiveSessions;

/// <summary>
/// DTO representing a single diary entry in a live game session.
/// Issue #2570 SP3 T4. <c>AuthorId</c> is <c>null</c> when the author's account is gone (#5515).
/// </summary>
internal record DiaryEntryDto(
    Guid Id,
    Guid? AuthorId,
    DateTimeOffset CreatedAt,
    string Text
);
