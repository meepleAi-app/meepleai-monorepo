using System.Security.Cryptography;
using System.Text.Json;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.GameManagement.Domain.Events;
using Api.BoundedContexts.GameManagement.Domain.Exceptions;
using Api.BoundedContexts.GameManagement.Domain.Models;
using Api.BoundedContexts.GameManagement.Domain.ValueObjects;
using Api.SharedKernel.Domain.Entities;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Domain.Exceptions;

namespace Api.BoundedContexts.GameManagement.Domain.Entities;

/// <summary>
/// Aggregate root representing a live board game session with real-time tracking.
/// Manages player participation, scoring, turn management, and session lifecycle.
/// </summary>
internal sealed class LiveGameSession : AggregateRoot<Guid>
{
    private const int SessionCodeLength = 6;
    private const int MaxGameNameLength = 255;
    private const int MaxNotesLength = 2000;
    private const int MaxPlayers = 20;
    private const int MaxTeams = 10;
    private const int MaxTurns = 9999;

    private readonly List<LiveSessionPlayer> _players = new();
    private readonly List<LiveSessionTeam> _teams = new();
    private readonly List<Guid> _turnOrder = new();
    private readonly List<RoundScore> _roundScores = new();
    private readonly List<TurnRecord> _turnRecords = new();
    private readonly List<RuleDisputeEntry> _disputes = new();
    private readonly List<DiaryEntry> _diaryEntries = new();
    private SetupChecklistData? _setupChecklist;

#pragma warning disable CS8618
    private LiveGameSession() : base()
#pragma warning restore CS8618
    {
    }

    // === Properties ===

    public string SessionCode { get; private set; }
    public Guid? GameId { get; private set; }

    /// <summary>
    /// Il gioco privato della partita (#5315), esclusivo con <see cref="GameId"/>: un id di
    /// <c>private_games</c> non va mai in <c>GameId</c>, che punta a <c>shared_games</c>.
    /// Nessuno dei due: la partita a nome libero.
    /// </summary>
    public Guid? PrivateGameId { get; private set; }

    public string GameName { get; private set; }
    public Guid? ToolkitId { get; private set; }
    /// <summary>
    /// Chi ha creato la partita. <c>null</c> quando il suo account è stato cancellato (#5369): la partita resta ai
    /// giocatori, e un <c>null</c> non è il creatore di nessuno.
    /// </summary>
    public Guid? CreatedByUserId { get; private set; }
    public PlayRecordVisibility Visibility { get; private set; }
    public Guid? GroupId { get; private set; }
    public LiveSessionStatus Status { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? StartedAt { get; private set; }
    public DateTime? PausedAt { get; private set; }
    public DateTime? CompletedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    public DateTime? LastSavedAt { get; private set; }
    public int CurrentTurnIndex { get; private set; }
    public int CurrentPhaseIndex { get; private set; }
    public string[] PhaseNames { get; private set; } = Array.Empty<string>();
    public SnapshotTriggerConfig? SnapshotTriggerConfig { get; private set; }
    public DateTime? LastSnapshotTimestamp { get; private set; }
    public SessionScoringConfig ScoringConfig { get; private set; }
    public JsonDocument? GameState { get; private set; }
    public string? Notes { get; private set; }
    public AgentSessionMode AgentMode { get; private set; }
    public TurnAdvancePolicy TurnAdvancePolicy { get; private set; }
    /// <summary>
    /// Id of the SessionTracking.Session companion created at-creation (Saga, ADR-083 SP0).
    /// Non-null for new sessions created with a catalog GameId; null for legacy rows and
    /// free-form sessions without a GameId (backfill tracked as OQ#5 follow-up).
    /// This is the real cross-BC correlation bridge (replaces the dead-code ChatSessionId).
    /// </summary>
    public Guid? TrackingSessionId { get; private set; }

    /// <summary>
    /// Id of the GameManagement <c>GameSession</c> aggregate correlated at session-start
    /// (Direzione A, ADR-083, Issue #2587 Slice 1).
    /// Non-null for sessions that were started with a catalog <see cref="GameId"/>; null for
    /// free-form sessions (no <c>GameId</c>) and sessions started before Slice 1 was deployed
    /// (lazy back-fill tracked separately).
    /// This link is the quota/lifecycle/history bridge: the <c>GameSession</c> owns
    /// the per-user quota counter and the public play-history visible in
    /// <c>UserLibrary</c>.
    /// </summary>
    public Guid? CorrelatedGameSessionId { get; private set; }

    public uint Xmin { get; private set; }

    // === Read-only collections ===

    public IReadOnlyList<LiveSessionPlayer> Players => _players.AsReadOnly();
    public IReadOnlyList<LiveSessionTeam> Teams => _teams.AsReadOnly();
    public IReadOnlyList<Guid> TurnOrder => _turnOrder.AsReadOnly();
    public IReadOnlyList<RoundScore> RoundScores => _roundScores.AsReadOnly();
    public IReadOnlyList<TurnRecord> TurnRecords => _turnRecords.AsReadOnly();
    public IReadOnlyList<RuleDisputeEntry> Disputes => _disputes.AsReadOnly();
    public IReadOnlyList<DiaryEntry> DiaryEntries => _diaryEntries.AsReadOnly();
    public SetupChecklistData? SetupChecklist => _setupChecklist;

    // === Computed Properties ===

    public int PlayerCount => _players.Count(p => p.IsActive);
    public bool HasPlayers => _players.Any(p => p.IsActive);
    public bool IsActive => Status is LiveSessionStatus.InProgress or LiveSessionStatus.Paused or LiveSessionStatus.Setup;
    public LiveSessionPlayer? Host => _players.FirstOrDefault(p => p.Role == PlayerRole.Host && p.IsActive);

    /// <summary>
    /// Returns true if <paramref name="userId"/> is authorized to act on this session as a participant:
    /// the session creator, OR an active linked player. Guest players (UserId == null) never match,
    /// and a removed/deactivated player (IsActive == false) loses access (#2561).
    /// Single source of truth for live-session participant authorization. Issue #2573.
    /// #5368: a seat proposed to an account that has not accepted yet does not match either: the proposal lives in
    /// <see cref="LiveSessionPlayer.ProposedUserId"/>, never in <see cref="LiveSessionPlayer.UserId"/>.
    /// </summary>
    public bool IsAuthorizedParticipant(Guid userId)
    {
        if (userId == Guid.Empty)
        {
            return false;
        }

        return CreatedByUserId == userId
            || _players.Any(p => p.IsActive && p.UserId == userId);
    }

    // === Factory Methods ===

    /// <summary>
    /// Creates a new live game session linked to a catalog game (<paramref name="gameId"/>), to a private
    /// game (<paramref name="privateGameId"/>, #5315), or to neither (a free-form session).
    /// </summary>
    public static LiveGameSession Create(
        Guid id,
        Guid createdByUserId,
        string gameName,
        TimeProvider? timeProvider = null,
        Guid? gameId = null,
        PlayRecordVisibility visibility = PlayRecordVisibility.Private,
        Guid? groupId = null,
        SessionScoringConfig? scoringConfig = null,
        AgentSessionMode agentMode = AgentSessionMode.None,
        TurnAdvancePolicy turnAdvancePolicy = TurnAdvancePolicy.Manual,
        Guid? trackingSessionId = null,
        Guid? correlatedGameSessionId = null,
        Guid? privateGameId = null)
    {
        if (id == Guid.Empty)
            throw new ValidationException("Session ID cannot be empty");

        if (createdByUserId == Guid.Empty)
            throw new ValidationException("Creator user ID cannot be empty");

        if (string.IsNullOrWhiteSpace(gameName))
            throw new ValidationException("Game name cannot be empty");

        var trimmedName = gameName.Trim();
        if (trimmedName.Length > MaxGameNameLength)
            throw new ValidationException($"Game name cannot exceed {MaxGameNameLength} characters");

        if (visibility == PlayRecordVisibility.Group && groupId == null)
            throw new ValidationException("Group ID is required for group visibility");

        // #5315: un gioco del catalogo o un gioco privato, non entrambi; nessuno dei due è la partita a nome libero.
        if (gameId.HasValue && privateGameId.HasValue)
            throw new ValidationException("A session is played on a catalog game or on a private game, not both");

        if (privateGameId == Guid.Empty)
            throw new ValidationException("Private game ID cannot be empty");

        var provider = timeProvider ?? TimeProvider.System;
        var now = provider.GetUtcNow().UtcDateTime;

        var session = new LiveGameSession
        {
            Id = id,
            SessionCode = GenerateSessionCode(),
            GameId = gameId,
            PrivateGameId = privateGameId,
            GameName = trimmedName,
            CreatedByUserId = createdByUserId,
            Visibility = visibility,
            GroupId = groupId,
            Status = LiveSessionStatus.Created,
            CreatedAt = now,
            UpdatedAt = now,
            CurrentTurnIndex = 0,
            ScoringConfig = scoringConfig ?? SessionScoringConfig.CreateDefault(),
            AgentMode = agentMode,
            TurnAdvancePolicy = turnAdvancePolicy,
            TrackingSessionId = trackingSessionId,
            CorrelatedGameSessionId = correlatedGameSessionId
        };

        session.AddDomainEvent(new LiveSessionCreatedEvent(id, createdByUserId, trimmedName, gameId));

        return session;
    }

    /// <summary>
    /// Reconstitutes a <see cref="LiveGameSession"/> from persistence without raising
    /// domain events. Used by <see cref="Infrastructure.Persistence.LiveSessionRepository"/>
    /// to materialise an aggregate from the database. NOT for application-level callers —
    /// use <see cref="Create"/> for new sessions.
    /// </summary>
    internal static LiveGameSession Reconstitute(
        Guid id,
        string sessionCode,
        Guid? gameId,
        string gameName,
        Guid? toolkitId,
        Guid? createdByUserId,
        PlayRecordVisibility visibility,
        Guid? groupId,
        LiveSessionStatus status,
        DateTime createdAt,
        DateTime? startedAt,
        DateTime? pausedAt,
        DateTime? completedAt,
        DateTime updatedAt,
        DateTime? lastSavedAt,
        int currentTurnIndex,
        int currentPhaseIndex,
        string[] phaseNames,
        SnapshotTriggerConfig? snapshotTriggerConfig,
        DateTime? lastSnapshotTimestamp,
        SessionScoringConfig scoringConfig,
        JsonDocument? gameState,
        string? notes,
        AgentSessionMode agentMode,
        TurnAdvancePolicy turnAdvancePolicy,
        Guid? trackingSessionId,
        uint xmin,
        IEnumerable<LiveSessionPlayer> players,
        IEnumerable<LiveSessionTeam> teams,
        IEnumerable<Guid> turnOrder,
        IEnumerable<RoundScore> roundScores,
        IEnumerable<TurnRecord> turnRecords,
        IEnumerable<RuleDisputeEntry> disputes,
        IEnumerable<DiaryEntry> diaryEntries,
        SetupChecklistData? setupChecklist,
        Guid? correlatedGameSessionId = null,
        Guid? privateGameId = null)
    {
        var session = new LiveGameSession
        {
            Id = id,
            SessionCode = sessionCode,
            GameId = gameId,
            PrivateGameId = privateGameId,
            GameName = gameName,
            ToolkitId = toolkitId,
            CreatedByUserId = createdByUserId,
            Visibility = visibility,
            GroupId = groupId,
            Status = status,
            CreatedAt = createdAt,
            StartedAt = startedAt,
            PausedAt = pausedAt,
            CompletedAt = completedAt,
            UpdatedAt = updatedAt,
            LastSavedAt = lastSavedAt,
            CurrentTurnIndex = currentTurnIndex,
            CurrentPhaseIndex = currentPhaseIndex,
            PhaseNames = phaseNames ?? Array.Empty<string>(),
            SnapshotTriggerConfig = snapshotTriggerConfig,
            LastSnapshotTimestamp = lastSnapshotTimestamp,
            ScoringConfig = scoringConfig,
            GameState = gameState,
            Notes = notes,
            AgentMode = agentMode,
            TurnAdvancePolicy = turnAdvancePolicy,
            TrackingSessionId = trackingSessionId,
            CorrelatedGameSessionId = correlatedGameSessionId,
            Xmin = xmin
        };

        if (setupChecklist != null)
        {
            session.SetSetupChecklist(setupChecklist);
        }

        session._players.AddRange(players);
        session._teams.AddRange(teams);
        session._turnOrder.AddRange(turnOrder);
        session._roundScores.AddRange(roundScores);
        session._turnRecords.AddRange(turnRecords);
        session._disputes.AddRange(disputes);
        session._diaryEntries.AddRange(diaryEntries);

        // Critical: Reconstitute MUST NOT raise events (we are not creating anything new).
        session.ClearDomainEvents();

        return session;
    }

    // === Player Management ===

    /// <summary>
    /// Adds a player to the session. The first player is automatically assigned Host role.
    /// <para>
    /// #5447: <paramref name="linkedByTheAccount"/> says that whoever asks is the owner of <paramref name="userId"/>, so
    /// the seat carries the account's consent (<see cref="LiveSessionPlayer.ConsentedAt"/>). Without it a linked seat is
    /// a relation somebody else wrote: the internal senders that seat others on their behalf (the start of a night).
    /// </para>
    /// </summary>
    public LiveSessionPlayer AddPlayer(
        Guid? userId,
        string displayName,
        PlayerColor color,
        TimeProvider? timeProvider = null,
        PlayerRole? role = null,
        string? avatarUrl = null,
        bool linkedByTheAccount = false)
    {
        if (linkedByTheAccount && userId is null)
            throw new ValidationException("A guest seat has no account to link itself");

        if (Status == LiveSessionStatus.Completed)
            throw StatusConflict("Cannot add players to a completed session");

        if (_players.Count(p => p.IsActive) >= MaxPlayers)
            throw new DomainException($"Cannot add more than {MaxPlayers} players to a session");

        if (userId.HasValue && _players.Any(p => p.IsActive && (p.UserId == userId || p.ProposedUserId == userId)))
            throw new DomainException($"User {userId} is already an active player in this session");

        var normalizedName = displayName.Trim().ToLowerInvariant();
        if (_players.Any(p => p.IsActive && string.Equals(p.DisplayName.Trim().ToLowerInvariant(), normalizedName, StringComparison.Ordinal)))
            throw new DomainException($"Player with display name '{displayName}' already exists in this session");

        if (_players.Any(p => p.IsActive && p.Color == color))
            throw new DomainException($"Color {color} is already taken by another player");

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var assignedRole = role ?? (!HasPlayers ? PlayerRole.Host : PlayerRole.Player);
        var playerId = Guid.NewGuid();

        var player = new LiveSessionPlayer(
            playerId,
            Id,
            userId,
            displayName,
            color,
            assignedRole,
            now,
            avatarUrl);

        if (linkedByTheAccount)
            player.RecordOwnLink(now);

        _players.Add(player);
        _turnOrder.Add(playerId);
        UpdatedAt = now;

        AddDomainEvent(new LiveSessionPlayerAddedEvent(Id, playerId, userId, displayName, assignedRole));

        return player;
    }

    // === Seat proposals (#5368) ===

    /// <summary>
    /// #5368: il codice del 409 di una proposta rifatta a chi l'ha già rifiutata nella stessa partita. Ogni proposta è
    /// una notifica: senza questo, il rifiuto non fermava nulla.
    /// </summary>
    public const string SeatProposalDeclinedErrorCode = "seat_proposal_declined";

    /// <summary>
    /// The 409 code for a write that names a value the score cell no longer holds: an undo after someone
    /// wrote the cell again (#4728), a proposal confirmed on a cell that changed (#4277).
    /// </summary>
    public const string ScoreChangedErrorCode = "score_changed";

    /// <summary>
    /// #5368: aggiunge un posto da ospite, col solo <paramref name="displayName"/>, e lo propone all'account
    /// <paramref name="proposedUserId"/>. Finché l'account non accetta il posto non è suo: <see cref="LiveSessionPlayer.UserId"/>
    /// resta <c>null</c>, quindi niente accesso, niente <c>PlayRecord</c> alla chiusura, niente partecipante del
    /// tracciamento e niente nome del profilo. Chi crea la partita collega sé stesso con <see cref="AddPlayer"/>, senza
    /// proposta.
    /// </summary>
    public LiveSessionPlayer AddProposedPlayer(
        Guid proposedUserId,
        string displayName,
        PlayerColor color,
        TimeProvider? timeProvider = null,
        PlayerRole? role = null,
        string? avatarUrl = null)
    {
        if (proposedUserId == Guid.Empty)
            throw new ValidationException("Proposed user ID cannot be empty");

        if (CreatedByUserId == proposedUserId)
            throw new DomainException("The creator of the session takes a seat without a proposal");

        if (_players.Any(p => p.IsActive && (p.UserId == proposedUserId || p.ProposedUserId == proposedUserId)))
            throw new DomainException($"User {proposedUserId} is already an active player in this session");

        // Ogni posto, anche quelli tolti dal tavolo: togliere il posto rifiutato non cancella il rifiuto.
        if (_players.Any(p => p.DeclinedByUserId == proposedUserId))
            throw new ConflictException(
                SeatProposalDeclinedErrorCode, "This account already declined a seat in this session");

        var player = AddPlayer(null, displayName, color, timeProvider, role, avatarUrl);
        player.Propose(proposedUserId, UpdatedAt);

        AddDomainEvent(new LiveSessionSeatProposedEvent(Id, player.Id, proposedUserId, CreatedByUserId, GameName));

        return player;
    }

    /// <summary>
    /// #5368: il posto attivo proposto a <paramref name="userId"/>, o <c>null</c>. Un account ha al più una proposta per
    /// partita (<see cref="AddProposedPlayer"/> lo rifiuta altrimenti).
    /// </summary>
    public LiveSessionPlayer? SeatProposedTo(Guid userId) =>
        userId == Guid.Empty ? null : _players.FirstOrDefault(p => p.IsActive && p.ProposedUserId == userId);

    /// <summary>
    /// #5368: <paramref name="userId"/> accetta il posto che gli è stato proposto. Il posto si collega al suo account e
    /// prende <paramref name="displayName"/>, il nome del profilo, che il chiamante ha già reso unico al tavolo. Una
    /// partita chiusa non si accetta più (409): la chiusura ha lasciato il posto da ospite.
    /// </summary>
    public LiveSessionPlayer AcceptSeatProposal(Guid userId, string displayName, TimeProvider? timeProvider = null)
    {
        if (Status == LiveSessionStatus.Completed)
            throw StatusConflict("Cannot accept a seat of a completed session");

        var player = SeatProposedTo(userId)
            ?? throw new NotFoundException("LiveSessionSeatProposal", Id.ToString());

        if (_players.Any(p => p.IsActive && p.UserId == userId))
            throw new ConflictException($"User {userId} is already seated in this session");

        var normalizedName = (displayName ?? string.Empty).Trim().ToLowerInvariant();
        if (_players.Any(p => p.IsActive && p.Id != player.Id
                && string.Equals(p.DisplayName.Trim().ToLowerInvariant(), normalizedName, StringComparison.Ordinal)))
            throw new DomainException($"Player with display name '{displayName}' already exists in this session");

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        player.AcceptProposal(displayName!, now);

        UpdatedAt = now;
        AddDomainEvent(new LiveSessionSeatLinkedEvent(Id, player.Id, userId, player.DisplayName));

        return player;
    }

    /// <summary>
    /// #5368: <paramref name="userId"/> rifiuta il posto che gli è stato proposto, che resta un ospite col suo nome. La
    /// partita ricorda il rifiuto: una nuova proposta alla stessa persona è un 409 (<see cref="SeatProposalDeclinedErrorCode"/>).
    /// Nessuna proposta per lui (già rifiutata, posto tolto, partita chiusa): 404.
    /// </summary>
    public LiveSessionPlayer DeclineSeatProposal(Guid userId, TimeProvider? timeProvider = null)
    {
        var player = SeatProposedTo(userId)
            ?? throw new NotFoundException("LiveSessionSeatProposal", Id.ToString());

        player.DeclineProposal();
        UpdatedAt = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;

        return player;
    }

    /// <summary>
    /// Removes a player from the session.
    /// </summary>
    public void RemovePlayer(Guid playerId, TimeProvider? timeProvider = null)
    {
        if (Status == LiveSessionStatus.Completed)
            throw StatusConflict("Cannot remove players from a completed session");

        var player = _players.FirstOrDefault(p => p.Id == playerId && p.IsActive)
            ?? throw new DomainException($"Active player {playerId} not found in this session");

        if (player.Role == PlayerRole.Host && _players.Count(p => p.IsActive) > 1)
            throw new ConflictException("Cannot remove the host while other players are active. Transfer host role first.");

        player.Deactivate();
        _turnOrder.Remove(playerId);

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        UpdatedAt = now;

        AddDomainEvent(new LiveSessionPlayerRemovedEvent(Id, playerId));
    }

    /// <summary>
    /// Sets the turn order for players.
    /// </summary>
    public void SetTurnOrder(List<Guid> playerIds, TimeProvider? timeProvider = null)
    {
        if (Status == LiveSessionStatus.Completed)
            throw StatusConflict("Cannot change turn order in a completed session");

        ArgumentNullException.ThrowIfNull(playerIds);

        var activePlayerIds = _players.Where(p => p.IsActive && p.Role != PlayerRole.Spectator)
            .Select(p => p.Id)
            .ToHashSet();

        foreach (var pid in playerIds)
        {
            if (!activePlayerIds.Contains(pid))
                throw new DomainException($"Player {pid} is not an active non-spectator player in this session");
        }

        _turnOrder.Clear();
        _turnOrder.AddRange(playerIds);

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        UpdatedAt = now;

        AddDomainEvent(new LiveSessionTurnOrderChangedEvent(Id, _turnOrder.AsReadOnly()));
    }

    // === Team Management ===

    /// <summary>
    /// Creates a new team in the session.
    /// </summary>
    public LiveSessionTeam CreateTeam(string name, string color, TimeProvider? timeProvider = null)
    {
        if (Status == LiveSessionStatus.Completed)
            throw StatusConflict("Cannot create teams in a completed session");

        if (_teams.Count >= MaxTeams)
            throw new DomainException($"Cannot create more than {MaxTeams} teams in a session");

        var normalizedName = name.Trim().ToLowerInvariant();
        if (_teams.Any(t => string.Equals(t.Name.Trim().ToLowerInvariant(), normalizedName, StringComparison.Ordinal)))
            throw new DomainException($"Team with name '{name}' already exists in this session");

        var teamId = Guid.NewGuid();
        var team = new LiveSessionTeam(teamId, Id, name, color);
        _teams.Add(team);

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        UpdatedAt = now;

        AddDomainEvent(new LiveSessionTeamCreatedEvent(Id, teamId, name.Trim()));

        return team;
    }

    /// <summary>
    /// Assigns a player to a team.
    /// </summary>
    public void AssignPlayerToTeam(Guid playerId, Guid teamId, TimeProvider? timeProvider = null)
    {
        if (Status == LiveSessionStatus.Completed)
            throw StatusConflict("Cannot assign players to teams in a completed session");

        var player = _players.FirstOrDefault(p => p.Id == playerId && p.IsActive)
            ?? throw new DomainException($"Active player {playerId} not found in this session");

        var team = _teams.FirstOrDefault(t => t.Id == teamId)
            ?? throw new DomainException($"Team {teamId} not found in this session");

        // Remove from old team if assigned
        if (player.TeamId.HasValue)
        {
            var oldTeam = _teams.FirstOrDefault(t => t.Id == player.TeamId.Value);
            oldTeam?.RemovePlayer(playerId);
        }

        team.AddPlayer(playerId);
        player.AssignToTeam(teamId);

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        UpdatedAt = now;

        AddDomainEvent(new LiveSessionPlayerAssignedToTeamEvent(Id, playerId, teamId));
    }

    // === Lifecycle Management ===

    /// <summary>
    /// The 409 for an action the current <see cref="Status"/> does not admit (#4844): a stable code in the
    /// body for the client to translate, the English sentence for the logs. The caller has already
    /// decided that the status is wrong; this only names why. <paramref name="codeWhenInProgress"/>
    /// matters only to the actions that reject a running game (start, resume).
    /// </summary>
    private ConflictException StatusConflict(
        string message,
        string codeWhenInProgress = LiveSessionConflictCodes.SessionAlreadyStarted)
        => new(LiveSessionConflictCodes.ForRejectedStatus(Status, codeWhenInProgress), message);

    /// <summary>
    /// Transitions the session to Setup status.
    /// </summary>
    public void MoveToSetup(TimeProvider? timeProvider = null)
    {
        if (Status != LiveSessionStatus.Created)
            throw StatusConflict($"Cannot move to Setup from {Status} status. Must be Created.");

        Status = LiveSessionStatus.Setup;
        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        UpdatedAt = now;
    }

    /// <summary>
    /// Starts the game session. Requires at least one active player.
    /// </summary>
    public void Start(TimeProvider? timeProvider = null)
    {
        if (Status != LiveSessionStatus.Setup && Status != LiveSessionStatus.Created)
            throw StatusConflict($"Cannot start session from {Status} status. Must be Created or Setup.");

        if (!HasPlayers)
            throw new ConflictException("Cannot start session without any active players");

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        Status = LiveSessionStatus.InProgress;
        StartedAt = now;
        CurrentTurnIndex = 1;
        UpdatedAt = now;

        AddDomainEvent(new LiveSessionStartedEvent(Id, now));
    }

    /// <summary>
    /// Pauses the session.
    /// </summary>
    public void Pause(TimeProvider? timeProvider = null)
    {
        if (Status != LiveSessionStatus.InProgress)
            throw StatusConflict($"Cannot pause session from {Status} status. Must be InProgress.");

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        Status = LiveSessionStatus.Paused;
        PausedAt = now;
        UpdatedAt = now;

        AddDomainEvent(new LiveSessionPausedEvent(Id, now));
    }

    /// <summary>
    /// Resumes a paused session.
    /// </summary>
    public void Resume(TimeProvider? timeProvider = null)
    {
        if (Status != LiveSessionStatus.Paused)
            throw StatusConflict(
                $"Cannot resume session from {Status} status. Must be Paused.",
                LiveSessionConflictCodes.SessionNotPaused);

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        Status = LiveSessionStatus.InProgress;
        PausedAt = null;
        UpdatedAt = now;

        AddDomainEvent(new LiveSessionResumedEvent(Id, now));
    }

    /// <summary>
    /// Completes the session.
    /// </summary>
    public void Complete(TimeProvider? timeProvider = null)
    {
        if (Status != LiveSessionStatus.InProgress && Status != LiveSessionStatus.Paused)
            throw StatusConflict($"Cannot complete session from {Status} status. Must be InProgress or Paused.");

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        Status = LiveSessionStatus.Completed;
        CompletedAt = now;
        UpdatedAt = now;

        // #5368: una proposta senza risposta cade con la chiusura, e il posto resta un ospite per sempre: il PlayRecord
        // qui sotto lo registra col solo nome, perché il suo UserId è null.
        foreach (var proposed in _players.Where(p => p.AwaitsConfirmation))
        {
            proposed.ClearProposal();
        }

        var playerSnapshots = _players
            .Where(p => p.IsActive && p.Role != PlayerRole.Spectator)
            .Select(p => new CompletedPlayerSnapshot(p.Id, p.UserId, p.DisplayName, p.TotalScore, p.CurrentRank))
            .ToList();

        var scoreSnapshots = _roundScores
            .Select(s => new CompletedScoreSnapshot(s.PlayerId, s.Dimension, s.Value, s.Unit))
            .ToList();

        AddDomainEvent(new LiveSessionCompletedEvent(
            Id, now, CurrentTurnIndex,
            GameId, GameName, CreatedByUserId, Visibility, GroupId,
            StartedAt ?? CreatedAt, StartedAt, Notes,
            playerSnapshots, scoreSnapshots));
    }

    /// <summary>
    /// Saves the session state. Updates LastSavedAt timestamp.
    /// </summary>
    public void Save(TimeProvider? timeProvider = null)
    {
        if (!IsActive)
            throw StatusConflict($"Cannot save session in {Status} status. Must be Setup, InProgress, or Paused.");

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        LastSavedAt = now;
        UpdatedAt = now;

        AddDomainEvent(new LiveSessionSavedEvent(Id, now));
    }

    // === Scoring ===

    /// <summary>
    /// Records a score for a player in a specific round and dimension. The cell is replaced, not added to.
    /// </summary>
    /// <returns>
    /// The value the cell held before this write, or <c>null</c> if it was empty (#4728). It is read on this
    /// aggregate, under the same match as the replacement, so it is the cell's value at the moment of the
    /// write; the save with <c>xmin</c> makes the two atomic.
    /// </returns>
    public int? RecordScore(
        Guid playerId,
        int round,
        string dimension,
        int value,
        TimeProvider? timeProvider = null,
        string? unit = null)
    {
        if (Status != LiveSessionStatus.InProgress && Status != LiveSessionStatus.Paused)
            throw StatusConflict($"Cannot record scores in {Status} status. Must be InProgress or Paused.");

        _ = _players.FirstOrDefault(p => p.Id == playerId && p.IsActive)
            ?? throw new DomainException($"Active player {playerId} not found in this session");

        if (!ScoringConfig.HasDimension(dimension))
            throw new DomainException($"Dimension '{dimension}' is not enabled in this session's scoring config");

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var score = new RoundScore(playerId, round, dimension, value, now, unit);

        // Replace existing score for same player/round/dimension
        bool IsThisCell(RoundScore s) => IsScoreCell(s, playerId, round, dimension);
        var previous = _roundScores.FirstOrDefault(IsThisCell);
        _roundScores.RemoveAll(IsThisCell);

        _roundScores.Add(score);
        RecalculatePlayerScores();
        UpdatedAt = now;

        AddDomainEvent(new LiveSessionScoreRecordedEvent(Id, playerId, round, dimension, value));
        return previous?.Value;
    }

    /// <summary>
    /// Undoes a write of a score cell (#4728): puts back <paramref name="previousValue"/>, or empties the cell
    /// when it is <c>null</c>, that is when the write had filled an empty cell.
    /// </summary>
    /// <param name="playerId">The player of the cell.</param>
    /// <param name="round">The round of the cell.</param>
    /// <param name="dimension">The dimension of the cell, matched ignoring case like <see cref="RecordScore"/>.</param>
    /// <param name="writtenValue">The value the undone write put in the cell.</param>
    /// <param name="previousValue">The value that write replaced, as <see cref="RecordScore"/> returned it.</param>
    /// <param name="timeProvider">The clock of the change; the system clock when absent.</param>
    /// <exception cref="ConflictException">
    /// <see cref="ScoreChangedErrorCode"/> when the cell no longer holds <paramref name="writtenValue"/>: someone
    /// wrote it, or undid it, after that write, and undoing now would erase their change. The check runs on this
    /// aggregate, and the save with <c>xmin</c> makes it atomic with the change.
    /// </exception>
    public void UndoScore(
        Guid playerId,
        int round,
        string dimension,
        int writtenValue,
        int? previousValue,
        TimeProvider? timeProvider = null)
    {
        if (Status != LiveSessionStatus.InProgress && Status != LiveSessionStatus.Paused)
            throw StatusConflict($"Cannot undo scores in {Status} status. Must be InProgress or Paused.");

        var cell = _roundScores.FirstOrDefault(s => IsScoreCell(s, playerId, round, dimension));
        if (cell is null || cell.Value != writtenValue)
        {
            var found = cell is null ? "an empty cell" : $"{cell.Value}";
            throw new ConflictException(
                ScoreChangedErrorCode,
                $"The score cell changed: expected {writtenValue}, found {found}.");
        }

        if (previousValue is { } value)
        {
            RecordScore(playerId, round, cell.Dimension, value, timeProvider, cell.Unit);
            return;
        }

        _roundScores.Remove(cell);
        RecalculatePlayerScores();
        UpdatedAt = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        AddDomainEvent(new LiveSessionScoreRemovedEvent(Id, playerId, round, cell.Dimension));
    }

    /// <summary>One cell of the score sheet: player, round and dimension, the dimension ignoring case.</summary>
    private static bool IsScoreCell(RoundScore score, Guid playerId, int round, string dimension) =>
        score.PlayerId == playerId &&
        score.Round == round &&
        string.Equals(score.Dimension, dimension, StringComparison.OrdinalIgnoreCase);

    // === Turn Management ===

    /// <summary>
    /// Advances to the next turn.
    /// </summary>
    public void AdvanceTurn(TimeProvider? timeProvider = null)
    {
        if (Status != LiveSessionStatus.InProgress)
            throw StatusConflict($"Cannot advance turn in {Status} status. Must be InProgress.");

        if (CurrentTurnIndex >= MaxTurns)
            throw new DomainException($"Cannot exceed {MaxTurns} turns");

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;

        // Record the ending of current turn
        var currentTurnRecord = _turnRecords.LastOrDefault();
        if (currentTurnRecord != null && !currentTurnRecord.IsCompleted)
        {
            var completedRecord = new TurnRecord(
                currentTurnRecord.TurnIndex,
                currentTurnRecord.PlayerId,
                currentTurnRecord.StartedAt,
                currentTurnRecord.PhaseIndex,
                currentTurnRecord.PhaseName,
                now);

            _turnRecords.Remove(currentTurnRecord);
            _turnRecords.Add(completedRecord);
        }

        CurrentTurnIndex++;
        CurrentPhaseIndex = 0; // Reset phase to start of new turn
        var nextPlayerId = GetCurrentTurnPlayerId();

        // Start new turn record with phase 0
        var phaseName = PhaseNames.Length > 0 ? PhaseNames[0] : null;
        _turnRecords.Add(new TurnRecord(CurrentTurnIndex, nextPlayerId, now, 0, phaseName));

        UpdatedAt = now;

        AddDomainEvent(new LiveSessionTurnAdvancedEvent(Id, CurrentTurnIndex, nextPlayerId));
    }

    /// <summary>
    /// Advances to the next phase within the current turn.
    /// If at the last phase, wraps to phase 0 (start of next turn cycle).
    /// </summary>
    public void AdvancePhase(TimeProvider? timeProvider = null)
    {
        if (Status != LiveSessionStatus.InProgress)
            throw StatusConflict($"Cannot advance phase in {Status} status. Must be InProgress.");

        if (PhaseNames.Length == 0)
            throw new DomainException("No phases configured for this session. Link a toolkit with turn phases first.");

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;

        if (CurrentPhaseIndex >= PhaseNames.Length - 1)
        {
            // Last phase reached - wrap to 0
            CurrentPhaseIndex = 0;
        }
        else
        {
            CurrentPhaseIndex++;
        }

        // Update the current turn record with phase info
        var currentTurnRecord = _turnRecords.LastOrDefault();
        if (currentTurnRecord != null && !currentTurnRecord.IsCompleted)
        {
            var updatedRecord = new TurnRecord(
                currentTurnRecord.TurnIndex,
                currentTurnRecord.PlayerId,
                currentTurnRecord.StartedAt,
                CurrentPhaseIndex,
                PhaseNames.Length > CurrentPhaseIndex ? PhaseNames[CurrentPhaseIndex] : null);

            _turnRecords.Remove(currentTurnRecord);
            _turnRecords.Add(updatedRecord);
        }

        UpdatedAt = now;

        AddDomainEvent(new LiveSessionPhaseAdvancedEvent(
            Id, CurrentTurnIndex, CurrentPhaseIndex,
            PhaseNames.Length > CurrentPhaseIndex ? PhaseNames[CurrentPhaseIndex] : null,
            PhaseNames.Length));
    }

    /// <summary>
    /// Sets the policy that controls how turns advance.
    /// </summary>
    public void SetTurnAdvancePolicy(TurnAdvancePolicy policy, TimeProvider? timeProvider = null)
    {
        if (Status == LiveSessionStatus.Completed)
            throw StatusConflict("Cannot change turn advance policy on a completed session");

        TurnAdvancePolicy = policy;
        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        UpdatedAt = now;
    }

    /// <summary>
    /// Configures phase names from a toolkit's turn template.
    /// </summary>
    public void ConfigurePhases(string[] phaseNames, TimeProvider? timeProvider = null)
    {
        if (Status == LiveSessionStatus.Completed)
            throw StatusConflict("Cannot configure phases on a completed session");

        ArgumentNullException.ThrowIfNull(phaseNames);

        PhaseNames = phaseNames.Select(p => p.Trim()).Where(p => p.Length > 0).ToArray();
        CurrentPhaseIndex = 0;

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        UpdatedAt = now;
    }

    /// <summary>
    /// Sets the snapshot trigger configuration for automatic snapshots.
    /// </summary>
    public void SetSnapshotTriggerConfig(SnapshotTriggerConfig config, TimeProvider? timeProvider = null)
    {
        if (Status == LiveSessionStatus.Completed)
            throw StatusConflict("Cannot change snapshot config on a completed session");

        ArgumentNullException.ThrowIfNull(config);

        SnapshotTriggerConfig = config;
        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        UpdatedAt = now;
    }

    /// <summary>
    /// Records the timestamp of the last snapshot for debounce purposes.
    /// </summary>
    public void RecordSnapshotTimestamp(DateTime timestamp)
    {
        LastSnapshotTimestamp = timestamp;
    }

    /// <summary>
    /// Gets the visible tool names for the current phase.
    /// Returns null if no phase-specific visibility is configured.
    /// </summary>
    public string? GetCurrentPhaseName() =>
        PhaseNames.Length > CurrentPhaseIndex ? PhaseNames[CurrentPhaseIndex] : null;

    // === Disputes ===

    /// <summary>
    /// Adds a rule dispute arbitration entry to the session log.
    /// Disputes are stored as JSONB and represent AI-resolved rule questions.
    /// </summary>
    public void AddDispute(RuleDisputeEntry dispute)
    {
        ArgumentNullException.ThrowIfNull(dispute);
        _disputes.Add(dispute);
    }

    // === Setup Checklist ===

    /// <summary>
    /// Sets the setup checklist for the session (initial assignment).
    /// </summary>
    public void SetSetupChecklist(SetupChecklistData checklist)
    {
        _setupChecklist = checklist ?? throw new ArgumentNullException(nameof(checklist));
    }

    /// <summary>
    /// Updates the setup checklist for the session.
    /// </summary>
    public void UpdateSetupChecklist(SetupChecklistData checklist)
    {
        _setupChecklist = checklist ?? throw new ArgumentNullException(nameof(checklist));
    }

    // === Diary ===

    /// <summary>
    /// Appends an immutable diary entry authored by the given user.
    /// Only rejects <see cref="LiveSessionStatus.Completed"/> sessions (Paused is allowed — AC-DIARY-3).
    /// </summary>
    public void AddDiaryEntry(Guid authorId, string text, TimeProvider? timeProvider = null)
    {
        if (Status == LiveSessionStatus.Completed)
            throw StatusConflict("Cannot add diary entries to a completed session");

        if (authorId == Guid.Empty)
            throw new ValidationException("Author ID cannot be empty");

        if (string.IsNullOrWhiteSpace(text))
            throw new ValidationException("Diary entry text cannot be empty");

        var now = new DateTimeOffset((timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime, TimeSpan.Zero);
        var entry = new DiaryEntry(Guid.NewGuid(), authorId, now, text.Trim());

        _diaryEntries.Add(entry);

        AddDomainEvent(new LiveSessionDiaryEntryAddedEvent(Id, entry.Id, entry.AuthorId, entry.Text, entry.CreatedAt));
    }

    // === State & Notes ===

    /// <summary>
    /// Updates the session notes.
    /// </summary>
    public void UpdateNotes(string? notes, TimeProvider? timeProvider = null)
    {
        if (Status == LiveSessionStatus.Completed)
            throw StatusConflict("Cannot update notes on a completed session");

        if (notes != null)
        {
            var trimmed = notes.Trim();
            if (trimmed.Length > MaxNotesLength)
                throw new ValidationException($"Notes cannot exceed {MaxNotesLength} characters");
            notes = trimmed;
        }

        Notes = notes;
        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        UpdatedAt = now;
    }

    /// <summary>
    /// Updates the game state (free-form JSON). The previous <see cref="JsonDocument"/>
    /// (if any) is disposed to release its <see cref="System.Buffers.ArrayPool{T}"/> rental;
    /// callers must not retain references to the prior value.
    /// </summary>
    public void UpdateGameState(JsonDocument? gameState, TimeProvider? timeProvider = null)
    {
        if (Status == LiveSessionStatus.Completed)
            throw StatusConflict("Cannot update game state on a completed session");

        // Dispose the prior JsonDocument before reassigning. JsonDocument owns pooled buffers
        // and only releases them on Dispose — repeated assignments without disposal cause
        // steady ArrayPool starvation visible as LOH growth (auto-save sweep × active sessions).
        GameState?.Dispose();
        GameState = gameState;
        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        UpdatedAt = now;
        // #3025 L1: stream the change. Carry the raw JSON string (copied now) — NOT the
        // JsonDocument, which this method disposes on the next call.
        AddDomainEvent(new LiveSessionGameStateEvent(Id, gameState?.RootElement.GetRawText()));
    }

    /// <summary>
    /// Links a toolkit to this session.
    /// </summary>
    public void LinkToolkit(Guid toolkitId, TimeProvider? timeProvider = null)
    {
        if (Status == LiveSessionStatus.Completed)
            throw StatusConflict("Cannot link toolkit to a completed session");

        if (toolkitId == Guid.Empty)
            throw new ValidationException("Toolkit ID cannot be empty");

        ToolkitId = toolkitId;
        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        UpdatedAt = now;
    }

    // === Companion ===

    /// <summary>
    /// Lazily assigns the SessionTracking companion id to a legacy live session
    /// that was created before SP0 (i.e. <see cref="TrackingSessionId"/> is <see langword="null"/>).
    /// <para>
    /// Idempotency semantics (explicit, by owner decision B):
    /// <list type="bullet">
    ///   <item>If <see cref="TrackingSessionId"/> is <see langword="null"/> → sets the property.</item>
    ///   <item>If <see cref="TrackingSessionId"/> equals <paramref name="companionId"/> → no-op (idempotent).</item>
    ///   <item>If <see cref="TrackingSessionId"/> is already set to a <em>different</em> value →
    ///         throws <see cref="InvalidOperationException"/> (programmer error: two conflicting companions).</item>
    /// </list>
    /// </para>
    /// Invoked exclusively by <c>EnsureCompanionCommandHandler</c> (ADR-083 SP5-c, Issue #2600).
    /// </summary>
    /// <param name="companionId">The id of the newly-created <c>SessionTracking.Session</c> companion.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="companionId"/> is <see cref="Guid.Empty"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when <see cref="TrackingSessionId"/> is already set to a different, non-empty value.
    /// </exception>
    public void SetTrackingSessionId(Guid companionId)
    {
        if (companionId == Guid.Empty)
            throw new ArgumentException("Companion id cannot be empty.", nameof(companionId));

        if (TrackingSessionId == companionId)
            return; // no-op — idempotent

        if (TrackingSessionId.HasValue)
            throw new InvalidOperationException(
                $"TrackingSessionId is already set to {TrackingSessionId.Value} on live session {Id}. " +
                $"Cannot overwrite with a different companion id {companionId}.");

        TrackingSessionId = companionId;
    }

    /// <summary>
    /// Associates the <c>GameManagement.GameSession</c> quota/lifecycle aggregate with this
    /// live session (Direzione A, ADR-083, Issue #2587 Slice 1).
    /// Called by <c>StartLiveSessionCommandHandler</c> immediately after creating the
    /// correlated <c>GameSession</c> during session start.
    /// <para>
    /// Idempotency semantics (mirror of <see cref="SetTrackingSessionId"/>):
    /// <list type="bullet">
    ///   <item>If <see cref="CorrelatedGameSessionId"/> is <see langword="null"/> → sets the property.</item>
    ///   <item>If <see cref="CorrelatedGameSessionId"/> equals <paramref name="companionId"/> → no-op (idempotent re-start guard).</item>
    ///   <item>If <see cref="CorrelatedGameSessionId"/> is already set to a <em>different</em> value →
    ///         throws <see cref="InvalidOperationException"/> (programmer error: two conflicting companions).</item>
    /// </list>
    /// </para>
    /// </summary>
    /// <param name="companionId">The id of the newly-created <c>GameManagement.GameSession</c> aggregate.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="companionId"/> is <see cref="Guid.Empty"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when <see cref="CorrelatedGameSessionId"/> is already set to a different, non-empty value.
    /// </exception>
    public void SetCorrelatedGameSessionId(Guid companionId)
    {
        if (companionId == Guid.Empty)
            throw new ArgumentException("Correlated GameSession id cannot be empty.", nameof(companionId));

        if (CorrelatedGameSessionId == companionId)
            return; // no-op — idempotent re-start guard

        if (CorrelatedGameSessionId.HasValue)
            throw new InvalidOperationException(
                $"CorrelatedGameSessionId is already set to {CorrelatedGameSessionId.Value} on live session {Id}. " +
                $"Cannot overwrite with a different companion id {companionId}.");

        CorrelatedGameSessionId = companionId;
    }

    // === Query Methods ===

    /// <summary>
    /// Gets a player by ID.
    /// </summary>
    public LiveSessionPlayer? GetPlayer(Guid playerId) =>
        _players.FirstOrDefault(p => p.Id == playerId);

    /// <summary>
    /// Gets the player whose turn it currently is.
    /// </summary>
    public Guid GetCurrentTurnPlayerId()
    {
        if (_turnOrder.Count == 0)
            return _players.FirstOrDefault(p => p.IsActive && p.Role != PlayerRole.Spectator)?.Id ?? Guid.Empty;

        var nonSpectators = _turnOrder.Where(pid =>
        {
            var p = _players.FirstOrDefault(pl => pl.Id == pid);
            return p != null && p.IsActive && p.Role != PlayerRole.Spectator;
        }).ToList();

        if (nonSpectators.Count == 0)
            return Guid.Empty;

        // #4112: `(CurrentTurnIndex - 1) % n` indicizzava FUORI RANGE prima dell'avvio.
        // `CurrentTurnIndex` vale 0 alla creazione e diventa 1 solo in `Start()`, mentre
        // `AddPlayer` appende già a `_turnOrder` — quindi l'uscita anticipata su
        // `_turnOrder.Count == 0` non scatta. In C# il `%` tiene il segno del dividendo, cioè
        // `(0 - 1) % n` è **-1** per ogni n > 1, e `nonSpectators[-1]` lancia.
        //
        // Con un solo giocatore `(0-1) % 1` fa 0, e tutto sembrava funzionare: ecco perché il
        // difetto è sopravvissuto fino a quando un flusso ha aggiunto il secondo giocatore
        // prima di avviare la sessione.
        //
        // Prima dell'avvio il «giocatore di turno» è il **primo** in ordine di turno. Un
        // modulo positivo (`((x % n) + n) % n`) sarebbe corretto come indice e sbagliato come
        // semantica: darebbe l'ultimo.
        if (CurrentTurnIndex <= 0)
            return nonSpectators[0];

        // Il modulo copre il caso opposto: `CurrentTurnIndex` può superare il numero di
        // giocatori (i turni avanzano, la lista no), e allora il giro riparte dal primo.
        var turnIndex = (CurrentTurnIndex - 1) % nonSpectators.Count;
        return nonSpectators[turnIndex];
    }

    /// <summary>
    /// Gets a team by ID.
    /// </summary>
    public LiveSessionTeam? GetTeam(Guid teamId) =>
        _teams.FirstOrDefault(t => t.Id == teamId);

    // === Private Helpers ===

    private static string GenerateSessionCode()
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // Excluded I/O/0/1 for readability
        Span<byte> bytes = stackalloc byte[SessionCodeLength];
        RandomNumberGenerator.Fill(bytes);

        var code = new char[SessionCodeLength];
        for (var i = 0; i < SessionCodeLength; i++)
            code[i] = chars[bytes[i] % chars.Length];

        return new string(code);
    }

    private void RecalculatePlayerScores()
    {
        var activePlayers = _players.Where(p => p.IsActive && p.Role != PlayerRole.Spectator).ToList();

        foreach (var player in activePlayers)
        {
            var totalScore = _roundScores
                .Where(s => s.PlayerId == player.Id)
                .Sum(s => s.Value);

            player.UpdateScore(totalScore, 0); // Rank calculated after all scores
        }

        // Calculate ranks (highest score = rank 1)
        var ranked = activePlayers
            .OrderByDescending(p => p.TotalScore)
            .ToList();

        for (var i = 0; i < ranked.Count; i++)
        {
            var rank = i + 1;
            // Handle ties: same score = same rank
            if (i > 0 && ranked[i].TotalScore == ranked[i - 1].TotalScore)
                rank = ranked[i - 1].CurrentRank;

            ranked[i].UpdateScore(ranked[i].TotalScore, rank);
        }
    }
}
