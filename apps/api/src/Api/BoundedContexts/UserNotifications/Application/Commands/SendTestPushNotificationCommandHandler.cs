using Api.BoundedContexts.UserNotifications.Application.Commands;
using Api.BoundedContexts.UserNotifications.Application.Constants;
using Api.BoundedContexts.UserNotifications.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.Services;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Infrastructure.Persistence;

namespace Api.BoundedContexts.UserNotifications.Application.Commands;

/// <summary>
/// Sends a test push notification to verify the user's subscription works.
/// Issue #4416: Push notification testing.
/// </summary>
/// <remarks>
/// #5384: a subscription stored before the endpoint rule may point outside the browser push services. The service
/// refuses it before any request (<see cref="PushEndpointNotAllowedException"/>); here the subscription is cleared, as
/// an unsubscribe does, and the answer is a 409 with <see cref="SubscriptionRefusedCode"/>, which the client can tell
/// apart from the 409 of a user with no subscription.
/// </remarks>
internal class SendTestPushNotificationCommandHandler : ICommandHandler<SendTestPushNotificationCommand>
{
    /// <summary>The 409's code when the stored subscription was refused and cleared.</summary>
    public const string SubscriptionRefusedCode = "push_subscription_refused";

    private readonly INotificationPreferencesRepository _repository;
    private readonly IPushNotificationService _pushService;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<SendTestPushNotificationCommandHandler> _logger;

    public SendTestPushNotificationCommandHandler(
        INotificationPreferencesRepository repository,
        IPushNotificationService pushService,
        IUnitOfWork unitOfWork,
        ILogger<SendTestPushNotificationCommandHandler> logger)
    {
        _repository = repository;
        _pushService = pushService;
        _unitOfWork = unitOfWork;
        _logger = logger;
    }

    public async Task Handle(SendTestPushNotificationCommand command, CancellationToken cancellationToken)
    {
        var prefs = await _repository.GetByUserIdAsync(command.UserId, cancellationToken).ConfigureAwait(false);

        if (prefs is null || !prefs.HasPushSubscription)
        {
            _logger.LogWarning("Test push requested but no subscription found for user {UserId}", command.UserId);
            throw new ConflictException("No push subscription found. Please enable push notifications first.");
        }

        try
        {
            await _pushService.SendPushNotificationAsync(
                prefs.PushEndpoint!,
                prefs.PushP256dhKey!,
                prefs.PushAuthKey!,
                "Test Notification",
                "Push notifications are working correctly!",
                NotificationRoutes.SettingsNotifications,
                cancellationToken).ConfigureAwait(false);
        }
        catch (PushEndpointNotAllowedException ex)
        {
            prefs.ClearPushSubscription();
            await _repository.UpdateAsync(prefs, cancellationToken).ConfigureAwait(false);
            await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            _logger.LogWarning(
                ex,
                "Push subscription of user {UserId} refused at send time and cleared: not a browser push service endpoint",
                command.UserId);
            throw new ConflictException(
                SubscriptionRefusedCode,
                "Your push subscription is no longer accepted. Please enable push notifications again.",
                ex);
        }

        _logger.LogInformation("Test push notification sent to user {UserId}", command.UserId);
    }
}
