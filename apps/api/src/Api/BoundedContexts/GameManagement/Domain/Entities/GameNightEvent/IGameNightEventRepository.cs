using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.SharedKernel.Infrastructure.Persistence;

namespace Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent;

/// <summary>
/// Repository interface for GameNightEvent aggregate.
/// Issue #42: GameNightEvent + GameNightRsvp domain entities.
/// </summary>
internal interface IGameNightEventRepository : IRepository<GameNightEvent, Guid>
{
    /// <summary>
    /// Gets the user's upcoming published game nights (organized or invited), ordered by scheduled date.
    /// #4748: a list of nights is never every night: the same rule as reading one by id.
    /// </summary>
    Task<IReadOnlyList<GameNightEvent>> GetUpcomingAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the most recently completed game nights, DESC by ScheduledAt.
    /// F20 #1974 (audit 2026-06-07): wires the dashboard "Recenti" slot
    /// (Asse C P2 follow-up). Also surfaces published events whose
    /// scheduled time has passed, since the BE does not auto-mark
    /// Published → Completed on a scheduler.
    /// </summary>
    /// <param name="userId">The viewer: only nights they organize or are invited to (#4748).</param>
    /// <param name="limit">Maximum rows to return (capped at 50 in the
    /// implementation for safety).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<IReadOnlyList<GameNightEvent>> GetCompletedAsync(Guid userId, int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets game nights where the user is organizer or invited.
    /// </summary>
    Task<IReadOnlyList<GameNightEvent>> GetByUserAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// #5515: the ids of the nights <paramref name="organizerId"/> organizes that are not over yet — Draft, Published or
    /// InProgress — for the deletion of their account, which concludes or cancels each of them before the foreign key
    /// clears the organizer. Every one, not a page: the deletion must leave none behind.
    /// </summary>
    Task<IReadOnlyList<Guid>> GetOpenNightIdsOrganizedByAsync(Guid organizerId, CancellationToken cancellationToken = default);

    /// <summary>
    /// #4759: whether <paramref name="userId"/> accepted an email invitation to this night while logged in.
    /// Such a guest has no RSVP row on the aggregate (the invitations are another aggregate), so the
    /// aggregate alone cannot say they sit at the table. The same rule filters the lists above. An empty
    /// id is nobody.
    /// </summary>
    Task<bool> HasAcceptedEmailInvitationAsync(Guid gameNightId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// #4780 PR 4: the accounts that sit at this night through an email invitation they accepted while logged in — the
    /// rule of <see cref="HasAcceptedEmailInvitationAsync"/>, read for the whole night: accepted, answered by an
    /// account, and addressed to that account's email (a forwarded link seats nobody). In the order they answered.
    /// </summary>
    Task<IReadOnlyList<Guid>> GetAcceptedEmailGuestUserIdsAsync(Guid gameNightId, CancellationToken cancellationToken = default);

    /// <summary>
    /// #4780 PR 4: the email invitations of this night accepted WITHOUT an account, in the order they answered — who
    /// takes part in the night with no account «Avvia» could seat. The name is the one typed on the answer, raw: the
    /// caller makes it a table name (<c>RosterDisplayNames</c>), never shown as it is.
    /// </summary>
    Task<IReadOnlyList<AcceptedGuestWithoutAccount>> GetAcceptedGuestsWithoutAccountAsync(
        Guid gameNightId, CancellationToken cancellationToken = default);

    /// <summary>
    /// #4921: the RSVP state an email guest reads as, per night, derived from the invitation they answered
    /// while logged in (same binding as <see cref="HasAcceptedEmailInvitationAsync"/>): <c>Accepted</c> or
    /// <c>Declined</c>. A night where the user answered none, or answered a link sent to another address,
    /// is absent. No RSVP row is written on that path, so the aggregate cannot say it; the lists ask once
    /// for all their nights.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, RsvpStatus>> GetEmailGuestRsvpStatusesAsync(
        IReadOnlyCollection<Guid> gameNightIds, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// #4947: serializes the seat decisions on one night. Takes a PostgreSQL transaction-scoped advisory lock keyed
    /// by the night, held until the surrounding transaction ends, so that «count who sits, then write an answer»
    /// cannot overlap another such decision on the same night. Callers run inside
    /// <c>IUnitOfWork.ExecuteInTransactionAsync</c>; outside a transaction the lock would be released at once, so the
    /// implementation refuses to take it. A no-op on a provider that is not PostgreSQL.
    /// </summary>
    Task LockSeatsAsync(Guid gameNightId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets published events with ScheduledAt between from and to, for reminder scheduling.
    /// </summary>
    Task<IReadOnlyList<GameNightEvent>> GetEventsNeedingReminderAsync(
        DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds the GameNightEvent aggregate containing a linked Session
    /// (matched via <c>GameNightSession.SessionId</c>). Returns null if the Session
    /// is standalone (not linked to any GameNight).
    /// </summary>
    /// <remarks>
    /// Used by <c>SessionStartedHandler</c> (Asse A WP2 T3, invariante #15) to locate
    /// the parent game night when a Session transitions to live mode.
    /// </remarks>
    Task<GameNightEvent?> FindByLinkedSessionIdAsync(Guid sessionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds the GameNightEvent aggregate that owns a linked Session
    /// (matched via <c>GameNightSession.SessionId</c>), loaded <b>detached</b> (AsNoTracking).
    /// Returns null if the Session is not linked to any GameNight.
    /// </summary>
    /// <remarks>
    /// Distinct from <see cref="FindByLinkedSessionIdAsync"/> (which loads TRACKED for the
    /// invariante #15 mutate-in-place flow): the go-live orchestrator
    /// (<c>GoLiveSessionCommandHandler</c>, epic #3188 Slice 2) mutates the aggregate and persists
    /// via the detached <c>UpdateAsync</c> full-remap + <c>.Update()</c> pattern (same as
    /// <c>GetByIdAsync</c> feeding <c>StartGameNightSessionCommandHandler</c>). A tracked load
    /// would collide with that fresh-entity <c>.Update()</c> on the same key.
    /// </remarks>
    Task<GameNightEvent?> GetByLinkedSessionIdAsync(Guid sessionId, CancellationToken cancellationToken = default);

    // ── Candidate voting (approval model) — Issue #2700 ──────────────────────
    // Votes are immutable append/remove children persisted with tracked Add/Remove.
    // They deliberately bypass the aggregate's detached-Update full-remap: EF's
    // Update() marks a brand-new PK-set child as Modified → 0-row UPDATE. Loading the
    // event (which Includes Votes) still preserves existing votes across an event edit.

    /// <summary>Inserts a single approval vote (tracked Add → INSERT).</summary>
    Task AddVoteAsync(GameNightVote vote, CancellationToken cancellationToken = default);

    /// <summary>Removes a single approval vote by its id (tracked delete). No-op when absent.</summary>
    Task RemoveVoteAsync(Guid voteId, CancellationToken cancellationToken = default);

    /// <summary>Persists the organiser's resolved tie-break winner on the event row.</summary>
    Task SetVotingWinnerAsync(Guid eventId, Guid? winnerGameId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds a shared game night by its summary share token — Issue #2702. Returns null when the
    /// token is unknown or sharing was revoked. Possession of the token is the authorisation.
    /// </summary>
    Task<GameNightEvent?> GetByShareTokenAsync(string shareToken, CancellationToken cancellationToken = default);
}
