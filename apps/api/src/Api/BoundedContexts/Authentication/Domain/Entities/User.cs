using Api.BoundedContexts.Authentication.Domain.Constants;
using Api.BoundedContexts.Authentication.Domain.Events;
using Api.BoundedContexts.Authentication.Domain.ValueObjects;
using Api.Middleware.Exceptions; // C3: ConflictException (HTTP 409 mapping)
using Api.SharedKernel.Domain.ValueObjects;
using Api.SharedKernel.Domain.Enums; // Epic #4068: UserAccountStatus (moved to SharedKernel)
using Api.SharedKernel.Domain.Entities;
using Api.SharedKernel.Domain.Exceptions;

namespace Api.BoundedContexts.Authentication.Domain.Entities;

/// <summary>
/// User aggregate root.
/// Represents an authenticated user in the system with identity, credentials, and role.
/// </summary>
public sealed class User : AggregateRoot<Guid>
{
    public Email Email { get; private set; }
    public string DisplayName { get; private set; }
    /// <summary>
    /// User's password hash. Null for OAuth-only users that have never set a password (C2/C3 fix).
    /// </summary>
    public PasswordHash? PasswordHash { get; private set; }
    public Role Role { get; private set; }
    public UserTier Tier { get; private set; }
    public UserAccountStatus Status { get; private set; } // Epic #4068 (replaces IsSuspended)
    public DateTime CreatedAt { get; private set; }
    public bool IsDemoAccount { get; private set; }

    // Suspension properties
    public bool IsSuspended { get; private set; }
    public DateTime? SuspendedAt { get; private set; }
    public string? SuspendReason { get; private set; }

    // User preferences
    public string Language { get; private set; }
    public bool EmailNotifications { get; private set; }
    public string Theme { get; private set; }
    public int DataRetentionDays { get; private set; }

    // Privacy preferences
    public bool ShowProfile { get; private set; } = true;
    public bool ShowActivity { get; private set; } = true;
    public bool ShowLibrary { get; private set; } = true;

    /// <summary>
    /// #5447: «they can find me by name». Off by default: the user search finds the account only for who already played
    /// with it (<c>PlayerFindability</c>). On, anyone with an account finds it by name, and can propose it a seat.
    /// </summary>
    public bool FindableByName { get; private set; }

    // Gamification properties (Issue #3141)
    public int Level { get; private set; }
    public int ExperiencePoints { get; private set; }

    // Account lockout properties (Issue #3339)
    public int FailedLoginAttempts { get; private set; }
    public DateTime? LockedUntil { get; private set; }

    // Email verification properties (Issue #3672)
    public bool EmailVerified { get; private set; }
    public DateTime? EmailVerifiedAt { get; private set; }
    public DateTime? VerificationGracePeriodEndsAt { get; private set; }

    // 2FA properties (DDD Value Objects)
    public TotpSecret? TotpSecret { get; private set; }
    public bool IsTwoFactorEnabled { get; private set; }
    public DateTime? TwoFactorEnabledAt { get; private set; }

    // Backup codes collection (DDD)
    private readonly List<BackupCode> _backupCodes = new();
    public IReadOnlyCollection<BackupCode> BackupCodes => _backupCodes.AsReadOnly();

    // Admin invitation properties (admin invitation flow)
    public Guid? InvitedByUserId { get; private set; }
    public DateTime? InvitationExpiresAt { get; private set; }

    // Onboarding preferences (Issue #124: Invitation system)
    public List<string>? Interests { get; private set; }

    // Profile & Onboarding
    public string? AvatarUrl { get; private set; }
    public string? Bio { get; private set; }
    public DateTime? OnboardingWizardSeenAt { get; private set; }
    public DateTime? OnboardingDismissedAt { get; private set; }

    // Issue #323: Onboarding completion tracking
    public bool OnboardingCompleted { get; private set; }
    public bool OnboardingSkipped { get; private set; }
    public DateTime? OnboardingCompletedAt { get; private set; }

    // Navigation properties (not part of domain model, for EF Core only)
    private readonly List<Session> _sessions = new();
    private readonly List<OAuthAccount> _oauthAccounts = new();
    public IReadOnlyCollection<Session> Sessions => _sessions.AsReadOnly();
    public IReadOnlyCollection<OAuthAccount> OAuthAccounts => _oauthAccounts.AsReadOnly();

    /// <summary>
    /// Private constructor for EF Core.
    /// </summary>
#pragma warning disable CS8618 // Non-nullable property must contain a non-null value when exiting constructor
    private User() : base()
#pragma warning restore CS8618
    {
    }

    /// <summary>
    /// Creates a new user. <paramref name="language"/> is the language the account starts with (#4783);
    /// without it, or with one the product cannot write in, it is <see cref="UserLanguage.Default"/>.
    /// </summary>
    public User(
        Guid id,
        Email email,
        string displayName,
        PasswordHash passwordHash,
        Role role,
        UserTier? tier = null,
        string? language = null) : base(id)
    {
        Email = email ?? throw new ArgumentNullException(nameof(email));
        DisplayName = displayName ?? throw new ArgumentNullException(nameof(displayName));
        PasswordHash = passwordHash ?? throw new ArgumentNullException(nameof(passwordHash));
        Role = role ?? throw new ArgumentNullException(nameof(role));
        Tier = tier ?? UserTier.Free; // Default to Free tier
        Status = UserAccountStatus.Active; // Epic #4068
        CreatedAt = DateTime.UtcNow;

        // Default preferences
        Language = UserLanguage.Resolve(language);
        EmailNotifications = true;
        Theme = "system";
        DataRetentionDays = 90;

        // Default privacy settings
        ShowProfile = true;
        ShowActivity = true;
        ShowLibrary = true;

        // Default gamification (Issue #3141)
        Level = 1;
        ExperiencePoints = 0;

        // Default lockout state (Issue #3339)
        FailedLoginAttempts = 0;
        LockedUntil = null;

        IsTwoFactorEnabled = false;
    }

    /// <summary>
    /// Creates a new user in Pending state (admin-provisioned, no password yet).
    /// The user must activate their account via invitation to set a password and become Active.
    /// </summary>
    /// <param name="email">The user's email address.</param>
    /// <param name="displayName">The user's display name.</param>
    /// <param name="role">The assigned role.</param>
    /// <param name="tier">The assigned subscription tier.</param>
    /// <param name="invitedByUserId">The ID of the admin who created this invitation.</param>
    /// <param name="expiresAt">When the invitation expires (UTC).</param>
    /// <param name="timeProvider">Time provider for testability.</param>
    /// <returns>A new User in Pending state.</returns>
    public static User CreatePending(
        Email email,
        string displayName,
        Role role,
        UserTier tier,
        Guid invitedByUserId,
        DateTime expiresAt,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(email);
        ArgumentNullException.ThrowIfNull(displayName);
        ArgumentNullException.ThrowIfNull(role);
        ArgumentNullException.ThrowIfNull(tier);
        ArgumentNullException.ThrowIfNull(timeProvider);

        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = email,
            DisplayName = displayName,
            PasswordHash = null,
            Role = role,
            Tier = tier,
            Status = UserAccountStatus.Pending,
            CreatedAt = timeProvider.GetUtcNow().UtcDateTime,
            InvitedByUserId = invitedByUserId,
            InvitationExpiresAt = expiresAt,
            EmailVerified = false,

            // Default preferences
            Language = UserLanguage.Default,
            EmailNotifications = true,
            Theme = "system",
            DataRetentionDays = 90,

            // Default privacy settings
            ShowProfile = true,
            ShowActivity = true,
            ShowLibrary = true,

            // Default gamification (Issue #3141)
            Level = 1,
            ExperiencePoints = 0,

            // Default lockout state (Issue #3339)
            FailedLoginAttempts = 0,
            LockedUntil = null,

            IsTwoFactorEnabled = false,
        };

        user.AddDomainEvent(new UserProvisionedEvent(
            user.Id,
            email.Value,
            displayName,
            role.Value,
            tier.Value,
            invitedByUserId));

        return user;
    }

    /// <summary>
    /// Creates a new user authenticated through an OAuth provider (C3+I8).
    /// PasswordHash is left null as the canonical "OAuth-only" marker — the legacy
    /// behaviour of stamping a 32-byte random Base64 string into PasswordHash is
    /// removed because that value was never a valid PBKDF2 hash and made the
    /// account silently non-recoverable via local password change.
    /// EmailVerified is true: the OAuth provider has already validated the address.
    /// </summary>
    public static User CreateForOAuth(
        Guid id,
        Email email,
        string displayName,
        Role role,
        UserTier? tier,
        string oauthProvider,
        TimeProvider timeProvider,
        string? language = null)
    {
        ArgumentNullException.ThrowIfNull(email);
        ArgumentNullException.ThrowIfNull(displayName);
        ArgumentNullException.ThrowIfNull(role);
        ArgumentException.ThrowIfNullOrWhiteSpace(oauthProvider);
        ArgumentNullException.ThrowIfNull(timeProvider);

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var user = new User
        {
            Id = id,
            Email = email,
            DisplayName = displayName,
            PasswordHash = null,                // OAuth-only marker (C3)
            Role = role,
            Tier = tier ?? UserTier.Free,
            Status = UserAccountStatus.Active,
            CreatedAt = now,
            EmailVerified = true,               // Provider has already verified
            EmailVerifiedAt = now,
            VerificationGracePeriodEndsAt = null,

            // Default preferences (mirror standard User ctor defaults)
            Language = UserLanguage.Resolve(language),
            EmailNotifications = true,
            Theme = "system",
            DataRetentionDays = 90,

            // Default privacy settings
            ShowProfile = true,
            ShowActivity = true,
            ShowLibrary = true,

            // Default gamification (Issue #3141)
            Level = 1,
            ExperiencePoints = 0,

            // Default lockout state (Issue #3339)
            FailedLoginAttempts = 0,
            LockedUntil = null,

            IsTwoFactorEnabled = false,
        };

        user.AddDomainEvent(new UserCreatedViaOAuthEvent(id, email.Value, oauthProvider));
        return user;
    }

    /// <summary>
    /// Activates a pending user account from an invitation.
    /// Transitions the user from Pending to Active, sets their password, and marks email as verified.
    /// </summary>
    /// <param name="passwordHash">The user's chosen password hash.</param>
    /// <param name="timeProvider">Time provider for testability.</param>
    /// <param name="language">
    /// The language of the person activating the account (#4783), or null to leave the one the account
    /// was provisioned with.
    /// </param>
    /// <exception cref="InvalidOperationException">Thrown when user is not in Pending status.</exception>
    /// <remarks>
    /// #5515: <see cref="InvitedByUserId"/> is null when the admin who invited them has deleted the account since. The
    /// invitation stays theirs to accept, and the event says so with a null inviter.
    /// </remarks>
    public void ActivateFromInvitation(
        PasswordHash passwordHash, TimeProvider timeProvider, string? language = null)
    {
        ArgumentNullException.ThrowIfNull(passwordHash);
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (Status != UserAccountStatus.Pending)
            throw new InvalidOperationException("Only users in Pending status can be activated from an invitation.");

        PasswordHash = passwordHash;
        Status = UserAccountStatus.Active;
        // #4783: the account was provisioned with the default language, with no browser in front of it; the
        // person activating it has one. A caller that knows nothing leaves what is there.
        if (language is not null)
            Language = UserLanguage.Resolve(language);
        EmailVerified = true;
        EmailVerifiedAt = timeProvider.GetUtcNow().UtcDateTime;
        VerificationGracePeriodEndsAt = null;

        AddDomainEvent(new UserActivatedFromInvitationEvent(
            Id,
            Email.Value,
            Role.Value,
            Tier.Value,
            InvitedByUserId));
    }

    /// <summary>
    /// Verifies if the provided password is correct.
    /// Returns false for OAuth-only users that have no password set (C2 fix).
    /// </summary>
    public bool VerifyPassword(string plaintextPassword)
    {
        if (PasswordHash is null)
        {
            return false;
        }

        return PasswordHash.Verify(plaintextPassword);
    }

    /// <summary>
    /// Changes the user's password (requires current password verification).
    /// </summary>
    /// <exception cref="ConflictException">Thrown when the user is OAuth-only
    /// (PasswordHash is null), so there is no current password to compare against.
    /// Maps to HTTP 409 with an actionable message instead of a misleading 400
    /// "Current password is incorrect".</exception>
    public void ChangePassword(string currentPassword, PasswordHash newPasswordHash)
    {
        // C3: short-circuit OAuth-only users (PasswordHash == null) before
        // VerifyPassword. Without this guard, VerifyPassword returns false
        // (null-safe since #01) and the user gets the misleading
        // "Current password is incorrect" error.
        if (PasswordHash is null)
            throw new ConflictException(
                "Cannot change password for an OAuth-only account. " +
                "Set a password via account settings first.");

        if (!VerifyPassword(currentPassword))
            throw new DomainException("Current password is incorrect");

        PasswordHash = newPasswordHash;
        AddDomainEvent(new PasswordChangedEvent(Id));
    }

    /// <summary>
    /// Updates the user's password (admin-only operation, no current password required).
    /// Use this in admin password reset scenarios.
    /// </summary>
    public void UpdatePassword(PasswordHash newPasswordHash)
    {
        PasswordHash = newPasswordHash;
        AddDomainEvent(new PasswordResetEvent(Id));
    }

    /// <summary>
    /// Marks this user as a demo account.
    /// Demo accounts can authenticate without password validation for demonstration purposes.
    /// </summary>
    public void MarkAsDemoAccount()
    {
        IsDemoAccount = true;
    }

    /// <summary>
    /// Suspends the user account. Suspended users cannot login.
    /// Epic #4068: Updated to use UserAccountStatus
    /// </summary>
    public void Suspend(string? reason = null, TimeProvider? timeProvider = null)
    {
        if (Status == UserAccountStatus.Suspended)
            throw new DomainException("User is already suspended");
        if (Status == UserAccountStatus.Banned)
            throw new DomainException("Cannot suspend banned user");

        Status = UserAccountStatus.Suspended;
        IsSuspended = true;
        // R2: optional TimeProvider; defaults to TimeProvider.System for
        // backward compatibility with the 100+ existing call sites that
        // don't pass one.
        SuspendedAt = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        SuspendReason = reason;
        AddDomainEvent(new UserSuspendedEvent(Id, reason));
    }

    /// <summary>
    /// Bans the user account permanently (Epic #4068)
    /// </summary>
    public void Ban(string reason, TimeProvider? timeProvider = null)
    {
        if (Status == UserAccountStatus.Banned)
            throw new DomainException("User is already banned");

        Status = UserAccountStatus.Banned;
        IsSuspended = true; // Maintain backward compat
        // R2: optional TimeProvider for testability.
        SuspendedAt = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        SuspendReason = reason;
        AddDomainEvent(new UserSuspendedEvent(Id, reason)); // Reuse event
    }

    /// <summary>
    /// Unsuspends (reactivates) the user account.
    /// Epic #4068: Updated to use UserAccountStatus
    /// </summary>
    public void Unsuspend()
    {
        if (!IsSuspended)
            throw new DomainException("User is not suspended");
        if (Status == UserAccountStatus.Banned)
            throw new DomainException("Cannot unsuspend banned user - use Unban instead");

        Status = UserAccountStatus.Active;
        IsSuspended = false;
        SuspendedAt = null;
        SuspendReason = null;
        AddDomainEvent(new UserUnsuspendedEvent(Id));
    }

    /// <summary>
    /// Unbans the user account (Epic #4068)
    /// </summary>
    public void Unban()
    {
        if (Status != UserAccountStatus.Banned)
            throw new DomainException("User is not banned");

        Status = UserAccountStatus.Active;
        IsSuspended = false;
        SuspendedAt = null;
        SuspendReason = null;
        AddDomainEvent(new UserUnsuspendedEvent(Id));
    }

    /// <summary>
    /// Checks if the user can authenticate (not suspended/banned).
    /// Epic #4068: Updated to check UserAccountStatus
    /// </summary>
    public bool CanAuthenticate() => Status == UserAccountStatus.Active;

    /// <summary>
    /// Updates the user's email address.
    /// </summary>
    public void UpdateEmail(Email newEmail)
    {
        ArgumentNullException.ThrowIfNull(newEmail);
        if (Email == newEmail)
            return; // No change

        var oldEmail = Email;
        Email = newEmail;
        AddDomainEvent(new EmailChangedEvent(Id, oldEmail, newEmail));
    }

    /// <summary>
    /// #5449: moves the account to an address whose owner has just followed the confirmation link sent there. Following
    /// it proves the address, so the account is verified on it, whatever it was on the old one; the grace period of an
    /// unverified account ends here.
    /// </summary>
    /// <remarks>
    /// Raises <see cref="EmailChangedEvent"/>, not <see cref="EmailVerifiedEvent"/>: the account changed address, it did
    /// not finish its registration. <see cref="UpdateEmail"/> stays as it is for the admin panel, which is out of #5449.
    /// </remarks>
    public void ConfirmEmailChange(Email newEmail, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(newEmail);

        if (Email != newEmail)
        {
            var oldEmail = Email;
            Email = newEmail;
            AddDomainEvent(new EmailChangedEvent(Id, oldEmail, newEmail));
        }

        EmailVerified = true;
        EmailVerifiedAt = now;
        VerificationGracePeriodEndsAt = null;
    }

    /// <summary>
    /// #5449: brings the account back to the address it had before a confirmed change, because the owner of that address
    /// followed the link of the notice. The verification is the one the account had there, as the change request kept
    /// it at the confirmation, grace period included: what the account had given up comes back as it was.
    /// </summary>
    /// <remarks>Raises <see cref="EmailChangedEvent"/>, as every move of the address does.</remarks>
    public void RevertEmailChange(
        Email previousEmail,
        bool emailVerified,
        DateTime? emailVerifiedAt,
        DateTime? verificationGracePeriodEndsAt)
    {
        ArgumentNullException.ThrowIfNull(previousEmail);

        if (Email != previousEmail)
        {
            var abandonedEmail = Email;
            Email = previousEmail;
            AddDomainEvent(new EmailChangedEvent(Id, abandonedEmail, previousEmail));
        }

        EmailVerified = emailVerified;
        EmailVerifiedAt = emailVerifiedAt;
        VerificationGracePeriodEndsAt = verificationGracePeriodEndsAt;
    }

    /// <summary>
    /// Updates the user's display name.
    /// </summary>
    public void UpdateDisplayName(string newDisplayName)
    {
        if (string.IsNullOrWhiteSpace(newDisplayName))
            throw new ValidationException(nameof(DisplayName), "Display name cannot be empty");

        if (string.Equals(DisplayName, newDisplayName, StringComparison.Ordinal))
            return; // No change

        DisplayName = newDisplayName;
    }

    /// <summary>
    /// Assigns a new role to the user.
    /// </summary>
    public void AssignRole(Role newRole, Role requesterRole)
    {
        ArgumentNullException.ThrowIfNull(newRole);
        ArgumentNullException.ThrowIfNull(requesterRole);

        // Only SuperAdmin can assign roles
        if (!requesterRole.IsSuperAdmin())
            throw new DomainException("Only the SuperAdmin can assign roles");

        // Cannot assign SuperAdmin role (it's seeded, not assignable)
        if (newRole.IsSuperAdmin())
            throw new DomainException("SuperAdmin role cannot be assigned — it is created during system seed only");

        // Cannot change a SuperAdmin's role (immutable)
        if (this.Role.IsSuperAdmin())
            throw new DomainException("SuperAdmin role is immutable and cannot be changed");

        var oldRole = this.Role;
        Role = newRole;
        AddDomainEvent(new RoleChangedEvent(Id, oldRole, newRole));
    }

    /// <summary>
    /// Updates the user's role (superadmin-only operation).
    /// Use this in admin handlers where authorization is already verified.
    /// </summary>
    public void UpdateRole(Role newRole)
    {
        ArgumentNullException.ThrowIfNull(newRole);

        // SuperAdmin role is immutable
        if (this.Role.IsSuperAdmin())
            throw new DomainException("SuperAdmin role is immutable and cannot be changed");

        // Cannot promote to SuperAdmin via UpdateRole
        if (newRole.IsSuperAdmin())
            throw new DomainException("SuperAdmin role cannot be assigned — it is created during system seed only");

        if (this.Role == newRole)
            return; // No change

        var oldRole = this.Role;
        Role = newRole;
        AddDomainEvent(new RoleChangedEvent(Id, oldRole, newRole));
    }

    /// <summary>
    /// Sets the user's level (admin-only operation).
    /// Issue #3141: Allow admins to manually adjust user level.
    /// </summary>
    /// <param name="level">New level value (must be 0-100)</param>
    /// <exception cref="ArgumentException">Thrown when level is out of range</exception>
    public void SetLevel(int level)
    {
        if (level < 0)
            throw new ArgumentException("Level cannot be negative", nameof(level));
        if (level > 100)
            throw new ArgumentException("Level cannot exceed 100", nameof(level));

        if (Level == level)
            return; // No change

        var oldLevel = Level;
        Level = level;
        AddDomainEvent(new UserLevelChangedEvent(Id, oldLevel, level));
    }

    /// <summary>
    /// Adds experience points to the user (future gamification).
    /// Issue #3141: Foundation for XP-based level progression.
    /// </summary>
    /// <param name="points">Experience points to add (must be >= 0)</param>
    /// <exception cref="ArgumentException">Thrown when points is negative</exception>
    public void AddExperience(int points)
    {
        if (points < 0)
            throw new ArgumentException("Experience points cannot be negative", nameof(points));

        ExperiencePoints += points;
    }

    #region Account Lockout (Issue #3339)

    /// <summary>
    /// Default maximum failed login attempts before account lockout. #5036: 3, decided by the product owner on
    /// 2026-11-16 (was 5).
    /// </summary>
    public const int DefaultMaxFailedAttempts = 3;

    /// <summary>
    /// Default lockout duration in minutes. #5036: 30, decided by the product owner on 2026-11-16 (was 15).
    /// </summary>
    public const int DefaultLockoutDurationMinutes = 30;

    /// <summary>
    /// Checks if the account is currently locked out.
    /// </summary>
    /// <param name="timeProvider">Optional time provider for testing.</param>
    /// <returns>True if account is locked and lockout period has not expired.</returns>
    public bool IsLockedOut(TimeProvider? timeProvider = null)
    {
        if (LockedUntil == null) return false;
        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        return now < LockedUntil;
    }

    /// <summary>
    /// Gets the remaining lockout duration.
    /// </summary>
    /// <param name="timeProvider">Optional time provider for testing.</param>
    /// <returns>Remaining lockout time, or TimeSpan.Zero if not locked.</returns>
    public TimeSpan GetRemainingLockoutDuration(TimeProvider? timeProvider = null)
    {
        if (LockedUntil == null) return TimeSpan.Zero;
        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var remaining = LockedUntil.Value - now;
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    /// <summary>
    /// Records a failed login attempt and locks account if threshold exceeded.
    /// Issue #3339: Account lockout after failed login attempts.
    /// </summary>
    /// <param name="ipAddress">IP address of the failed attempt (for audit).</param>
    /// <param name="maxAttempts">Maximum failed attempts before lockout (default: <see cref="DefaultMaxFailedAttempts"/>).</param>
    /// <param name="lockoutMinutes">Lockout duration in minutes (default: <see cref="DefaultLockoutDurationMinutes"/>).</param>
    /// <param name="timeProvider">Optional time provider for testing.</param>
    /// <returns>True if account was locked as a result of this attempt.</returns>
    public bool RecordFailedLogin(
        string? ipAddress = null,
        int maxAttempts = DefaultMaxFailedAttempts,
        int lockoutMinutes = DefaultLockoutDurationMinutes,
        TimeProvider? timeProvider = null)
    {
        // If already locked, don't increment counter
        if (IsLockedOut(timeProvider))
            return false;

        // #5036: a lock that has expired starts a new count, so every lock takes maxAttempts wrong passwords again.
        // Without this the counter stays at the threshold, and the first wrong password after the lock expires closes
        // the account for another full lockout.
        if (LockedUntil != null)
        {
            FailedLoginAttempts = 0;
            LockedUntil = null;
        }

        FailedLoginAttempts++;

        if (FailedLoginAttempts >= maxAttempts)
        {
            var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
            LockedUntil = now.AddMinutes(lockoutMinutes);
            AddDomainEvent(new AccountLockedEvent(Id, FailedLoginAttempts, LockedUntil.Value, ipAddress));
            return true;
        }

        return false;
    }

    /// <summary>
    /// Records a successful login and resets the failed attempts counter.
    /// Issue #3339: Reset counter on successful login.
    /// </summary>
    public void RecordSuccessfulLogin()
    {
        if (FailedLoginAttempts > 0 || LockedUntil != null)
        {
            FailedLoginAttempts = 0;
            LockedUntil = null;
        }
    }

    /// <summary>
    /// Manually unlocks the account (admin operation).
    /// Issue #3339: Admin can manually unlock accounts.
    /// </summary>
    /// <param name="adminId">ID of the admin performing the unlock.</param>
    /// <exception cref="DomainException">Thrown when account is not locked.</exception>
    public void Unlock(Guid adminId)
    {
        if (LockedUntil == null && FailedLoginAttempts == 0)
            throw new DomainException("Account is not locked");

        FailedLoginAttempts = 0;
        LockedUntil = null;
        AddDomainEvent(new AccountUnlockedEvent(Id, wasManualUnlock: true, adminId));
    }

    #endregion

    /// <summary>
    /// Enables two-factor authentication for this user with TOTP secret and backup codes.
    /// DDD: Uses TotpSecret and BackupCode value objects.
    /// </summary>
    /// <param name="totpSecret">Encrypted TOTP secret value object.</param>
    /// <param name="backupCodes">List of backup code value objects (optional for testing).</param>
    /// <param name="timeProvider">Optional TimeProvider for testability (R2). Defaults to TimeProvider.System.</param>
    /// <exception cref="ArgumentNullException">Thrown when totpSecret is null.</exception>
    /// <exception cref="DomainException">Thrown when 2FA is already enabled or backup codes are invalid.</exception>
    public void Enable2FA(TotpSecret totpSecret, List<BackupCode>? backupCodes = null, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(totpSecret);


        if (IsTwoFactorEnabled)
            throw new DomainException("Two-factor authentication is already enabled");

        // Validate backup codes if provided
        if (backupCodes != null && backupCodes.Any(bc => bc.IsUsed))
            throw new DomainException("Cannot enable 2FA with used backup codes");

        TotpSecret = totpSecret;
        IsTwoFactorEnabled = true;
        // R2: optional TimeProvider for testability.
        TwoFactorEnabledAt = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;

        // Replace backup codes if provided
        _backupCodes.Clear();
        if (backupCodes != null)
        {
            _backupCodes.AddRange(backupCodes);
        }

        AddDomainEvent(new TwoFactorEnabledEvent(Id, _backupCodes.Count));
    }

    /// <summary>
    /// Disables two-factor authentication for this user.
    /// DDD: Clears TotpSecret and all backup codes.
    /// </summary>
    /// <param name="wasAdminOverride">Whether this was an admin override for account recovery.</param>
    /// <exception cref="DomainException">Thrown when 2FA is not enabled.</exception>
    public void Disable2FA(bool wasAdminOverride = false)
    {
        if (!IsTwoFactorEnabled)
            throw new DomainException("Two-factor authentication is not enabled");

        TotpSecret = null;
        IsTwoFactorEnabled = false;
        TwoFactorEnabledAt = null;
        _backupCodes.Clear();

        AddDomainEvent(new TwoFactorDisabledEvent(Id, wasAdminOverride));
    }

    /// <summary>
    /// Checks if this user requires two-factor authentication.
    /// </summary>
    public bool RequiresTwoFactor() => IsTwoFactorEnabled;

    /// <summary>
    /// Marks a backup code as used.
    /// DDD: Enforces single-use business rule through BackupCode value object.
    /// </summary>
    /// <param name="backupCodeHash">The hash of the backup code to mark as used.</param>
    /// <param name="usedAt">The timestamp when the code was used.</param>
    /// <exception cref="DomainException">Thrown when code not found or already used.</exception>
    public void UseBackupCode(string backupCodeHash, DateTime usedAt)
    {
        var code = _backupCodes.FirstOrDefault(bc => string.Equals(bc.HashedValue, backupCodeHash, StringComparison.Ordinal));
        if (code == null)
            throw new DomainException("Backup code not found");

        code.MarkAsUsed(usedAt);
    }

    /// <summary>
    /// Gets the count of unused backup codes.
    /// </summary>
    public int GetUnusedBackupCodesCount()
    {
        return _backupCodes.Count(bc => !bc.IsUsed);
    }

    /// <summary>
    /// Checks if a backup code exists and is unused.
    /// </summary>
    public bool HasUnusedBackupCode(string backupCodeHash)
    {
        return _backupCodes.Any(bc => string.Equals(bc.HashedValue, backupCodeHash, StringComparison.Ordinal) && !bc.IsUsed);
    }

    /// <summary>
    /// Links an OAuth provider account to this user.
    /// Business rule: Only one account per provider is allowed.
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when account is null.</exception>
    /// <exception cref="DomainException">Thrown when provider is already linked.</exception>
    public void LinkOAuthAccount(OAuthAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);


        // Validate provider is supported (account constructor already validates this, but check again)
        if (!OAuthAccount.SupportedProviders.Contains(account.Provider))
            throw new ValidationException(nameof(account.Provider), $"Unsupported OAuth provider: {account.Provider}");

        // Business rule: One account per provider
        if (_oauthAccounts.Any(a => a.Provider.Equals(account.Provider, StringComparison.OrdinalIgnoreCase)))
            throw new DomainException($"OAuth provider '{account.Provider}' is already linked to this user");

        _oauthAccounts.Add(account);
        AddDomainEvent(new OAuthAccountLinkedEvent(Id, account.Provider, account.ProviderUserId));
    }

    /// <summary>
    /// Unlinks an OAuth provider account from this user.
    /// Business rule: Cannot unlink if it's the only authentication method (prevents lockout).
    /// </summary>
    /// <exception cref="ValidationException">Thrown when provider is null or empty.</exception>
    /// <exception cref="DomainException">Thrown when provider is not linked or unlinking would cause lockout.</exception>
    public void UnlinkOAuthAccount(string provider)
    {
        if (string.IsNullOrWhiteSpace(provider))
            throw new ValidationException(nameof(provider), "Provider cannot be empty");

        // Find the account
        var account = _oauthAccounts.FirstOrDefault(a => a.Provider.Equals(provider, StringComparison.OrdinalIgnoreCase));
        if (account == null)
            throw new DomainException($"OAuth provider '{provider}' is not linked to this user");

        // Business rule: Cannot unlink if it would leave user with no auth methods (prevent lockout)
        // User must have EITHER a password OR at least 2 OAuth accounts (so after removing one, at least 1 remains)
        bool hasPassword = PasswordHash != null;
        bool willHaveOAuthAfterUnlink = _oauthAccounts.Count > 1;

        if (!hasPassword && !willHaveOAuthAfterUnlink)
            throw new DomainException("Cannot unlink OAuth account: User must have at least one authentication method (password or OAuth) to prevent account lockout");

        _oauthAccounts.Remove(account);
        AddDomainEvent(new OAuthAccountUnlinkedEvent(Id, provider));
    }

    /// <summary>
    /// Retrieves an OAuth account for the specified provider.
    /// </summary>
    /// <param name="provider">The OAuth provider (e.g., "google", "discord", "github").</param>
    /// <returns>The OAuth account if found; otherwise, null.</returns>
    public OAuthAccount? GetOAuthAccount(string provider)
    {
        if (string.IsNullOrWhiteSpace(provider))
            return null;

        return _oauthAccounts.FirstOrDefault(a => a.Provider.Equals(provider, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Checks if the user has an OAuth account linked for the specified provider.
    /// </summary>
    /// <param name="provider">The OAuth provider (e.g., "google", "discord", "github").</param>
    /// <returns>True if the provider is linked; otherwise, false.</returns>
    public bool HasOAuthAccount(string provider)
    {
        if (string.IsNullOrWhiteSpace(provider))
            return false;

        return _oauthAccounts.Any(a => a.Provider.Equals(provider, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Checks if the user has at least one authentication method available.
    /// Used to prevent lockout when unlinking OAuth accounts.
    /// </summary>
    /// <returns>True if user has password OR at least one OAuth account; otherwise, false.</returns>
    public bool HasAnyAuthenticationMethod()
    {
        // User has password authentication
        bool hasPassword = PasswordHash != null;

        // User has at least one OAuth account
        bool hasOAuth = _oauthAccounts.Count > 0;

        return hasPassword || hasOAuth;
    }

    /// <summary>
    /// Updates the user's subscription tier.
    /// Only admins can change user tiers.
    /// </summary>
    /// <param name="newTier">The new tier to assign.</param>
    /// <param name="requesterRole">The role of the user requesting the tier change.</param>
    /// <exception cref="ArgumentNullException">Thrown when newTier or requesterRole is null.</exception>
    /// <exception cref="DomainException">Thrown when requester is not an admin.</exception>
    public void UpdateTier(UserTier newTier, Role requesterRole)
    {
        ArgumentNullException.ThrowIfNull(newTier);


        ArgumentNullException.ThrowIfNull(requesterRole);


        // #3842 — IsAdmin() e' un confronto esatto su "admin": un SUPERADMIN veniva respinto qui,
        // dopo esserlo gia' stato dall'handler. La gerarchia dei ruoli e' scritta in un posto solo,
        // HasPermission, che dichiara "SuperAdmin has all permissions": usarla invece di
        // riformulare la regola e' cio' che impedisce alla prossima guardia di sbagliare di nuovo.
        if (!requesterRole.HasPermission(Role.Admin))
            throw new DomainException("Only administrators can change user tiers");

        if (Tier == newTier)
            return; // No change

        var oldTier = Tier;
        Tier = newTier;
        AddDomainEvent(new UserTierChangedEvent(Id, oldTier, newTier));
    }

    /// <summary>
    /// Updates the user's preferences (language, theme, notifications, data retention).
    /// </summary>
    public void UpdatePreferences(string language, string theme, bool emailNotifications, int dataRetentionDays)
    {
        if (string.IsNullOrWhiteSpace(language))
            throw new ValidationException(nameof(language), "Language cannot be empty");

        if (string.IsNullOrWhiteSpace(theme))
            throw new ValidationException(nameof(theme), "Theme cannot be empty");

        var validThemes = new[] { "light", "dark", "system" };
        if (!validThemes.Contains(theme, StringComparer.Ordinal))
            throw new ValidationException(nameof(theme), $"Theme must be one of: {string.Join(", ", validThemes)}");

        if (dataRetentionDays <= 0)
            throw new ValidationException(nameof(dataRetentionDays), "Data retention days must be positive");

        Language = language;
        Theme = theme;
        EmailNotifications = emailNotifications;
        DataRetentionDays = dataRetentionDays;
    }

    /// <summary>
    /// Updates the user's privacy settings (profile visibility).
    /// </summary>
    public void UpdatePrivacySettings(bool showProfile, bool showActivity, bool showLibrary)
    {
        ShowProfile = showProfile;
        ShowActivity = showActivity;
        ShowLibrary = showLibrary;
    }

    /// <summary>#5447: whether the accounts that never played with this user find it by name (<see cref="FindableByName"/>).</summary>
    public void SetFindableByName(bool findableByName)
    {
        FindableByName = findableByName;
    }

    /// <summary>
    /// Updates the user's onboarding interest selections.
    /// Issue #124: Invitation system onboarding wizard.
    /// </summary>
    /// <param name="interests">List of interest tags selected by the user</param>
    /// <remarks>#5385: a copy, so the caller's list cannot change the aggregate afterwards.</remarks>
    public void UpdateInterests(List<string>? interests)
    {
        Interests = interests?.ToList();
    }

    #region Onboarding

    /// <summary>
    /// Marks the onboarding wizard as seen. Idempotent — early return if already set.
    /// </summary>
    public void MarkOnboardingWizardSeen()
    {
        if (OnboardingWizardSeenAt.HasValue) return;
        OnboardingWizardSeenAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Dismisses the onboarding checklist. Idempotent — early return if already dismissed.
    /// </summary>
    public void DismissOnboarding()
    {
        if (OnboardingDismissedAt.HasValue) return;
        OnboardingDismissedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Updates the user's avatar URL.
    /// </summary>
    public void UpdateAvatarUrl(string avatarUrl)
    {
        AvatarUrl = avatarUrl;
    }

    /// <summary>
    /// Updates the user's bio.
    /// </summary>
    public void UpdateBio(string bio)
    {
        Bio = bio;
    }

    /// <summary>
    /// Marks the user's onboarding as completed.
    /// Issue #323: Onboarding completion tracking.
    /// </summary>
    public void CompleteOnboarding()
    {
        OnboardingCompleted = true;
        OnboardingSkipped = false;
        OnboardingCompletedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Marks the user's onboarding as skipped.
    /// Issue #323: Onboarding completion tracking.
    /// </summary>
    public void SkipOnboarding()
    {
        OnboardingCompleted = true;
        OnboardingSkipped = true;
        OnboardingCompletedAt = DateTime.UtcNow;
    }

    #endregion

    #region Persistence Hydration Methods (internal - S3011 fix)

    /// <summary>
    /// Restores 2FA state from persistence layer.
    /// Internal method to avoid reflection in repository (S3011 compliance).
    /// Should only be called by UserRepository during entity materialization.
    /// </summary>
    internal void Restore2FAState(
        TotpSecret? totpSecret,
        bool isTwoFactorEnabled,
        DateTime? twoFactorEnabledAt,
        IEnumerable<BackupCode> backupCodes)
    {
        TotpSecret = totpSecret;
        IsTwoFactorEnabled = isTwoFactorEnabled;
        TwoFactorEnabledAt = twoFactorEnabledAt;
        _backupCodes.Clear();
        _backupCodes.AddRange(backupCodes);
    }

    /// <summary>
    /// Restores 2FA setup-in-progress state (TotpSecret and/or BackupCodes) without flipping
    /// the IsTwoFactorEnabled flag. Internal hydration helper used by UserRepository when the
    /// persistence row carries a TotpSecretEncrypted or BackupCode rows but IsTwoFactorEnabled
    /// is still false (Issue #1533: stale rows or the setup window between TotpService.SetupAsync
    /// and the first OTP confirmation).
    ///
    /// Both arguments are independently optional: pass <c>null</c> for an absent setup secret
    /// and an empty collection for absent codes. Decoupling these from the IsTwoFactorEnabled
    /// invariant ensures subsequent UpdateAsync calls preserve the setup secret and recovery
    /// codes even when they reach the domain aggregate via a path that does not enable 2FA
    /// (e.g. ChangeUserRoleCommand, SuspendUserCommand).
    /// </summary>
    internal void RestoreSetupInProgressState(TotpSecret? totpSecret, IEnumerable<BackupCode> backupCodes)
    {
        ArgumentNullException.ThrowIfNull(backupCodes);

        TotpSecret = totpSecret;
        _backupCodes.Clear();
        _backupCodes.AddRange(backupCodes);
    }

    /// <summary>
    /// Restores OAuth accounts from persistence layer.
    /// Internal method to avoid reflection in repository (S3011 compliance).
    /// Should only be called by UserRepository during entity materialization.
    /// </summary>
    internal void RestoreOAuthAccounts(IEnumerable<OAuthAccount> oauthAccounts)
    {
        _oauthAccounts.Clear();
        _oauthAccounts.AddRange(oauthAccounts);
    }

    /// <summary>
    /// Restores suspension state from persistence layer.
    /// Internal method to avoid reflection in repository (S3011 compliance).
    /// Should only be called by UserRepository during entity materialization.
    /// </summary>
    internal void RestoreSuspensionState(bool isSuspended, DateTime? suspendedAt, string? suspendReason)
    {
        IsSuspended = isSuspended;
        SuspendedAt = suspendedAt;
        SuspendReason = suspendReason;
    }

    /// <summary>
    /// Restores gamification state (Level/XP) from persistence layer.
    /// Issue #3141: Internal method to avoid reflection in repository (S3011 compliance).
    /// Should only be called by UserRepository during entity materialization.
    /// </summary>
    internal void RestoreGamificationState(int level, int experiencePoints)
    {
        Level = level;
        ExperiencePoints = experiencePoints;
    }

    /// <summary>
    /// Restores lockout state from persistence layer.
    /// Issue #3339: Internal method to avoid reflection in repository (S3011 compliance).
    /// Should only be called by UserRepository during entity materialization.
    /// </summary>
    internal void RestoreLockoutState(int failedLoginAttempts, DateTime? lockedUntil)
    {
        FailedLoginAttempts = failedLoginAttempts;
        LockedUntil = lockedUntil;
    }

    /// <summary>
    /// Verifies the user's email address.
    /// Issue #3672: Email verification flow.
    /// </summary>
    public void VerifyEmail()
    {
        if (EmailVerified)
            return; // Already verified, idempotent

        EmailVerified = true;
        EmailVerifiedAt = DateTime.UtcNow;
        VerificationGracePeriodEndsAt = null; // Clear grace period

        AddDomainEvent(new EmailVerifiedEvent(Id, EmailVerifiedAt.Value));
    }

    /// <summary>
    /// Checks if user is currently in the email verification grace period.
    /// Issue #3672: 7-day grace period for existing users.
    /// </summary>
    /// <param name="timeProvider">Optional time provider for testability (matches IsLockedOut pattern)</param>
    public bool IsInGracePeriod(TimeProvider? timeProvider = null)
    {
        if (VerificationGracePeriodEndsAt == null) return false;
        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        return now < VerificationGracePeriodEndsAt;
    }

    /// <summary>
    /// Checks if user requires email verification (not verified and past grace period).
    /// Issue #3672: Used by EmailVerificationMiddleware for enforcement.
    /// </summary>
    /// <param name="timeProvider">Optional time provider for testability</param>
    public bool RequiresVerification(TimeProvider? timeProvider = null) =>
        !EmailVerified && !IsInGracePeriod(timeProvider);

    /// <summary>
    /// Sets the email verification grace period.
    /// Issue #3672: Called during migration for existing users.
    /// </summary>
    /// <param name="gracePeriodEndsAt">When the grace period ends (UTC)</param>
    public void SetVerificationGracePeriod(DateTime gracePeriodEndsAt)
    {
        if (EmailVerified)
            return; // Already verified, no grace period needed

        VerificationGracePeriodEndsAt = gracePeriodEndsAt;
    }

    /// <summary>
    /// Restores profile and onboarding state from persistence layer.
    /// Should only be called by UserRepository during entity materialization.
    /// </summary>
    internal void RestoreOnboardingState(string? avatarUrl, string? bio, DateTime? wizardSeenAt, DateTime? dismissedAt)
    {
        AvatarUrl = avatarUrl;
        Bio = bio;
        OnboardingWizardSeenAt = wizardSeenAt;
        OnboardingDismissedAt = dismissedAt;
    }

    /// <summary>
    /// Restores invitation state from persistence layer.
    /// Internal method to avoid reflection in repository (S3011 compliance).
    /// Should only be called by UserRepository during entity materialization.
    /// </summary>
    internal void RestoreInvitationState(Guid? invitedByUserId, DateTime? invitationExpiresAt)
    {
        InvitedByUserId = invitedByUserId;
        InvitationExpiresAt = invitationExpiresAt;
    }

    /// <summary>
    /// Restores account status from persistence layer.
    /// Issue #124: Internal method to avoid reflection in repository (S3011 compliance).
    /// Should only be called by UserRepository during entity materialization.
    /// </summary>
    internal void RestoreAccountStatus(UserAccountStatus status)
    {
        Status = status;
    }

    /// <summary>
    /// Restores password hash from persistence layer. Null for pending (invited) users.
    /// Issue #124: Internal method to avoid reflection in repository (S3011 compliance).
    /// Should only be called by UserRepository during entity materialization.
    /// </summary>
    internal void RestorePasswordHash(PasswordHash? passwordHash)
    {
        PasswordHash = passwordHash;
    }

    /// <summary>
    /// Restores email verification state from persistence layer.
    /// Issue #3672: Internal method to avoid reflection in repository (S3011 compliance).
    /// Should only be called by UserRepository during entity materialization.
    /// </summary>
    internal void RestoreEmailVerificationState(bool emailVerified, DateTime? emailVerifiedAt, DateTime? verificationGracePeriodEndsAt)
    {
        EmailVerified = emailVerified;
        EmailVerifiedAt = emailVerifiedAt;
        VerificationGracePeriodEndsAt = verificationGracePeriodEndsAt;
    }

    /// <summary>
    /// Restores onboarding state from persistence layer.
    /// Issue #323: Onboarding completion tracking.
    /// </summary>
    internal void RestoreOnboardingState(bool onboardingCompleted, bool onboardingSkipped, DateTime? onboardingCompletedAt)
    {
        OnboardingCompleted = onboardingCompleted;
        OnboardingSkipped = onboardingSkipped;
        OnboardingCompletedAt = onboardingCompletedAt;
    }

    /// <summary>
    /// Restores the onboarding interests from persistence layer.
    /// </summary>
    /// <remarks>
    /// #5385: without it a loaded user had no interests, and once the repository wrote them, every other update of the
    /// user (preferences, profile, role…) would have written NULL over the saved ones. Not <see cref="UpdateInterests"/>:
    /// a stored row is taken as it is, whatever rule the command applies to a new list.
    /// </remarks>
    internal void RestoreInterests(IEnumerable<string>? interests)
    {
        Interests = interests?.ToList();
    }

    #endregion
}
