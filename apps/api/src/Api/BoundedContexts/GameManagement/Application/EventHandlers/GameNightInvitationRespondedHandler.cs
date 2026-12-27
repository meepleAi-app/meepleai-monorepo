using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.BoundedContexts.GameManagement.Application.Queries.GameNights;
using Api.BoundedContexts.GameManagement.Application.Services;
using Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent;
using Api.BoundedContexts.GameManagement.Domain.Events;
using Api.SharedKernel.Services;
using MediatR;
using Microsoft.Extensions.Caching.Hybrid;

namespace Api.BoundedContexts.GameManagement.Application.EventHandlers;

/// <summary>
/// Subscribes to <see cref="GameNightInvitationRespondedEvent"/> and performs
/// the post-RSVP fan-out:
/// <list type="number">
///   <item>Invalidate the <c>game-night-invitation:{token}</c> cache tag so
///         the next read of the public surface returns the fresh
///         <c>AlreadyRespondedAs</c>/<c>RespondedAt</c> projection.</item>
///   <item>Send the RSVP confirmation email to the responding guest
///         (D1 a — see spec §5).</item>
/// </list>
/// Issue #607 (Wave A.5a): GameNight token-based RSVP backend extension.
/// </summary>
/// <remarks>
/// <para>
/// Pitfall #2620 — injects raw <see cref="HybridCache"/> (NOT the
/// <c>IHybridCacheService</c> wrapper) so we share the native tag index used
/// by <see cref="GetGameNightInvitationByTokenQueryHandler"/> as producer.
/// </para>
/// <para>
/// Multi-instance deployment caveat: <c>RemoveByTagAsync</c> evicts the L2
/// distributed entry but only the L1 of this process — same caveat documented
/// in legacy <c>VectorDocumentIndexedForKbFlagHandler</c>.
/// </para>
/// </remarks>
internal sealed class GameNightInvitationRespondedHandler
    : INotificationHandler<GameNightInvitationRespondedEvent>
{
    private readonly IGameNightInvitationRepository _invitationRepository;
    private readonly IGameNightEventRepository _gameNightRepository;
    private readonly IUserRepository _userRepository;
    private readonly IGameNightEmailService _emailService;
    private readonly IGameNightGuestEmailOptOutRepository _optOutRepository;
    private readonly IPublicBaseUrlProvider _publicBaseUrl;
    private readonly HybridCache _cache;
    private readonly ILogger<GameNightInvitationRespondedHandler> _logger;

    public GameNightInvitationRespondedHandler(
        IGameNightInvitationRepository invitationRepository,
        IGameNightEventRepository gameNightRepository,
        IUserRepository userRepository,
        IGameNightEmailService emailService,
        IGameNightGuestEmailOptOutRepository optOutRepository,
        IPublicBaseUrlProvider publicBaseUrl,
        HybridCache cache,
        ILogger<GameNightInvitationRespondedHandler> logger)
    {
        _invitationRepository = invitationRepository ?? throw new ArgumentNullException(nameof(invitationRepository));
        _gameNightRepository = gameNightRepository ?? throw new ArgumentNullException(nameof(gameNightRepository));
        _userRepository = userRepository ?? throw new ArgumentNullException(nameof(userRepository));
        _emailService = emailService ?? throw new ArgumentNullException(nameof(emailService));
        _optOutRepository = optOutRepository ?? throw new ArgumentNullException(nameof(optOutRepository));
        _publicBaseUrl = publicBaseUrl ?? throw new ArgumentNullException(nameof(publicBaseUrl));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task Handle(
        GameNightInvitationRespondedEvent notification,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        // Step 1 — cache invalidation (idempotent / cheap).
        var cacheTag = GetGameNightInvitationByTokenQueryHandler.CacheTagPrefix + notification.Token;
        await _cache.RemoveByTagAsync(cacheTag, cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Invalidated cache tag {CacheTag} after invitation {InvitationId} responded as {Status}",
            cacheTag,
            notification.GameNightInvitationId,
            notification.Status);

        // Step 2 — confirmation email (only when the responder said yes; declined
        // guests don't need a confirmation, matching existing user-RSVP behavior).
        if (notification.Status != Domain.Enums.GameNightInvitationStatus.Accepted)
        {
            return;
        }

        var invitation = await _invitationRepository
            .GetByIdAsync(notification.GameNightInvitationId, cancellationToken)
            .ConfigureAwait(false);

        if (invitation is null)
        {
            _logger.LogWarning(
                "Invitation {InvitationId} disappeared between event raise and handler — skipping confirmation email",
                notification.GameNightInvitationId);
            return;
        }

        // #4721: the organizer can withdraw an accepted invitation, and this event reaches the handler through
        // the outbox, seconds after the answer. A guest who has been taken off the night in between must not
        // be written "You're in". It also leaves the row alone: the write below rewrites the whole invitation,
        // and would put back the status the withdrawal just changed.
        if (invitation.Status != Domain.Enums.GameNightInvitationStatus.Accepted)
        {
            _logger.LogInformation(
                "Skipping RSVP confirmation email for invitation {InvitationId}: it is {Status} now, no longer accepted",
                invitation.Id, invitation.Status);
            return;
        }

        // Issue #1940 / iso-1 Fix 4: skip if the confirmation email was already sent for this
        // invitation. Guards against duplicate confirmation emails on a retried/rolled-back event
        // (SMTP has no remote dedup; the guest would otherwise receive the same confirmation twice).
        if (invitation.RsvpConfirmationSentAt is not null)
        {
            _logger.LogDebug(
                "Skipping RSVP confirmation email for invitation {InvitationId}: already sent at {SentAt} (iso-1)",
                invitation.Id, invitation.RsvpConfirmationSentAt.Value);
            return;
        }

        // #4846: an address that asked to stop hearing about game nights gets no mail, and this one included. The
        // RSVP token is held by the organizer too and /respond is anonymous, so an «accept» is not proof that the
        // address's owner made a gesture: without this check, whoever invites an opted-out address and accepts for
        // it makes it receive a mail with the night's free-text title and location in it. Not marked: the mark says
        // «written to».
        if (await _optOutRepository.ExistsAsync(invitation.Email, cancellationToken).ConfigureAwait(false))
        {
            _logger.LogInformation(
                "Skipping RSVP confirmation email for invitation {InvitationId}: its address asked to stop game night emails",
                invitation.Id);
            return;
        }

        // A row written by an instance that predates the column has no key, so no opt-out link to put in the mail.
        // Failing would send the event back through the outbox to fail the same way; the confirmation is skipped,
        // loudly, and not marked.
        if (invitation.UnsubscribeKey is not { } unsubscribeKey)
        {
            _logger.LogWarning(
                "Skipping RSVP confirmation email for invitation {InvitationId}: it has no unsubscribe key",
                invitation.Id);
            return;
        }

        var gameNight = await _gameNightRepository
            .GetByIdAsync(invitation.GameNightId, cancellationToken)
            .ConfigureAwait(false);

        if (gameNight is null)
        {
            _logger.LogWarning(
                "GameNight {GameNightId} not found for confirmation email of invitation {InvitationId}",
                invitation.GameNightId,
                invitation.Id);
            return;
        }

        // #4856: the answer is refused once the night is cancelled, but this event reaches the handler seconds after
        // it. A guest who accepted just before the cancellation must not be written «you're in» for a night that is
        // off: the cancellation email is the one that tells them. Not marked: the mark says «written to».
        if (gameNight.Status == Domain.Enums.GameNightStatus.Cancelled)
        {
            _logger.LogInformation(
                "Skipping RSVP confirmation email for invitation {InvitationId}: game night {GameNightId} was cancelled",
                invitation.Id, gameNight.Id);
            return;
        }

        // #4754: same language and zone as the invitation the guest answered — the organizer's. (The footer used
        // to carry an unsubscribe link built without the site's base URL, so it was relative and pointed
        // at no page; since #4846 it carries the one-tap opt-out, built on the public address.)
        // #5515: a night without an organizer (a deleted account): the email goes out in the default language.
        var organizer = gameNight.OrganizerId is { } organizerId
            ? await _userRepository.GetByIdAsync(organizerId, cancellationToken).ConfigureAwait(false)
            : null;

        await _emailService.SendGameNightRsvpConfirmationEmailAsync(
            toEmail: invitation.Email,
            title: gameNight.Title,
            scheduledAt: gameNight.ScheduledAt,
            location: gameNight.Location,
            unsubscribeUrl: GameNightGuestLinks.Unsubscribe(_publicBaseUrl.GetBaseUrl(), unsubscribeKey),
            locale: new GameNightEmailLocale(organizer?.Language, gameNight.TimeZoneId),
            ct: cancellationToken).ConfigureAwait(false);

        // Mark the confirmation as sent so a retried event short-circuits above. Only the mark is written (#4744):
        // `invitation` is a copy read before the email, and rewriting it whole would undo a withdrawal that arrived
        // while the email went out (#4721).
        await _invitationRepository
            .MarkRsvpConfirmationSentAsync(invitation.Id, DateTimeOffset.UtcNow, cancellationToken)
            .ConfigureAwait(false);
    }
}
