namespace Api.Infrastructure.Entities;

/// <summary>
/// #5449: persistence model of <c>EmailChangeRequest</c>. Its own table, apart from <c>email_verifications</c>, so a
/// confirmation token of a change is not a registration verification token, and the reverse.
/// </summary>
public class EmailChangeRequestEntity
{
    required public Guid Id { get; set; }
    required public Guid UserId { get; set; }
    required public string CurrentEmail { get; set; }
    required public string NewEmail { get; set; }
    required public string ConfirmTokenHash { get; set; }
    required public string CancelTokenHash { get; set; }
    required public DateTime CreatedAt { get; set; }
    required public DateTime ExpiresAt { get; set; }
    public DateTime? ConfirmedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public DateTime? SupersededAt { get; set; }

    /// <summary>The verification the account had on <see cref="CurrentEmail"/> at the confirmation; null before it.</summary>
    public bool? PreviousEmailVerified { get; set; }
    public DateTime? PreviousEmailVerifiedAt { get; set; }
    public DateTime? PreviousVerificationGracePeriodEndsAt { get; set; }
    public DateTime? RevertedAt { get; set; }

    /// <summary>Postgres <c>xmin</c>, the optimistic concurrency token (ADR-060). A system column: no migration adds it.</summary>
    public uint Xmin { get; set; }

    public UserEntity User { get; set; } = null!;
}
