using System.Text.Json;
using Api.Observability;
using Api.SharedKernel.Infrastructure.Http;
using WebPush;

namespace Api.Services;

/// <summary>
/// Web Push notification service using VAPID authentication.
/// Issue #4416: Push notifications via Service Worker.
/// </summary>
/// <remarks>
/// #5384: the endpoint comes from the user, so the send goes out only to a browser push service. Two guards, one list
/// (<see cref="EgressAllowLists.WebPush"/>):
/// <list type="bullet">
///   <item><see cref="WebPushEndpointPolicy"/> before anything else, VAPID keys or not: a refused endpoint throws
///   <see cref="PushEndpointNotAllowedException"/>, outside the catch-all below, and no request is made;</item>
///   <item>the <see cref="HttpClientName"/> client, registered with the SSRF connect-pin and no redirects: an allowed
///   name that resolves to an internal address fails at connect.</item>
/// </list>
/// The client is the factory's, so <see cref="WebPushClient"/> does not dispose it.
/// </remarks>
internal sealed class PushNotificationService : IPushNotificationService, IDisposable
{
    /// <summary>The named <see cref="HttpClient"/> with the SSRF pin (<c>UserNotificationsServiceExtensions</c>).</summary>
    public const string HttpClientName = "WebPush";

    private readonly ILogger<PushNotificationService> _logger;
    private readonly WebPushClient _pushClient;
    private readonly VapidDetails? _vapidDetails;

    public PushNotificationService(
        IHttpClientFactory httpClientFactory,
        IConfiguration configuration,
        ILogger<PushNotificationService> logger)
    {
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        _logger = logger;
        _pushClient = new WebPushClient(httpClientFactory.CreateClient(HttpClientName));

        var publicKey = configuration["Push:VapidPublicKey"];
        var privateKey = configuration["Push:VapidPrivateKey"];
        var subject = configuration["Push:VapidSubject"] ?? "mailto:admin@meepleai.dev";

        if (!string.IsNullOrEmpty(publicKey) && !string.IsNullOrEmpty(privateKey))
        {
            _vapidDetails = new VapidDetails(subject, publicKey, privateKey);
            _logger.LogInformation("Push notification service initialized with VAPID keys");
        }
        else
        {
            _logger.LogWarning("Push notification service initialized without VAPID keys - push notifications will not be sent");
        }
    }

    public async Task SendPushNotificationAsync(
        string endpoint,
        string p256dhKey,
        string authKey,
        string title,
        string body,
        string? url = null,
        CancellationToken ct = default)
    {
        var refusal = WebPushEndpointPolicy.Refusal(endpoint);
        if (refusal is not null)
        {
            MeepleAiMetrics.RecordEgressBlocked(MeepleAiMetrics.EgressSinks.WebPush, refusal);
            _logger.LogWarning(
                "Push notification not sent: the stored endpoint is not a browser push service endpoint ({Reason})",
                refusal);
            throw new PushEndpointNotAllowedException();
        }

        if (_vapidDetails == null)
        {
            _logger.LogWarning("Cannot send push notification: VAPID keys not configured");
            return;
        }

        var subscription = new PushSubscription(endpoint, p256dhKey, authKey);

        var payload = JsonSerializer.Serialize(new
        {
            title,
            body,
            url = url ?? "/"
        });

        try
        {
            await _pushClient.SendNotificationAsync(subscription, payload, _vapidDetails, ct).ConfigureAwait(false);
            _logger.LogInformation("Push notification sent to endpoint {Endpoint}", endpoint[..Math.Min(50, endpoint.Length)]);
        }
        catch (WebPushException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Gone)
        {
            _logger.LogWarning(ex, "Push subscription expired (410 Gone) for endpoint {Endpoint}", endpoint[..Math.Min(50, endpoint.Length)]);
            throw;
        }
#pragma warning disable CA1031
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send push notification to endpoint {Endpoint}", endpoint[..Math.Min(50, endpoint.Length)]);
        }
#pragma warning restore CA1031
    }

    public void Dispose()
    {
        _pushClient.Dispose();
    }
}
