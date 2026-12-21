using MediatR;

namespace Api.BoundedContexts.SessionTracking.Application.Queries;

/// <summary>
/// DTO for a vision snapshot.
/// </summary>
internal record VisionSnapshotDto(
    Guid Id,
    Guid SessionId,
    int TurnNumber,
    string? Caption,
    bool HasGameState,
    DateTime CreatedAt,
    List<VisionSnapshotImageDto> Images);

/// <summary>
/// DTO for a vision snapshot image.
/// </summary>
internal record VisionSnapshotImageDto(
    Guid Id,
    string? DownloadUrl,
    string MediaType,
    int Width,
    int Height,
    int OrderIndex);

/// <summary>
/// DTO for game state extraction result.
/// </summary>
internal record GameStateResult(
    Guid SnapshotId,
    string? GameStateJson,
    bool IsExtracted,
    DateTime SnapshotCreatedAt);

/// <summary>
/// Query to get all vision snapshots for a session.
/// <para>#5485: <c>RequestedBy</c> is the authenticated caller, taken from the principal by the endpoint; the handler
/// lets only the owner or a registered participant read.</para>
/// </summary>
internal record GetVisionSnapshotsQuery(Guid SessionId, Guid RequestedBy) : IRequest<List<VisionSnapshotDto>>;

/// <summary>
/// Query to get the latest extracted game state for a session.
/// <para>#5485: <c>RequestedBy</c> is the authenticated caller, taken from the principal by the endpoint; the handler
/// lets only the owner or a registered participant read.</para>
/// </summary>
internal record GetLatestGameStateQuery(Guid SessionId, Guid RequestedBy) : IRequest<GameStateResult?>;
