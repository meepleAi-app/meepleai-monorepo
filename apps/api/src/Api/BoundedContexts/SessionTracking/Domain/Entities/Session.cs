using System.ComponentModel.DataAnnotations;
using Api.BoundedContexts.SessionTracking.Domain.Enums;
using Api.BoundedContexts.SessionTracking.Domain.Services;
using Api.BoundedContexts.SessionTracking.Domain.ValueObjects;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Domain.Interfaces;

namespace Api.BoundedContexts.SessionTracking.Domain.Entities;

/// <summary>
/// Session aggregate root representing a collaborative game session.
/// </summary>
/// <remarks>
/// Implements <see cref="IDomainEventSource"/> so that domain events (e.g.
/// <c>session.created</c>, <c>session.finalized</c>) can be raised and collected
/// by the <c>domain_event_logs</c> pipeline (BE-3 #1590).  This is a light,
/// additive change — Session is NOT converted to a full AggregateRoot subclass;
/// its existing factory, value-objects, and persistence mapping are unchanged.
/// </remarks>
public class Session : IDomainEventSource
{
    private readonly List<Participant> _participants = [];

    // ── Domain event plumbing (BE-3 #1590, C1) ──────────────────────────────
    private readonly List<IDomainEvent> _domainEvents = new();

    /// <inheritdoc />
    public IReadOnlyCollection<IDomainEvent> DomainEvents => _domainEvents.AsReadOnly();

    /// <summary>
    /// Appends a domain event to the pending-events list.
    /// Called by domain methods after state transitions (e.g. Create, Finalize).
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="domainEvent"/> is null.</exception>
    public void AddDomainEvent(IDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        _domainEvents.Add(domainEvent);
    }

    /// <inheritdoc />
    public void ClearDomainEvents() => _domainEvents.Clear();
    // ── End domain event plumbing ────────────────────────────────────────────

    /// <summary>
    /// Session unique identifier.
    /// </summary>
    public Guid Id { get; private set; }

    /// <summary>
    /// User who created the session (owner). <c>null</c> quando il suo account è stato cancellato (#5369): la
    /// sessione resta ai partecipanti, e un <c>null</c> non è il proprietario di nessuno.
    /// </summary>
    public Guid? UserId { get; private set; }

    /// <summary>
    /// Game reference. Required for all sessions (BR: min 1 game per session).
    /// </summary>
    public Guid GameId { get; private set; }

    /// <summary>
    /// Optional link to the libro-game campaign this sitting advances (#2632, SI-1).
    /// Non-null only for GameNight-attached gamebook play (D-WHEN); standalone play
    /// stays Session-less. The persistent reading position remains in SessionBookProgress —
    /// this Session is the spine attachment + lifecycle carrier only.
    /// </summary>
    public Guid? GamebookCampaignId { get; private set; }

    /// <summary>
    /// Unique 6-character session code for easy sharing.
    /// </summary>
    [MaxLength(6)]
    public string SessionCode { get; private set; } = string.Empty;

    /// <summary>
    /// Session type: Generic or GameSpecific.
    /// </summary>
    public SessionType SessionType { get; private set; }

    /// <summary>
    /// Current session status.
    /// </summary>
    public SessionStatus Status { get; private set; }

    /// <summary>
    /// Date and time when the session was played.
    /// </summary>
    public DateTime SessionDate { get; private set; }

    /// <summary>
    /// Optional location where session was played.
    /// </summary>
    [MaxLength(100)]
    public string? Location { get; private set; }

    /// <summary>
    /// When the session was finalized.
    /// </summary>
    public DateTime? FinalizedAt { get; private set; }

    /// <summary>
    /// When the session transitioned to live mode (via <see cref="OpenLiveMode"/>).
    /// Null until live mode is opened. Distinct from <see cref="CreatedAt"/> (Asse A
    /// semantic alignment #1896, invariante #11 — 3 distinct timestamps: createdAt
    /// always, startedAt/completedAt nullable).
    /// </summary>
    public DateTime? StartedAt { get; private set; }

    /// <summary>
    /// True when the session is currently in live mode: <see cref="StartedAt"/> is set
    /// AND <see cref="FinalizedAt"/> is still null. Used to enforce invariante #14
    /// (max 1 live session per GameNight at any given moment) at the GameNight level.
    /// Computed property (not persisted).
    /// </summary>
    public bool IsLive => StartedAt.HasValue && FinalizedAt is null;

    /// <summary>
    /// Polymorphic scoring type for this session (Asse A semantic alignment #1896, T9,
    /// DEC-1). Defaults to <see cref="ScoreType.Points"/>. Updated via
    /// <see cref="SetScores"/> together with <see cref="ScoreData"/>.
    /// </summary>
    public ScoreType ScoringType { get; private set; } = ScoreType.Points;

    /// <summary>
    /// Polymorphic score data as JSON string (persisted as JSONB). Shape varies by
    /// <see cref="ScoringType"/> — validated by the corresponding IScoringStrategy in
    /// the application layer (T10). Default = empty JSON object <c>"{}"</c>.
    /// </summary>
    public string ScoreData { get; private set; } = "{}";

    /// <summary>
    /// Soft delete flag.
    /// </summary>
    public bool IsDeleted { get; private set; }

    /// <summary>
    /// Soft delete timestamp.
    /// </summary>
    public DateTime? DeletedAt { get; private set; }

    /// <summary>
    /// Unique invite token for session sharing.
    /// </summary>
    [MaxLength(64)]
    public string? InviteToken { get; private set; }

    /// <summary>
    /// When the invite token expires (null = never expires).
    /// </summary>
    public DateTime? InviteExpiresAt { get; private set; }

    /// <summary>
    /// Audit: Created timestamp.
    /// </summary>
    public DateTime CreatedAt { get; private set; } = DateTime.UtcNow;

    /// <summary>
    /// Audit: Last updated timestamp.
    /// </summary>
    public DateTime? UpdatedAt { get; private set; }

    /// <summary>
    /// Audit: Creator user ID.
    /// </summary>
    public Guid? CreatedBy { get; private set; }

    /// <summary>
    /// Audit: Last updater user ID.
    /// </summary>
    public Guid? UpdatedBy { get; private set; }

    /// <summary>
    /// Concurrency token letto dalla riga (#3651, ADR-060). Il mapper lo trasporta fino a
    /// <c>Update()</c>, che il repository esegue su un grafo detached: senza round-trip la WHERE
    /// conterrebbe <c>xmin = 0</c> e ogni scrittura fallirebbe (#3688).
    /// </summary>
    public uint Xmin { get; private set; }

    /// <summary>
    /// Turn order as JSON array of participant IDs. Null if not yet set.
    /// </summary>
    public string? TurnOrderJson { get; private set; }

    /// <summary>
    /// Method used to set the turn order: "Manual" | "Random".
    /// </summary>
    [MaxLength(16)]
    public string? TurnOrderMethod { get; private set; }

    /// <summary>
    /// Seed used when TurnOrderMethod=Random, for audit/reproducibility.
    /// </summary>
    public int? TurnOrderSeed { get; private set; }

    /// <summary>
    /// Zero-based index of the current player in the turn order.
    /// </summary>
    public int? CurrentTurnIndex { get; private set; }

    /// <summary>
    /// Session participants.
    /// </summary>
    public IReadOnlyCollection<Participant> Participants => _participants.AsReadOnly();

    /// <summary>
    /// Whether <paramref name="userId"/> may read this session: the owner or any
    /// participant. Single source of truth for session read-access authorization (#3119).
    /// The rule itself lives in <see cref="SessionAccessPolicy"/>, shared with the handlers that read the
    /// persisted row; it is fail-closed on an empty id.
    /// </summary>
    public bool IsAccessibleBy(Guid userId) =>
        SessionAccessPolicy.IsAccessible(UserId, _participants.Select(p => p.UserId), userId);

    /// <summary>
    /// Private constructor for EF Core.
    /// </summary>
    private Session()
    {
    }

    /// <summary>
    /// Factory method to create a new session.
    /// </summary>
    /// <param name="userId">User creating the session.</param>
    /// <param name="gameId">Required game reference (BR: min 1 game per session).</param>
    /// <param name="sessionType">Session type.</param>
    /// <param name="location">Optional location.</param>
    /// <param name="sessionDate">Optional session date (defaults to now).</param>
    /// <param name="gamebookCampaignId">Optional libro-game campaign link (#2632 SI-1); non-null only for GameNight-attached gamebook play.</param>
    /// <param name="ownerDisplayName">The name the owner sits under (#4780); «Owner» only when there is none.</param>
    /// <returns>New session instance.</returns>
    public static Session Create(
        Guid userId,
        Guid gameId,
        SessionType sessionType,
        string? location = null,
        DateTime? sessionDate = null,
        Guid? gamebookCampaignId = null,
        string? ownerDisplayName = null)
    {
        if (userId == Guid.Empty)
            throw new ArgumentException("User ID cannot be empty.", nameof(userId));

        if (gameId == Guid.Empty)
            throw new ArgumentException("Game ID cannot be empty.", nameof(gameId));

        var session = new Session
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            GameId = gameId,
            GamebookCampaignId = gamebookCampaignId,
            SessionCode = GenerateSessionCode(),
            SessionType = sessionType,
            Status = SessionStatus.Active,
            SessionDate = sessionDate ?? DateTime.UtcNow,
            Location = location,
            CreatedBy = userId,
            IsDeleted = false,
            // Assegnazione esplicita: il setter è altrimenti raggiunto solo dalla reflection di
            // SessionMapper e S1144 farebbe fallire la build. È anche semanticamente vero — una
            // riga mai persistita non ha ancora un xmin (#3688 lo documenta).
            Xmin = 0,
        };

        // Automatically add creator as first participant (owner). #4780: under the name the caller gives it — the
        // literal «Owner» reached the live table through the go-live, and the night's winner through the roster.
        // The literal stays only for a caller that has no name to give.
        session.AddParticipant(
            ParticipantInfo.Create(
                displayName: string.IsNullOrWhiteSpace(ownerDisplayName) ? "Owner" : ownerDisplayName,
                isOwner: true,
                joinOrder: 1),
            userId
        );

        return session;
    }

    /// <summary>
    /// Adds a participant to the session.
    /// </summary>
    /// <param name="participantInfo">Participant information.</param>
    /// <param name="userId">Optional user ID for registered users.</param>
    public void AddParticipant(ParticipantInfo participantInfo, Guid? userId = null)
    {
        if (Status == SessionStatus.Finalized)
            throw new ConflictException("Cannot add participants to finalized session.");

        ArgumentNullException.ThrowIfNull(participantInfo);

        var participant = new Participant
        {
            Id = Guid.NewGuid(),
            SessionId = Id,
            UserId = userId,
            DisplayName = participantInfo.DisplayName,
            IsOwner = participantInfo.IsOwner,
            Role = participantInfo.IsOwner ? ParticipantRole.Host : ParticipantRole.Player,
            JoinOrder = _participants.Count + 1,
            CreatedAt = DateTime.UtcNow
        };

        _participants.Add(participant);
    }

    /// <summary>
    /// Removes a participant from the session (kick).
    /// Only works on active/paused sessions. Cannot remove the host.
    /// <para>
    /// Removing someone also withdraws what let them in (#4883): the session code is rotated and the
    /// invite token revoked. Joining is open to anyone holding either of them, so leaving both
    /// untouched would let the removed participant walk back in at once.
    /// </para>
    /// </summary>
    /// <param name="participantId">Participant to remove.</param>
    public void RemoveParticipant(Guid participantId)
    {
        if (Status == SessionStatus.Finalized)
            throw new ConflictException("Cannot remove participants from finalized session.");

        var participant = _participants.FirstOrDefault(p => p.Id == participantId)
            ?? throw new NotFoundException($"Participant {participantId} not found in session.");

        if (participant.IsOwner)
            throw new ConflictException("Cannot remove the session host.");

        _participants.Remove(participant);

        RotateSessionCode();
        RevokeInviteToken();
    }

    /// <summary>
    /// Replaces the session code with a new random one. The old code stops opening the session.
    /// </summary>
    public void RotateSessionCode()
    {
        string newCode;
        do
        {
            newCode = GenerateSessionCode();
        }
        while (string.Equals(newCode, SessionCode, StringComparison.Ordinal));

        SessionCode = newCode;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Marks a participant as ready for the next phase/turn.
    /// </summary>
    /// <param name="participantId">Participant to mark ready.</param>
    public void MarkParticipantReady(Guid participantId)
    {
        if (Status != SessionStatus.Active)
            throw new ConflictException($"Cannot mark ready in session with status {Status}.");

        var participant = _participants.FirstOrDefault(p => p.Id == participantId)
            ?? throw new NotFoundException($"Participant {participantId} not found in session.");

        participant.IsReady = true;
    }

    /// <summary>
    /// Resets all participants' ready state (e.g., after advancing a phase).
    /// </summary>
    public void ResetAllReady()
    {
        foreach (var participant in _participants)
        {
            participant.IsReady = false;
        }
    }

    /// <summary>
    /// #5368: the account a seat of the live game was proposed to has accepted it. The seat joined this session as a guest
    /// (a proposed seat is a guest until then), named <paramref name="guestDisplayName"/>: that participant is linked to
    /// <paramref name="userId"/> and takes <paramref name="displayName"/>, the seat's new name, so that the close still
    /// matches the two (<c>CompleteNightLinkForLiveSessionCommand.LiveRanks</c>: a linked participant by account, a guest
    /// by the exact name). Returns false, and changes nothing, when there is no such guest (the seat was seated at the
    /// creation and never joined) or the account is already a participant.
    /// </summary>
    public bool LinkGuestParticipant(string guestDisplayName, Guid userId, string displayName)
    {
        if (Status == SessionStatus.Finalized)
            throw new ConflictException("Cannot link participants in a finalized session.");

        if (userId == Guid.Empty || _participants.Any(p => p.UserId == userId))
            return false;

        var guest = _participants.FirstOrDefault(p => p.UserId is null && !p.IsOwner
            && string.Equals(p.DisplayName, guestDisplayName, StringComparison.Ordinal));
        if (guest is null)
            return false;

        guest.DisplayName = ParticipantInfo.Create(displayName, isOwner: false, guest.JoinOrder).DisplayName;
        guest.UserId = userId;
        UpdatedAt = DateTime.UtcNow;
        return true;
    }

    /// <summary>
    /// Changes a participant's role. Only a Host can change roles.
    /// Cannot demote the last Host.
    /// </summary>
    /// <param name="participantId">Participant whose role is changing.</param>
    /// <param name="newRole">The new role to assign.</param>
    /// <param name="requestedBy">User ID of the requester (must be Host).</param>
    public void AssignParticipantRole(Guid participantId, ParticipantRole newRole, Guid requestedBy)
    {
        if (Status == SessionStatus.Finalized)
            throw new ConflictException("Cannot change roles in a finalized session.");

        var requester = _participants.FirstOrDefault(p => p.UserId == requestedBy)
            ?? throw new NotFoundException($"Requester {requestedBy} is not a participant.");

        if (requester.Role != ParticipantRole.Host)
            throw new ForbiddenException("Only hosts can assign roles.");

        var participant = _participants.FirstOrDefault(p => p.Id == participantId)
            ?? throw new NotFoundException($"Participant {participantId} not found in session.");

        // Cannot demote the last Host
        if (participant.Role == ParticipantRole.Host && newRole != ParticipantRole.Host)
        {
            var hostCount = _participants.Count(p => p.Role == ParticipantRole.Host);
            if (hostCount <= 1)
                throw new ConflictException("Cannot demote the last host. Promote another participant first.");
        }

        participant.Role = newRole;
        // Sync IsOwner flag with Host role
        participant.IsOwner = newRole == ParticipantRole.Host;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Transitions the session to live mode.
    /// Sets <see cref="StartedAt"/> = UtcNow and raises a
    /// <see cref="Events.SessionStartedDomainEvent"/> so that
    /// <c>GameManagement.SessionStartedHandler</c> (T3) can transition the parent
    /// <c>GameNight</c> from <c>Published</c> → <c>InProgress</c> (invariante #15).
    ///
    /// <para>Invariante #11 (Asse A semantic alignment #1896): Session has 3 distinct
    /// timestamps — <see cref="CreatedAt"/> always, <see cref="StartedAt"/> nullable
    /// (set here), <see cref="FinalizedAt"/> nullable (set by <see cref="Finalize"/>).
    /// </para>
    ///
    /// <para>Invariante #14: max 1 live session per GameNight at any given moment —
    /// enforced at the GameNight aggregate (T3 handler) before allowing a
    /// <see cref="Events.SessionStartedDomainEvent"/> to trigger the GameNight transition.</para>
    /// </summary>
    /// <exception cref="ConflictException">Thrown when the session is already in live mode
    /// or when it has already been finalized.</exception>
    public void OpenLiveMode()
    {
        if (IsLive)
            throw new ConflictException(
                $"Session {Id} is already in live mode (StartedAt={StartedAt:O}).");
        if (FinalizedAt.HasValue)
            throw new ConflictException(
                $"Session {Id} is already finalized (FinalizedAt={FinalizedAt:O}). Cannot open live mode.");

        StartedAt = DateTime.UtcNow;
        UpdatedAt = StartedAt;

        AddDomainEvent(new Events.SessionStartedDomainEvent
        {
            SessionId = Id,
            UserId = UserId,
            GameId = GameId,
            StartedAt = StartedAt.Value
        });
    }

    /// <summary>
    /// Pauses an active session.
    /// </summary>
    public void Pause()
    {
        if (Status != SessionStatus.Active)
            throw new ConflictException($"Cannot pause session with status {Status}.");

        Status = SessionStatus.Paused;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Resumes a paused session.
    /// </summary>
    public void Resume()
    {
        if (Status != SessionStatus.Paused)
            throw new ConflictException($"Cannot resume session with status {Status}.");

        Status = SessionStatus.Active;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Finalizes the session (no further modifications allowed).
    /// </summary>
    /// <param name="winnerId">Optional winner participant ID.</param>
    public void Finalize(Guid? winnerId = null)
    {
        if (Status == SessionStatus.Finalized)
            throw new ConflictException("Session is already finalized.");

        if (winnerId.HasValue && !_participants.Any(p => p.Id == winnerId.Value))
            throw new ArgumentException("Winner ID must be a valid participant.", nameof(winnerId));

        Status = SessionStatus.Finalized;
        FinalizedAt = DateTime.UtcNow;
        UpdatedAt = DateTime.UtcNow;

        // If winner specified, mark as rank 1
        if (winnerId.HasValue)
        {
            var winner = _participants.First(p => p.Id == winnerId.Value);
            winner.SetFinalRank(1);
        }
    }

    /// <summary>
    /// #4780 — keeps the final rank of every participant. The finalize used to compute the ranks and drop them («known
    /// limitation»), and the history's winner, the night recap's leaderboard and the export read an empty column.
    /// </summary>
    /// <param name="finalRanks">The rank of each participant, by participant id: all of them, none other.</param>
    public void RecordFinalRanks(IReadOnlyDictionary<Guid, int> finalRanks)
    {
        ArgumentNullException.ThrowIfNull(finalRanks);

        if (finalRanks.Count != _participants.Count || _participants.Any(p => !finalRanks.ContainsKey(p.Id)))
            throw new ArgumentException("Every participant, and only the participants, must have a final rank.", nameof(finalRanks));

        foreach (var participant in _participants)
        {
            participant.SetFinalRank(finalRanks[participant.Id]);
        }

        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Sets the polymorphic score data for this session and raises a
    /// <see cref="Events.SessionScoresUpdatedEvent"/>.
    ///
    /// <para>Asse A semantic alignment #1896 (T9, DEC-1): supersedes any prior
    /// <see cref="ScoringType"/>/<see cref="ScoreData"/> assignment. JSON validation
    /// against the per-type schema is performed by FluentValidation in the
    /// application layer (T10 — <c>SaveSessionCommandHandler</c>); this method only
    /// guards the trivial empty-string invariant.</para>
    /// </summary>
    /// <param name="scoringType">Polymorphic scoring type (Points, BinaryWin, Objectives, Ranking).</param>
    /// <param name="scoreData">JSON string carrying the per-type score payload. Must not be empty.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="scoreData"/> is null, empty, or whitespace.</exception>
    public void SetScores(ScoreType scoringType, string scoreData)
    {
        if (string.IsNullOrWhiteSpace(scoreData))
            throw new ArgumentException("ScoreData cannot be empty.", nameof(scoreData));

        ScoringType = scoringType;
        ScoreData = scoreData;
        UpdatedAt = DateTime.UtcNow;

        AddDomainEvent(new Events.SessionScoresUpdatedEvent(Id, scoringType, scoreData));
    }

    /// <summary>
    /// Sets the turn order for this session.
    /// </summary>
    /// <param name="method">Manual or Random.</param>
    /// <param name="order">Ordered participant IDs.</param>
    /// <param name="seed">Required when method is Random (for audit).</param>
    public void SetTurnOrder(
        Api.BoundedContexts.SessionTracking.Domain.Enums.TurnOrderMethod method,
        IReadOnlyList<Guid> order,
        int? seed)
    {
        if (Status == SessionStatus.Finalized)
            throw new ConflictException("Cannot set turn order on finalized session.");

        ArgumentNullException.ThrowIfNull(order);
        if (order.Count == 0)
            throw new ArgumentException("Turn order cannot be empty.", nameof(order));

        var participantIds = _participants.Select(p => p.Id).ToHashSet();
        foreach (var id in order)
        {
            if (!participantIds.Contains(id))
                throw new ArgumentException($"Participant {id} is not in this session.", nameof(order));
        }

        if (method == Api.BoundedContexts.SessionTracking.Domain.Enums.TurnOrderMethod.Random && !seed.HasValue)
            throw new ArgumentException("Random turn order requires a seed for audit.", nameof(seed));

        TurnOrderJson = System.Text.Json.JsonSerializer.Serialize(order);
        TurnOrderMethod = method.ToString();
        TurnOrderSeed = seed;
        CurrentTurnIndex = 0;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Advances the turn to the next player in the turn order (cyclic).
    /// Requires the session to be Active and a turn order to be set.
    /// Plan 1bis — T1.
    /// </summary>
    /// <returns>
    /// A tuple describing the transition: the prior index, the new index, and
    /// the corresponding participant IDs (used by the command handler to emit
    /// a <c>turn_advanced</c> diary event).
    /// </returns>
    public AdvanceTurnResult AdvanceTurn()
    {
        if (Status != SessionStatus.Active)
            throw new ConflictException($"Cannot advance turn in session with status {Status}.");

        if (string.IsNullOrEmpty(TurnOrderJson) || !CurrentTurnIndex.HasValue)
            throw new ConflictException("Turn order is not set for this session.");

        var order = System.Text.Json.JsonSerializer.Deserialize<List<Guid>>(TurnOrderJson)
            ?? new List<Guid>();
        if (order.Count == 0)
            throw new ConflictException("Turn order is empty.");

        var fromIndex = CurrentTurnIndex.Value;
        var toIndex = (fromIndex + 1) % order.Count;
        var fromParticipantId = order[fromIndex];
        var toParticipantId = order[toIndex];

        CurrentTurnIndex = toIndex;
        UpdatedAt = DateTime.UtcNow;

        return new AdvanceTurnResult(fromIndex, toIndex, fromParticipantId, toParticipantId);
    }

    /// <summary>
    /// Updates audit information.
    /// </summary>
    /// <param name="userId">User performing the update.</param>
    public void UpdateAudit(Guid userId)
    {
        UpdatedAt = DateTime.UtcNow;
        UpdatedBy = userId;
    }

    /// <summary>
    /// Soft deletes the session.
    /// </summary>
    public void SoftDelete()
    {
        IsDeleted = true;
        DeletedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Generates an invite token for the session.
    /// </summary>
    /// <param name="expiresInHours">Optional expiration in hours (null = never expires).</param>
    /// <returns>The generated invite token.</returns>
    public string GenerateInviteToken(int? expiresInHours = null)
    {
        if (Status == SessionStatus.Finalized)
            throw new ConflictException("Cannot generate invite for finalized session.");

        InviteToken = GenerateSecureToken();
        InviteExpiresAt = expiresInHours.HasValue
            ? DateTime.UtcNow.AddHours(expiresInHours.Value)
            : null;
        UpdatedAt = DateTime.UtcNow;

        return InviteToken;
    }

    /// <summary>
    /// Validates if the invite token is valid and not expired.
    /// </summary>
    /// <param name="token">Token to validate.</param>
    /// <returns>True if valid, false otherwise.</returns>
    public bool IsInviteTokenValid(string token)
    {
        if (string.IsNullOrEmpty(InviteToken))
            return false;

        if (!string.Equals(InviteToken, token, StringComparison.Ordinal))
            return false;

        if (InviteExpiresAt.HasValue && InviteExpiresAt.Value < DateTime.UtcNow)
            return false;

        return true;
    }

    /// <summary>
    /// Revokes the current invite token.
    /// </summary>
    public void RevokeInviteToken()
    {
        InviteToken = null;
        InviteExpiresAt = null;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Generates a secure random token.
    /// </summary>
    private static string GenerateSecureToken()
    {
        var randomBytes = new byte[32];
        using var rng = System.Security.Cryptography.RandomNumberGenerator.Create();
        rng.GetBytes(randomBytes);
        return Convert.ToBase64String(randomBytes)
            .Replace("+", "-")
            .Replace("/", "_")
            .Replace("=", "");
    }

    /// <summary>
    /// Generates a unique 6-character session code.
    /// Excludes confusing characters: 0, O, I, 1.
    /// </summary>
    private static string GenerateSessionCode()
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // Exclude 0, O, I, 1
        var code = new char[6];

        using var rng = System.Security.Cryptography.RandomNumberGenerator.Create();
        var randomBytes = new byte[6];
        rng.GetBytes(randomBytes);

        for (int i = 0; i < 6; i++)
        {
            code[i] = chars[randomBytes[i] % chars.Length];
        }

        return new string(code);
    }
}

/// <summary>
/// Result of a <see cref="Session.AdvanceTurn"/> transition, carrying the
/// prior and next turn indices together with the corresponding participant
/// IDs so that command handlers can emit a diary event.
/// Plan 1bis — T1.
/// </summary>
public sealed record AdvanceTurnResult(
    int FromIndex,
    int ToIndex,
    Guid FromParticipantId,
    Guid ToParticipantId);

/// <summary>
/// Session type enumeration.
/// </summary>
public enum SessionType
{
    /// <summary>
    /// Generic session without specific game reference.
    /// </summary>
    Generic = 0,

    /// <summary>
    /// Session linked to a specific game.
    /// </summary>
    GameSpecific = 1
}

/// <summary>
/// Session status enumeration.
/// </summary>
public enum SessionStatus
{
    /// <summary>
    /// Session is currently active.
    /// </summary>
    Active = 0,

    /// <summary>
    /// Session is paused (can be resumed).
    /// </summary>
    Paused = 1,

    /// <summary>
    /// Session is finalized (no further changes).
    /// </summary>
    Finalized = 2
}

/// <summary>
/// Participant entity (owned by Session).
/// </summary>
public class Participant
{
    /// <summary>
    /// Participant unique identifier.
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// Session reference.
    /// </summary>
    public Guid SessionId { get; set; }

    /// <summary>
    /// Optional user reference for registered users.
    /// </summary>
    public Guid? UserId { get; set; }

    /// <summary>
    /// Display name for the participant.
    /// </summary>
    [MaxLength(50)]
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// Indicates if participant is the session owner.
    /// </summary>
    public bool IsOwner { get; set; }

    /// <summary>
    /// Participant role in the session (Host, Player, Spectator).
    /// Determines which actions the participant can perform.
    /// </summary>
    public ParticipantRole Role { get; set; } = ParticipantRole.Player;

    /// <summary>
    /// Whether this participant is ready for the next phase/turn.
    /// </summary>
    public bool IsReady { get; set; }

    /// <summary>
    /// Order in which participant joined (1-based).
    /// </summary>
    public int JoinOrder { get; set; }

    /// <summary>
    /// Final rank in the game (1 = winner).
    /// </summary>
    public int? FinalRank { get; set; }

    /// <summary>
    /// When participant joined.
    /// </summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>
    /// Sets the final rank for this participant.
    /// </summary>
    internal void SetFinalRank(int rank)
    {
        if (rank <= 0)
            throw new ArgumentException("Rank must be positive.", nameof(rank));

        FinalRank = rank;
    }
}