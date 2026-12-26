namespace Api.BoundedContexts.AgentMemory.Infrastructure.Entities;

/// <summary>
/// Infrastructure entity for GroupMemory aggregate.
/// Maps domain GroupMemory to database table for play group memory persistence.
/// </summary>
public class GroupMemoryEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>
    /// Chi ha creato il gruppo. <c>null</c> quando il suo account non c'è più (#5515): il gruppo resta ai membri.
    /// </summary>
    public Guid? CreatorId { get; set; }
    public string? MembersJson { get; set; }  // JSONB
    public string? PreferencesJson { get; set; }  // JSONB
    public string? StatsJson { get; set; }  // JSONB
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }

    /// <summary>
    /// Last domain event id processed against this aggregate (issue #1939 / CF-3).
    /// </summary>
    public Guid? LastProcessedEventId { get; set; }

    /// <summary>JSONB array of the session ids already counted (#4839, option C); null on rows older than the column.</summary>
    public string? ProcessedSessionIdsJson { get; set; }
}
