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
/// #5310: the validators of a score proposal and of its confirmation run since the validators of the commands without a
/// response run. Both asked <c>Value &gt;= 0</c>, and a negative score is a score: a guest proposes a penalty
/// (<c>POST /live-sessions/{id}/scores/propose</c>, whose schema takes any number), the assistant proposes a lost round,
/// and <c>RoundScore</c> takes it. Each would have had a 422. The commands go through the pipeline <c>Program</c>
/// registers, to a probe in place of the handler.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5310")]
public sealed class ScoreProposalsThroughThePipelineTests
{
    [Theory]
    [InlineData(-3)]
    [InlineData(0)]
    [InlineData(12)]
    public async Task AProposalOfAnyPoints_ReachesTheHandler(int value)
    {
        var (probe, provider) = Pipeline<ProposeScoreCommand>();

        await provider.SendAsync(Proposal(value: value));

        probe.Received.Should().ContainSingle().Which.Value.Should().Be(value);
    }

    [Theory]
    [InlineData(-3)]
    [InlineData(0)]
    [InlineData(12)]
    public async Task AConfirmationOfAnyPoints_ReachesTheHandler(int value)
    {
        var (probe, provider) = Pipeline<ConfirmScoreProposalCommand>();

        await provider.SendAsync(Confirmation(value: value));

        probe.Received.Should().ContainSingle().Which.Value.Should().Be(value);
    }

    [Fact]
    public async Task AProposedDimensionLongerThanRoundScoreTakes_IsRefusedBeforeTheHandler()
    {
        var (probe, provider) = Pipeline<ProposeScoreCommand>();

        var refused = await provider.Invoking(p => p.SendAsync(Proposal(dimension: new string('d', 51))))
            .Should().ThrowAsync<ValidationException>();

        refused.Which.Errors.Should().ContainSingle(e => e.PropertyName == nameof(ProposeScoreCommand.Dimension));
        probe.Received.Should().BeEmpty();
    }

    [Fact]
    public async Task AConfirmedDimensionLongerThanRoundScoreTakes_IsRefusedBeforeTheHandler()
    {
        var (probe, provider) = Pipeline<ConfirmScoreProposalCommand>();

        var refused = await provider.Invoking(p => p.SendAsync(Confirmation(dimension: new string('d', 51))))
            .Should().ThrowAsync<ValidationException>();

        refused.Which.Errors.Should().ContainSingle(e => e.PropertyName == nameof(ConfirmScoreProposalCommand.Dimension));
        probe.Received.Should().BeEmpty();
    }

    [Fact]
    public async Task ADimensionOfFiftyCharacters_ReachesBothHandlers()
    {
        var (proposals, proposing) = Pipeline<ProposeScoreCommand>();
        var (confirmations, confirming) = Pipeline<ConfirmScoreProposalCommand>();

        await proposing.SendAsync(Proposal(dimension: new string('d', 50)));
        await confirming.SendAsync(Confirmation(dimension: new string('d', 50)));

        proposals.Received.Should().ContainSingle();
        confirmations.Received.Should().ContainSingle();
    }

    private static ProposeScoreCommand Proposal(int value = 5, string dimension = "points") =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Round: 1, Dimension: dimension, Value: value, ProposerName: "Luca");

    private static ConfirmScoreProposalCommand Confirmation(int value = 5, string dimension = "points") =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Round: 1, Dimension: dimension, Value: value);

    private static (ProbeHandler<TCommand> Probe, ServiceProvider Provider) Pipeline<TCommand>()
        where TCommand : IRequest
    {
        var probe = new ProbeHandler<TCommand>();
        var provider = MediatRPipelineHost.Build(services =>
            services.AddSingleton<IRequestHandler<TCommand>>(probe));
        return (probe, provider);
    }
}
