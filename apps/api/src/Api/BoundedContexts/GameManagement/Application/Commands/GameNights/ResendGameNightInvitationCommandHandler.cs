using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.BoundedContexts.GameManagement.Application.Services;
using Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Services;
using Microsoft.Extensions.Configuration;

namespace Api.BoundedContexts.GameManagement.Application.Commands.GameNights;

/// <summary>
/// Sends a pending invitation by email again (#4706), with the same token, so the link the guest may already hold
/// keeps working.
/// </summary>
/// <remarks>
/// <para>
/// The address belongs to someone who has no account and did not ask for these emails: an organizer, or a script in
/// their name, must not be able to write to it over and over. An invitation is therefore sent again at most once per
/// <see cref="ResendInterval"/>, counted from its creation or from its last resend. The decision is a single
/// conditional update (<see cref="IGameNightInvitationRepository.TryClaimResendAsync"/>), taken before the email goes
/// out: two requests at once cannot both pass it.
/// </para>
/// <para>
/// An address that asked to stop (#4846) gets no email, but the claim is taken and the answer is the same as for
/// anyone, a resend refused within the interval included: the organizer cannot tell who opted out.
/// </para>
/// <para>
/// A pending invitation past its expiry cannot be answered (<see cref="GameNightInvitation.Accept"/>), so the claim
/// also moves the expiry to at least the configured length from now: otherwise the guest would receive a link that
/// says the invitation has expired. When the email cannot be sent, the claim is given back, so the organizer can try
/// again at once instead of waiting for an email that never left.
/// </para>
/// </remarks>
internal sealed class ResendGameNightInvitationCommandHandler : ICommandHandler<ResendGameNightInvitationCommand>
{
    /// <summary>The shortest time between two sends of the same invitation.</summary>
    internal static readonly TimeSpan ResendInterval = TimeSpan.FromHours(1);

    private const string ExpiryDaysConfigKey = "GameNight:InvitationExpiryDays";
    private const int DefaultExpiryDays = 14;

    private readonly IGameNightInvitationRepository _invitations;
    private readonly IGameNightEventRepository _gameNights;
    private readonly GameNightInvitationEmailSender _sender;
    private readonly IPublicBaseUrlProvider _publicBaseUrl;
    private readonly IConfiguration _configuration;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ResendGameNightInvitationCommandHandler> _logger;

    public ResendGameNightInvitationCommandHandler(
        IGameNightInvitationRepository invitations,
        IGameNightEventRepository gameNights,
        IUserRepository userRepository,
        IGameCoreDataProvider gameCoreData,
        IGameNightEmailService emailService,
        IGameNightGuestEmailOptOutRepository optOutRepository,
        IPublicBaseUrlProvider publicBaseUrl,
        IConfiguration configuration,
        TimeProvider timeProvider,
        ILogger<ResendGameNightInvitationCommandHandler> logger)
    {
        _invitations = invitations ?? throw new ArgumentNullException(nameof(invitations));
        _gameNights = gameNights ?? throw new ArgumentNullException(nameof(gameNights));
        _sender = new GameNightInvitationEmailSender(userRepository, gameCoreData, emailService, optOutRepository);
        _publicBaseUrl = publicBaseUrl ?? throw new ArgumentNullException(nameof(publicBaseUrl));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task Handle(ResendGameNightInvitationCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var gameNight = await _gameNights.GetByIdAsync(command.GameNightId, cancellationToken).ConfigureAwait(false)
            ?? throw new NotFoundException("GameNightEvent", command.GameNightId.ToString());

        if (gameNight.OrganizerId != command.OrganizerUserId)
        {
            throw new AccessDeniedException("Only the organizer can send an invitation again.");
        }

        // An invitation of another night is "not found" here, not "forbidden": the organizer owns this night, and must
        // not learn whether an id belongs to someone else's.
        var invitation = await _invitations.GetByIdAsync(command.InvitationId, cancellationToken).ConfigureAwait(false);
        if (invitation is null || invitation.GameNightId != command.GameNightId)
        {
            throw new NotFoundException("GameNightInvitation", command.InvitationId.ToString());
        }

        var utcNow = _timeProvider.GetUtcNow();

        // A night that is not published, or that has already begun, has nothing left to invite to.
        if (gameNight.Status != GameNightStatus.Published || gameNight.ScheduledAt <= utcNow)
        {
            throw new ConflictException("The invitations of a night that is not open any more cannot be sent again.");
        }

        // Whether the invitation is still pending is decided by the claim below, on the row as it is then: a check here
        // would only repeat it on a read that may already be stale.

        // #4774: the link is written from the public address; with none configured the call fails here, before the
        // claim, not after a claim that no email will ever use.
        var baseUrl = _publicBaseUrl.GetBaseUrl();
        var expiryDays = _configuration.GetValue<int?>(ExpiryDaysConfigKey) ?? DefaultExpiryDays;

        var claimed = await _invitations.TryClaimResendAsync(
                invitation.Id,
                sentAt: utcNow,
                lastSentNoLaterThan: utcNow - ResendInterval,
                expiresAtLeastAt: utcNow.AddDays(expiryDays),
                cancellationToken)
            .ConfigureAwait(false);

        if (!claimed)
        {
            // Either sent less than an interval ago, or not pending: answered, declined or withdrawn, before the request
            // or since the read above. A fresh read tells them apart (the context does not track by default, so this is
            // the row as it is now).
            var current = await _invitations.GetByIdAsync(invitation.Id, cancellationToken).ConfigureAwait(false);
            if (current is null || current.Status != GameNightInvitationStatus.Pending)
            {
                throw new ConflictException("The invitation is not pending any more and cannot be sent again.");
            }

            throw new TooManyRequestsException(
                "invitation_resent_recently",
                $"This invitation was sent less than {ResendInterval.TotalMinutes:0} minutes ago.");
        }

        try
        {
            // The claim is taken: from here the send belongs to the server, not to the request. A request aborted
            // mid-send must neither stop an email already on its way nor give the claim back, or aborting requests on
            // purpose would get around the interval.
            await _sender.SendAsync(gameNight, invitation, baseUrl, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await ReleaseClaimAsync(invitation, utcNow).ConfigureAwait(false);
            throw;
        }
    }

    private async Task ReleaseClaimAsync(GameNightInvitation invitation, DateTimeOffset claimedAt)
    {
        try
        {
            // Not the request's token: the request may be what was cancelled, and the claim still has to go back.
            await _invitations.ReleaseResendClaimAsync(
                    invitation.Id, claimedAt, invitation.LastResentAt, invitation.ExpiresAt, CancellationToken.None)
                .ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Best effort: the failure being reported is the email's, not this one
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Could not give back the resend claim of invitation {InvitationId}; it can be sent again after the interval",
                invitation.Id);
        }
#pragma warning restore CA1031
    }
}
