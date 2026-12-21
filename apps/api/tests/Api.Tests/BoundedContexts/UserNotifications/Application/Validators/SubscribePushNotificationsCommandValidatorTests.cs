using Api.BoundedContexts.UserNotifications.Application.Commands;
using Api.BoundedContexts.UserNotifications.Application.Validators;
using Api.Observability;
using Api.SharedKernel.Infrastructure.Http;
using Api.Tests.Constants;
using FluentAssertions;
using FluentValidation.TestHelper;
using Xunit;

namespace Api.Tests.BoundedContexts.UserNotifications.Application.Validators;

/// <summary>
/// #5384 — the endpoint of a push subscription is where the server POSTs the notification, so it must be an https
/// URL of a browser push service (<see cref="WebPushEndpointPolicy"/>, <see cref="EgressAllowLists.WebPush"/>). Before,
/// any absolute URL was stored, and <c>POST /notifications/push/test</c> made the server send a request to it.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "UserNotifications")]
[Trait("Issue", "5384")]
public sealed class SubscribePushNotificationsCommandValidatorTests
{
    /// <summary>
    /// One endpoint per push service, with the host and path its browsers hand out (<c>PushSubscription.endpoint</c>).
    /// Each list entry needs one: see <see cref="EveryAllowListEntry_HasARealEndpointSample_AndEverySampleAnEntry"/>.
    /// </summary>
    /// <remarks>
    /// The token is a readable placeholder: the rule reads scheme, port and host, and an invented token with the entropy
    /// of a real one is reported by GitGuardian as a secret (PR #5390).
    /// </remarks>
    private static readonly string[] AcceptedSamples =
    [
        // Chrome, Edge, Opera, Brave, Samsung Internet: Firebase Cloud Messaging, legacy and Web Push paths.
        "https://fcm.googleapis.com/fcm/send/sample-fcm-token",
        "https://fcm.googleapis.com/wp/sample-fcm-token",
        // Firefox: Mozilla autopush.
        "https://updates.push.services.mozilla.com/wpush/v2/sample-autopush-token",
        // Windows: WNS, on a regional sub-domain.
        "https://wns2-par02p.notify.windows.com/w/?token=sample-wns-token",
        // Safari: Apple Push Notification service for the web.
        "https://web.push.apple.com/sample-apns-token",
    ];

    private readonly SubscribePushNotificationsCommandValidator _validator = new();

    public static TheoryData<string> Accepted => new(AcceptedSamples);

    [Theory]
    [MemberData(nameof(Accepted))]
    public void ARealPushServiceEndpoint_IsAccepted(string endpoint)
    {
        _validator.TestValidate(Subscribe(endpoint)).ShouldNotHaveAnyValidationErrors();
    }

    [Theory]
    // Internal hosts: what #5384 is about.
    [InlineData("http://redis:6379/")]
    [InlineData("https://redis/")]
    [InlineData("https://localhost/")]
    [InlineData("https://10.0.0.5/x")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    [InlineData("https://[::1]/")]
    // A push service's name, but not its scheme, port or host.
    [InlineData("http://fcm.googleapis.com/fcm/send/x")]
    [InlineData("https://fcm.googleapis.com:8443/fcm/send/x")]
    [InlineData("https://fcm.googleapis.com@evil.example/")]
    [InlineData("https://u:p@fcm.googleapis.com/wp/x")]
    [InlineData("https://fcm.googleapis.com.evil.example/")]
    [InlineData("https://evilfcm.googleapis.com/")]
    [InlineData("https://storage.googleapis.com/bucket/object")]
    [InlineData("https://notify.windows.com.evil.example/")]
    // The parent zone of each entry: a push service's neighbours are not push services.
    [InlineData("https://www.apple.com/")]
    [InlineData("https://login.windows.com/")]
    [InlineData("https://services.mozilla.com/")]
    [InlineData("https://www.googleapis.com/")]
    [InlineData("https://push.example.com/endpoint")]
    // Not an https URL at all.
    [InlineData("ftp://fcm.googleapis.com/x")]
    [InlineData("not a url")]
    public void AnEndpointOutsideTheBrowserPushServices_IsRefused(string endpoint)
    {
        _validator.TestValidate(Subscribe(endpoint))
            .ShouldHaveValidationErrorFor(x => x.Endpoint)
            .WithErrorMessage(SubscribePushNotificationsCommandValidator.EndpointMessage);
    }

    [Fact]
    public void EveryAllowListEntry_HasARealEndpointSample_AndEverySampleAnEntry()
    {
        var hosts = AcceptedSamples.Select(sample => new Uri(sample).IdnHost).ToList();

        EgressAllowLists.WebPush
            .Where(entry => !hosts.Any(host => HostSuffixMatcher.Matches(host, [entry])))
            .Should().BeEmpty("a push service in the list says what its endpoints look like, with a sample above");
        hosts
            .Where(host => !HostSuffixMatcher.Matches(host, EgressAllowLists.WebPush))
            .Should().BeEmpty("a sample stands for an entry of the list");
    }

    [Fact]
    public void TheListIsTheFourPushServices_AndAChangeIsDeliberate()
    {
        // Widening an entry to its parent zone (push.apple.com to apple.com) keeps every sample matched: only the exact
        // list notices. Changing it is a security decision: change it here, with a sample and a refused neighbour.
        EgressAllowLists.WebPush.Should().BeEquivalentTo(
            "fcm.googleapis.com", "updates.push.services.mozilla.com", "notify.windows.com", "push.apple.com");
    }

    [Theory]
    [InlineData("http://fcm.googleapis.com/x", MeepleAiMetrics.EgressBlockReasons.Scheme)]
    [InlineData("not a url", MeepleAiMetrics.EgressBlockReasons.Scheme)]
    [InlineData("https://fcm.googleapis.com:8443/x", MeepleAiMetrics.EgressBlockReasons.Port)]
    [InlineData("https://u:p@fcm.googleapis.com/x", MeepleAiMetrics.EgressBlockReasons.HostNotAllowed)]
    [InlineData("https://redis/", MeepleAiMetrics.EgressBlockReasons.HostNotAllowed)]
    [InlineData("https://fcm.googleapis.com/wp/x", null)]
    public void TheRefusal_NamesItsReason_ForTheEgressCounter(string endpoint, string? reason)
    {
        // A refusal at send time is counted with its reason: host_not_allowed alone is the warning that a push
        // service moved, so a scheme or port refusal must not inflate it.
        WebPushEndpointPolicy.Refusal(endpoint).Should().Be(reason);
    }

    private static SubscribePushNotificationsCommand Subscribe(string endpoint) =>
        new(Guid.NewGuid(), endpoint, "sample-p256dh-key", "sample-auth-key");
}
