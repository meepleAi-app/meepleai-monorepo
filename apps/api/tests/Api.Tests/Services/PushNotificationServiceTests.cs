using System.Net;
using Api.Services;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Api.Tests.Services;

/// <summary>
/// #5384 — the send goes only to a browser push service, even when the stored subscription points elsewhere: it was
/// stored before the rule, when any absolute URL was taken. The refusal comes before anything else, VAPID keys or not,
/// and no request leaves. The client is the factory's named one, the client with the SSRF pin.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "UserNotifications")]
[Trait("Issue", "5384")]
public sealed class PushNotificationServiceTests
{
    [Theory]
    [InlineData("http://redis:6379/")]
    [InlineData("https://10.0.0.5/x")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    [InlineData("https://push.example.com/endpoint")]
    public async Task AStoredEndpointOutsideThePushServices_IsRefused_AndNoRequestLeaves(string endpoint)
    {
        var (service, recorder) = Service(WebPushTestKeys.ConfigurationWithVapid());

        var act = () => SendAsync(service, endpoint);

        await act.Should().ThrowAsync<PushEndpointNotAllowedException>();
        recorder.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task TheRefusal_ComesBeforeTheVapidCheck()
    {
        // Without keys the service sends nothing anyway; the refusal must still reach the caller, which clears the row.
        var (service, recorder) = Service(WebPushTestKeys.ConfigurationWithoutVapid());

        var act = () => SendAsync(service, "http://redis:6379/");

        await act.Should().ThrowAsync<PushEndpointNotAllowedException>();
        recorder.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task APushServiceEndpoint_IsPostedThroughTheNamedClient()
    {
        const string endpoint = "https://fcm.googleapis.com/wp/sample-fcm-token";
        var (service, recorder) = Service(WebPushTestKeys.ConfigurationWithVapid());

        await SendAsync(service, endpoint);

        recorder.Requests.Should().ContainSingle()
            .Which.Should().Match<HttpRequestMessage>(r => r.Method == HttpMethod.Post && r.RequestUri == new Uri(endpoint));
    }

    private static async Task SendAsync(PushNotificationService service, string endpoint)
    {
        var (p256dh, auth) = WebPushTestKeys.BrowserKeys();
        await service.SendPushNotificationAsync(endpoint, p256dh, auth, "Title", "Body", "/", CancellationToken.None);
    }

    private static (PushNotificationService Service, RecordingHandler Recorder) Service(IConfiguration configuration)
    {
        var recorder = new RecordingHandler();
        var service = new PushNotificationService(
            new OnlyTheWebPushClient(recorder), configuration, NullLogger<PushNotificationService>.Instance);
        return (service, recorder);
    }

    /// <summary>
    /// A factory that answers only the pinned client's name. A service that asked for the default client, or a
    /// misspelled name, would get an unpinned client from the real factory without any error.
    /// </summary>
    private sealed class OnlyTheWebPushClient(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            name.Should().Be(PushNotificationService.HttpClientName, "the push send must use the client with the SSRF pin");
            return new HttpClient(handler, disposeHandler: false);
        }
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created));
        }
    }
}
