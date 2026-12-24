using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.GameManagement.Domain.Events;
using Api.BoundedContexts.GameManagement.Domain.ValueObjects;
using Api.SharedKernel.Domain.Entities;

namespace Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent;

/// <summary>
/// Aggregate root representing a token-based game-night invitation.
/// Issue #607 (Wave A.5a): GameNight token-based RSVP backend extension.
/// </summary>
/// <remarks>
/// <para>
/// Distinct from the existing <see cref="GameNightRsvp"/> entity owned by
/// <see cref="GameNightEvent"/>: that flow tracks RSVPs by <c>UserId</c> for users already
/// known to the system. This aggregate persists the public, token-addressable invitation
/// (sent by email to addresses that may not yet be registered) and its lifecycle.
/// </para>
/// <para>
/// Idempotency contract (D2 b — see spec §2.2): repeating the current response is a
/// no-op (returns <c>false</c>); attempting to switch between Accepted ⇄ Declined is
/// rejected and surfaces as 409 Conflict at the endpoint layer; responses on terminal
/// Expired/Cancelled invitations are rejected and surface as 410 Gone.
/// </para>
/// </remarks>
internal sealed class GameNightInvitation : AggregateRoot<Guid>
{
    /// <summary>
    /// Maximum length of <see cref="RespondedByName"/>. Aligned with EF column
    /// width and FluentValidation rule on the endpoint DTO. Issue #1169.
    /// </summary>
    public const int MaxRespondedByNameLength = 120;

    public string Token { get; private set; }
    public Guid GameNightId { get; private set; }
    public string Email { get; private set; }
    public GameNightInvitationStatus Status { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? RespondedAt { get; private set; }
    public Guid? RespondedByUserId { get; private set; }

    /// <summary>
    /// Optional display name typed by the guest at RSVP time. Decoupled from
    /// <see cref="RespondedByUserId"/>: an anonymous guest (no cookie auth) can
    /// still leave a name, and an authenticated user may RSVP "on behalf of"
    /// (e.g., for their partner) under a different display name than their
    /// account profile. Null when the guest skipped the field or the response
    /// was made by a system flow that did not collect a name.
    /// Issue #1169.
    /// </summary>
    public string? RespondedByName { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
    public Guid? CreatedBy { get; private set; }

    /// <summary>
    /// Timestamp of the last RSVP confirmation email successfully sent for this invitation
    /// (issue #1940 / iso-1). When non-null the
    /// <c>GameNightInvitationRespondedHandler</c> MUST skip sending another confirmation
    /// email — guards against duplicate confirmations on a retried/rolled-back event.
    /// </summary>
    public DateTimeOffset? RsvpConfirmationSentAt { get; private set; }

    /// <summary>
    /// When the «the night is cancelled» email was sent to this invitation (#4853). When non-null the
    /// <c>GameNightCancelledGuestEmailHandler</c> MUST NOT write again: the event reaches handlers more than
    /// once (Hybrid dispatch publishes inline AND through the outbox; OutboxOnly redelivers a batch that failed
    /// to commit), and SMTP has no remote dedup.
    /// </summary>
    public DateTimeOffset? CancellationNoticeSentAt { get; private set; }

    /// <summary>
    /// The credential for «stop writing to this address» (#4846), distinct from <see cref="Token"/> on purpose. The
    /// token is the RSVP capability and the organizer holds it (it comes back in the 201 of the creation, to share
    /// the link by hand); the opt-out is global, every organizer's mail to the address, so its credential must be
    /// one only the address has seen. It is written in the emails that go to the address and nowhere else: not in
    /// any DTO, not in a log. <c>null</c> only on a row older than the column, which the migration fills.
    /// </summary>
    public string? UnsubscribeKey { get; private set; }

    /// <summary>
    /// When the 24 hour reminder was sent to this invitation (#4846). When non-null the
    /// <c>GameNightReminder24hGuestEmailHandler</c> MUST NOT write again, for the reason of the mark above.
    /// </summary>
    public DateTimeOffset? Reminder24hSentAt { get; private set; }

    /// <summary>
    /// #4706: when the organizer last sent this invitation again by hand. Null when it was never sent again; the
    /// wait between two sends runs from here, or from <see cref="CreatedAt"/>.
    /// </summary>
    public DateTimeOffset? LastResentAt { get; private set; }

    /// <summary>
    /// The row version PostgreSQL keeps in its <c>xmin</c> system column (#4744, ADR-060), as the aggregate was read.
    /// It travels through the mapper so that the <c>UPDATE</c> says <c>WHERE xmin = @read</c>: a write that overlaps
    /// another is refused instead of silently undoing it. <c>0</c> for an invitation never persisted.
    /// </summary>
    public uint Xmin { get; private set; }

#pragma warning disable CS8618
    private GameNightInvitation() : base() { } // EF Core
#pragma warning restore CS8618

    private GameNightInvitation(
        Guid id,
        string token,
        Guid gameNightId,
        string email,
        GameNightInvitationStatus status,
        DateTimeOffset expiresAt,
        DateTimeOffset? respondedAt,
        Guid? respondedByUserId,
        string? respondedByName,
        DateTimeOffset createdAt,
        Guid? createdBy,
        DateTimeOffset? rsvpConfirmationSentAt = null,
        DateTimeOffset? cancellationNoticeSentAt = null,
        string? unsubscribeKey = null,
        DateTimeOffset? reminder24hSentAt = null,
        uint xmin = 0,
        DateTimeOffset? lastResentAt = null) : base(id)
    {
        Token = token;
        GameNightId = gameNightId;
        Email = email;
        Status = status;
        ExpiresAt = expiresAt;
        RespondedAt = respondedAt;
        RespondedByUserId = respondedByUserId;
        RespondedByName = respondedByName;
        CreatedAt = createdAt;
        CreatedBy = createdBy;
        RsvpConfirmationSentAt = rsvpConfirmationSentAt;
        CancellationNoticeSentAt = cancellationNoticeSentAt;
        UnsubscribeKey = unsubscribeKey;
        Reminder24hSentAt = reminder24hSentAt;
        Xmin = xmin;
        LastResentAt = lastResentAt;
    }

    /// <summary>
    /// Creates a new pending invitation with a freshly-generated token.
    /// Raises <see cref="GameNightInvitationCreatedEvent"/>.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// When <paramref name="gameNightId"/> or <paramref name="createdBy"/> is empty,
    /// when <paramref name="email"/> is null/whitespace, or when
    /// <paramref name="expiresAt"/> is not strictly in the future relative to
    /// <paramref name="utcNow"/>.
    /// </exception>
    public static GameNightInvitation Create(
        Guid gameNightId,
        string email,
        DateTimeOffset expiresAt,
        Guid createdBy,
        DateTimeOffset utcNow)
    {
        if (gameNightId == Guid.Empty)
            throw new ArgumentException("GameNightId is required", nameof(gameNightId));
        if (createdBy == Guid.Empty)
            throw new ArgumentException("CreatedBy is required", nameof(createdBy));
        if (string.IsNullOrWhiteSpace(email))
            throw new ArgumentException("Email is required", nameof(email));
        if (expiresAt <= utcNow)
            throw new ArgumentException("ExpiresAt must be in the future", nameof(expiresAt));

        var token = InvitationToken.Generate().Value;
        var normalizedEmail = GameNightGuestEmailOptOut.Normalize(email);
        var id = Guid.NewGuid();

        var invitation = new GameNightInvitation(
            id: id,
            token: token,
            gameNightId: gameNightId,
            email: normalizedEmail,
            status: GameNightInvitationStatus.Pending,
            expiresAt: expiresAt,
            respondedAt: null,
            respondedByUserId: null,
            respondedByName: null,
            createdAt: utcNow,
            createdBy: createdBy,
            unsubscribeKey: InvitationToken.Generate().Value);

        invitation.AddDomainEvent(new GameNightInvitationCreatedEvent(
            gameNightInvitationId: id,
            gameNightId: gameNightId,
            email: normalizedEmail,
            token: token,
            expiresAt: expiresAt));

        return invitation;
    }

    /// <summary>
    /// Reconstitutes an invitation from persistence data. Skips invariant checks.
    /// <paramref name="respondedByName"/> is optional and defaults to null so
    /// pre-#1169 callers (and tests that pre-date the column) compile unchanged.
    /// </summary>
    internal static GameNightInvitation Reconstitute(
        Guid id,
        string token,
        Guid gameNightId,
        string email,
        GameNightInvitationStatus status,
        DateTimeOffset expiresAt,
        DateTimeOffset? respondedAt,
        Guid? respondedByUserId,
        DateTimeOffset createdAt,
        Guid? createdBy,
        string? respondedByName = null,
        DateTimeOffset? rsvpConfirmationSentAt = null,
        DateTimeOffset? cancellationNoticeSentAt = null,
        string? unsubscribeKey = null,
        DateTimeOffset? reminder24hSentAt = null,
        uint xmin = 0,
        DateTimeOffset? lastResentAt = null)
    {
        return new GameNightInvitation(
            id: id,
            token: token,
            gameNightId: gameNightId,
            email: email,
            status: status,
            expiresAt: expiresAt,
            respondedAt: respondedAt,
            respondedByUserId: respondedByUserId,
            respondedByName: respondedByName,
            createdAt: createdAt,
            createdBy: createdBy,
            rsvpConfirmationSentAt: rsvpConfirmationSentAt,
            cancellationNoticeSentAt: cancellationNoticeSentAt,
            unsubscribeKey: unsubscribeKey,
            reminder24hSentAt: reminder24hSentAt,
            xmin: xmin,
            lastResentAt: lastResentAt);
    }

    /// <summary>
    /// Records that the RSVP confirmation email has been sent for this invitation
    /// (issue #1940 / iso-1 Fix 4).
    /// </summary>
    public void MarkConfirmationSent(DateTimeOffset utcNow)
    {
        RsvpConfirmationSentAt = utcNow;
    }

    /// <summary>
    /// Records that the «the night is cancelled» email has been sent to this invitation (#4853).
    /// </summary>
    public void MarkCancellationNoticeSent(DateTimeOffset utcNow)
    {
        CancellationNoticeSentAt = utcNow;
    }

    /// <summary>
    /// Records that the 24 hour reminder has been sent to this invitation (#4846).
    /// </summary>
    public void MarkReminder24hSent(DateTimeOffset utcNow)
    {
        Reminder24hSentAt = utcNow;
    }

    /// <summary>
    /// Accepts the invitation. Idempotent (D2 b):
    /// Pending→Accepted returns <c>true</c>; Accepted→Accepted no-ops returns <c>false</c>;
    /// Declined throws (caller maps to 409); Expired/Cancelled throws (caller maps to 410).
    /// </summary>
    /// <param name="userId">Optional responder identity (cookie-authenticated only).</param>
    /// <param name="utcNow">Clock reading used for the transition timestamp.</param>
    /// <param name="respondedByName">
    /// Optional guest-supplied display name (issue #1169). Trimmed and capped at
    /// <see cref="MaxRespondedByNameLength"/> chars. Null/whitespace becomes null
    /// (treated as "anonymous"). Only persisted when the call transitions state
    /// (idempotent same-state replays do not overwrite a prior name).
    /// </param>
    public bool Accept(Guid? userId, DateTimeOffset utcNow, string? respondedByName = null)
    {
        return Respond(GameNightInvitationStatus.Accepted, userId, utcNow, respondedByName);
    }

    /// <summary>
    /// Declines the invitation. Idempotent (D2 b) — symmetric to <see cref="Accept"/>.
    /// </summary>
    /// <param name="userId">Optional responder identity (cookie-authenticated only).</param>
    /// <param name="utcNow">Clock reading used for the transition timestamp.</param>
    /// <param name="respondedByName">Optional guest-supplied display name (issue #1169).</param>
    public bool Decline(Guid? userId, DateTimeOffset utcNow, string? respondedByName = null)
    {
        return Respond(GameNightInvitationStatus.Declined, userId, utcNow, respondedByName);
    }

    /// <summary>
    /// #4921: the answer the ACCOUNT that answered this invitation gives again, from the app. The token
    /// path refuses a switch (D2 b) because a public link replayed must not flip an answer; an account
    /// that is the responder is not a replay, and changing one's mind is what the member RSVPs allow,
    /// so for them the switch is admitted — the seat check is the caller's. Same answer → <c>false</c>;
    /// another account, or a cancelled or expired invitation → <see cref="InvalidOperationException"/>.
    /// </summary>
    public bool ChangeAnswer(GameNightInvitationStatus desired, Guid userId, DateTimeOffset utcNow)
    {
        if (desired is not (GameNightInvitationStatus.Accepted or GameNightInvitationStatus.Declined))
        {
            throw new ArgumentOutOfRangeException(nameof(desired), desired, "An answer is Accepted or Declined.");
        }

        if (userId == Guid.Empty || RespondedByUserId != userId)
        {
            throw new InvalidOperationException("Only the account that answered this invitation can change the answer.");
        }

        if (Status == GameNightInvitationStatus.Cancelled || Status == GameNightInvitationStatus.Expired)
        {
            throw new InvalidOperationException($"Cannot respond to invitation in status {Status}.");
        }

        if (Status == desired)
        {
            return false;
        }

        Status = desired;
        RespondedAt = utcNow;

        AddDomainEvent(new GameNightInvitationRespondedEvent(
            gameNightInvitationId: Id,
            gameNightId: GameNightId,
            token: Token,
            status: desired,
            respondedByUserId: userId));

        return true;
    }

    /// <summary>
    /// Cancels a pending or accepted invitation (organizer revokes, or parent GameNight
    /// is cancelled). Idempotent: cancelling an already-cancelled invitation is a no-op.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// When the invitation is in <see cref="GameNightInvitationStatus.Declined"/> or
    /// <see cref="GameNightInvitationStatus.Expired"/> (no transition path defined).
    /// </exception>
    public void Cancel(DateTimeOffset utcNow)
    {
        switch (Status)
        {
            case GameNightInvitationStatus.Cancelled:
                return; // idempotent
            case GameNightInvitationStatus.Pending:
            case GameNightInvitationStatus.Accepted:
                Status = GameNightInvitationStatus.Cancelled;
                RespondedAt = utcNow;
                return;
            case GameNightInvitationStatus.Declined:
            case GameNightInvitationStatus.Expired:
                throw new InvalidOperationException(
                    $"Cannot cancel invitation in status {Status}.");
            default:
                throw new InvalidOperationException(
                    $"Unknown invitation status: {Status}.");
        }
    }

    /// <summary>
    /// True iff the invitation is still <see cref="GameNightInvitationStatus.Pending"/>
    /// and the cutoff has passed. Terminal states (Accepted/Declined/Cancelled) are not
    /// considered expired — expiry only matters for un-responded invitations.
    /// </summary>
    public bool IsExpired(DateTimeOffset utcNow)
    {
        return Status == GameNightInvitationStatus.Pending && utcNow >= ExpiresAt;
    }

    private bool Respond(
        GameNightInvitationStatus desired,
        Guid? userId,
        DateTimeOffset utcNow,
        string? respondedByName = null)
    {
        // Terminal lifecycle states block all responses (caller maps to 410).
        if (Status == GameNightInvitationStatus.Cancelled ||
            Status == GameNightInvitationStatus.Expired)
        {
            throw new InvalidOperationException(
                $"Cannot respond to invitation in status {Status}.");
        }

        // Implicit expiry on read: pending invitation past cutoff is treated as expired.
        if (Status == GameNightInvitationStatus.Pending && utcNow >= ExpiresAt)
        {
            throw new InvalidOperationException(
                "Cannot respond to invitation: it has expired.");
        }

        // Idempotent same-response (D2 b): no transition, no event, no name overwrite.
        if (Status == desired)
        {
            return false;
        }

        // Switching between Accepted ⇄ Declined is rejected (caller maps to 409).
        if (Status != GameNightInvitationStatus.Pending)
        {
            throw new InvalidOperationException(
                $"Cannot change response: invitation is already {Status}.");
        }

        Status = desired;
        RespondedAt = utcNow;
        RespondedByUserId = userId;
        RespondedByName = NormalizeRespondedByName(respondedByName);

        AddDomainEvent(new GameNightInvitationRespondedEvent(
            gameNightInvitationId: Id,
            gameNightId: GameNightId,
            token: Token,
            status: desired,
            respondedByUserId: userId));

        return true;
    }

    /// <summary>
    /// Trims and caps the guest-supplied display name. Whitespace-only and
    /// empty values become null so downstream consumers do not need to
    /// distinguish "" from "no name given". Defense-in-depth against
    /// validators that have been bypassed (the FluentValidation rule on the
    /// command is still the primary gate, so length overflow there returns
    /// 400 before reaching the aggregate).
    /// </summary>
    private static string? NormalizeRespondedByName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        return trimmed.Length <= MaxRespondedByNameLength
            ? trimmed
            : trimmed[..MaxRespondedByNameLength];
    }
}
