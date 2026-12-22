using Api.BoundedContexts.Authentication.Domain.Events;
using Api.SharedKernel.Domain.Entities;

namespace Api.BoundedContexts.Authentication.Domain.Entities;

/// <summary>
/// #5449: a request to move an account to another address, waiting for the owner of that address to follow the
/// confirmation link. Until then the account stays on <see cref="CurrentEmail"/>, with its verification, and the new
/// address occupies nothing: it is not on <c>users</c>, so nothing stops another account from taking it, and the
/// uniqueness is checked when the link is followed.
/// </summary>
/// <remarks>
/// <para>
/// Two links, two tokens, each stored as a hash: the confirmation goes to <see cref="NewEmail"/>, the cancellation to
/// <see cref="CurrentEmail"/>. They live in their own columns of their own table, so neither one can be spent on the
/// other's endpoint, nor on the registration verification (<c>email_verifications</c>).
/// </para>
/// <para>
/// A request is open until it is confirmed, cancelled, superseded by a later request of the same user, or expired.
/// A request is made also when the new address belongs to another account (no confirmation is sent then): the answer
/// to the user is the same, and a later request must void it like any other.
/// </para>
/// <para>
/// A confirmed request can still be <b>reverted</b> for <see cref="RevertWindow"/>, from the link of the notice (user's
/// decision, 2026-12-21). Who holds a stolen session on an account without a password confirms at once from an address
/// of his own, and the link of the real owner would otherwise be worth nothing. So the confirmation keeps, on the
/// request, the verification the account had on <see cref="CurrentEmail"/>, and the revert gives it back.
/// </para>
/// <para>
/// Optimistic concurrency on Postgres <c>xmin</c> (ADR-060, <see cref="Xmin"/>): a confirmation and a cancellation of the
/// same request at the same instant cannot both be written, the second gets a 409.
/// </para>
/// </remarks>
internal sealed class EmailChangeRequest : AggregateRoot<Guid>
{
    /// <summary>How long both links work: the same day the registration verification gives.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    /// <summary>How long after the confirmation the link of the notice still brings the account back.</summary>
    public static readonly TimeSpan RevertWindow = TimeSpan.FromDays(7);

    public Guid UserId { get; private set; }

    /// <summary>The address the account was on when the change was asked, and where the notice went.</summary>
    public string CurrentEmail { get; private set; } = string.Empty;

    /// <summary>The address asked for, normalized as <c>Email</c> normalizes it.</summary>
    public string NewEmail { get; private set; } = string.Empty;

    public string ConfirmTokenHash { get; private set; } = string.Empty;
    public string CancelTokenHash { get; private set; } = string.Empty;
    public DateTime CreatedAt { get; private set; }
    public DateTime ExpiresAt { get; private set; }
    public DateTime? ConfirmedAt { get; private set; }
    public DateTime? CancelledAt { get; private set; }
    public DateTime? SupersededAt { get; private set; }

    /// <summary>
    /// The verification the account had on <see cref="CurrentEmail"/> when the change was confirmed; null until then.
    /// The revert gives it back as it was, grace period included.
    /// </summary>
    public bool? PreviousEmailVerified { get; private set; }

    public DateTime? PreviousEmailVerifiedAt { get; private set; }

    public DateTime? PreviousVerificationGracePeriodEndsAt { get; private set; }

    /// <summary>When the owner of the old address brought the account back to it, after the confirmation.</summary>
    public DateTime? RevertedAt { get; private set; }

    /// <summary>The Postgres <c>xmin</c> the request was read with (ADR-060); 0 for one not saved yet.</summary>
    public uint Xmin { get; private set; }

    private EmailChangeRequest(Guid id) : base(id) { }

    /// <summary>For the repository, which restores every column with <see cref="RestoreState"/>.</summary>
    internal static EmailChangeRequest CreateForHydration(Guid id) => new(id);

    public static EmailChangeRequest Create(
        Guid userId,
        string currentEmail,
        string newEmail,
        string confirmTokenHash,
        string cancelTokenHash,
        DateTime now)
    {
        if (userId == Guid.Empty)
            throw new ArgumentException("User id cannot be empty", nameof(userId));
        ArgumentException.ThrowIfNullOrWhiteSpace(currentEmail);
        ArgumentException.ThrowIfNullOrWhiteSpace(newEmail);
        ArgumentException.ThrowIfNullOrWhiteSpace(confirmTokenHash);
        ArgumentException.ThrowIfNullOrWhiteSpace(cancelTokenHash);
        if (string.Equals(confirmTokenHash, cancelTokenHash, StringComparison.Ordinal))
            throw new ArgumentException("The two links must carry different tokens", nameof(cancelTokenHash));

        var request = new EmailChangeRequest(Guid.NewGuid())
        {
            UserId = userId,
            CurrentEmail = currentEmail,
            NewEmail = newEmail,
            ConfirmTokenHash = confirmTokenHash,
            CancelTokenHash = cancelTokenHash,
            CreatedAt = now,
            ExpiresAt = now.Add(Lifetime),
        };
        request.AddDomainEvent(new EmailChangeRequestedEvent(request.Id, userId, currentEmail, newEmail));
        return request;
    }

    public bool IsConfirmed => ConfirmedAt is not null;

    /// <summary>Neither confirmed, cancelled nor superseded; it may still be expired.</summary>
    public bool IsOpen => ConfirmedAt is null && CancelledAt is null && SupersededAt is null;

    public bool IsExpired(DateTime now) => now >= ExpiresAt;

    /// <summary>Open and not expired: the only state in which the confirmation link moves the account.</summary>
    public bool CanBeConfirmed(DateTime now) => IsOpen && !IsExpired(now);

    public bool IsReverted => RevertedAt is not null;

    /// <summary>
    /// Confirmed, not reverted yet, and confirmed less than <see cref="RevertWindow"/> ago. Whether the account is still
    /// where this request put it, and whether its old address is still free, is for the caller to check: they are not
    /// on the request.
    /// </summary>
    public bool CanBeReverted(DateTime now) =>
        ConfirmedAt is { } confirmedAt && RevertedAt is null && now < confirmedAt.Add(RevertWindow);

    /// <summary>
    /// The owner of <see cref="NewEmail"/> followed the link. The verification the account had on
    /// <see cref="CurrentEmail"/> is kept here, for <see cref="Revert"/>.
    /// </summary>
    public void Confirm(
        DateTime now,
        bool previousEmailVerified,
        DateTime? previousEmailVerifiedAt,
        DateTime? previousVerificationGracePeriodEndsAt)
    {
        if (!CanBeConfirmed(now))
            throw new InvalidOperationException("Only an open, unexpired email change request can be confirmed");

        ConfirmedAt = now;
        PreviousEmailVerified = previousEmailVerified;
        PreviousEmailVerifiedAt = previousEmailVerifiedAt;
        PreviousVerificationGracePeriodEndsAt = previousVerificationGracePeriodEndsAt;
    }

    /// <summary>The owner of the current address stopped it. Idempotent; a confirmed request cannot be cancelled.</summary>
    public void Cancel(DateTime now)
    {
        if (IsConfirmed)
            throw new InvalidOperationException("A confirmed email change request cannot be cancelled");

        if (CancelledAt is not null)
            return;

        CancelledAt = now;
        AddDomainEvent(new EmailChangeCancelledEvent(Id, UserId, CurrentEmail, NewEmail));
    }

    /// <summary>
    /// The owner of <see cref="CurrentEmail"/> brought the account back, within <see cref="RevertWindow"/> of the
    /// confirmation. The account is moved by the caller, with the verification kept by <see cref="Confirm"/>.
    /// </summary>
    public void Revert(DateTime now)
    {
        if (!CanBeReverted(now))
            throw new InvalidOperationException(
                "Only a confirmed email change, not reverted yet and within its window, can be reverted");

        RevertedAt = now;
        AddDomainEvent(new EmailChangeRevertedEvent(Id, UserId, CurrentEmail, NewEmail));
    }

    /// <summary>A later request of the same user voids this one, so only the last link works.</summary>
    public void Supersede(DateTime now)
    {
        if (IsOpen)
            SupersededAt = now;
    }

    internal void RestoreState(
        Guid userId,
        string currentEmail,
        string newEmail,
        string confirmTokenHash,
        string cancelTokenHash,
        DateTime createdAt,
        DateTime expiresAt,
        DateTime? confirmedAt,
        DateTime? cancelledAt,
        DateTime? supersededAt,
        bool? previousEmailVerified,
        DateTime? previousEmailVerifiedAt,
        DateTime? previousVerificationGracePeriodEndsAt,
        DateTime? revertedAt,
        uint xmin)
    {
        UserId = userId;
        CurrentEmail = currentEmail;
        NewEmail = newEmail;
        ConfirmTokenHash = confirmTokenHash;
        CancelTokenHash = cancelTokenHash;
        CreatedAt = createdAt;
        ExpiresAt = expiresAt;
        ConfirmedAt = confirmedAt;
        CancelledAt = cancelledAt;
        SupersededAt = supersededAt;
        PreviousEmailVerified = previousEmailVerified;
        PreviousEmailVerifiedAt = previousEmailVerifiedAt;
        PreviousVerificationGracePeriodEndsAt = previousVerificationGracePeriodEndsAt;
        RevertedAt = revertedAt;
        Xmin = xmin;
    }
}
