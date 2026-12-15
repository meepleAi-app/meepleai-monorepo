using Api.BoundedContexts.UserNotifications.Application.Commands;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.BoundedContexts.UserNotifications.Application.Validators;

/// <summary>
/// #5384 — the subscribe command has no response, and until #5388 its validator never ran: any string reached the
/// store. Through the pipeline <c>Program</c> registers, an internal endpoint stops at the validator (422 at the route)
/// and a push service's reaches the handler, here a probe.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "UserNotifications")]
[Trait("Issue", "5384")]
public sealed class SubscribePushThroughThePipelineTests
{
    [Fact]
    public async Task AnInternalEndpoint_IsRefusedBeforeTheHandler()
    {
        var (probe, provider) = Pipeline();

        var refused = await provider.Invoking(p => p.SendAsync(Subscribe("http://redis:6379/")))
            .Should().ThrowAsync<ValidationException>();

        refused.Which.Errors.Should().ContainSingle(e => e.PropertyName == nameof(SubscribePushNotificationsCommand.Endpoint));
        probe.Received.Should().BeEmpty();
    }

    [Fact]
    public async Task APushServiceEndpoint_ReachesTheHandler()
    {
        var (probe, provider) = Pipeline();

        await provider.SendAsync(Subscribe("https://fcm.googleapis.com/wp/sample-fcm-token"));

        probe.Received.Should().ContainSingle();
    }

    private static SubscribePushNotificationsCommand Subscribe(string endpoint) =>
        new(Guid.NewGuid(), endpoint, "sample-p256dh-key", "sample-auth-key");

    private static (ProbeHandler<SubscribePushNotificationsCommand> Probe, ServiceProvider Provider) Pipeline()
    {
        var probe = new ProbeHandler<SubscribePushNotificationsCommand>();
        var provider = MediatRPipelineHost.Build(services =>
            services.AddSingleton<IRequestHandler<SubscribePushNotificationsCommand>>(probe));
        return (probe, provider);
    }
}
