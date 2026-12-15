using Api.BoundedContexts.GameManagement.Application.Commands.Session;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.BoundedContexts.GameManagement.Application.Validators.Session;

/// <summary>
/// #5310: <c>ConfirmScoreProposalCommandValidator</c> runs since the validators of the commands without a response run.
/// It asked <c>Value &gt;= 0</c>, and the assistant proposes negative points (a penalty, a lost round: the toolset and
/// the proposal card both carry the sign), which <c>RoundScore</c> takes: a host confirming one would have had a 422.
/// The command goes through the pipeline <c>Program</c> registers, to a probe in place of the handler.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5310")]
public sealed class ConfirmScoreProposalThroughThePipelineTests
{
    [Theory]
    [InlineData(-3)]
    [InlineData(0)]
    [InlineData(12)]
    public async Task AProposalOfAnyPoints_ReachesTheHandler(int value)
    {
        var (probe, provider) = Pipeline();

        await provider.SendAsync(Proposal(value: value));

        probe.Received.Should().ContainSingle().Which.Value.Should().Be(value);
    }

    [Fact]
    public async Task ADimensionLongerThanRoundScoreTakes_IsRefusedBeforeTheHandler()
    {
        var (probe, provider) = Pipeline();

        var refused = await provider.Invoking(p => p.SendAsync(Proposal(dimension: new string('d', 51))))
            .Should().ThrowAsync<ValidationException>();

        refused.Which.Errors.Should().ContainSingle(e => e.PropertyName == nameof(ConfirmScoreProposalCommand.Dimension));
        probe.Received.Should().BeEmpty();
    }

    [Fact]
    public async Task ADimensionOfFiftyCharacters_ReachesTheHandler()
    {
        var (probe, provider) = Pipeline();

        await provider.SendAsync(Proposal(dimension: new string('d', 50)));

        probe.Received.Should().ContainSingle();
    }

    private static ConfirmScoreProposalCommand Proposal(int value = 5, string dimension = "points") =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Round: 1, Dimension: dimension, Value: value);

    private static (ProbeHandler<ConfirmScoreProposalCommand> Probe, ServiceProvider Provider) Pipeline()
    {
        var probe = new ProbeHandler<ConfirmScoreProposalCommand>();
        var provider = MediatRPipelineHost.Build(services =>
            services.AddSingleton<IRequestHandler<ConfirmScoreProposalCommand>>(probe));
        return (probe, provider);
    }
}
