using Api.BoundedContexts.Administration.Application.Commands;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.BoundedContexts.Administration.Application.Commands;

/// <summary>
/// #5310: <c>LogAiRequestCommandValidator</c> runs since the validators of the commands without a response run, and it
/// runs after the answer: the endpoints send the telemetry once the model has answered. A refusal sent straight from
/// the endpoint would turn an answer already produced and paid into a 422, or cut a stream at its end.
/// <see cref="AiRequestLogSender"/> keeps it in the log. Through the pipeline <c>Program</c> registers, to a probe in
/// place of the handler.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Administration")]
[Trait("Issue", "5310")]
public sealed class AiRequestLogSenderTests
{
    private const string Question = "Quante carte pesca il primo giocatore?";

    [Fact]
    public async Task ARefusedLog_DoesNotFailTheAnswer_AndIsLoggedWithoutTheQuestion()
    {
        var (probe, mediator, logger) = Pipeline();
        // A question longer than the validator takes: the stream endpoint logs the user's question as it came.
        var question = Question + new string('?', 10_001);

        var send = () => AiRequestLogSender.SendAsync(
            mediator, Log(question, confidence: 1.4), logger, TestContext.Current.CancellationToken);

        await send.Should().NotThrowAsync();
        probe.Received.Should().BeEmpty();
        logger.Entries.Should().ContainSingle()
            .Which.Should().StartWith("Warning:").And.Contain("qa-stream").And.Contain("Query").And.Contain("Confidence")
            .And.NotContain(Question);
    }

    [Fact]
    public async Task AnAcceptedLog_ReachesTheHandler()
    {
        var (probe, mediator, logger) = Pipeline();

        await AiRequestLogSender.SendAsync(mediator, Log(Question, confidence: 0.8), logger, TestContext.Current.CancellationToken);

        probe.Received.Should().ContainSingle().Which.Query.Should().Be(Question);
        logger.Entries.Should().BeEmpty();
    }

    private static LogAiRequestCommand Log(string question, double confidence) =>
        new(UserId: null, GameId: null, Endpoint: "qa-stream", Query: question, ResponseSnippet: "Due.",
            LatencyMs: 900, Confidence: confidence);

    private static (ProbeHandler<LogAiRequestCommand> Probe, IMediator Mediator, RecordingLogger<AiRequestLogSenderTests> Logger) Pipeline()
    {
        var probe = new ProbeHandler<LogAiRequestCommand>();
        var provider = MediatRPipelineHost.Build(services =>
            services.AddSingleton<IRequestHandler<LogAiRequestCommand>>(probe));
        var scope = provider.CreateScope();
        return (probe, scope.ServiceProvider.GetRequiredService<IMediator>(), new RecordingLogger<AiRequestLogSenderTests>());
    }
}
