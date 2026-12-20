using Api.BoundedContexts.KnowledgeBase.Application.Commands;
using Api.BoundedContexts.KnowledgeBase.Domain;
using Api.Models;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Validators;

/// <summary>
/// #5387 — the playground chat is a streaming request, and its validator never ran: MediatR sends a streaming request
/// through the stream pipeline, which was empty. Through the pipeline <c>Program</c> registers, an empty or over-long
/// message is refused before the handler yields anything, and a valid one reaches it.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5387")]
public sealed class PlaygroundChatThroughThePipelineTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AnEmptyMessage_IsRefused_BeforeTheHandler(string message)
    {
        var (probe, provider) = Pipeline();

        var refused = await provider.Invoking(p => ReadAllAsync(p, Chat(message)))
            .Should().ThrowAsync<ValidationException>();

        refused.Which.Errors.Should().Contain(e => e.PropertyName == nameof(PlaygroundChatCommand.Message));
        probe.Received.Should().BeEmpty();
    }

    [Fact]
    public async Task AMessageLongerThanTheChatTakes_IsRefused_BeforeTheHandler()
    {
        var (probe, provider) = Pipeline();

        await provider.Invoking(p => ReadAllAsync(p, Chat(new string('x', PlaygroundLimits.ChatMessageMaxLength + 1))))
            .Should().ThrowAsync<ValidationException>();

        probe.Received.Should().BeEmpty();
    }

    [Fact]
    public async Task AMessageAtTheLimit_ReachesTheHandler_AndItsEventsComeBack()
    {
        var (probe, provider) = Pipeline();

        var events = await ReadAllAsync(provider, Chat(new string('x', PlaygroundLimits.ChatMessageMaxLength)));

        probe.Received.Should().ContainSingle();
        events.Select(e => e.Type).Should().Equal(StreamingEventType.StateUpdate, StreamingEventType.Complete);
    }

    // #5423: the system message replaces an agent's prompt, so it has an agent prompt's limit.

    [Fact]
    public async Task ASystemMessageLongerThanAnAgentPrompt_IsRefused_BeforeTheHandler()
    {
        var (probe, provider) = Pipeline();
        var command = Chat("Hi") with { SystemMessage = new string('x', PlaygroundLimits.AgentPromptMaxLength + 1) };

        var refused = await provider.Invoking(p => ReadAllAsync(p, command))
            .Should().ThrowAsync<ValidationException>();

        refused.Which.Errors.Should().ContainSingle()
            .Which.PropertyName.Should().Be(nameof(PlaygroundChatCommand.SystemMessage));
        probe.Received.Should().BeEmpty();
    }

    [Fact]
    public async Task ASystemMessageAtTheLimit_ReachesTheHandler()
    {
        var (probe, provider) = Pipeline();
        var systemMessage = new string('x', PlaygroundLimits.AgentPromptMaxLength);

        await ReadAllAsync(provider, Chat("Hi") with { SystemMessage = systemMessage });

        probe.Received.Should().ContainSingle().Which.SystemMessage.Should().Be(systemMessage);
    }

    // Blank counts as no override (the agent's prompt is used), so its length is not an override's length either.
    [Fact]
    public async Task ABlankSystemMessageLongerThanTheLimit_ReachesTheHandler_AsNoOverride()
    {
        var (probe, provider) = Pipeline();
        var systemMessage = new string(' ', PlaygroundLimits.AgentPromptMaxLength + 1);

        await ReadAllAsync(provider, Chat("Hi") with { SystemMessage = systemMessage });

        probe.Received.Should().ContainSingle();
    }

    private static PlaygroundChatCommand Chat(string message) => new(AgentDefinitionId: Guid.NewGuid(), Message: message);

    private static async Task<List<RagStreamingEvent>> ReadAllAsync(ServiceProvider provider, PlaygroundChatCommand command)
    {
        await using var scope = provider.CreateAsyncScope();
        var events = new List<RagStreamingEvent>();
        await foreach (var item in scope.ServiceProvider.GetRequiredService<IMediator>().CreateStream(command, Ct))
        {
            events.Add(item);
        }

        return events;
    }

    private static (ProbeStreamHandler Probe, ServiceProvider Provider) Pipeline()
    {
        var probe = new ProbeStreamHandler();
        var provider = MediatRPipelineHost.Build(services =>
            services.AddSingleton<IStreamRequestHandler<PlaygroundChatCommand, RagStreamingEvent>>(probe));
        return (probe, provider);
    }

    /// <summary>In place of the real handler: records the command and answers with two events.</summary>
    private sealed class ProbeStreamHandler : IStreamRequestHandler<PlaygroundChatCommand, RagStreamingEvent>
    {
        public List<PlaygroundChatCommand> Received { get; } = [];

        public async IAsyncEnumerable<RagStreamingEvent> Handle(
            PlaygroundChatCommand request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Received.Add(request);
            yield return new RagStreamingEvent(StreamingEventType.StateUpdate, null, DateTime.UtcNow);
            await Task.Yield();
            yield return new RagStreamingEvent(StreamingEventType.Complete, null, DateTime.UtcNow);
        }
    }
}
