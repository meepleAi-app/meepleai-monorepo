using System.Security.Cryptography;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.Authentication;
using Api.Middleware.Exceptions;
using Api.Observability;
using Api.SharedKernel.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using OtpNet;

namespace Api.Services;

/// <summary>
/// Service for TOTP-based two-factor authentication
/// AUTH-07: Implements TOTP generation, verification, and backup codes
/// </summary>
internal class TotpService : ITotpService
{
    private readonly MeepleAiDbContext _dbContext;
    private readonly IEncryptionService _encryptionService;
    private readonly AuditService _auditService;
    private readonly IPasswordHashingService _passwordHashingService;
    private readonly IRateLimitService _rateLimitService;
    private readonly IAlertingService _alertingService;
    private readonly StackExchange.Redis.IConnectionMultiplexer _redis;
    private readonly ILogger<TotpService> _logger;
    private readonly TimeProvider _timeProvider;

    private const int SecretSizeBytes = 20; // 160 bits (TOTP standard)
    private const int BackupCodeCount = 10;
    private const int BackupCodeLength = 8;
    private const string TotpIssuer = "MeepleAI";
    private const int TimeStepSeconds = 30; // TOTP time step (standard)
    private const int TimeWindowSteps = 2; // Allow ±2 steps (60 second window)

    // SEC-05: Rate limiting constants for brute force protection (Issue #576)
    private const int MaxTotpAttempts = 5; // Maximum attempts
    private const double TotpRateLimitWindowSeconds = 300; // 5 minutes window
    private const int LockoutDurationMinutes = 15; // Account lockout duration
    private const int AlertThresholdAttempts = 10; // Alert after N+ failures

    public TotpService(
        MeepleAiDbContext dbContext,
        IEncryptionService encryptionService,
        AuditService auditService,
        IPasswordHashingService passwordHashingService,
        IRateLimitService rateLimitService,
        IAlertingService alertingService,
        StackExchange.Redis.IConnectionMultiplexer redis,
        ILogger<TotpService> logger,
        TimeProvider? timeProvider = null)
    {
        _dbContext = dbContext;
        _encryptionService = encryptionService;
        _auditService = auditService;
        _passwordHashingService = passwordHashingService;
        _rateLimitService = rateLimitService;
        _alertingService = alertingService;
        _redis = redis;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Generate TOTP setup with secret, QR code, and backup codes
    /// </summary>
    public async Task<TotpSetupResponse> GenerateSetupAsync(Guid userId, string userEmail, CancellationToken cancellationToken = default)
    {
        // Issue #888 + #1628: AsTracking() is REQUIRED — DbContext default is NoTracking
        // (PERF-06 in InfrastructureServiceExtensions.cs:162), so without it EF won't detect
        // mutations and SaveChangesAsync returns 0 affected rows. Mirrors UserRepository.UpdateAsync.
        var user = await _dbContext.Users
            .AsTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            .ConfigureAwait(false);
        if (user == null)
        {
            _logger.LogWarning("2FA setup failed: User {UserId} not found", userId);
            throw new InvalidOperationException("User not found");
        }

        // Generate TOTP secret (160-bit)
        var secret = GenerateSecret();
        var encryptedSecret = await _encryptionService.EncryptAsync(secret, purpose: "TotpSecrets").ConfigureAwait(false);

        // Generate QR code URL (otpauth:// URI format for authenticator apps)
        var qrCodeUrl = GenerateQrCodeUrl(userEmail, secret);

        // Generate backup codes
        var backupCodes = GenerateBackupCodes();

        // Store encrypted secret (not enabled yet - requires verification).
        user.TotpSecretEncrypted = encryptedSecret;
        user.IsTwoFactorEnabled = false; // Not enabled until verified
        await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // Delete existing backup codes if re-enrolling.
        // AsTracking(): under the global NoTracking default (PERF-06), RemoveRange must operate
        // on tracked entities; loading detached then RemoveRange relies on EF's implicit
        // re-attach-as-Deleted, which throws if a conflicting instance is already tracked.
        var existingCodes = await _dbContext.UserBackupCodes
            .AsTracking()
            .Where(bc => bc.UserId == userId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (existingCodes.Count > 0)
        {
            _dbContext.UserBackupCodes.RemoveRange(existingCodes);
        }

        // Store backup codes (hashed with PBKDF2, same security as passwords)
        foreach (var code in backupCodes)
        {
            var codeHash = HashBackupCode(code);
            _dbContext.UserBackupCodes.Add(new UserBackupCodeEntity
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                CodeHash = codeHash,
                IsUsed = false,
                CreatedAt = _timeProvider.GetUtcNow().UtcDateTime
            });
        }
        await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        await _auditService.LogAsync(userId.ToString(), "TwoFactorSetup", "TwoFactor", userId.ToString(), "Success",
            "User generated 2FA setup").ConfigureAwait(false);
        _logger.LogInformation("2FA setup generated for user {UserId}", userId);

        // SEC-08: Track 2FA setup operation
        MeepleAiMetrics.Record2FALifecycle("setup", userId: userId.ToString());

        return new TotpSetupResponse
        {
            Secret = secret, // Only shown once during setup
            QrCodeUrl = qrCodeUrl,
            BackupCodes = backupCodes // Only shown once during setup
        };
    }

    /// <summary>
    /// Enable 2FA after verifying TOTP code (prevents misconfiguration)
    /// </summary>
    public async Task<bool> EnableTwoFactorAsync(Guid userId, string totpCode, CancellationToken cancellationToken = default)
    {
        // Issue #888 + #1628: AsTracking() required because DbContext default is NoTracking (PERF-06).
        var user = await _dbContext.Users
            .AsTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            .ConfigureAwait(false);
        if (user == null)
        {
            _logger.LogWarning("2FA enable failed: User {UserId} not found", userId);
            return false;
        }

        if (string.IsNullOrEmpty(user.TotpSecretEncrypted))
        {
            _logger.LogWarning("2FA enable failed: No secret configured for user {UserId}", userId);
            return false;
        }

        // Decrypt secret and verify code (constant-time with artificial delay - Issue #2621)
        var secret = await _encryptionService.DecryptAsync(user.TotpSecretEncrypted, purpose: "TotpSecrets").ConfigureAwait(false);
        var (isValid, _) = await VerifyTotpCodeAsync(secret, totpCode, cancellationToken).ConfigureAwait(false); // Discard timeStep during setup

        if (!isValid)
        {
            _logger.LogWarning("2FA enable failed: Invalid code for user {UserId}", userId);
            await _auditService.LogAsync(userId.ToString(), "TwoFactorEnable", "TwoFactor", userId.ToString(), "Failed",
                "Invalid verification code").ConfigureAwait(false);
            return false;
        }

        // Enable 2FA.
        user.IsTwoFactorEnabled = true;
        user.TwoFactorEnabledAt = _timeProvider.GetUtcNow().UtcDateTime;
        await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        await _auditService.LogAsync(userId.ToString(), "TwoFactorEnable", "TwoFactor", userId.ToString(), "Success",
            "User enabled 2FA").ConfigureAwait(false);
        _logger.LogInformation("2FA enabled for user {UserId}", userId);

        // SEC-08: Track 2FA enable operation
        MeepleAiMetrics.Record2FALifecycle("enable", userId: userId.ToString());

        return true;
    }

    /// <summary>
    /// Verify TOTP code during login with comprehensive multi-layer security
    /// SEC-05 (Issue #576): Brute force protection - rate limiting + lockout + alerting
    /// SEC-07 (Issue #1787): Replay attack prevention - nonce validation
    /// SEC-08 (Issue #1788): Security monitoring - Prometheus metrics
    /// </summary>
    public async Task<bool> VerifyCodeAsync(Guid userId, string code, CancellationToken cancellationToken = default)
    {
        var user = await _dbContext.Users.FindAsync(userId).ConfigureAwait(false);
        if (user == null || !user.IsTwoFactorEnabled || string.IsNullOrEmpty(user.TotpSecretEncrypted))
        {
            _logger.LogWarning("2FA verify failed: Invalid user state for {UserId}", userId);
            return false;
        }

        if (!await ValidateTotpRateLimitAndLockoutAsync(userId, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        // SEC-07: Replay attack prevention
        // FIX: Use deterministic hash (SHA256) instead of salted PBKDF2
        var codeHash = HashTotpCodeDeterministic(code);

        if (await IsReplayAttackAsync(userId, codeHash, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        // Decrypt secret and verify code (constant-time with artificial delay - Issue #2621)
        var secret = await _encryptionService.DecryptAsync(user.TotpSecretEncrypted, purpose: "TotpSecrets").ConfigureAwait(false);
        var (isValid, timeStep) = await VerifyTotpCodeAsync(secret, code, cancellationToken).ConfigureAwait(false);

        if (!isValid)
        {
            await HandleTotpFailureAsync(userId, cancellationToken).ConfigureAwait(false);
            return false;
        }

        return await HandleTotpSuccessAsync(userId, codeHash, timeStep, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Verify backup code and mark as used (single-use enforcement)
    /// SECURITY FIX: Uses transaction with Serializable isolation to prevent race conditions
    /// SEC-05 (Issue #576): Brute force protection with rate limiting and alerting
    /// </summary>
    public async Task<bool> VerifyBackupCodeAsync(Guid userId, string backupCode, CancellationToken cancellationToken = default)
    {
        var user = await _dbContext.Users.FindAsync(userId).ConfigureAwait(false);
        if (user == null || !user.IsTwoFactorEnabled)
        {
            _logger.LogWarning("Backup code verify failed: Invalid user state for {UserId}", userId);
            return false;
        }

        if (!await ValidateBackupRateLimitAndLockoutAsync(userId, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        return await ExecuteBackupCodeTransactionAsync(userId, backupCode, cancellationToken).ConfigureAwait(false);
    }
    /// <summary>
    /// Disable 2FA with password and code verification
    /// </summary>
    public async Task DisableTwoFactorAsync(Guid userId, string password, string totpOrBackupCode, CancellationToken cancellationToken = default)
    {
        // Issue #888 + #1628: AsTracking() required because DbContext default is NoTracking (PERF-06).
        var user = await _dbContext.Users
            .AsTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            .ConfigureAwait(false);
        if (user == null)
        {
            _logger.LogWarning("2FA disable failed: User {UserId} not found", userId);
            throw new InvalidOperationException("User not found");
        }

        // OAuth-only users don't have a password - require OAuth re-authentication
        if (user.PasswordHash == null)
        {
            _logger.LogWarning("2FA disable failed: OAuth-only user {UserId} cannot use password auth", userId);
            await _auditService.LogAsync(userId.ToString(), "TwoFactorDisable", "TwoFactor", userId.ToString(), "Failed",
                "OAuth user - password authentication not available").ConfigureAwait(false);
            throw new AccessDeniedException("OAuth users must re-authenticate via OAuth provider");
        }

        // Verify password first (using private method, need to duplicate logic)
        var isPasswordValid = VerifyPassword(user.PasswordHash, password);
        if (!isPasswordValid)
        {
            _logger.LogWarning("2FA disable failed: Invalid password for user {UserId}", userId);
            await _auditService.LogAsync(userId.ToString(), "TwoFactorDisable", "TwoFactor", userId.ToString(), "Failed",
                "Invalid password").ConfigureAwait(false);
            throw new AccessDeniedException("Invalid password");
        }

        // Verify TOTP code or backup code
        var isTotpValid = await VerifyCodeAsync(userId, totpOrBackupCode).ConfigureAwait(false);
        var isBackupValid = !isTotpValid && await VerifyBackupCodeAsync(userId, totpOrBackupCode).ConfigureAwait(false);

        if (!isTotpValid && !isBackupValid)
        {
            _logger.LogWarning("2FA disable failed: Invalid verification code for user {UserId}", userId);
            await _auditService.LogAsync(userId.ToString(), "TwoFactorDisable", "TwoFactor", userId.ToString(), "Failed",
                "Invalid verification code").ConfigureAwait(false);
            throw new AccessDeniedException("Invalid verification code");
        }

        // Disable 2FA and clear all data.
        user.IsTwoFactorEnabled = false;
        user.TotpSecretEncrypted = null;
        user.TwoFactorEnabledAt = null;

        // Delete all backup codes (used and unused).
        // AsTracking(): see GenerateSetupAsync — RemoveRange needs tracked entities under the
        // global NoTracking default (PERF-06).
        var allBackupCodes = await _dbContext.UserBackupCodes
            .AsTracking()
            .Where(bc => bc.UserId == userId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        _dbContext.UserBackupCodes.RemoveRange(allBackupCodes);

        await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        await _auditService.LogAsync(userId.ToString(), "TwoFactorDisable", "TwoFactor", userId.ToString(), "Success",
            "User disabled 2FA").ConfigureAwait(false);
        _logger.LogInformation("2FA disabled for user {UserId}", userId);

        // SEC-08: Track 2FA disable operation
        MeepleAiMetrics.Record2FALifecycle("disable", userId: userId.ToString());
    }

    /// <summary>
    /// Get 2FA status for user
    /// </summary>
    public async Task<TwoFactorStatusResponse> GetTwoFactorStatusAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var user = await _dbContext.Users.FindAsync(userId).ConfigureAwait(false);
        if (user == null)
        {
            throw new InvalidOperationException("User not found");
        }

        var unusedBackupCodes = await _dbContext.UserBackupCodes
            .Where(bc => bc.UserId == userId && !bc.IsUsed)
            .CountAsync().ConfigureAwait(false);

        return new TwoFactorStatusResponse
        {
            IsEnabled = user.IsTwoFactorEnabled,
            EnabledAt = user.TwoFactorEnabledAt,
            UnusedBackupCodesCount = unusedBackupCodes
        };
    }

    /// <summary>
    /// SP5 S3 — D-S3-4b: read-only lockout check (does not consume the rate-limit bucket).
    /// Delegates to the same <see cref="IsAccountLockedOutAsync"/> used internally by
    /// <see cref="VerifyCodeAsync"/>, so the step-up endpoint and the verify flow share one
    /// source of truth for the lockout state.
    /// </summary>
    public virtual async Task<bool> IsLockedOutAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        return await IsAccountLockedOutAsync(userId, "totp").ConfigureAwait(false);
    }

    // ==================== PRIVATE HELPER METHODS ====================

    private async Task<bool> ValidateTotpRateLimitAndLockoutAsync(Guid userId, CancellationToken cancellationToken)
    {
        // SEC-05: Rate limiting check (5 attempts per 5 minutes) - LAYER 1
        var rateLimitKey = $"2fa:totp:{userId}";
        var rateLimitResult = await _rateLimitService.CheckRateLimitAsync(
            rateLimitKey,
            MaxTotpAttempts,
            MaxTotpAttempts / TotpRateLimitWindowSeconds,
            cancellationToken).ConfigureAwait(false);

        if (!rateLimitResult.Allowed)
        {
            _logger.LogWarning("🚨 2FA rate limit exceeded for user {UserId}. Retry after {RetryAfter}s",
                userId, rateLimitResult.RetryAfterSeconds);

            await _auditService.LogAsync(userId.ToString(), "TotpRateLimitExceeded", "TwoFactor", userId.ToString(), "Blocked",
                $"Rate limit exceeded. Retry after {rateLimitResult.RetryAfterSeconds}s").ConfigureAwait(false);

            await CheckAndTriggerSecurityAlertAsync(userId, "TOTP", cancellationToken).ConfigureAwait(false);
            return false;
        }

        // SEC-05: Account lockout check (5 failures = 15min lockout) - LAYER 2
        var isLockedOut = await IsAccountLockedOutAsync(userId, "totp").ConfigureAwait(false);
        if (isLockedOut)
        {
            _logger.LogWarning("🔒 Account locked out for user {UserId} due to excessive failed 2FA attempts", userId);
            await _auditService.LogAsync(userId.ToString(), "TotpAccountLockedOut", "TwoFactor", userId.ToString(), "Blocked",
                $"Account locked for {LockoutDurationMinutes} minutes").ConfigureAwait(false);
            return false;
        }

        return true;
    }

    private async Task<bool> IsReplayAttackAsync(Guid userId, string codeHash, CancellationToken cancellationToken)
    {
        // SEC-07: Replay attack prevention (Issue #1789) - LAYER 3
        var alreadyUsed = await _dbContext.UsedTotpCodes
            .Where(u => u.UserId == userId &&
                        u.CodeHash == codeHash &&
                        u.ExpiresAt > _timeProvider.GetUtcNow().UtcDateTime)
            .AnyAsync(cancellationToken).ConfigureAwait(false);

        if (alreadyUsed)
        {
            _logger.LogWarning("🔴 TOTP replay attack detected for user {UserId}", userId);
            await _auditService.LogAsync(userId.ToString(), "TotpReplayAttempt", "TwoFactor", userId.ToString(), "Blocked",
                "Replay attack prevented - code already used").ConfigureAwait(false);

            // SEC-08: Track replay attack for security monitoring
            MeepleAiMetrics.Record2FAVerification("totp", success: false, userId: userId.ToString(), isReplayAttack: true);
            return true;
        }

        return false;
    }

    private async Task HandleTotpFailureAsync(Guid userId, CancellationToken cancellationToken)
    {
        _logger.LogWarning("2FA verify failed: Invalid TOTP code for user {UserId}", userId);
        await _auditService.LogAsync(userId.ToString(), "TwoFactorVerify", "TwoFactor", userId.ToString(), "Failed",
            "Failed TOTP code attempt").ConfigureAwait(false);

        // SEC-05: Track failed attempt for lockout
        await TrackFailedAttemptAsync(userId, "totp").ConfigureAwait(false);
        await CheckAndTriggerSecurityAlertAsync(userId, "TOTP", cancellationToken).ConfigureAwait(false);

        // SEC-08: Track failed TOTP attempt
        MeepleAiMetrics.Record2FAVerification("totp", success: false, userId: userId.ToString());
    }

    private async Task<bool> HandleTotpSuccessAsync(Guid userId, string codeHash, long timeStep, CancellationToken cancellationToken)
    {
        // SEC-05: Clear failed attempts on success
        await ClearFailedAttemptsAsync(userId, "totp").ConfigureAwait(false);

        // SEC-07: Store used code to prevent replay (Issue #1787)
        var expiresAt = _timeProvider.GetUtcNow().UtcDateTime.AddMinutes(2);

        try
        {
            await _dbContext.UsedTotpCodes.AddAsync(new UsedTotpCodeEntity
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                CodeHash = codeHash,
                TimeStep = timeStep,
                UsedAt = _timeProvider.GetUtcNow().UtcDateTime,
                ExpiresAt = expiresAt
            }, cancellationToken).ConfigureAwait(false);
            await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            _logger.LogInformation("2FA verify success for user {UserId}, code stored for replay prevention", userId);

            // SEC-08: Track successful TOTP verification
            MeepleAiMetrics.Record2FAVerification("totp", success: true, userId: userId.ToString());
            return true;
        }
        catch (DbUpdateException ex) when (IsDuplicateKeyViolation(ex))
        {
            // Concurrent request already stored this code - replay attack detected at DB level
            _logger.LogWarning(ex, "🔴 TOTP replay attack detected via DB constraint for user {UserId}", userId);
            await _auditService.LogAsync(userId.ToString(), "TotpReplayAttempt", "TwoFactor", userId.ToString(), "Blocked",
                "Replay attack prevented by database constraint - concurrent request").ConfigureAwait(false);

            // SEC-08: Track replay attack detected by DB constraint
            MeepleAiMetrics.Record2FAVerification("totp", success: false, userId: userId.ToString(), isReplayAttack: true);
            return false;
        }
    }

    private async Task<bool> ValidateBackupRateLimitAndLockoutAsync(Guid userId, CancellationToken cancellationToken)
    {
        // SEC-05: Rate limiting check (5 attempts per 5 minutes) - same as TOTP
        var rateLimitKey = $"2fa:backup:{userId}";
        var rateLimitResult = await _rateLimitService.CheckRateLimitAsync(
            rateLimitKey,
            MaxTotpAttempts,
            MaxTotpAttempts / TotpRateLimitWindowSeconds,
            cancellationToken).ConfigureAwait(false);

        if (!rateLimitResult.Allowed)
        {
            _logger.LogWarning("🚨 Backup code rate limit exceeded for user {UserId}. Retry after {RetryAfter}s",
                userId, rateLimitResult.RetryAfterSeconds);

            await _auditService.LogAsync(userId.ToString(), "BackupRateLimitExceeded", "TwoFactor", userId.ToString(), "Blocked",
                $"Rate limit exceeded. Retry after {rateLimitResult.RetryAfterSeconds}s").ConfigureAwait(false);

            // Check if we should trigger security alert
            await CheckAndTriggerSecurityAlertAsync(userId, "BackupCode", cancellationToken).ConfigureAwait(false);

            return false;
        }

        // Check for account lockout (separate from rate limiting)
        var isLockedOut = await IsAccountLockedOutAsync(userId, "backup").ConfigureAwait(false);
        if (isLockedOut)
        {
            _logger.LogWarning("🔒 Account locked out for user {UserId} due to excessive failed backup code attempts", userId);
            await _auditService.LogAsync(userId.ToString(), "BackupAccountLockedOut", "TwoFactor", userId.ToString(), "Blocked",
                $"Account locked for {LockoutDurationMinutes} minutes").ConfigureAwait(false);
            return false;
        }

        return true;
    }

    private async Task<bool> ExecuteBackupCodeTransactionAsync(Guid userId, string backupCode, CancellationToken cancellationToken)
    {
        // Issue #2894: the DbContext enables EnableRetryOnFailure (NpgsqlRetryingExecutionStrategy) both in
        // production (InfrastructureServiceExtensions.cs) and in the integration test factory, which forbids a
        // user-initiated transaction unless it runs through an execution strategy. Wrap the whole
        // read-verify-mark-used unit so a serialization conflict rolls back and re-runs atomically as one
        // retriable operation — matching the repo convention (HandleOAuthCallbackCommandHandler, AuditLoggingBehavior, …).
        // #5162: through ExecuteRewindingAsync, not the bare strategy. After a commit that failed (a 40001, or the
        // connection lost), the tracker still held the code marked used: the retry's query found it unused in the
        // database, identity resolution handed back the tracked instance, IsUsed = true was no change, only UsedAt
        // was written — and the code stayed usable. Every attempt now starts from the tracker as it was before.
        var outcome = await _dbContext.ExecuteRewindingAsync(async _ =>
        {
            // Use transaction with Serializable isolation to prevent concurrent use of same code
            using var transaction = await _dbContext.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
            try
            {
                // Get all unused backup codes for user (within transaction)
                // Issue #3866: `.AsTracking()` is REQUIRED — the DbContext default is NoTracking
                // (PERF-06), so the `storedCode.IsUsed = true` below reached no change tracker and
                // SaveChangesAsync wrote nothing. A backup code was accepted again, and again: the
                // single-use guarantee this Serializable transaction exists to enforce did not hold.
                // Same defect as #1627 in this very service, in a method it did not reach.
                var backupCodes = await _dbContext.UserBackupCodes
                    .AsTracking()
                    .Where(bc => bc.UserId == userId && !bc.IsUsed)
                    .ToListAsync(cancellationToken).ConfigureAwait(false);

                if (backupCodes.Count == 0)
                {
                    // The audit is written after the strategy, in the switch below (#5164).
                    _logger.LogWarning("Backup code verify failed: No unused codes for user {UserId}", userId);
                    return BackupCodeOutcome.NoCodes;
                }

                // Verify code against hashed codes (constant-time comparison via PBKDF2)
                foreach (var storedCode in backupCodes)
                {
                    var isMatch = VerifyBackupCode(storedCode.CodeHash, backupCode);
                    if (isMatch)
                    {
                        // Mark as used (atomic with transaction commit)
                        storedCode.IsUsed = true;
                        storedCode.UsedAt = _timeProvider.GetUtcNow().UtcDateTime;
                        await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

                        var remainingCodes = backupCodes.Count - 1;
                        await _auditService.LogAsync(userId.ToString(), "BackupCodeUsed", "TwoFactor", userId.ToString(), "Success",
                            $"User authenticated with backup code ({remainingCodes} remaining)").ConfigureAwait(false);
                        _logger.LogInformation("Backup code used for user {UserId}, {Remaining} codes remaining",
                            userId, remainingCodes);

                        // Warn if low on backup codes
                        if (remainingCodes < 3)
                        {
                            _logger.LogWarning("User {UserId} has only {Remaining} backup codes remaining",
                                userId, remainingCodes);
                        }

                        // Non-transactional side-effects (Clear failed attempts, metrics) run once
                        // after the strategy completes — see the switch below.
                        return BackupCodeOutcome.Matched;
                    }
                }

                // No match found. Non-transactional side-effects (failed-attempt tracking, alert, metrics, audit)
                // run once after the strategy completes — see the switch below.
                _logger.LogWarning("Backup code verify failed: Invalid code for user {UserId}", userId);

                return BackupCodeOutcome.NoMatch;
            }
            catch (DbUpdateException ex)
            {
                // Rewrapping a statement-time serialization failure (DbUpdateException) as a NON-transient
                // InvalidOperationException intentionally suppresses an execution-strategy retry for this
                // path — do NOT "simplify" this catch. A commit-time 40001 still propagates as a transient
                // PostgresException and IS retried, which is why the side-effects live outside the strategy.
                _logger.LogError(ex, "Database error during backup code verification for user {UserId}", userId);
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                throw new InvalidOperationException("Failed to verify backup code due to database error", ex);
            }
            catch (CryptographicException ex)
            {
                _logger.LogError(ex, "Cryptographic error during backup code verification for user {UserId}", userId);
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                throw new InvalidOperationException("Failed to verify backup code due to cryptographic error", ex);
            }
        }, cancellationToken).ConfigureAwait(false);

        // #2894 review: non-transactional side-effects run exactly ONCE on the final outcome, deliberately
        // OUTSIDE strategy.ExecuteAsync. A commit-time serialization conflict (Postgres 40001) is transient,
        // so the strategy re-runs the delegate — but the Redis lockout counters, the security alert, and the
        // metrics below must not double-fire on that retry. The DB read-verify-mark-used unit is what re-runs.
        switch (outcome)
        {
            case BackupCodeOutcome.Matched:
                await ClearFailedAttemptsAsync(userId, "backup").ConfigureAwait(false); // SEC-05
                MeepleAiMetrics.Record2FAVerification("backup_code", success: true, userId: userId.ToString()); // SEC-08
                return true;

            // #5164: the audit of a failed attempt is written here, after the strategy. Inside the delegate it went
            // through AuditService, which saves on this same context, into the Serializable transaction — which a
            // failed attempt never commits: the row was rolled back with it, and no failed attempt left a trace.
            case BackupCodeOutcome.NoMatch:
                await _auditService.LogAsync(userId.ToString(), "BackupCodeVerify", "TwoFactor", userId.ToString(), "Failed",
                    "Failed backup code attempt").ConfigureAwait(false);
                await TrackFailedAttemptAsync(userId, "backup").ConfigureAwait(false); // SEC-05 lockout
                await CheckAndTriggerSecurityAlertAsync(userId, "BackupCode", cancellationToken).ConfigureAwait(false);
                MeepleAiMetrics.Record2FAVerification("backup_code", success: false, userId: userId.ToString()); // SEC-08
                return false;

            case BackupCodeOutcome.NoCodes:
                await _auditService.LogAsync(userId.ToString(), "BackupCodeVerify", "TwoFactor", userId.ToString(), "Failed",
                    "No unused backup codes available").ConfigureAwait(false);
                return false;

            default:
                return false;
        }
    }

    /// <summary>
    /// Outcome of the transactional backup-code check, returned from the retriable execution strategy so
    /// non-transactional side-effects (Redis lockout counters, security alert, metrics) run exactly once.
    /// </summary>
    private enum BackupCodeOutcome
    {
        NoCodes,
        NoMatch,
        Matched
    }

    /// <summary>
    /// Generate cryptographically secure 160-bit TOTP secret
    /// </summary>
    private static string GenerateSecret()
    {
        var key = KeyGeneration.GenerateRandomKey(SecretSizeBytes);
        return Base32Encoding.ToString(key);
    }

    /// <summary>
    /// Generate otpauth:// URL for QR code (compatible with all authenticator apps)
    /// </summary>
    private static string GenerateQrCodeUrl(string userEmail, string secret)
    {
        var issuer = Uri.EscapeDataString(TotpIssuer);
        var email = Uri.EscapeDataString(userEmail);
        var secretParam = Uri.EscapeDataString(secret);

        // Format: otpauth://totp/ISSUER:EMAIL?secret=SECRET&issuer=ISSUER
        return $"otpauth://totp/{issuer}:{email}?secret={secretParam}&issuer={issuer}";
    }

    /// <summary>
    /// The least time a TOTP check takes, whatever the code (Issue #2621): the check is padded to it on the service's
    /// clock. #5192: on <see cref="TimeProvider"/>, so a test reads it on a fake clock instead of racing the machine.
    /// </summary>
    internal static readonly TimeSpan MinimumVerificationDuration = TimeSpan.FromMilliseconds(5);

    /// <summary>
    /// Verify TOTP code with time window (±2 steps = 60 seconds total)
    /// SECURITY: Issue #1787 - Returns timeStep for nonce tracking
    /// SECURITY: Issue #2621 - Constant-time verification with artificial delay to prevent timing attacks
    /// </summary>
    internal async Task<(bool isValid, long timeStep)> VerifyTotpCodeAsync(
        string secret,
        string code,
        CancellationToken cancellationToken = default)
    {
        // ⚠️ SECURITY CRITICAL: Constant-time implementation
        // All code paths MUST take the same execution time to prevent timing attacks
        // that could allow attackers to optimize TOTP brute force attempts.

        var started = _timeProvider.GetTimestamp();
        long timeStep = 0;
        bool isValid = false;

        try
        {
            var secretBytes = Base32Encoding.ToBytes(secret);
            var totp = new Totp(secretBytes, step: TimeStepSeconds);

            // Verify with time window for clock skew tolerance
            // VerificationWindow(previous: 2, future: 2) = ±60 seconds
            isValid = totp.VerifyTotp(code, out long timeStepMatched,
                new VerificationWindow(previous: TimeWindowSteps, future: TimeWindowSteps));

            if (isValid)
            {
                timeStep = timeStepMatched;
                _logger.LogDebug("TOTP code verified at time step {TimeStep}", timeStepMatched);
            }
        }
        catch (ArgumentException ex)
        {
            _logger.LogError(ex, "Invalid TOTP secret or code format during verification");
            // isValid already false
        }
        catch (FormatException ex)
        {
            _logger.LogError(ex, "TOTP code format error during verification");
            // isValid already false
        }

        // ⚠️ CRITICAL: Artificial delay to normalize timing across all code paths
        // Target: 5ms baseline - prevents timing attack differentiation between valid/invalid codes
        // Must execute AFTER verification completes to avoid leaking information through early returns
        var elapsed = _timeProvider.GetElapsedTime(started);

        if (elapsed < MinimumVerificationDuration)
        {
            var remainingDelay = MinimumVerificationDuration - elapsed;
            await Task.Delay(remainingDelay, _timeProvider, cancellationToken).ConfigureAwait(false);
        }

        return (isValid, timeStep);
    }

    /// <summary>
    /// Generate 10 secure backup codes (8 characters each, XXXX-XXXX format)
    /// </summary>
    private static List<string> GenerateBackupCodes()
    {
        var codes = new List<string>();
        for (int i = 0; i < BackupCodeCount; i++)
        {
            codes.Add(GenerateRandomCode());
        }
        return codes;
    }

    /// <summary>
    /// Generate cryptographically secure random backup code
    /// Format: XXXX-XXXX (8 chars, no ambiguous characters like O/0, I/1, l/1)
    /// </summary>
    private static string GenerateRandomCode()
    {
        // Remove ambiguous characters: O, 0, I, l, 1
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var codeChars = new char[BackupCodeLength];

        // Use cryptographically secure random
        using var rng = RandomNumberGenerator.Create();
        var randomBytes = new byte[BackupCodeLength];
        rng.GetBytes(randomBytes);

        for (int i = 0; i < BackupCodeLength; i++)
        {
            codeChars[i] = chars[randomBytes[i] % chars.Length];
        }

        var code = new string(codeChars);

        // Format as XXXX-XXXX for readability
        return $"{code.Substring(0, 4)}-{code.Substring(4, 4)}";
    }

    /// <summary>
    /// Hash backup code with PBKDF2 using centralized IPasswordHashingService
    /// </summary>
    private string HashBackupCode(string code)
    {
        return _passwordHashingService.HashSecret(code);
    }

    /// <summary>
    /// Verify backup code against hash using centralized IPasswordHashingService
    /// </summary>
    private bool VerifyBackupCode(string encodedHash, string code)
    {
        return _passwordHashingService.VerifySecret(code, encodedHash);
    }

    /// <summary>
    /// Verify password against hash using centralized IPasswordHashingService
    /// </summary>
    private bool VerifyPassword(string encodedHash, string password)
    {
        return _passwordHashingService.VerifySecret(password, encodedHash);
    }

    // ========================================
    // SEC-05 (Issue #576): Brute Force Protection Helpers
    // ========================================

    /// <summary>
    /// Track failed 2FA attempt in Redis for lockout mechanism.
    /// Pattern: Sliding window counter with 15-minute TTL.
    /// </summary>
    private async Task TrackFailedAttemptAsync(Guid userId, string attemptType)
    {
        var redisKey = $"2fa:failed:{attemptType}:{userId}";
        var redisDb = _redis.GetDatabase();
        var lockoutExpiry = TimeSpan.FromMinutes(LockoutDurationMinutes);

        // Increment counter with sliding window expiry
        await redisDb.StringIncrementAsync(redisKey).ConfigureAwait(false);
        await redisDb.KeyExpireAsync(redisKey, lockoutExpiry).ConfigureAwait(false);

        _logger.LogDebug("Tracked failed {AttemptType} attempt for user {UserId}", attemptType, userId);
    }

    /// <summary>
    /// Check if account is locked out due to excessive failed attempts.
    /// Lockout triggers after 5 failed attempts within 15-minute window.
    /// </summary>
    private async Task<bool> IsAccountLockedOutAsync(Guid userId, string attemptType)
    {
        var redisKey = $"2fa:failed:{attemptType}:{userId}";
        var redisDb = _redis.GetDatabase();
        var failedAttempts = (int)await redisDb.StringGetAsync(redisKey).ConfigureAwait(false);

        var isLockedOut = failedAttempts >= MaxTotpAttempts;
        if (isLockedOut)
        {
            _logger.LogWarning("Account locked: {FailedAttempts} failed {AttemptType} attempts for user {UserId}",
                failedAttempts, attemptType, userId);
        }

        return isLockedOut;
    }

    /// <summary>
    /// Clear failed attempt counter after successful verification.
    /// </summary>
    private async Task ClearFailedAttemptsAsync(Guid userId, string attemptType)
    {
        var redisKey = $"2fa:failed:{attemptType}:{userId}";
        var redisDb = _redis.GetDatabase();
        await redisDb.KeyDeleteAsync(redisKey).ConfigureAwait(false);

        _logger.LogDebug("Cleared failed {AttemptType} attempts for user {UserId}", attemptType, userId);
    }

    /// <summary>
    /// Check if security alert threshold reached and trigger alert.
    /// Alerts on 10+ failed attempts to detect sophisticated attacks.
    /// </summary>
    private async Task CheckAndTriggerSecurityAlertAsync(Guid userId, string attemptType, CancellationToken cancellationToken)
    {
        var redisKey = $"2fa:failed:{attemptType.ToLowerInvariant()}:{userId}";
        var redisDb = _redis.GetDatabase();
        var failedAttempts = (int)await redisDb.StringGetAsync(redisKey).ConfigureAwait(false);

        if (failedAttempts >= AlertThresholdAttempts)
        {
            _logger.LogWarning("🚨 SECURITY ALERT: {FailedAttempts} failed {AttemptType} attempts for user {UserId}",
                failedAttempts, attemptType, userId);

            await _alertingService.SendAlertAsync(
                alertType: $"2FA_BRUTE_FORCE_{attemptType.ToUpperInvariant()}",
                severity: "critical",
                message: $"Potential brute force attack detected: {failedAttempts} failed {attemptType} attempts for user {userId}",
                metadata: new Dictionary<string, object>
(StringComparer.Ordinal)
                {
                    ["user_id"] = userId.ToString(),
                    ["attempt_type"] = attemptType,
                    ["failed_attempts"] = failedAttempts,
                    ["threshold"] = AlertThresholdAttempts,
                    ["lockout_active"] = failedAttempts >= MaxTotpAttempts
                },
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// SEC-07 (Issue #1789): Hash TOTP code deterministically for replay attack prevention.
    /// Uses SHA256 without salt since TOTP codes are short-lived (60s) and single-use.
    /// This ensures the same code produces the same hash for replay detection.
    /// </summary>
    /// <param name="code">6-digit TOTP code</param>
    /// <returns>Deterministic SHA256 hash (hex string)</returns>
    private static string HashTotpCodeDeterministic(string code)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(code);
        var hashBytes = SHA256.HashData(bytes);
        return Convert.ToHexString(hashBytes);
    }

    /// <summary>
    /// Checks if a DbUpdateException is caused by a unique constraint violation.
    /// Used to detect TOTP replay attacks when concurrent requests try to insert the same code.
    /// </summary>
    private static bool IsDuplicateKeyViolation(DbUpdateException ex)
    {
        // PostgreSQL unique constraint violation: 23505
        if (ex.InnerException is Npgsql.PostgresException pgEx)
        {
            return string.Equals(pgEx.SqlState, "23505", StringComparison.Ordinal); // unique_violation
        }

        // Generic fallback for other databases
        return ex.InnerException?.Message.Contains("unique", StringComparison.OrdinalIgnoreCase) ?? false;
    }
}
