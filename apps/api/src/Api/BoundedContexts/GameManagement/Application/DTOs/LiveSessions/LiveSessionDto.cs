using System.Text.Json;

using Api.BoundedContexts.GameManagement.Domain.Enums;

namespace Api.BoundedContexts.GameManagement.Application.DTOs.LiveSessions;

/// <summary>
/// Full DTO for live game session details.
/// Issue #4749: CQRS queries for live sessions.
/// </summary>
internal record LiveSessionDto(
    Guid Id,
    string SessionCode,
    Guid? GameId,
    string GameName,
    string GameSlug,
    Guid? CreatedByUserId, // #5369: null quando l'account del creatore è stato cancellato
    LiveSessionStatus Status,
    PlayRecordVisibility Visibility,
    Guid? GroupId,
    DateTime CreatedAt,
    DateTime? StartedAt,
    DateTime? PausedAt,
    DateTime? CompletedAt,
    DateTime UpdatedAt,
    DateTime? LastSavedAt,
    int CurrentTurnIndex,
    Guid? CurrentTurnPlayerId,
    AgentSessionMode AgentMode,
    string? Notes,
    // #3025 L1: opaque live game-state. JsonElement (serializable) — the domain holds a JsonDocument.
    JsonElement? GameState,
    IReadOnlyList<LiveSessionPlayerDto> Players,
    IReadOnlyList<LiveSessionTeamDto> Teams,
    IReadOnlyList<LiveSessionRoundScoreDto> RoundScores,
    LiveSessionScoringConfigDto ScoringConfig,
    // #4780: a completed live game whose game night still holds its sitting in progress — «Termina partita» ran,
    // its best-effort follow-up on the night did not. The page says so and links the night, where «Completa
    // partita» closes the sitting. Filled only for a completed game (the only one the follow-up concerns).
    Guid? GameNightId = null,
    bool NightSittingStillOpen = false,
    // #5350: the private game the session is played on (#5315), never together with GameId. The session assistant
    // reads its rulebook through it.
    Guid? PrivateGameId = null
);

/// <summary>
/// Compact summary DTO for session list views.
/// </summary>
internal record LiveSessionSummaryDto(
    Guid Id,
    string SessionCode,
    string GameName,
    string GameSlug,
    LiveSessionStatus Status,
    int PlayerCount,
    int CurrentTurnIndex,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? LastSavedAt
);

/// <summary>
/// DTO for a player in a live session.
/// </summary>
/// <remarks>
/// #5368: <c>AwaitingConfirmation</c> — the seat was proposed to an account that has not answered: until then it is a
/// guest, <c>UserId</c> is null. Which account it was proposed to is not here: the creator chose it, nobody else at the
/// table needs it.
/// </remarks>
internal record LiveSessionPlayerDto(
    Guid Id,
    Guid? UserId,
    string DisplayName,
    string? AvatarUrl,
    PlayerColor Color,
    PlayerRole Role,
    Guid? TeamId,
    int TotalScore,
    int CurrentRank,
    DateTime JoinedAt,
    bool IsActive,
    bool AwaitingConfirmation = false
);

/// <summary>
/// DTO for a team in a live session.
/// </summary>
internal record LiveSessionTeamDto(
    Guid Id,
    string Name,
    string Color,
    IReadOnlyList<Guid> PlayerIds,
    int TeamScore,
    int CurrentRank
);

/// <summary>
/// DTO for a round score entry.
/// </summary>
internal record LiveSessionRoundScoreDto(
    Guid PlayerId,
    int Round,
    string Dimension,
    int Value,
    string? Unit,
    DateTime RecordedAt
);

/// <summary>
/// DTO for scoring configuration.
/// </summary>
internal record LiveSessionScoringConfigDto(
    IReadOnlyList<string> EnabledDimensions,
    IReadOnlyDictionary<string, string> DimensionUnits
);
