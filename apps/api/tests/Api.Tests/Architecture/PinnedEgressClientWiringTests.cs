using System.Net;
using Api.BoundedContexts.UserNotifications.Infrastructure.DependencyInjection;
using Api.Extensions;
using Api.Services;
using Api.SharedKernel.Infrastructure.Http;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Api.Tests.Architecture;

/// <summary>
/// Issue #3495 Slice E — behavioural counterpart to
/// <see cref="EgressHttpClientPinArchitectureTests"/>: the source gate proves
/// <c>ConfigureSsrfPin</c> is written at the registration site, these tests prove the resulting
/// client actually dials through the pin.
/// <para>
/// Each test resolves the client from the REAL registration seam and asserts two things: the request
/// fails closed when the host resolves to a private/reserved address, and the injected resolver was
/// consulted. The second assertion is what makes the test non-vacuous — without the pin the default
/// handler would do its own DNS and never touch the stub, so a silently dropped pin fails this
/// deterministically. Mirrors <c>BggCoverDownloaderPinIntegrationTests</c> (#3495 fix 3/N).
/// </para>
/// <para>
/// The typed <c>IBggApiClient</c> is exercised through the same registration helper as the named
/// client below, but is not driven end-to-end here: its transient-error retry policy would sleep
/// 2+4+8s on the blocked connect. Its pin is enforced by the source gate, which covers both call
/// sites.
/// </para>
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Architecture")]
[Trait("Issue", "3495")]
public sealed class PinnedEgressClientWiringTests
{
    private sealed class StubDnsResolver : IDnsResolver
    {
        private readonly IPAddress _address;
        public int ResolveCalls { get; private set; }

        public StubDnsResolver(string ip) => _address = IPAddress.Parse(ip);

        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct)
        {
            ResolveCalls++;
            return Task.FromResult<IReadOnlyList<IPAddress>>(new[] { _address });
        }
    }

    [Fact]
    public async Task BggApiClient_FailsClosed_WhenTheBggHostResolvesToAPrivateAddress()
    {
        // 169.254.169.254 is the cloud metadata endpoint: the canonical SSRF target.
        var dns = new StubDnsResolver("169.254.169.254");
        var services = new ServiceCollection();
        // Registered BEFORE the seam so ConfigureSsrfPin's TryAddSingleton does not override the stub.
        services.AddSingleton<IDnsResolver>(dns);
        InfrastructureServiceExtensions.AddBoardGameGeekClientsForTests(services);
        using var provider = services.BuildServiceProvider();

        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("BggApi");

        var act = () => client.GetAsync(new Uri("search?query=catan", UriKind.Relative), CancellationToken.None);

        await act.Should().ThrowAsync<HttpRequestException>(
            "the SSRF connect-pin must block a BGG host that resolves to a reserved address");
        dns.ResolveCalls.Should().BeGreaterThan(0, "the connect-pin must consult the injected resolver");
    }

    [Fact]
    public async Task SlackApiClient_FailsClosed_WhenTheWebhookHostResolvesToAPrivateAddress()
    {
        var dns = new StubDnsResolver("127.0.0.1");
        var services = new ServiceCollection();
        services.AddSingleton<IDnsResolver>(dns);
        UserNotificationsServiceExtensions.AddSlackApiClientForTests(services);
        using var provider = services.BuildServiceProvider();

        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("SlackApi");

        // The URL is public, but the stored Slack connection could point anywhere — the pin decides
        // on the RESOLVED address, which is loopback here.
        using var body = new StringContent("{}");
        var act = () => client.PostAsync(
            new Uri("https://hooks.slack.com/services/T000/B000/xxx"), body, CancellationToken.None);

        await act.Should().ThrowAsync<HttpRequestException>(
            "the SSRF connect-pin must block a Slack target that resolves to loopback");
        dns.ResolveCalls.Should().BeGreaterThan(0, "the connect-pin must consult the injected resolver");
    }

    [Fact]
    [Trait("Issue", "5384")]
    public async Task WebPushClient_FailsClosed_WhenAPushServiceHostResolvesToAPrivateAddress()
    {
        // The endpoint names a push service, but the name is only a name: the pin decides on the resolved address.
        var dns = new StubDnsResolver("169.254.169.254");
        using var provider = WebPushProvider(dns);

        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(PushNotificationService.HttpClientName);

        using var body = new StringContent("{}");
        var act = () => client.PostAsync(new Uri("https://fcm.googleapis.com/wp/x"), body, CancellationToken.None);

        await act.Should().ThrowAsync<HttpRequestException>(
            "the SSRF connect-pin must block a push host that resolves to the metadata address");
        dns.ResolveCalls.Should().BeGreaterThan(0, "the connect-pin must consult the injected resolver");
    }

    [Fact]
    [Trait("Issue", "5384")]
    public async Task WebPushClient_RefusesAHostOutsideThePushServices_BeforeResolvingIt()
    {
        // The list of the pin, the same as the endpoint rule's: a host that is not a push service is refused before its
        // name is resolved. The answer the stub would give is a documentation address (TEST-NET-3), never dialled.
        var dns = new StubDnsResolver("203.0.113.10");
        using var provider = WebPushProvider(dns);

        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(PushNotificationService.HttpClientName);

        using var body = new StringContent("{}");
        var act = () => client.PostAsync(new Uri("https://evil.example/wp/x"), body, CancellationToken.None);

        await act.Should().ThrowAsync<HttpRequestException>(
            "the push client's pin must refuse a host outside EgressAllowLists.WebPush");
        dns.ResolveCalls.Should().Be(0, "the allow-list is checked before the name is resolved");
    }

    [Fact]
    [Trait("Issue", "5384")]
    public async Task PushNotificationService_SendsThroughThePinnedClient()
    {
        // The two tests above ask the factory for the client themselves; this one lets the real service ask. Asking for
        // the default client, or a misspelled name, gets an unpinned client without an error, and the stub resolver
        // would never be consulted. The service swallows the failed send, so the resolver is what the test can see.
        var dns = new StubDnsResolver("169.254.169.254");
        using var provider = WebPushProvider(dns);
        using var service = new PushNotificationService(
            provider.GetRequiredService<IHttpClientFactory>(),
            WebPushTestKeys.ConfigurationWithVapid(),
            NullLogger<PushNotificationService>.Instance);
        var (p256dh, auth) = WebPushTestKeys.BrowserKeys();

        await service.SendPushNotificationAsync(
            "https://fcm.googleapis.com/wp/x", p256dh, auth, "Title", "Body", "/", CancellationToken.None);

        dns.ResolveCalls.Should().BeGreaterThan(0, "the push send must dial through the client with the SSRF pin");
    }

    [Fact]
    [Trait("Issue", "5384")]
    public void TheUserNotificationsContext_RegistersThePushClient_PinnedAndWithoutRedirects()
    {
        // The registration Program runs, not the test seam: without AddWebPushClient in the context, the factory would
        // answer the name with an unpinned default client, and the seam-based tests above would still pass. The pin
        // re-checks the host of each redirect hop but not its scheme, and no push service answers a send with a
        // redirect: the push client follows none.
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddUserNotificationsContext(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        HttpMessageHandler handler = provider.GetRequiredService<IHttpMessageHandlerFactory>()
            .CreateHandler(PushNotificationService.HttpClientName);
        while (handler is DelegatingHandler delegating)
        {
            handler = delegating.InnerHandler!;
        }

        var primary = handler.Should().BeOfType<SocketsHttpHandler>(
            "the push client's primary handler is the SSRF connect-pin's").Subject;
        primary.ConnectCallback.Should().NotBeNull("the primary handler dials through the SSRF connect-pin");
        primary.AllowAutoRedirect.Should().BeFalse("a redirect from a push host must not be followed");
    }

    private static ServiceProvider WebPushProvider(StubDnsResolver dns)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IDnsResolver>(dns);
        UserNotificationsServiceExtensions.AddWebPushClientForTests(services);
        return services.BuildServiceProvider();
    }
}
