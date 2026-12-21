using System.Security.Cryptography;
using Api.Helpers;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

internal class PasswordResetService : IPasswordResetService
{
    private const int TokenSize = 32;
    private const int TokenExpiryMinutes = 30;
    private const int RateLimitPerHour = 3;
    private readonly MeepleAiDbContext _db;
    private readonly IEmailService _emailService;
    private readonly IRateLimitService _rateLimitService;
    private readonly IPasswordHashingService _passwordHashingService;
    private readonly ILogger<PasswordResetService> _logger;
    private readonly TimeProvider _timeProvider;

    public PasswordResetService(
        MeepleAiDbContext db,
        IEmailService emailService,
        IRateLimitService rateLimitService,
        IPasswordHashingService passwordHashingService,
        ILogger<PasswordResetService> logger,
        TimeProvider? timeProvider = null)
    {
        _db = db;
        _emailService = emailService;
        _rateLimitService = rateLimitService;
        _passwordHashingService = passwordHashingService;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<bool> RequestPasswordResetAsync(string email, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            throw new ArgumentException("Email is required", nameof(email));
        }

        var normalizedEmail = email.Trim().ToLowerInvariant();
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        // Rate limiting check
        var rateLimitKey = $"password_reset:{normalizedEmail}";
        var rateLimitResult = await _rateLimitService.CheckRateLimitAsync(
            rateLimitKey,
            maxTokens: RateLimitPerHour,
            refillRate: RateLimitPerHour / 3600.0, // Refill over 1 hour
            ct).ConfigureAwait(false);

        if (!rateLimitResult.Allowed)
        {
            _logger.LogWarning(
                "Password reset rate limit exceeded for email: {Email}. Retry after {RetryAfter}s",
                DataMasking.MaskEmail(normalizedEmail),
                rateLimitResult.RetryAfterSeconds);
            throw new InvalidOperationException("Too many password reset requests. Please try again later.");
        }

        // Find user by email
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == normalizedEmail, ct).ConfigureAwait(false);

        // For security, always return success even if user doesn't exist
        // This prevents email enumeration attacks
        if (user == null)
        {
            _logger.LogInformation("Password reset requested for non-existent email");
            return true;
        }

        // Invalidate any existing unused tokens for this user; saved below, with the new one.
        await InvalidateOpenTokensAsync(user.Id, ct).ConfigureAwait(false);

        // Generate new token
        var tokenBytes = RandomNumberGenerator.GetBytes(TokenSize);
        var resetTokenValue = Convert.ToBase64String(tokenBytes)
            .Replace("+", "-")
            .Replace("/", "_")
            .Replace("=", "");

        var tokenHash = HashToken(resetTokenValue);

        var resetToken = new PasswordResetTokenEntity
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = tokenHash,
            ExpiresAt = now.AddMinutes(TokenExpiryMinutes),
            IsUsed = false,
            CreatedAt = now
        };

        _db.PasswordResetTokens.Add(resetToken);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        // Send email
        try
        {
            await _emailService.SendPasswordResetEmailAsync(
                user.Email,
                user.DisplayName ?? user.Email,
                resetTokenValue,
                language: user.Language,
                ct).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Do not catch general exception types
        catch (Exception ex)
#pragma warning restore CA1031
        {
            // SECURITY + RESILIENCE PATTERN: Email failures must not leak user enumeration
            // Rationale: Password reset requests must have consistent behavior regardless of
            // whether the email sends successfully. Throwing an exception would allow attackers
            // to enumerate valid email addresses by observing response differences. We silently
            // fail and log the error for operational monitoring only.
            // Context: Email failures are typically external (SMTP down, network timeout)
            _logger.LogError(
                ex,
                "Failed to send password reset email to user: {UserId}",
                user.Id);
        }

        _logger.LogInformation(
            "Password reset token created for user: {UserId}",
            user.Id);

        return true;
    }

    public async Task<int> InvalidateOpenTokensAsync(Guid userId, CancellationToken ct = default)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        // #3882: .AsTracking() richiesto — il default del DbContext e' NoTracking (PERF-06), quindi
        // senza di esso il token.IsUsed = true sotto non raggiungeva alcun change tracker: ogni
        // "reinvia" lasciava validi anche i link precedenti, e un utente poteva accumulare token
        // attivi senza limite.
        var openTokens = await _db.PasswordResetTokens
            .AsTracking()
            .Where(t => t.UserId == userId && !t.IsUsed && t.ExpiresAt > now)
            .ToListAsync(ct).ConfigureAwait(false);

        foreach (var token in openTokens)
        {
            token.IsUsed = true;
        }

        return openTokens.Count;
    }

    public async Task<bool> ValidateResetTokenAsync(string token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var tokenHash = HashToken(token);

        var resetToken = await _db.PasswordResetTokens
            .FirstOrDefaultAsync(t => t.TokenHash == tokenHash, ct).ConfigureAwait(false);

        if (resetToken == null)
        {
            return false;
        }

        if (resetToken.IsUsed)
        {
            _logger.LogWarning(
                "Attempt to reuse password reset token: {TokenId}",
                resetToken.Id);
            return false;
        }

        if (resetToken.ExpiresAt <= now)
        {
            _logger.LogInformation(
                "Expired password reset token: {TokenId}",
                resetToken.Id);
            return false;
        }

        return true;
    }

    public async Task<(bool Success, Guid? UserId)> ResetPasswordAsync(
        string token,
        string newPassword,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new ArgumentException("Token is required", nameof(token));
        }

        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 8)
        {
            throw new ArgumentException("Password must be at least 8 characters", nameof(newPassword));
        }

        // Validate password complexity
        if (!IsValidPassword(newPassword))
        {
            throw new ArgumentException(
                "Password must contain at least one uppercase letter, one lowercase letter, and one number",
                nameof(newPassword));
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var tokenHash = HashToken(token);

        // #3882: .AsTracking() richiesto, ed e' il difetto piu' grave della famiglia. Senza, questa
        // lettura e la navigazione User che la accompagna erano DETACHED: il token non veniva
        // marcato usato (quindi RESTAVA RIUTILIZZABILE), la password non veniva cambiata, e le
        // sessioni non venivano revocate. Il metodo ritornava comunque (true, user.Id).
        var resetToken = await _db.PasswordResetTokens
            .AsTracking()
            .Include(t => t.User)
            .FirstOrDefaultAsync(t => t.TokenHash == tokenHash, ct).ConfigureAwait(false);

        if (resetToken == null)
        {
            _logger.LogWarning("Invalid password reset token");
            return (false, null);
        }

        if (resetToken.IsUsed)
        {
            _logger.LogWarning(
                "Attempt to reuse password reset token: {TokenId}",
                resetToken.Id);
            return (false, null);
        }

        if (resetToken.ExpiresAt <= now)
        {
            _logger.LogInformation(
                "Expired password reset token: {TokenId}",
                resetToken.Id);
            return (false, null);
        }

        // Mark token as used
        resetToken.IsUsed = true;

        // Update user password
        var user = resetToken.User;
        if (user == null)
        {
            _logger.LogError(
                "User not found for password reset token: {TokenId}",
                resetToken.Id);
            return (false, null);
        }

        user.PasswordHash = HashPassword(newPassword);

        // #5044: chi ha la casella di posta riprende l'account, come col reset dell'admin (#5042). Senza, l'endpoint di
        // conferma faceva entrare l'utente una volta, con la sessione che apre da se', e il login successivo rispondeva
        // account_locked anche con la password nuova. Le due colonne si scrivono sempre: EF scrive solo cio' che vede
        // cambiato rispetto alla lettura qui sopra, quindi un tentativo sbagliato salvato da un login dopo quella lettura
        // resterebbe nel database. L'UPDATE c'e' comunque, per la password.
        user.FailedLoginAttempts = 0;
        user.LockedUntil = null;
        var userEntry = _db.Entry(user);
        userEntry.Property(u => u.FailedLoginAttempts).IsModified = true;
        userEntry.Property(u => u.LockedUntil).IsModified = true;

        // Revoke all existing sessions for security.
        // #3882: .AsTracking() richiesto — e' la mitigazione che questo commento dichiara, e senza
        // tracking non avveniva: dopo un reset password le sessioni aperte restavano tutte valide.
        var existingSessions = await _db.UserSessions
            .AsTracking()
            .Where(s => s.UserId == user.Id && s.RevokedAt == null)
            .ToListAsync(ct).ConfigureAwait(false);

        foreach (var session in existingSessions)
        {
            session.RevokedAt = now;
        }

        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        _logger.LogInformation(
            "Password reset completed for user: {UserId}",
            user.Id);

        return (true, user.Id);
    }

    private static string HashToken(string token)
    {
        return CryptographyHelper.ComputeSha256HashBase64(token);
    }

    private string HashPassword(string password)
    {
        return _passwordHashingService.HashSecret(password);
    }

    private static bool IsValidPassword(string password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < 8)
        {
            return false;
        }

        var hasUpper = false;
        var hasLower = false;
        var hasNumber = false;

        foreach (var c in password)
        {
            if (char.IsUpper(c)) hasUpper = true;
            if (char.IsLower(c)) hasLower = true;
            if (char.IsDigit(c)) hasNumber = true;

            if (hasUpper && hasLower && hasNumber)
            {
                return true;
            }
        }

        return hasUpper && hasLower && hasNumber;
    }
}
