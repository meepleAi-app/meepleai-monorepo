using Api.Observability;

namespace Api.SharedKernel.Infrastructure.Http;

/// <summary>
/// #5384 — the rule a push subscription's endpoint must meet: an <c>https</c> URL on the default port, without user
/// information, whose host is one of the browser push services (<see cref="EgressAllowLists.WebPush"/>). The endpoint
/// arrives in the body of <c>POST /notifications/push/subscribe</c>, and the server later POSTs the notification to
/// it: without this rule a user could make the server send a request to an internal host.
/// </summary>
/// <remarks>
/// It runs twice: in <c>SubscribePushNotificationsCommandValidator</c>, so a refused endpoint is never stored, and in
/// <c>PushNotificationService</c> before each send, for the subscriptions stored before the rule. The <c>WebPush</c>
/// client's connect-pin applies the same list again at connect, and adds what a URL cannot show: the address the host
/// resolves to. The parse is the one WebPush uses to build its request (<see cref="Uri"/>), so the rule and the send
/// read the same host. Pure: no metrics, no log; the caller records a refusal at send time.
/// </remarks>
internal static class WebPushEndpointPolicy
{
    /// <summary>Whether <paramref name="endpoint"/> is a push service endpoint the server may send to.</summary>
    public static bool IsAllowed(string? endpoint) => Refusal(endpoint) is null;

    /// <summary>
    /// Why <paramref name="endpoint"/> is refused, as a <see cref="MeepleAiMetrics.EgressBlockReasons"/> constant; null
    /// when it is allowed.
    /// </summary>
    public static string? Refusal(string? endpoint)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return MeepleAiMetrics.EgressBlockReasons.Scheme;
        }

        if (!uri.IsDefaultPort)
        {
            return MeepleAiMetrics.EgressBlockReasons.Port;
        }

        return uri.UserInfo.Length == 0 && HostSuffixMatcher.Matches(uri.IdnHost, EgressAllowLists.WebPush)
            ? null
            : MeepleAiMetrics.EgressBlockReasons.HostNotAllowed;
    }
}
