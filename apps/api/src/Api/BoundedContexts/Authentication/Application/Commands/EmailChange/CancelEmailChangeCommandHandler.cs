using Api.BoundedContexts.Authentication.Domain.Entities;
using Api.BoundedContexts.Authentication.Domain.Repositories;
using Api.BoundedContexts.Authentication.Domain.ValueObjects;
using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.Middleware.Exceptions;
using Api.Services;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.Authentication.Application.Commands.EmailChange;

/// <summary>
/// #5449: the owner of the address a notice went to follows its link. Before the confirmation it stops the change;
/// within <see cref="EmailChangeRequest.RevertWindow"/> after it, it brings the account back.
/// </summary>
/// <remarks>
/// <para>
/// <b>While the account is on the address of the notice</b>, the link stops every change of the account still waiting
/// from that address, not only the one of this notice: whoever asked once can ask again, and the older notice is the
/// one the owner may find first. For the same reason it does not expire with its request: stopping a change is
/// harmless.
/// </para>
/// <para>
/// <b>Once the account has moved</b> (user's decision, 2026-12-21), the link brings it back, for
/// <see cref="EmailChangeRequest.RevertWindow"/> from the confirmation. Who holds a stolen session on an account without
/// a password confirms at once from an address of his own; without this, the notice to the real owner would be worth
/// nothing. The revert is the confirmed change that took the account away from the address of the notice — the last
/// one confirmed — and it happens only if:
/// <list type="bullet">
///   <item>the account is still where that change put it: after a later change the link says
///   <see cref="EmailChangeErrorCodes.AccountMoved"/>;</item>
///   <item>the window is still open, otherwise <see cref="EmailChangeErrorCodes.RevertExpired"/>;</item>
///   <item>no other account took the old address meanwhile, otherwise
///   <see cref="EmailChangeErrorCodes.OldAddressTaken"/>.</item>
/// </list>
/// The account goes back with the verification it had there, kept by the confirmation; every session of the account
/// is revoked, and every password reset link still open is voided, because whoever took the account may have asked one
/// at the address he moved it to. All of it in one save: either the account is back and closed to the intruder, or
/// nothing changed.
/// </para>
/// </remarks>
internal sealed class CancelEmailChangeCommandHandler : ICommandHandler<CancelEmailChangeCommand, CancelEmailChangeResult>
{
    private const string RevokeReason = "Email change reverted by the owner of the previous address";

    private readonly IEmailChangeRequestRepository _requests;
    private readonly IUserRepository _users;
    private readonly ISessionRepository _sessions;
    private readonly IPasswordResetService _passwordResets;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<CancelEmailChangeCommandHandler> _logger;
    private readonly ISessionCacheService? _sessionCache;

    public CancelEmailChangeCommandHandler(
        IEmailChangeRequestRepository requests,
        IUserRepository users,
        ISessionRepository sessions,
        IPasswordResetService passwordResets,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider,
        ILogger<CancelEmailChangeCommandHandler> logger,
        ISessionCacheService? sessionCache = null)
    {
        _requests = requests ?? throw new ArgumentNullException(nameof(requests));
        _users = users ?? throw new ArgumentNullException(nameof(users));
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _passwordResets = passwordResets ?? throw new ArgumentNullException(nameof(passwordResets));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _sessionCache = sessionCache;
    }

    public async Task<CancelEmailChangeResult> Handle(CancelEmailChangeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var request = await _requests
            .GetByCancelTokenHashAsync(EmailChangeTokens.Hash(command.Token), cancellationToken)
            .ConfigureAwait(false)
            ?? throw InvalidLink();

        // The requests go with the account (cascade): no account, no link.
        var user = await _users.GetByIdAsync(request.UserId, cancellationToken).ConfigureAwait(false)
            ?? throw InvalidLink();

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        if (string.Equals(user.Email.Value, request.CurrentEmail, StringComparison.Ordinal))
        {
            await StopWaitingChangesAsync(user, request.CurrentEmail, now, cancellationToken).ConfigureAwait(false);
            return new CancelEmailChangeResult(Reverted: false);
        }

        await RevertAsync(user, request.CurrentEmail, now, cancellationToken).ConfigureAwait(false);
        return new CancelEmailChangeResult(Reverted: true);
    }

    private async Task StopWaitingChangesAsync(User user, string noticeAddress, DateTime now, CancellationToken cancellationToken)
    {
        var open = await _requests.GetOpenByUserIdAsync(user.Id, cancellationToken).ConfigureAwait(false);
        var stopped = 0;
        foreach (var waiting in open.Where(r => string.Equals(r.CurrentEmail, noticeAddress, StringComparison.Ordinal)))
        {
            waiting.Cancel(now);
            await _requests.UpdateAsync(waiting, cancellationToken).ConfigureAwait(false);
            stopped++;
        }

        if (stopped > 0)
            await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Email change cancelled for user {UserId}: {Stopped} request(s) stopped",
            user.Id,
            stopped);
    }

    private async Task RevertAsync(User user, string noticeAddress, DateTime now, CancellationToken cancellationToken)
    {
        // The change that took the account away from the address of this notice. A notice of an earlier request from the
        // same address brings it back too, for the reason given for the cancellation: the owner may find that one first.
        var confirmed = await _requests.GetLatestConfirmedByUserIdAsync(user.Id, cancellationToken).ConfigureAwait(false);
        if (confirmed is null
            || confirmed.IsReverted
            || !string.Equals(confirmed.CurrentEmail, noticeAddress, StringComparison.Ordinal)
            || !string.Equals(confirmed.NewEmail, user.Email.Value, StringComparison.Ordinal))
        {
            throw new ConflictException(
                EmailChangeErrorCodes.AccountMoved,
                "The account has moved since this change, and this link can no longer bring it back");
        }

        if (!confirmed.CanBeReverted(now))
        {
            throw new ConflictException(
                EmailChangeErrorCodes.RevertExpired,
                "The change was confirmed too long ago to be undone from this link");
        }

        var previousEmail = new Email(confirmed.CurrentEmail);
        if (await _users.ExistsByEmailAsync(previousEmail, cancellationToken).ConfigureAwait(false))
            throw OldAddressTaken();

        user.RevertEmailChange(
            previousEmail,
            confirmed.PreviousEmailVerified ?? false,
            confirmed.PreviousEmailVerifiedAt,
            confirmed.PreviousVerificationGracePeriodEndsAt);
        confirmed.Revert(now);

        // The same revocation as the logout from every device (LogoutAllDevicesCommandHandler), in this save.
        var sessions = await _sessions.GetActiveSessionsByUserIdAsync(user.Id, cancellationToken).ConfigureAwait(false);
        foreach (var session in sessions)
        {
            session.Revoke(_timeProvider, RevokeReason);
            await _sessions.UpdateAsync(session, cancellationToken).ConfigureAwait(false);
        }

        var voidedResetLinks = await _passwordResets
            .InvalidateOpenTokensAsync(user.Id, cancellationToken)
            .ConfigureAwait(false);

        await _users.UpdateAsync(user, cancellationToken).ConfigureAwait(false);
        await _requests.UpdateAsync(confirmed, cancellationToken).ConfigureAwait(false);
        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (CounterTableIdempotency.IsUniqueViolation(ex))
        {
            // Another account took the old address between the check above and this write.
            throw OldAddressTaken();
        }

        await InvalidateCachedSessionsAsync(sessions.Select(s => s.TokenHash)).ConfigureAwait(false);

        _logger.LogInformation(
            "Email change reverted for user {UserId}: {Sessions} session(s) revoked, {ResetLinks} reset link(s) voided",
            user.Id,
            sessions.Count,
            voidedResetLinks);
    }

    /// <summary>After the commit, as the logout from every device does: a cache failure must not undo the revert.</summary>
    private async Task InvalidateCachedSessionsAsync(IEnumerable<string> tokenHashes)
    {
        if (_sessionCache is null)
            return;

        foreach (var tokenHash in tokenHashes)
        {
            try
            {
                await _sessionCache.InvalidateAsync(tokenHash, CancellationToken.None).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Do not catch general exception types
            // RESILIENCE: the sessions are revoked in the database; the cache only shortens how long one is still read.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                _logger.LogWarning(ex, "Failed to invalidate the cache of a session revoked by an email change revert");
            }
        }
    }

    private static HttpException InvalidLink() => new(
        StatusCodes.Status400BadRequest,
        EmailChangeErrorCodes.LinkInvalid,
        "The email change link is not valid");

    private static ConflictException OldAddressTaken() => new(
        EmailChangeErrorCodes.OldAddressTaken,
        "The previous address is now used by another account");
}
