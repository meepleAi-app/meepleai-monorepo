using Api.BoundedContexts.GameManagement.Domain.Events;
using Api.BoundedContexts.GameManagement.Domain.ValueObjects;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Domain.Entities;
using Api.SharedKernel.Domain.Exceptions;
using Api.SharedKernel.Domain.Validation;

namespace Api.BoundedContexts.GameManagement.Domain.Entities;

/// <summary>
/// GameSession aggregate root representing an active or completed game play session.
/// </summary>
internal sealed class GameSession : AggregateRoot<Guid>
{
    /// <summary>
    /// Il gioco del catalogo (<c>shared_games</c>). Nullo quando la sessione riguarda un gioco privato
    /// (#5315): esattamente uno fra questo e <see cref="PrivateGameId"/>.
    /// </summary>
    public Guid? GameId { get; private set; }

    /// <summary>
    /// Il gioco privato (<c>private_games</c>) della sessione, #5315: le partite sui giochi privati
    /// contano nella quota e nello storico come le altre. Esclusivo con <see cref="GameId"/>.
    /// </summary>
    public Guid? PrivateGameId { get; private set; }

    /// <summary>
    /// The user who created this session. Used for session quota enforcement.
    /// Issue #3070: Added for session limits per user tier.
    /// </summary>
    public Guid? CreatedByUserId { get; private set; }

    public SessionStatus Status { get; private set; }
    public DateTime StartedAt { get; private set; }
    public DateTime? CompletedAt { get; private set; }
    public string? Notes { get; private set; }

    // Players participating in this session
    private readonly List<SessionPlayer> _players = new();
    public IReadOnlyList<SessionPlayer> Players => _players.AsReadOnly();

    // Winner tracking (nullable, set when session completes)
    public string? WinnerName { get; private set; }

    /// <summary>
    /// Private constructor for EF Core.
    /// </summary>
#pragma warning disable CS8618
    private GameSession() : base()
#pragma warning restore CS8618
    {
    }

    /// <summary>
    /// Creates a new game session in Setup status.
    /// </summary>
    /// <param name="id">Unique session identifier</param>
    /// <param name="gameId">The catalog game being played; null when <paramref name="privateGameId"/> is set</param>
    /// <param name="players">Players participating in the session</param>
    /// <param name="createdByUserId">Optional user ID of the session creator (for quota enforcement)</param>
    /// <param name="privateGameId">The private game being played (#5315); null when <paramref name="gameId"/> is set</param>
    public GameSession(
        Guid id,
        Guid? gameId,
        IEnumerable<SessionPlayer> players,
        Guid? createdByUserId = null,
        Guid? privateGameId = null) : base(id)
    {
        // #5315: esattamente uno fra il gioco del catalogo e il gioco privato, come GameToolkit (#4972).
        // Guid.Empty non è un gioco: vale come assente.
        var hasGameId = gameId.HasValue && gameId.Value != Guid.Empty;
        var hasPrivateGameId = privateGameId.HasValue && privateGameId.Value != Guid.Empty;

        if (hasGameId && hasPrivateGameId)
            throw new ArgumentException("GameId and PrivateGameId are mutually exclusive", nameof(privateGameId));

        if (!hasGameId && !hasPrivateGameId)
            throw new ArgumentException("GameId cannot be empty without a PrivateGameId", nameof(gameId));

        ArgumentNullException.ThrowIfNull(players);
        var playerList = players.ToList();

        if (playerList.Count == 0)
            throw new ArgumentException("Session must have at least one player", nameof(players));

        if (playerList.Count > 100)
            throw new ArgumentException("Session cannot have more than 100 players", nameof(players));

        GameId = hasGameId ? gameId : null;
        PrivateGameId = hasPrivateGameId ? privateGameId : null;
        CreatedByUserId = createdByUserId;
        Status = SessionStatus.Setup;
        StartedAt = DateTime.UtcNow;
        _players.AddRange(playerList);

        AddDomainEvent(new GameSessionCreatedEvent(id, GameId, playerList.Count));
    }

    /// <summary>
    /// Ricostituisce una sessione letta dal database, così com'è (#4613).
    /// </summary>
    /// <remarks>
    /// Solo per il repository. Il costruttore pubblico è quello di una sessione NUOVA: porta lo stato a Setup, la
    /// data di inizio ad "adesso" e solleva <see cref="GameSessionCreatedEvent"/>. Usato per ricostruire una riga,
    /// ogni aggregato letto portava già un «creata», e <c>UpdateAsync</c> lo consegnava al collector insieme
    /// all'evento vero: l'audit registrava una creazione falsa a ogni avvio, pausa, ripresa o fine.
    /// Nessun evento, quindi, e nessuna validazione: la riga è già stata scritta, e una sessione salvata non
    /// diventa illeggibile perché la regola di una sessione nuova cambia (id del gioco, numero di giocatori).
    /// </remarks>
    internal static GameSession Reconstitute(
        Guid id,
        Guid? gameId,
        Guid? createdByUserId,
        SessionStatus status,
        DateTime startedAt,
        DateTime? completedAt,
        string? winnerName,
        string? notes,
        IEnumerable<SessionPlayer> players,
        Guid? privateGameId = null)
    {
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(players);

        var session = new GameSession
        {
            Id = id,
            GameId = gameId,
            PrivateGameId = privateGameId,
            CreatedByUserId = createdByUserId,
            Status = status,
            StartedAt = startedAt,
            CompletedAt = completedAt,
            WinnerName = winnerName,
            Notes = notes,
        };
        session._players.AddRange(players);
        return session;
    }

    /// <summary>
    /// Starts the game session (moves from Setup to InProgress).
    /// </summary>
    public void Start()
    {
        if (Status != SessionStatus.Setup)
            throw new ConflictException($"Cannot start session in {Status} status. Session must be in Setup.");

        Status = SessionStatus.InProgress;

        AddDomainEvent(new GameSessionStartedEvent(Id, GameId, DateTime.UtcNow));
    }

    /// <summary>
    /// Pauses the game session (moves from InProgress to Paused).
    /// </summary>
    // #3662: queste guardie sollevavano `InvalidOperationException`, che
    // ApiExceptionHandlerMiddleware.cs:465 mappa a **404 Not Found**. Mettere in pausa una
    // sessione nello stato sbagliato rispondeva quindi «The requested resource was not
    // found» per una risorsa che ESISTE -- un messaggio che manda a cercare l'id sbagliato
    // invece dello stato sbagliato. E' il pitfall #2568 (ConflictException 409 /
    // NotFoundException 404, mai InvalidOperationException), lo stesso gia' corretto su
    // BatchJob.
    public void Pause()
    {
        if (Status != SessionStatus.InProgress)
            throw new ConflictException($"Cannot pause session in {Status} status. Session must be InProgress.");

        Status = SessionStatus.Paused;

        AddDomainEvent(new GameSessionPausedEvent(Id, DateTime.UtcNow));
    }

    /// <summary>
    /// Resumes the game session (moves from Paused to InProgress).
    /// </summary>
    public void Resume()
    {
        if (Status != SessionStatus.Paused)
            throw new ConflictException($"Cannot resume session in {Status} status. Session must be Paused.");

        Status = SessionStatus.InProgress;

        AddDomainEvent(new GameSessionResumedEvent(Id, DateTime.UtcNow));
    }

    /// <summary>
    /// Completes the session with optional winner.
    /// Can be completed from InProgress or Paused status.
    /// </summary>
    public void Complete(string? winnerName = null)
    {
        if (Status != SessionStatus.InProgress && Status != SessionStatus.Paused)
            throw new ConflictException($"Cannot complete session in {Status} status. Session must be InProgress or Paused.");

        // Validate winner name length (consistent with SessionPlayer validation)
        if (winnerName != null)
        {
            var trimmed = winnerName.Trim();
            if (trimmed.Length > PlayerNameLimit.MaxLength)
                throw new ValidationException($"Winner name cannot exceed {PlayerNameLimit.MaxLength} characters");
            WinnerName = trimmed;
        }
        else
        {
            WinnerName = null;
        }

        Status = SessionStatus.Completed;
        CompletedAt = DateTime.UtcNow;

        AddDomainEvent(new GameSessionCompletedEvent(Id, GameId, DateTime.UtcNow, Duration));
    }

    /// <summary>
    /// Abandons the session (player quit, game interrupted).
    /// </summary>
    public void Abandon(string? reason = null)
    {
        if (Status.IsFinished)
            throw new ConflictException($"Cannot abandon finished session (status: {Status})");

        Status = SessionStatus.Abandoned;
        CompletedAt = DateTime.UtcNow;

        if (!string.IsNullOrWhiteSpace(reason))
        {
            Notes = Notes != null ? $"{Notes}\nAbandoned: {reason}" : $"Abandoned: {reason}";
        }

        AddDomainEvent(new GameSessionAbandonedEvent(Id, DateTime.UtcNow, reason));
    }

    /// <summary>
    /// Adds a player to the session.
    /// Can only add players when session is not finished (Setup, InProgress, or Paused).
    /// </summary>
    public void AddPlayer(SessionPlayer player)
    {
        ArgumentNullException.ThrowIfNull(player);

        if (Status.IsFinished)
            throw new ConflictException($"Cannot add player to finished session (status: {Status})");

        if (_players.Count >= 100)
            throw new ConflictException("Session cannot have more than 100 players");

        if (HasPlayer(player.PlayerName))
            throw new ConflictException($"Player '{player.PlayerName}' is already in this session");

        _players.Add(player);

        AddDomainEvent(new PlayerAddedToSessionEvent(Id, player.PlayerName, _players.Count));
    }

    /// <summary>
    /// Adds notes to the session.
    /// </summary>
    public void AddNotes(string notes)
    {
        if (string.IsNullOrWhiteSpace(notes))
            return;

        var trimmed = notes.Trim();
        Notes = Notes != null ? $"{Notes}\n{trimmed}" : trimmed;
    }

    /// <summary>
    /// Gets the duration of the session.
    /// </summary>
    public TimeSpan Duration =>
        CompletedAt.HasValue
            ? CompletedAt.Value - StartedAt
            : DateTime.UtcNow - StartedAt;

    /// <summary>
    /// Convenience accessor for duration expressed in minutes.
    /// </summary>
    public double DurationMinutes => Math.Max(0, Duration.TotalMinutes);

    /// <summary>
    /// Gets total player count.
    /// </summary>
    public int PlayerCount => _players.Count;

    /// <summary>
    /// Checks if a specific player participated.
    /// </summary>
    public bool HasPlayer(string playerName)
    {
        if (string.IsNullOrWhiteSpace(playerName))
            return false;

        var normalized = playerName.Trim().ToLowerInvariant();
        return _players.Any(p => string.Equals(p.PlayerName.ToLowerInvariant(), normalized, StringComparison.Ordinal));
    }

    /// <summary>
    /// Transitions the shadow/correlated GameSession directly to Completed from any
    /// non-terminal state, WITHOUT raising domain events.
    ///
    /// Use ONLY when this GameSession is a quota/history shadow of a
    /// <c>LiveGameSession</c> — i.e. it was created by the Slice 1 correlation saga
    /// and its lifecycle side-effects (audit, contributor credits) are owned entirely
    /// by the <c>LiveGameSession</c> and its own domain events. Raising
    /// <c>GameSessionStartedEvent</c> or <c>GameSessionCompletedEvent</c> here would
    /// generate spurious audit entries and unintentionally credit SharedGameCatalog
    /// contributors for sessions they didn't participate in through the normal flow.
    ///
    /// Idempotent: if the session is already in a terminal state
    /// (<see cref="SessionStatus.IsFinished"/>) this is a safe no-op.
    /// </summary>
    /// <param name="timeProvider">
    /// Time provider used to stamp <see cref="CompletedAt"/>. Pass
    /// <see cref="TimeProvider.System"/> in production; use a fake in tests.
    /// </param>
    public void MarkCorrelatedComplete(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (Status.IsFinished)
            return; // Idempotent: already terminal — no-op.

        Status = SessionStatus.Completed;
        CompletedAt = timeProvider.GetUtcNow().UtcDateTime;

        // Intentionally NO AddDomainEvent call.
        // Events for the real session lifecycle are dispatched by LiveGameSession.
    }

    /// <summary>
    /// Terminates the session due to quota enforcement.
    /// Issue #3671: Automatic termination when user exceeds session quota.
    /// </summary>
    /// <param name="reason">Reason for termination (e.g., "QuotaExceeded")</param>
    public void TerminateForQuota(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        if (Status.IsFinished)
            throw new ConflictException($"Cannot terminate finished session (status: {Status})");

        Status = SessionStatus.Abandoned;
        CompletedAt = DateTime.UtcNow;

        // Add notes for audit trail
        Notes = Notes != null ? $"{Notes}\nAuto-terminated: {reason}" : $"Auto-terminated: {reason}";

        // Raise domain event for quota termination (different from user abandonment)
        AddDomainEvent(new GameSessionTerminatedEvent(Id, CreatedByUserId ?? Guid.Empty, reason, DateTime.UtcNow));
    }
}
