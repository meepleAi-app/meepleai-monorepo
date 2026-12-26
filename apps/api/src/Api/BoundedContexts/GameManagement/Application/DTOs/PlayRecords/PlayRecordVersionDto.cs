namespace Api.BoundedContexts.GameManagement.Application.DTOs.PlayRecords;

/// <summary>
/// DTO representing a single version snapshot of a PlayRecord's editable details.
/// Returned by GET /play-records/{id}/versions (creator-only, last 5 DESC).
/// Issue #2437-3: version history + restore.
/// <c>CreatedByUserId</c> is <c>null</c> when the account of who made the change is gone (#5515).
/// </summary>
public record PlayRecordVersionDto(
    int VersionNumber,
    DateTime SessionDate,
    string? Notes,
    string? Location,
    DateTime CreatedAt,
    Guid? CreatedByUserId);
