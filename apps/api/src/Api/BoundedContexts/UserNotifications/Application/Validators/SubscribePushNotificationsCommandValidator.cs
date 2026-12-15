using Api.BoundedContexts.UserNotifications.Application.Commands;
using Api.SharedKernel.Infrastructure.Http;
using FluentValidation;

namespace Api.BoundedContexts.UserNotifications.Application.Validators;

/// <summary>
/// Validates push subscription data.
/// Issue #4416: Push notifications via Service Worker.
/// </summary>
/// <remarks>
/// #5384: the endpoint is where the server will POST the notification, so it must be an https URL of a browser push
/// service (<see cref="WebPushEndpointPolicy"/>), not any absolute URL: otherwise a user could point the server at an
/// internal host. The send checks it again, for the subscriptions stored before the rule.
/// </remarks>
internal class SubscribePushNotificationsCommandValidator : AbstractValidator<SubscribePushNotificationsCommand>
{
    public const string EndpointMessage = "Endpoint must be an https URL of a browser push service";

    public SubscribePushNotificationsCommandValidator()
    {
        RuleFor(x => x.UserId).NotEmpty();
        RuleFor(x => x.Endpoint)
            .NotEmpty()
            .MaximumLength(2048)
            .Must(WebPushEndpointPolicy.IsAllowed)
            .WithMessage(EndpointMessage);
        RuleFor(x => x.P256dhKey).NotEmpty().MaximumLength(512);
        RuleFor(x => x.AuthKey).NotEmpty().MaximumLength(512);
    }
}
