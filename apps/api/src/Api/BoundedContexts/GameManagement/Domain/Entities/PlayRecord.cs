using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.GameManagement.Domain.Events;
using Api.BoundedContexts.GameManagement.Domain.ValueObjects;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Domain.Entities;
using Api.SharedKernel.Domain.Exceptions;

namespace Api.BoundedContexts.GameManagement.Domain.Entities;

/// <summary>
/// PlayRecord aggregate root representing a historical record of a board game play session.
/// Distinct from GameSession (real-time AI agent play state) - this is for historical logging.
/// </summary>
internal sealed class PlayRecord : AggregateRoot<Guid>
{
    // Game Association (Optional)
    public Guid? GameId { get; private set; }
    public string GameName { get; private set; }

    // Ownership & Permissions
    /// <summary>
    /// Chi ha creato la partita registrata. <c>null</c> quando il suo account è stato cancellato (#5369): la partita
    /// resta ai giocatori, e un <c>null</c> non è il creatore di nessuno.
    /// </summary>
    public Guid? CreatedByUserId { get; private set; }
    public PlayRecordVisibility Visibility { get; private set; }
    public Guid? GroupId { get; private set; }

    // Session Metadata
    public DateTime SessionDate { get; private set; }
    public DateTime? StartTime { get; private set; }
    public DateTime? EndTime { get; private set; }
    public TimeSpan? Duration { get; private set; }
    public PlayRecordStatus Status { get; private set; }
    public string? Notes { get; private set; }
    public string? Location { get; private set; }

    // Share token (#2437-2, GameNightPlaylist pattern)
    public string? ShareToken { get; private set; }
    public bool IsShared { get; private set; }

    // Players & Scoring
    private readonly List<RecordPlayer> _players = new();
    public IReadOnlyList<RecordPlayer> Players => _players.AsReadOnly();

    // Photos (#2436 PR-B, ADR-067 — max 10 per record)
    private readonly List<PlayRecordPhoto> _photos = new();
    public IReadOnlyList<PlayRecordPhoto> Photos => _photos.AsReadOnly();

    // Scoring Configuration
    public SessionScoringConfig ScoringConfig { get; private set; }

    // Audit
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    /// <summary>Postgres xmin optimistic-concurrency token. Server-owned; the repository
    /// round-trips it for detached Update (ADR-060). #2436 PR-B / #2437-1.</summary>
    public uint Xmin { get; private set; }

    /// <summary>Repository-only: restore the xmin token after loading from persistence.</summary>
    internal void SetXmin(uint xmin) => Xmin = xmin;

    /// <summary>Generates a URL-safe share token for public read access (#2437-2, GameNightPlaylist pattern).</summary>
    public string GenerateShareToken()
    {
        ShareToken = Convert.ToBase64String(Guid.NewGuid().ToByteArray())
            .Replace("/", "_").Replace("+", "-").TrimEnd('=');
        IsShared = true;
        UpdatedAt = TimeProvider.System.GetUtcNow().UtcDateTime;
        return ShareToken;
    }

    /// <summary>Revokes the share token, disabling public access.</summary>
    public void RevokeShareToken()
    {
        ShareToken = null;
        IsShared = false;
        UpdatedAt = TimeProvider.System.GetUtcNow().UtcDateTime;
    }

    // Soft Delete (issue #2439 — mirrors GameBook.SoftDelete pattern)
    public bool IsDeleted { get; private set; }
    public DateTime? DeletedAt { get; private set; }

    /// <summary>
    /// Optional source domain event id used to dedupe at the DB level (issue #1938 / CF-2).
    /// When set, the UNIQUE partial index <c>UX_play_records_source_event_id</c> guards
    /// against duplicate inserts when the originating event handler is re-dispatched
    /// (rolled-back outer tx in #1535, MediatR transient retry, hand-replay).
    /// </summary>
    public Guid? SourceEventId { get; private set; }

    /// <summary>
    /// Private constructor for EF Core.
    /// </summary>
#pragma warning disable CS8618
    private PlayRecord() : base()
#pragma warning restore CS8618
    {
    }

    /// <summary>
    /// Creates a play record for a game in the catalog.
    /// </summary>
    public static PlayRecord CreateWithGame(
        Guid id,
        Guid gameId,
        string gameName,
        Guid userId,
        DateTime sessionDate,
        PlayRecordVisibility visibility,
        TimeProvider? timeProvider = null,
        Guid? groupId = null,
        SessionScoringConfig? scoringConfig = null,
        Guid? sourceEventId = null)
    {
        if (id == Guid.Empty)
            throw new ArgumentException("Id cannot be empty", nameof(id));

        if (gameId == Guid.Empty)
            throw new ArgumentException("GameId cannot be empty", nameof(gameId));

        if (string.IsNullOrWhiteSpace(gameName))
            throw new ValidationException("Game name cannot be empty");

        if (userId == Guid.Empty)
            throw new ArgumentException("UserId cannot be empty", nameof(userId));

        var provider = timeProvider ?? TimeProvider.System;
        var now = provider.GetUtcNow().UtcDateTime;

        if (sessionDate > now)
            throw new ValidationException("Session date cannot be in the future");

        if (visibility == PlayRecordVisibility.Group && groupId == null)
            throw new ValidationException("GroupId is required for group visibility");

        var record = new PlayRecord
        {
            Id = id,
            GameId = gameId,
            GameName = gameName.Trim(),
            CreatedByUserId = userId,
            Visibility = visibility,
            GroupId = groupId,
            SessionDate = sessionDate,
            Status = PlayRecordStatus.Planned,
            ScoringConfig = scoringConfig ?? SessionScoringConfig.CreateDefault(),
            CreatedAt = now,
            UpdatedAt = now,
            SourceEventId = sourceEventId
        };

        record.AddDomainEvent(new PlayRecordCreatedEvent(record.Id, userId, gameId, gameName));
        return record;
    }

    /// <summary>
    /// Creates a free-form play record for a game not in the catalog.
    /// </summary>
    public static PlayRecord CreateFreeForm(
        Guid id,
        string gameName,
        Guid userId,
        DateTime sessionDate,
        PlayRecordVisibility visibility,
        SessionScoringConfig scoringConfig,
        TimeProvider? timeProvider = null,
        Guid? groupId = null,
        Guid? sourceEventId = null)
    {
        if (id == Guid.Empty)
            throw new ArgumentException("Id cannot be empty", nameof(id));

        if (string.IsNullOrWhiteSpace(gameName))
            throw new ValidationException("Game name cannot be empty");

        if (userId == Guid.Empty)
            throw new ArgumentException("UserId cannot be empty", nameof(userId));

        var provider = timeProvider ?? TimeProvider.System;
        var now = provider.GetUtcNow().UtcDateTime;

        if (sessionDate > now)
            throw new ValidationException("Session date cannot be in the future");

        ArgumentNullException.ThrowIfNull(scoringConfig);

        if (visibility == PlayRecordVisibility.Group && groupId == null)
            throw new ValidationException("GroupId is required for group visibility");

        var record = new PlayRecord
        {
            Id = id,
            GameId = null,
            GameName = gameName.Trim(),
            CreatedByUserId = userId,
            Visibility = visibility,
            GroupId = groupId,
            SessionDate = sessionDate,
            Status = PlayRecordStatus.Planned,
            ScoringConfig = scoringConfig,
            CreatedAt = now,
            UpdatedAt = now,
            SourceEventId = sourceEventId
        };

        record.AddDomainEvent(new PlayRecordCreatedEvent(record.Id, userId, null, gameName));
        return record;
    }

    /// <summary>
    /// Ricostituisce una partita registrata letta dal database, così com'è (#4552). Giocatori, punteggi e foto si
    /// ripristinano dopo, con <see cref="RestorePlayer"/>, <see cref="RestoreScore"/> e <see cref="RestorePhoto"/>.
    /// </summary>
    /// <remarks>
    /// Solo per il repository. <see cref="CreateWithGame"/> e <see cref="CreateFreeForm"/> sono le factory di una
    /// partita nuova: sollevano <see cref="PlayRecordCreatedEvent"/>, datano ad "adesso" e rifiutano una data futura.
    /// Usate per ricostruire una riga, l'evento di creazione ripartiva al primo salvataggio successivo a ogni
    /// lettura. Nessuna validazione e nessun evento: la riga è già stata scritta.
    /// </remarks>
    internal static PlayRecord Reconstitute(
        Guid id,
        Guid? gameId,
        string gameName,
        Guid? createdByUserId,
        PlayRecordVisibility visibility,
        Guid? groupId,
        DateTime sessionDate,
        DateTime? startTime,
        DateTime? endTime,
        TimeSpan? duration,
        PlayRecordStatus status,
        string? notes,
        string? location,
        SessionScoringConfig scoringConfig,
        DateTime createdAt,
        DateTime updatedAt,
        bool isDeleted,
        DateTime? deletedAt,
        Guid? sourceEventId,
        string? shareToken,
        bool isShared,
        uint xmin) => new()
        {
            Id = id,
            GameId = gameId,
            GameName = gameName,
            CreatedByUserId = createdByUserId,
            Visibility = visibility,
            GroupId = groupId,
            SessionDate = sessionDate,
            StartTime = startTime,
            EndTime = endTime,
            Duration = duration,
            Status = status,
            Notes = notes,
            Location = location,
            ScoringConfig = scoringConfig,
            CreatedAt = createdAt,
            UpdatedAt = updatedAt,
            IsDeleted = isDeleted,
            DeletedAt = deletedAt,
            SourceEventId = sourceEventId,
            ShareToken = shareToken,
            IsShared = isShared,
            Xmin = xmin,
        };

    /// <summary>
    /// Adds a player to the play record.
    /// Can be a registered user or an external guest.
    /// </summary>
    public void AddPlayer(Guid? userId, string displayName, TimeProvider? timeProvider = null)
    {
        if (string.IsNullOrWhiteSpace(displayName))
            throw new ValidationException("Player display name cannot be empty");

        // Check for duplicate registered user
        if (userId.HasValue && _players.Any(p => p.UserId == userId))
            throw new DomainException($"User {userId} is already a player in this record");

        // Check for duplicate display name (case-insensitive)
        var normalizedName = displayName.Trim().ToLowerInvariant();
        if (_players.Any(p => string.Equals(p.DisplayName.ToLowerInvariant(), normalizedName, StringComparison.Ordinal)))
            throw new DomainException($"Player with display name '{displayName}' already exists in this record");

        if (_players.Count >= 100)
            throw new DomainException("Cannot add more than 100 players to a record");

        var player = new RecordPlayer(
            Guid.NewGuid(),
            Id,
            userId,
            displayName);

        _players.Add(player);
        UpdatedAt = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;

        AddDomainEvent(new PlayerAddedToRecordEvent(Id, player.Id, userId, displayName));
    }

    /// <summary>
    /// Restores a player from persistence with its original ID.
    /// Used by the repository during domain reconstitution — does not raise domain events.
    /// </summary>
    internal void RestorePlayer(Guid playerId, Guid? userId, string displayName)
    {
        var player = new RecordPlayer(playerId, Id, userId, displayName);
        _players.Add(player);
    }

    /// <summary>
    /// Attaches an uploaded photo. Max 10 per record (#2436 PR-B, ADR-067). Raises a domain event.
    /// </summary>
    /// <remarks>Una foto nuova ha sempre chi l'ha caricata: l'autore <c>null</c> è solo di una foto riletta (#5515).</remarks>
    public void AddPhoto(
        Guid photoId, string blobUrl, string? thumbnailUrl, long fileSizeBytes,
        string sha256Hash, string? ocrText, double? ocrConfidence, string? caption,
        Guid uploadedByUserId, TimeProvider? timeProvider = null)
    {
        if (uploadedByUserId == Guid.Empty)
            throw new ArgumentException("A new photo needs who uploaded it", nameof(uploadedByUserId));
        if (_photos.Count >= 10)
            throw new DomainException("Cannot attach more than 10 photos to a play record");

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var photo = new PlayRecordPhoto(photoId, Id, blobUrl, thumbnailUrl, fileSizeBytes,
            sha256Hash, ocrText, ocrConfidence, caption, uploadedByUserId, now);
        _photos.Add(photo);
        UpdatedAt = now;
        AddDomainEvent(new PlayRecordPhotoUploadedEvent(Id, photo.Id, uploadedByUserId));
    }

    /// <summary>
    /// Repository-only reconstitution from persistence (no domain event).
    /// </summary>
    /// <remarks><paramref name="uploadedByUserId"/> è <c>null</c> quando l'account di chi l'ha caricata non c'è più (#5515).</remarks>
    internal void RestorePhoto(
        Guid photoId, string blobUrl, string? thumbnailUrl, long fileSizeBytes,
        string sha256Hash, string? ocrText, double? ocrConfidence, string? caption,
        Guid? uploadedByUserId, DateTime uploadedAt)
    {
        _photos.Add(new PlayRecordPhoto(photoId, Id, blobUrl, thumbnailUrl, fileSizeBytes,
            sha256Hash, ocrText, ocrConfidence, caption, uploadedByUserId, uploadedAt));
    }

    /// <summary>
    /// Records a score for a player.
    /// </summary>
    public void RecordScore(Guid playerId, RecordScore score, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(score);

        var player = _players.FirstOrDefault(p => p.Id == playerId)
            ?? throw new DomainException($"Player {playerId} not found in record");

        // Validate dimension is in scoring config
        if (!ScoringConfig.HasDimension(score.Dimension))
            throw new ValidationException($"Scoring dimension '{score.Dimension}' is not enabled for this record");

        player.RecordScore(score);
        UpdatedAt = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;

        AddDomainEvent(new RecordScoreRecordedEvent(Id, playerId, score.Dimension, score.Value));
    }

    /// <summary>
    /// Repository-only: ripristina un punteggio salvato (#4552). A differenza di <see cref="RecordScore"/> non lo
    /// confronta con la configurazione dei punteggi, non tocca <see cref="UpdatedAt"/> e non solleva eventi: il
    /// punteggio non viene registrato adesso, è già stato registrato.
    /// </summary>
    internal void RestoreScore(Guid playerId, RecordScore score)
    {
        ArgumentNullException.ThrowIfNull(score);

        var player = _players.FirstOrDefault(p => p.Id == playerId)
            ?? throw new DomainException($"Player {playerId} not found in record");

        player.RecordScore(score);
    }

    /// <summary>
    /// Starts the play record (moves from Planned to InProgress).
    /// </summary>
    public void Start(TimeProvider? timeProvider = null)
    {
        if (Status != PlayRecordStatus.Planned)
            throw new ConflictException($"Cannot start record in {Status} status. Must be Planned.");

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        Status = PlayRecordStatus.InProgress;
        StartTime = now;
        UpdatedAt = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;

        AddDomainEvent(new PlayRecordStartedEvent(Id, StartTime.Value));
    }

    /// <summary>
    /// Completes the play record with optional manual duration.
    /// Duration is calculated from StartTime/EndTime if not provided.
    /// </summary>
    public void Complete(TimeSpan? manualDuration = null, TimeProvider? timeProvider = null)
    {
        if (Status == PlayRecordStatus.Completed)
            throw new ConflictException("Record is already completed");

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        Status = PlayRecordStatus.Completed;
        EndTime = now;

        // Calculate or use manual duration
        if (manualDuration.HasValue)
        {
            if (manualDuration.Value < TimeSpan.Zero)
                throw new ValidationException("Duration cannot be negative");

            if (manualDuration.Value > TimeSpan.FromDays(30))
                throw new ValidationException("Duration cannot exceed 30 days");

            Duration = manualDuration.Value;
        }
        else if (StartTime.HasValue)
        {
            Duration = EndTime.Value - StartTime.Value;
        }
        else
        {
            Duration = TimeSpan.Zero;
        }

        UpdatedAt = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;

        AddDomainEvent(new PlayRecordCompletedEvent(Id, Duration.Value));
    }

    /// <summary>
    /// Updates record details. Allowed even after completion for corrections.
    /// </summary>
    public void UpdateDetails(
        DateTime? sessionDate = null,
        string? notes = null,
        string? location = null,
        TimeProvider? timeProvider = null)
    {
        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;

        if (sessionDate.HasValue)
        {
            if (sessionDate.Value > now)
                throw new ValidationException("Session date cannot be in the future");

            SessionDate = sessionDate.Value;
        }

        if (notes != null)
            Notes = TrimWithin(notes, 2000, "Notes");

        if (location != null)
            Location = TrimWithin(location, 255, "Location");

        UpdatedAt = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;

        AddDomainEvent(new PlayRecordUpdatedEvent(Id));
    }

    /// <summary>
    /// Puts the editable details back as a stored version had them (#4843). <see cref="UpdateDetails"/> reads a
    /// <c>null</c> argument as «leave it alone», so it cannot bring a field back to «never set»: a restore through
    /// it kept the notes and the location written after the version. Here <c>null</c> is a value and clears the field.
    /// </summary>
    public void RestoreDetails(
        DateTime sessionDate,
        string? notes,
        string? location,
        TimeProvider? timeProvider = null)
    {
        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;

        if (sessionDate > now)
            throw new ValidationException("Session date cannot be in the future");

        SessionDate = sessionDate;
        Notes = notes == null ? null : TrimWithin(notes, 2000, "Notes");
        Location = location == null ? null : TrimWithin(location, 255, "Location");

        UpdatedAt = now;

        AddDomainEvent(new PlayRecordUpdatedEvent(Id));
    }

    private static string TrimWithin(string value, int maxLength, string field)
    {
        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
            throw new ValidationException($"{field} cannot exceed {maxLength} characters");

        return trimmed;
    }

    /// <summary>
    /// Archives the completed record.
    /// </summary>
    public void Archive(TimeProvider? timeProvider = null)
    {
        if (Status != PlayRecordStatus.Completed)
            throw new ConflictException("Only completed records can be archived");

        Status = PlayRecordStatus.Archived;
        UpdatedAt = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
    }

    /// <summary>
    /// Soft-deletes the record. Idempotent at the persistence layer because the
    /// EF query filter hides deleted rows (a second delete resolves to NotFound).
    /// </summary>
    public void SoftDelete(TimeProvider? timeProvider = null)
    {
        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        IsDeleted = true;
        DeletedAt = now;
        UpdatedAt = now;

        AddDomainEvent(new PlayRecordDeletedEvent(Id, CreatedByUserId));
    }

    /// <summary>
    /// Gets the number of players in the record.
    /// </summary>
    public int PlayerCount => _players.Count;

    /// <summary>
    /// Checks if the record has any players.
    /// </summary>
    public bool HasPlayers => _players.Count > 0;

    /// <summary>
    /// Gets player by ID.
    /// </summary>
    public RecordPlayer? GetPlayer(Guid playerId) =>
        _players.FirstOrDefault(p => p.Id == playerId);
}
