using System.Text.Json;
using Api.BoundedContexts.GameManagement.Domain.Events;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Domain.Entities;

namespace Api.BoundedContexts.GameManagement.Domain.Entities;

/// <summary>
/// Tracks the complete state of a game session, conforming to GameStateTemplate schema.
/// Supports snapshots for undo/history functionality and optimistic locking for concurrent updates.
/// </summary>
internal sealed class GameSessionState : AggregateRoot<Guid>
{
    /// <summary>Pre-restore backups are numbered from the restored turn plus this offset up.</summary>
    internal const int RestoreBackupTurnOffset = 1000;

    public Guid GameSessionId { get; private set; }
    public Guid TemplateId { get; private set; }
    public JsonDocument CurrentState { get; private set; }
    public int Version { get; private set; }
    public DateTime LastUpdatedAt { get; private set; }
    public string LastUpdatedBy { get; private set; }

    /// <summary>
    /// Concurrency token letto dalla riga (#3651, ADR-060). Distinto da <see cref="Version"/>, che
    /// è un contatore applicativo: questo è il token di sistema che il database aggiorna a ogni
    /// scrittura. L'aggregato lo trasporta perché <c>GameSessionStateRepository.UpdateAsync</c>
    /// stacca l'entità tracciata e riattacca un grafo <b>detached</b>: senza round-trip la WHERE
    /// conterrebbe <c>xmin = 0</c> e ogni scrittura fallirebbe (#3688).
    /// </summary>
    public uint Xmin { get; private set; }

    /// <summary>Carica il token letto. Chiamato solo dal mapper del repository.</summary>
    internal void SetXmin(uint xmin) => Xmin = xmin;

    private readonly List<GameStateSnapshot> _snapshots = new();
    public IReadOnlyList<GameStateSnapshot> Snapshots => _snapshots.AsReadOnly();

    /// <summary>
    /// Private constructor for EF Core.
    /// </summary>
#pragma warning disable CS8618
    private GameSessionState() : base()
#pragma warning restore CS8618
    {
    }

    /// <summary>
    /// Internal constructor for repository reconstruction from persistence.
    /// </summary>
    internal GameSessionState(
        Guid id,
        Guid gameSessionId,
        Guid templateId,
        JsonDocument currentState,
        int version,
        DateTime lastUpdatedAt,
        string lastUpdatedBy,
        List<GameStateSnapshot> snapshots) : base(id)
    {
        GameSessionId = gameSessionId;
        TemplateId = templateId;
        CurrentState = currentState;
        Version = version;
        LastUpdatedAt = lastUpdatedAt;
        LastUpdatedBy = lastUpdatedBy;
        _snapshots = snapshots;
    }

    /// <summary>
    /// Creates a new game session state initialized from template defaults.
    /// </summary>
    public static GameSessionState Create(
        Guid id,
        Guid gameSessionId,
        Guid templateId,
        JsonDocument initialState,
        string createdBy)
    {
        if (gameSessionId == Guid.Empty)
            throw new ArgumentException("GameSessionId cannot be empty", nameof(gameSessionId));

        if (templateId == Guid.Empty)
            throw new ArgumentException("TemplateId cannot be empty", nameof(templateId));

        ArgumentNullException.ThrowIfNull(initialState);

        if (string.IsNullOrWhiteSpace(createdBy))
            throw new ArgumentException("CreatedBy cannot be empty", nameof(createdBy));

        var state = new GameSessionState
        {
            Id = id,
            GameSessionId = gameSessionId,
            TemplateId = templateId,
            CurrentState = initialState,
            Version = 1,
            LastUpdatedAt = DateTime.UtcNow,
            LastUpdatedBy = createdBy.Trim()
        };

        state.AddDomainEvent(new GameStateInitializedEvent(id, gameSessionId, templateId));

        return state;
    }

    /// <summary>
    /// Updates the current state with new data (supports JSON Patch or full replacement).
    /// Increments version for optimistic locking.
    /// </summary>
    public void UpdateState(JsonDocument newState, string updatedBy)
    {
        ArgumentNullException.ThrowIfNull(newState);

        if (string.IsNullOrWhiteSpace(updatedBy))
            throw new ArgumentException("UpdatedBy cannot be empty", nameof(updatedBy));

        CurrentState = newState;
        Version++;
        LastUpdatedAt = DateTime.UtcNow;
        LastUpdatedBy = updatedBy.Trim();

        AddDomainEvent(new GameStateUpdatedEvent(Id, GameSessionId, Version, DateTime.UtcNow));
    }

    /// <summary>
    /// Creates a snapshot of the current state for undo/history functionality.
    /// </summary>
    public GameStateSnapshot CreateSnapshot(int turnNumber, string description, string createdBy)
    {
        if (turnNumber < 0)
            throw new ArgumentException("Turn number cannot be negative", nameof(turnNumber));

        if (string.IsNullOrWhiteSpace(createdBy))
            throw new ArgumentException("CreatedBy cannot be empty", nameof(createdBy));

        // Check for duplicate turn numbers.
        // #5254: a conflict with the current state (409, #2568), not InvalidOperationException, which
        // the middleware sends to the fallback as a 500.
        if (_snapshots.Any(s => s.TurnNumber == turnNumber))
            throw new ConflictException($"Snapshot for turn {turnNumber} already exists");

        var snapshot = GameStateSnapshot.Create(
            id: Guid.NewGuid(),
            sessionStateId: Id,
            state: CurrentState,
            turnNumber: turnNumber,
            description: description ?? $"Snapshot at turn {turnNumber}",
            createdBy: createdBy
        );

        _snapshots.Add(snapshot);

        AddDomainEvent(new GameStateSnapshotCreatedEvent(Id, snapshot.Id, turnNumber));

        return snapshot;
    }

    /// <summary>
    /// Restores state from a snapshot and creates a new snapshot of the current state before restoring.
    /// </summary>
    public void RestoreFromSnapshot(Guid snapshotId, string restoredBy)
    {
        if (string.IsNullOrWhiteSpace(restoredBy))
            throw new ArgumentException("RestoredBy cannot be empty", nameof(restoredBy));

        var snapshot = _snapshots.FirstOrDefault(s => s.Id == snapshotId);
        if (snapshot == null)
            throw new NotFoundException("GameStateSnapshot", snapshotId.ToString());

        // Create backup snapshot before restoring.
        // #5258: backups live from TurnNumber + 1000 up, apart from the game turns, on the first free
        // turn: always + 1000 made a second restore of the same snapshot a duplicate (409).
        var backupTurn = snapshot.TurnNumber + RestoreBackupTurnOffset;
        while (_snapshots.Exists(s => s.TurnNumber == backupTurn))
        {
            backupTurn++;
        }

        CreateSnapshot(
            turnNumber: backupTurn,
            description: $"Pre-restore backup from turn {snapshot.TurnNumber}",
            createdBy: restoredBy
        );

        // Restore state
        CurrentState = snapshot.State;
        Version++;
        LastUpdatedAt = DateTime.UtcNow;
        LastUpdatedBy = restoredBy.Trim();

        AddDomainEvent(new GameStateRestoredEvent(Id, snapshotId, snapshot.TurnNumber));
    }

    /// <summary>
    /// The turn the current state is at: its <c>"turn"</c> property when that is a non-negative integer,
    /// otherwise 1. #5258: one rule for ledger/confirm and apply-suggestion, which number their snapshots
    /// with it. A negative turn falls back too: <see cref="CreateSnapshot"/> refuses it, and apply-suggestion,
    /// which always snapshots, would answer 400 for a state it used to accept.
    /// </summary>
    public int GetCurrentTurn()
    {
        var root = CurrentState.RootElement;
        return root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("turn", out var turn)
            && turn.ValueKind == JsonValueKind.Number
            && turn.TryGetInt32(out var value)
            && value >= 0
                ? value
                : 1;
    }

    /// <summary>
    /// Gets snapshot by turn number.
    /// </summary>
    public GameStateSnapshot? GetSnapshotByTurn(int turnNumber)
    {
        return _snapshots.FirstOrDefault(s => s.TurnNumber == turnNumber);
    }

    /// <summary>
    /// Gets the most recent snapshot.
    /// </summary>
    public GameStateSnapshot? GetLatestSnapshot()
    {
        return _snapshots.OrderByDescending(s => s.CreatedAt).FirstOrDefault();
    }

    /// <summary>
    /// Returns state as JSON string for serialization.
    /// </summary>
    public string GetStateAsString()
    {
        using var stream = new MemoryStream();
        using var writer = new Utf8JsonWriter(stream);
        CurrentState.WriteTo(writer);
        writer.Flush();
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }
}
