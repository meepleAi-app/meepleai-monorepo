using Api.BoundedContexts.Authentication.Domain.Repositories;
using Api.BoundedContexts.Authentication.Domain.ValueObjects;
using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.Authentication.Application.Commands.EmailChange;

/// <summary>
/// #5449: moves the account to the new address, verified, when its owner follows the confirmation link.
/// </summary>
/// <remarks>
/// <para>
/// The uniqueness of the address is checked here, not when the change was asked: until now the address occupied
/// nothing, so another account may have taken it in the meantime, and the first to confirm keeps it. The unique index
/// on <c>users.Email</c> settles the race of two confirmations at the same instant.
/// </para>
/// <para>
/// A link already followed answers as if it had just been: a second click, a mail client that opens links to preview
/// them, a page reloaded. A request no longer open — superseded, cancelled — or expired is refused with
/// <see cref="EmailChangeErrorCodes.LinkInvalid"/>, without saying which, and so is one whose account has meanwhile
/// left the address it was asked from, and one the owner of the old address reverted.
/// </para>
/// <para>
/// The confirmation keeps on the request the verification the account had on the old address, before moving it: the
/// link of the notice can bring the account back for <see cref="Domain.Entities.EmailChangeRequest.RevertWindow"/>, and
/// gives it back as it was.
/// </para>
/// </remarks>
internal sealed class ConfirmEmailChangeCommandHandler : ICommandHandler<ConfirmEmailChangeCommand>
{
    private readonly IEmailChangeRequestRepository _requests;
    private readonly IUserRepository _users;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ConfirmEmailChangeCommandHandler> _logger;

    public ConfirmEmailChangeCommandHandler(
        IEmailChangeRequestRepository requests,
        IUserRepository users,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider,
        ILogger<ConfirmEmailChangeCommandHandler> logger)
    {
        _requests = requests ?? throw new ArgumentNullException(nameof(requests));
        _users = users ?? throw new ArgumentNullException(nameof(users));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task Handle(ConfirmEmailChangeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var request = await _requests
            .GetByConfirmTokenHashAsync(EmailChangeTokens.Hash(command.Token), cancellationToken)
            .ConfigureAwait(false)
            ?? throw InvalidLink();

        // Reverted by the owner of the old address: following the link again must not say the email changed.
        if (request.IsReverted)
            throw InvalidLink();

        if (request.IsConfirmed)
            return;

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        if (!request.CanBeConfirmed(now))
            throw InvalidLink();

        var user = await _users.GetByIdAsync(request.UserId, cancellationToken).ConfigureAwait(false);
        if (user is null || !string.Equals(user.Email.Value, request.CurrentEmail, StringComparison.Ordinal))
            throw InvalidLink();

        var newEmail = new Email(request.NewEmail);
        if (await _users.ExistsByEmailAsync(newEmail, cancellationToken).ConfigureAwait(false))
            throw Taken();

        // Before the move: what the request keeps is what the account gives up.
        request.Confirm(now, user.EmailVerified, user.EmailVerifiedAt, user.VerificationGracePeriodEndsAt);
        user.ConfirmEmailChange(newEmail, now);

        await _users.UpdateAsync(user, cancellationToken).ConfigureAwait(false);
        await _requests.UpdateAsync(request, cancellationToken).ConfigureAwait(false);
        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (CounterTableIdempotency.IsUniqueViolation(ex))
        {
            // Another account took the address between the check above and this write.
            throw Taken();
        }

        _logger.LogInformation("Email change confirmed for user {UserId}", user.Id);
    }

    private static HttpException InvalidLink() => new(
        StatusCodes.Status400BadRequest,
        EmailChangeErrorCodes.LinkInvalid,
        "The email change link is not valid or has expired");

    private static ConflictException Taken() => new(
        EmailChangeErrorCodes.EmailTaken,
        "The address is already used by another account");
}
