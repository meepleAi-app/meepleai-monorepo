using Api.BoundedContexts.Authentication.Application.Commands.EmailChange;
using Api.BoundedContexts.Authentication.Domain.Constants;
using Api.BoundedContexts.Authentication.Domain.Entities;
using Api.BoundedContexts.Authentication.Domain.Repositories;
using Api.BoundedContexts.Authentication.Domain.ValueObjects;
using Api.SharedKernel.Domain.ValueObjects;
using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.Infrastructure.Security;
using Api.Middleware.Exceptions;
using Api.Services;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.Exceptions;
using Api.SharedKernel.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.Authentication.Application.Commands;

/// <summary>
/// Handles updating user profile information.
/// Updates display name and/or email for the authenticated user.
/// </summary>
/// <remarks>
/// <para>
/// #5449: a new address is not written on the account. It needs the current password (an account made with OAuth
/// alone has none, and goes by the confirmation alone), and it becomes an <see cref="EmailChangeRequest"/>: the
/// account stays on its address, with its verification, until the owner of the new one follows the link sent there.
/// The address that the account is on gets a notice with a link to cancel.
/// </para>
/// <para>
/// The answer does not say whether the new address belongs to another account: the request is made in both cases, the
/// notice goes out in both, and only the confirmation is not sent to an address that is taken. The uniqueness is
/// checked when the link is followed.
/// </para>
/// </remarks>
internal class UpdateUserProfileCommandHandler : ICommandHandler<UpdateUserProfileCommand, UpdateUserProfileResult>
{
    // #5449: five new addresses an hour for an account, counted before the password is checked, so the limit also
    // bounds the guesses of a password through this route.
    internal const int MaxEmailChangesPerHour = 5;
    private const double EmailChangeRefillPerSecond = MaxEmailChangesPerHour / 3600.0;

    private readonly IUserRepository _userRepository;
    private readonly IEmailChangeRequestRepository _emailChangeRequests;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IRateLimitService _rateLimitService;
    private readonly IEmailService _emailService;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<UpdateUserProfileCommandHandler> _logger;

    public UpdateUserProfileCommandHandler(
        IUserRepository userRepository,
        IEmailChangeRequestRepository emailChangeRequests,
        IUnitOfWork unitOfWork,
        IRateLimitService rateLimitService,
        IEmailService emailService,
        TimeProvider timeProvider,
        ILogger<UpdateUserProfileCommandHandler> logger)
    {
        _userRepository = userRepository ?? throw new ArgumentNullException(nameof(userRepository));
        _emailChangeRequests = emailChangeRequests ?? throw new ArgumentNullException(nameof(emailChangeRequests));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _rateLimitService = rateLimitService ?? throw new ArgumentNullException(nameof(rateLimitService));
        _emailService = emailService ?? throw new ArgumentNullException(nameof(emailService));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<UpdateUserProfileResult> Handle(UpdateUserProfileCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        // Retrieve user
        var user = await _userRepository.GetByIdAsync(command.UserId, cancellationToken).ConfigureAwait(false);
        if (user == null)
        {
            throw new DomainException("User not found");
        }

        // Update display name if provided
        if (!string.IsNullOrWhiteSpace(command.DisplayName))
        {
            var trimmedDisplayName = command.DisplayName!.Trim();
            // #5333: no name with an «@», which shows an address to other users. UpdateUserProfileCommandValidator
            // refuses it too since #5310 turned on the validators of the commands without a response; this stays for a
            // sender whose pipeline has no ValidationBehavior.
            if (!DisplayNameWithoutAddress.Holds(trimmedDisplayName))
            {
                throw new ValidationException(nameof(command.DisplayName), DisplayNameWithoutAddress.Message);
            }

            if (!string.IsNullOrWhiteSpace(trimmedDisplayName))
            {
                user.UpdateDisplayName(trimmedDisplayName);
            }
        }

        // #5449: a new address starts a change; the same address again (in any case) changes nothing and asks nothing.
        PendingEmailChange? change = null;
        if (!string.IsNullOrWhiteSpace(command.Email))
        {
            var newEmail = new Email(command.Email!.Trim());
            if (newEmail != user.Email)
            {
                change = await StartEmailChangeAsync(user, newEmail, command.CurrentPassword, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        // Update avatar URL if provided
        if (!string.IsNullOrWhiteSpace(command.AvatarUrl))
        {
            user.UpdateAvatarUrl(command.AvatarUrl!.Trim());
        }

        // Update bio if provided
        if (!string.IsNullOrWhiteSpace(command.Bio))
        {
            user.UpdateBio(command.Bio!.Trim());
        }

        // Persist updates, and the change request with them
        await _userRepository.UpdateAsync(user, cancellationToken).ConfigureAwait(false);
        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // After the commit, so that every link that goes out points at a stored request.
        if (change is not null)
        {
            await SendEmailChangeMailsAsync(user, change).ConfigureAwait(false);
        }

        return new UpdateUserProfileResult(EmailChangePending: change is not null);
    }

    private async Task<PendingEmailChange> StartEmailChangeAsync(
        User user,
        Email newEmail,
        string? currentPassword,
        CancellationToken cancellationToken)
    {
        var limit = await _rateLimitService.CheckRateLimitAsync(
            $"email_change:{user.Id}",
            MaxEmailChangesPerHour,
            EmailChangeRefillPerSecond,
            cancellationToken).ConfigureAwait(false);
        if (!limit.Allowed)
        {
            _logger.LogWarning(
                "Email change rate limit exceeded for user {UserId}, retry after {RetryAfter}s",
                user.Id,
                limit.RetryAfterSeconds);
            throw new TooManyRequestsException(
                EmailChangeErrorCodes.RateLimited,
                $"Too many email change requests. Try again in {limit.RetryAfterSeconds} seconds.");
        }

        // An account made with OAuth alone has no password to ask for: the confirmation from the new address is the
        // only proof, as the contract of #5449 says.
        if (user.PasswordHash is not null)
        {
            if (string.IsNullOrEmpty(currentPassword))
            {
                throw new HttpException(
                    StatusCodes.Status400BadRequest,
                    EmailChangeErrorCodes.CurrentPasswordRequired,
                    "The current password is required to change the email address");
            }

            if (!user.VerifyPassword(currentPassword))
            {
                throw new HttpException(
                    StatusCodes.Status400BadRequest,
                    EmailChangeErrorCodes.CurrentPasswordIncorrect,
                    "The current password is incorrect");
            }
        }

        // The same work whether the address is free or taken, but for the confirmation mail: the answer, and as far as
        // reasonable its time, must not tell them apart.
        var newAddressIsFree = !await _userRepository.ExistsByEmailAsync(newEmail, cancellationToken).ConfigureAwait(false);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var open = await _emailChangeRequests.GetOpenByUserIdAsync(user.Id, cancellationToken).ConfigureAwait(false);
        foreach (var earlier in open)
        {
            // Only the last link works.
            earlier.Supersede(now);
            await _emailChangeRequests.UpdateAsync(earlier, cancellationToken).ConfigureAwait(false);
        }

        var confirmToken = EmailChangeTokens.NewToken();
        var cancelToken = EmailChangeTokens.NewToken();
        var request = EmailChangeRequest.Create(
            user.Id,
            user.Email.Value,
            newEmail.Value,
            EmailChangeTokens.Hash(confirmToken),
            EmailChangeTokens.Hash(cancelToken),
            now);
        await _emailChangeRequests.AddAsync(request, cancellationToken).ConfigureAwait(false);

        return new PendingEmailChange(newEmail.Value, newAddressIsFree, confirmToken, cancelToken);
    }

    /// <summary>
    /// The notice to the address the account is on, always; the confirmation to the new address, only if it is free.
    /// A failed send is logged and not raised: the change is stored, and the answer must stay the same.
    /// </summary>
    private async Task SendEmailChangeMailsAsync(User user, PendingEmailChange change)
    {
        // The request is committed: a client that goes away must not leave the notice unsent.
        var sends = new List<Task>(2)
        {
            SendQuietlyAsync(
                "notice",
                user.Id,
                () => _emailService.SendEmailChangeNoticeEmailAsync(
                    user.Email.Value, user.DisplayName, change.NewEmail, change.CancelToken, user.Language, CancellationToken.None)),
        };

        if (change.NewAddressIsFree)
        {
            sends.Add(SendQuietlyAsync(
                "confirmation",
                user.Id,
                () => _emailService.SendEmailChangeConfirmationEmailAsync(
                    change.NewEmail, user.DisplayName, change.ConfirmToken, user.Language, CancellationToken.None)));
        }
        else
        {
            _logger.LogInformation(
                "Email change for user {UserId} asks for {NewEmail}, which another account uses: no confirmation sent",
                user.Id,
                DataMasking.MaskEmail(change.NewEmail));
        }

        await Task.WhenAll(sends).ConfigureAwait(false);
    }

    private async Task SendQuietlyAsync(string mail, Guid userId, Func<Task> send)
    {
        try
        {
            await send().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Do not catch general exception types
        // The mail transport can fail in any way; the change is stored and the user can ask again.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogError(ex, "Failed to send the email change {Mail} for user {UserId}", mail, userId);
        }
    }

    private sealed record PendingEmailChange(string NewEmail, bool NewAddressIsFree, string ConfirmToken, string CancelToken);
}
