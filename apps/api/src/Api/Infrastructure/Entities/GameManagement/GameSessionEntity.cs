using Api.Infrastructure.Entities.SharedGameCatalog;
namespace Api.Infrastructure.Entities;

/// <summary>
/// EF Core entity for game session persistence.
/// Represents a play session of a board game.
/// </summary>
public class GameSessionEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>
    /// The catalog game (shared_games). Null for a session on a private game (#5315).
    /// </summary>
    public Guid? GameId { get; set; }

    /// <summary>
    /// The private game (private_games), mutually exclusive with <see cref="GameId"/> (#5315).
    /// </summary>
    public Guid? PrivateGameId { get; set; }

    /// <summary>
    /// The user who created this session. Used for session quota enforcement.
    /// Issue #3070: Added for session limits per user tier.
    /// Nullable for backwards compatibility with existing sessions.
    /// </summary>
    public Guid? CreatedByUserId { get; set; }

    public string Status { get; set; } = "Setup"; // Setup, InProgress, Completed, Abandoned
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAt { get; set; }
    public string? WinnerName { get; set; }
    public string? Notes { get; set; }

    // Players stored as JSON array (e.g., [{"PlayerName":"Alice","PlayerOrder":1,"Color":"Red"}])
    public string PlayersJson { get; set; } = "[]";

    // Navigation properties
    public SharedGameEntity? Game { get; set; }
    public UserEntity? CreatedByUser { get; set; }
}
