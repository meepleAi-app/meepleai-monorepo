using Api.BoundedContexts.AgentMemory.Application.Commands;
using Api.BoundedContexts.AgentMemory.Domain.Models;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.BoundedContexts.AgentMemory.Application.Validators;

/// <summary>
/// #5421 — a glossary entry had no validator: an entry could be as long as Kestrel lets a body be. Through the pipeline
/// <c>Program</c> registers, an entry with a field empty or longer than <see cref="GameMemoryLimits"/> lets it is refused
/// with a 422 before the handler, and an entry at the limits reaches it. A note keeps the validator it had, now on the
/// same constant as the domain.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "AgentMemory")]
[Trait("Issue", "5421")]
public sealed class GameMemoryWritesThroughThePipelineTests
{
    public static TheoryData<string, string, string, string> OffEntries => new()
    {
        { "", "Definizione", "it", nameof(AddGlossaryEntryCommand.Term) },
        { new string('t', GameMemoryLimits.MaxTermLength + 1), "Definizione", "it", nameof(AddGlossaryEntryCommand.Term) },
        { "Meeple", "", "it", nameof(AddGlossaryEntryCommand.Definition) },
        { "Meeple", new string('d', GameMemoryLimits.MaxDefinitionLength + 1), "it", nameof(AddGlossaryEntryCommand.Definition) },
        { "Meeple", "Definizione", "", nameof(AddGlossaryEntryCommand.Language) },
        { "Meeple", "Definizione", new string('l', GameMemoryLimits.MaxLanguageLength + 1), nameof(AddGlossaryEntryCommand.Language) },
    };

    [Theory]
    [MemberData(nameof(OffEntries))]
    public async Task AGlossaryEntryWithAFieldOff_IsRefused_BeforeTheHandler(
        string term, string definition, string language, string property)
    {
        var (probe, provider) = Pipeline<AddGlossaryEntryCommand>();

        var refused = await provider.Invoking(p => p.SendAsync(Entry(term, definition, language)))
            .Should().ThrowAsync<ValidationException>();

        refused.Which.Errors.Should().Contain(e => e.PropertyName == property);
        probe.Received.Should().BeEmpty();
    }

    [Fact]
    public async Task AGlossaryEntryAtTheLimits_ReachesTheHandler()
    {
        var (probe, provider) = Pipeline<AddGlossaryEntryCommand>();

        await provider.SendAsync(Entry(
            new string('t', GameMemoryLimits.MaxTermLength),
            new string('d', GameMemoryLimits.MaxDefinitionLength),
            new string('l', GameMemoryLimits.MaxLanguageLength)));

        probe.Received.Should().ContainSingle();
    }

    [Fact]
    public async Task ATermAndADefinitionAtTheLimits_WithSpacesAround_ReachTheHandler()
    {
        // The domain measures them after the trim, as it stores them: a trailing newline from a paste is not refused.
        var (probe, provider) = Pipeline<AddGlossaryEntryCommand>();

        await provider.SendAsync(Entry(
            "  " + new string('t', GameMemoryLimits.MaxTermLength) + " ",
            new string('d', GameMemoryLimits.MaxDefinitionLength) + "\n",
            "it"));

        probe.Received.Should().ContainSingle();
    }

    [Fact]
    public async Task ANoteLongerThanANoteMayBe_IsRefused_BeforeTheHandler_AndOneAtTheLimitReachesIt()
    {
        var (probe, provider) = Pipeline<AddMemoryNoteCommand>();

        await provider.Invoking(p => p.SendAsync(Note(new string('n', GameMemoryLimits.MaxNoteLength + 1))))
            .Should().ThrowAsync<ValidationException>();
        probe.Received.Should().BeEmpty();

        await provider.SendAsync(Note(new string('n', GameMemoryLimits.MaxNoteLength)));
        probe.Received.Should().ContainSingle();
    }

    private static AddGlossaryEntryCommand Entry(string term, string definition, string language) =>
        new(Guid.NewGuid(), Guid.NewGuid(), term, definition, language);

    private static AddMemoryNoteCommand Note(string content) => new(Guid.NewGuid(), Guid.NewGuid(), content);

    private static (ProbeHandler<TCommand> Probe, ServiceProvider Provider) Pipeline<TCommand>()
        where TCommand : IRequest
    {
        var probe = new ProbeHandler<TCommand>();
        var provider = MediatRPipelineHost.Build(services => services.AddSingleton<IRequestHandler<TCommand>>(probe));
        return (probe, provider);
    }
}
