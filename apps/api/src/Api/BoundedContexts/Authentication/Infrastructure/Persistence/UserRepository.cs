using Api.BoundedContexts.Authentication.Domain.Entities;
using Api.BoundedContexts.Authentication.Domain.ValueObjects;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Infrastructure;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.Authentication.Infrastructure.Persistence;

/// <summary>
/// EF Core implementation of User repository.
/// Maps between domain User entity and UserEntity persistence model.
/// </summary>
public class UserRepository : RepositoryBase, IUserRepository
{
    public UserRepository(MeepleAiDbContext dbContext, IDomainEventCollector eventCollector)
        : base(dbContext, eventCollector)
    {
    }

    public async Task<User?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        // Include OAuthAccounts for domain logic that requires checking auth methods
        var userEntity = await DbContext.Users
            .Include(u => u.BackupCodes)
            .Include(u => u.OAuthAccounts)
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == id, cancellationToken).ConfigureAwait(false);

        return userEntity != null ? MapToDomain(userEntity) : null;
    }

    public async Task<User?> GetByEmailAsync(Email email, CancellationToken cancellationToken = default)
    {
        // Include OAuthAccounts for domain logic that requires checking auth methods
        var userEntity = await DbContext.Users
            .Include(u => u.BackupCodes)
            .Include(u => u.OAuthAccounts)
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Email == email.Value, cancellationToken).ConfigureAwait(false);

        return userEntity != null ? MapToDomain(userEntity) : null;
    }

    public async Task<bool> ExistsByEmailAsync(Email email, CancellationToken cancellationToken = default)
    {
        return await DbContext.Users
            .AsNoTracking()
            .AnyAsync(u => u.Email == email.Value, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> HasAnyUsersAsync(CancellationToken cancellationToken = default)
    {
        return await DbContext.Users
            .AsNoTracking()
            .AnyAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<User>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        // Include OAuthAccounts for domain logic that requires checking auth methods
        var userEntities = await DbContext.Users
            .Include(u => u.BackupCodes)
            .Include(u => u.OAuthAccounts)
            .AsNoTracking()
            .Take(5000)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return userEntities.Select(MapToDomain).ToList();
    }

    public async Task AddAsync(User entity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        // Collect domain events BEFORE mapping to persistence entity
        CollectDomainEvents(entity);

        var userEntity = new Api.Infrastructure.Entities.UserEntity
        {
            Id = entity.Id,
            Email = entity.Email.Value,
            DisplayName = entity.DisplayName,
            PasswordHash = entity.PasswordHash?.Value,
            Role = entity.Role.Value,
            Tier = entity.Tier.Value,
            CreatedAt = entity.CreatedAt,
            TotpSecretEncrypted = entity.TotpSecret?.EncryptedValue,
            IsTwoFactorEnabled = entity.IsTwoFactorEnabled,
            TwoFactorEnabledAt = entity.TwoFactorEnabledAt,
            Language = entity.Language,
            EmailNotifications = entity.EmailNotifications,
            Theme = entity.Theme,
            DataRetentionDays = entity.DataRetentionDays,
            FindableByName = entity.FindableByName, // #5447
            // ISSUE-2886: Suspension fields
            IsSuspended = entity.IsSuspended,
            SuspendedAt = entity.SuspendedAt,
            SuspendReason = entity.SuspendReason,
            // ISSUE-3339: Account Lockout
            FailedLoginAttempts = entity.FailedLoginAttempts,
            LockedUntil = entity.LockedUntil,
            // ISSUE-3672: Email Verification
            EmailVerified = entity.EmailVerified,
            EmailVerifiedAt = entity.EmailVerifiedAt,
            VerificationGracePeriodEndsAt = entity.VerificationGracePeriodEndsAt,
            // Profile & Onboarding
            AvatarUrl = entity.AvatarUrl,
            Bio = entity.Bio,
            OnboardingWizardSeenAt = entity.OnboardingWizardSeenAt,
            OnboardingDismissedAt = entity.OnboardingDismissedAt,
            // #5385: the onboarding interests (a copy, so the aggregate's list is not shared with the tracker)
            Interests = entity.Interests?.ToList(),
            // Issue #124: Admin invitation flow — pending user fields
            Status = entity.Status.ToString(),
            InvitedByUserId = entity.InvitedByUserId,
            InvitationExpiresAt = entity.InvitationExpiresAt
        };

        // Map backup codes
        foreach (var backupCode in entity.BackupCodes)
        {
            userEntity.BackupCodes.Add(new Api.Infrastructure.Entities.UserBackupCodeEntity
            {
                Id = Guid.NewGuid(),
                UserId = entity.Id,
                CodeHash = backupCode.HashedValue,
                IsUsed = backupCode.IsUsed,
                UsedAt = backupCode.UsedAt,
                CreatedAt = DateTime.UtcNow
            });
        }

        await DbContext.Users.AddAsync(userEntity, cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateAsync(User entity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        // Collect domain events BEFORE updating persistence entity
        CollectDomainEvents(entity);

        // Load the existing user with backup codes for update
        // Note: We don't need to track OAuthAccounts here since they're managed via OAuthAccountRepository
        // Issue #888: AsTracking() is REQUIRED — DbContext default is NoTracking (PERF-06),
        // so without it EF won't detect mutations and SaveChangesAsync returns 0 affected rows.
        var existingUser = await DbContext.Users
            .Include(u => u.BackupCodes)
            .AsTracking()
            .FirstOrDefaultAsync(u => u.Id == entity.Id, cancellationToken).ConfigureAwait(false);

        if (existingUser == null)
        {
            throw new InvalidOperationException($"User with ID {entity.Id} not found for update");
        }

        // #4780: MapToDomain gives a user without a name their address as one, because the domain needs a name.
        // Written back, it became the stored name, shown to other users by every reader of the column. A name equal
        // to the address, the old one or the new one, is never written, whatever the column holds: the domain name
        // may be a stale filler of a user who has set a real name since it was read. Registration and the profile
        // refuse an «@» in a name, so no name a user chose is lost.
        var nameIsAnAddress = IsTheAddress(entity.DisplayName, existingUser.Email)
            || IsTheAddress(entity.DisplayName, entity.Email.Value);

        // Update scalar properties
        existingUser.Email = entity.Email.Value;
        if (!nameIsAnAddress)
        {
            existingUser.DisplayName = entity.DisplayName;
        }
        existingUser.PasswordHash = entity.PasswordHash?.Value;
        existingUser.Role = entity.Role.Value;
        existingUser.Tier = entity.Tier.Value;
        // Issue #124: Admin invitation flow — update status and invitation fields
        existingUser.Status = entity.Status.ToString();
        existingUser.InvitedByUserId = entity.InvitedByUserId;
        existingUser.InvitationExpiresAt = entity.InvitationExpiresAt;
        existingUser.TotpSecretEncrypted = entity.TotpSecret?.EncryptedValue;
        existingUser.IsTwoFactorEnabled = entity.IsTwoFactorEnabled;
        existingUser.TwoFactorEnabledAt = entity.TwoFactorEnabledAt;

        // Update preferences
        existingUser.Language = entity.Language;
        existingUser.EmailNotifications = entity.EmailNotifications;
        existingUser.Theme = entity.Theme;
        existingUser.DataRetentionDays = entity.DataRetentionDays;
        existingUser.FindableByName = entity.FindableByName; // #5447

        // ISSUE-2886: Update suspension state
        existingUser.IsSuspended = entity.IsSuspended;
        existingUser.SuspendedAt = entity.SuspendedAt;
        existingUser.SuspendReason = entity.SuspendReason;

        // ISSUE-3141: Update gamification fields
        existingUser.Level = entity.Level;
        existingUser.ExperiencePoints = entity.ExperiencePoints;

        // ISSUE-3339: Update lockout state
        existingUser.FailedLoginAttempts = entity.FailedLoginAttempts;
        existingUser.LockedUntil = entity.LockedUntil;

        // ISSUE-3672: Update email verification state
        existingUser.EmailVerified = entity.EmailVerified;
        existingUser.EmailVerifiedAt = entity.EmailVerifiedAt;
        existingUser.VerificationGracePeriodEndsAt = entity.VerificationGracePeriodEndsAt;

        // Profile & Onboarding
        existingUser.AvatarUrl = entity.AvatarUrl;
        existingUser.Bio = entity.Bio;
        existingUser.OnboardingWizardSeenAt = entity.OnboardingWizardSeenAt;
        existingUser.OnboardingDismissedAt = entity.OnboardingDismissedAt;

        // #5385: the onboarding interests were never written, so the ones chosen at onboarding were lost without an
        // error. MapToDomain restores them, so an update of anything else writes back the same list.
        existingUser.Interests = entity.Interests?.ToList();

        // Issue #323: Update onboarding state
        existingUser.OnboardingCompleted = entity.OnboardingCompleted;
        existingUser.OnboardingSkipped = entity.OnboardingSkipped;
        existingUser.OnboardingCompletedAt = entity.OnboardingCompletedAt;

        // Reconcile backup codes collection by CodeHash (Issue #1533).
        // The previous Clear() + foreach Add pattern collided with the UNIQUE INDEX on
        // CodeHash whenever hydrated domain codes were re-emitted (same hashes, new GUIDs)
        // — the DELETE + INSERT batch tripped the unique constraint and surfaced as a
        // DbUpdateConcurrencyException. Reconciling by hash also preserves the original
        // BackupCode Ids and CreatedAt timestamps when no semantic change occurred,
        // avoiding spurious audit churn on every UpdateAsync call.
        var persistedByHash = existingUser.BackupCodes.ToDictionary(
            bc => bc.CodeHash, StringComparer.Ordinal);
        var domainHashes = entity.BackupCodes
            .Select(bc => bc.HashedValue)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var persisted in existingUser.BackupCodes.ToList())
        {
            if (!domainHashes.Contains(persisted.CodeHash))
            {
                existingUser.BackupCodes.Remove(persisted);
            }
        }

        foreach (var domainCode in entity.BackupCodes)
        {
            if (persistedByHash.TryGetValue(domainCode.HashedValue, out var existing))
            {
                if (existing.IsUsed != domainCode.IsUsed || existing.UsedAt != domainCode.UsedAt)
                {
                    existing.IsUsed = domainCode.IsUsed;
                    existing.UsedAt = domainCode.UsedAt;
                }
            }
            else
            {
                existingUser.BackupCodes.Add(new Api.Infrastructure.Entities.UserBackupCodeEntity
                {
                    Id = Guid.NewGuid(),
                    UserId = entity.Id,
                    CodeHash = domainCode.HashedValue,
                    IsUsed = domainCode.IsUsed,
                    UsedAt = domainCode.UsedAt,
                    CreatedAt = DateTime.UtcNow
                });
            }
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task UpdateLockoutStateAsync(User user, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        CollectDomainEvents(user);

        // #5036: only the two lockout columns are copied. EF writes the properties it sees changed on the row it just
        // read, so every other column keeps whatever was saved after the request read the aggregate.
        var existingUser = await DbContext.Users
            .AsTracking()
            .FirstOrDefaultAsync(u => u.Id == user.Id, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"User with ID {user.Id} not found for update");

        existingUser.FailedLoginAttempts = user.FailedLoginAttempts;
        existingUser.LockedUntil = user.LockedUntil;
    }

    /// <inheritdoc />
    public async Task<bool> ReloadLockoutStateForUpdateAsync(User user, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);

        // AsNoTracking: the lock is taken all the same, and the values come from the row. A tracked query would hand back
        // an instance already in the tracker, with whatever a rolled-back attempt left in it, when the execution
        // strategy re-runs the transaction. The columns of users are PascalCase, so the key is the quoted "Id".
        var row = await DbContext.Users
            .FromSqlInterpolated($"SELECT * FROM users WHERE \"Id\" = {user.Id} FOR UPDATE")
            .AsNoTracking()
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (row is null)
            return false;

        user.RestoreLockoutState(row.FailedLoginAttempts, row.LockedUntil);
        return true;
    }

    public async Task DeleteAsync(User entity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var userEntity = await DbContext.Users.FindAsync(new object[] { entity.Id }, cancellationToken).ConfigureAwait(false);
        if (userEntity != null)
        {
            DbContext.Users.Remove(userEntity);
        }
    }

    public async Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await DbContext.Users
            .AsNoTracking()
            .AnyAsync(u => u.Id == id, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Guid>> GetIdsWithoutUserAsync(
        IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);

        var distinct = ids.Distinct().ToList();
        if (distinct.Count == 0)
        {
            return [];
        }

        var existing = (await DbContext.Users
                .AsNoTracking()
                .Where(u => distinct.Contains(u.Id))
                .Select(u => u.Id)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false))
            .ToHashSet();

        return distinct.Where(id => !existing.Contains(id)).ToList();
    }

    public async Task<IReadOnlyList<Api.Infrastructure.Entities.UserBackupCodeEntity>> GetBackupCodesAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        return await DbContext.UserBackupCodes
            .AsNoTracking()
            .Where(bc => bc.UserId == userId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    private static bool IsTheAddress(string? name, string? address) =>
        !string.IsNullOrWhiteSpace(name)
        && string.Equals(name.Trim(), address?.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Maps persistence entity to domain entity.
    /// </summary>
    private static User MapToDomain(Api.Infrastructure.Entities.UserEntity entity)
    {
        if (string.IsNullOrWhiteSpace(entity.Email))
        {
            throw new InvalidOperationException("Persisted user record is missing an Email value.");
        }

        if (string.IsNullOrWhiteSpace(entity.Role))
        {
            throw new InvalidOperationException($"Persisted user record {entity.Id} is missing a role.");
        }

        var email = new Email(entity.Email);
        // Issue #124: PasswordHash can be null for pending (invited) users
        var isPendingUser = string.IsNullOrWhiteSpace(entity.PasswordHash);
        var passwordHash = isPendingUser
            ? PasswordHash.Create("TemporaryPlaceholder123!") // Placeholder for constructor; overridden below
            : PasswordHash.FromStored(entity.PasswordHash!);
        var role = Role.Parse(entity.Role);
        var tier = !string.IsNullOrWhiteSpace(entity.Tier) ? UserTier.Parse(entity.Tier) : UserTier.Free;
        // #5160: never the email address. The column is NOT NULL with a generated default, and a migration gave a
        // generated name to the rows that held nothing or an address: the generated names are made when a row is
        // written, not here. A name that is still blank (an explicit "", or an entity built in memory without one)
        // stays blank, so that the readers who show it to others put their neutral name in its place (#4780) — a name
        // generated at each read would change at every request.
        var displayName = entity.DisplayName ?? string.Empty;

        var user = new User(
            id: entity.Id,
            email: email,
            displayName: displayName,
            passwordHash: passwordHash,
            role: role,
            tier: tier
        );

        // Issue #124: Restore null PasswordHash for pending users (overrides placeholder)
        if (isPendingUser)
        {
            user.RestorePasswordHash(null);
        }

        // Reconstruct preferences (use domain method to apply)
        user.UpdatePreferences(
            entity.Language,
            entity.Theme,
            entity.EmailNotifications,
            entity.DataRetentionDays);

        // #5447: restored, or an update of anything else would write the setting back as off.
        user.SetFindableByName(entity.FindableByName);

        // S3011 fix: Use internal hydration methods instead of reflection
        // Reconstruct 2FA state + backup codes.
        // Issue #1533: TotpSecret AND BackupCode hydration are intentionally DECOUPLED from
        // the IsTwoFactorEnabled invariant. A user can have a persisted setup secret + codes
        // without IsTwoFactorEnabled=true during the enrollment window (TotpService.SetupAsync
        // persists both, but the flag flips only on first OTP confirmation) or in stale states.
        // Without this hydration:
        //   - empty domain.BackupCodes → UpdateAsync's reconciliation removes all persisted codes
        //   - null  domain.TotpSecret  → UpdateAsync's scalar copy nulls TotpSecretEncrypted
        // Either side-effect breaks enrollment when an admin command (ChangeUserRoleCommand /
        // SuspendUserCommand) runs through UpdateAsync mid-flight.
        var backupCodes = entity.BackupCodes
            .Select(bc => BackupCode.FromHashed(bc.CodeHash, bc.IsUsed, bc.UsedAt))
            .ToList();
        var totpSecret = string.IsNullOrEmpty(entity.TotpSecretEncrypted)
            ? null
            : TotpSecret.FromEncrypted(entity.TotpSecretEncrypted);

        if (entity.IsTwoFactorEnabled && totpSecret is not null)
        {
            user.Restore2FAState(totpSecret, entity.IsTwoFactorEnabled, entity.TwoFactorEnabledAt, backupCodes);
        }
        else if (totpSecret is not null || backupCodes.Count > 0)
        {
            user.RestoreSetupInProgressState(totpSecret, backupCodes);
        }

        // Reconstruct OAuth accounts collection
        if (entity.OAuthAccounts.Count > 0)
        {
            // Reconstitute, non il costruttore pubblico (#4613): quello è di un collegamento nuovo, data creazione
            // e aggiornamento ad "adesso" e porta un OAuthAccountLinkedEvent.
            var oauthAccounts = entity.OAuthAccounts.Select(oauthEntity => OAuthAccount.Reconstitute(
                oauthEntity.Id,
                oauthEntity.UserId,
                oauthEntity.Provider,
                oauthEntity.ProviderUserId,
                oauthEntity.AccessTokenEncrypted,
                oauthEntity.RefreshTokenEncrypted,
                oauthEntity.TokenExpiresAt,
                oauthEntity.CreatedAt,
                oauthEntity.UpdatedAt
            )).ToList();

            // Use internal method instead of reflection (S3011 compliance)
            user.RestoreOAuthAccounts(oauthAccounts);
        }

        // ISSUE-2886: Restore suspension state
        if (entity.IsSuspended)
        {
            user.RestoreSuspensionState(entity.IsSuspended, entity.SuspendedAt, entity.SuspendReason);
        }

        // ISSUE-3141: Restore gamification state
        user.RestoreGamificationState(entity.Level, entity.ExperiencePoints);

        // ISSUE-3339: Restore lockout state
        user.RestoreLockoutState(entity.FailedLoginAttempts, entity.LockedUntil);

        // ISSUE-3672: Restore email verification state
        user.RestoreEmailVerificationState(
            entity.EmailVerified,
            entity.EmailVerifiedAt,
            entity.VerificationGracePeriodEndsAt);

        // Profile & Onboarding: Restore state
        user.RestoreOnboardingState(
            entity.AvatarUrl,
            entity.Bio,
            entity.OnboardingWizardSeenAt,
            entity.OnboardingDismissedAt);

        // Issue #323: Restore onboarding state
        user.RestoreOnboardingState(
            entity.OnboardingCompleted,
            entity.OnboardingSkipped,
            entity.OnboardingCompletedAt);

        // Issue #124: Restore account status and invitation state for pending users
        if (!string.IsNullOrWhiteSpace(entity.Status)
            && Enum.TryParse<Api.SharedKernel.Domain.Enums.UserAccountStatus>(entity.Status, out var status))
        {
            user.RestoreAccountStatus(status);
        }

        user.RestoreInvitationState(entity.InvitedByUserId, entity.InvitationExpiresAt);

        // #5385: the onboarding interests. Without this, the write in UpdateAsync would put NULL over them at every
        // other update of the user.
        user.RestoreInterests(entity.Interests);

        return user;
    }

    public async Task<int> CountAdminsAsync(CancellationToken cancellationToken = default)
    {
        var adminRole = Role.Admin.Value;
        var superAdminRole = Role.SuperAdmin.Value;
        return await DbContext.Users
            .AsNoTracking()
            .CountAsync(u => u.Role == adminRole || u.Role == superAdminRole, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> CountByRoleAsync(string roleName, CancellationToken cancellationToken = default)
    {
        var role = Role.Parse(roleName); // validates role name and normalizes to lowercase
        return await DbContext.Users
            .AsNoTracking()
            .CountAsync(u => u.Role == role.Value, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<User>> SearchAsync(string query, int maxResults, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return Array.Empty<User>();
        }

        // Include OAuthAccounts for domain logic that requires checking auth methods
        var userEntities = await DbContext.Users
            .Include(u => u.BackupCodes)
            .Include(u => u.OAuthAccounts)
            .Where(u => (u.DisplayName != null && u.DisplayName.Contains(query)) || u.Email.Contains(query))
            .OrderBy(u => u.DisplayName ?? u.Email)
            .Take(maxResults)
            .AsNoTracking()
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return userEntities.Select(MapToDomain).ToList();
    }

    public async Task<IReadOnlyList<User>> GetAdminUsersAsync(CancellationToken cancellationToken = default)
    {
        var adminRole = Role.Admin.Value;
        var superAdminRole = Role.SuperAdmin.Value;

        // Include OAuthAccounts for domain logic that requires checking auth methods
        var userEntities = await DbContext.Users
            .Include(u => u.BackupCodes)
            .Include(u => u.OAuthAccounts)
            .Where(u => u.Role == adminRole || u.Role == superAdminRole)
            .AsNoTracking()
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return userEntities.Select(MapToDomain).ToList();
    }
}
