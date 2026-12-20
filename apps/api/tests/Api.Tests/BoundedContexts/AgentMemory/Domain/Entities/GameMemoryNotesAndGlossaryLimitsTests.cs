using System.Reflection;
using Api.BoundedContexts.AgentMemory.Domain.Entities;
using Api.BoundedContexts.AgentMemory.Domain.Enums;
using Api.BoundedContexts.AgentMemory.Domain.Exceptions;
using Api.BoundedContexts.AgentMemory.Domain.Models;
using Api.SharedKernel.Domain.Exceptions;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.AgentMemory.Domain.Entities;

/// <summary>
/// #5421 — the notes and the glossary of a game's memory, per owner, within <see cref="GameMemoryLimits"/>: 20 notes of
/// 5000 characters; 100 entries, with a term of 200, a definition of 2000 and a language of 16. They share the row of the
/// house rules, which the live assistant reads whole on every turn and every tool call. The domain is where every writer
/// passes; the validators only see one note or one entry.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "AgentMemory")]
[Trait("Issue", "5421")]
public sealed class GameMemoryNotesAndGlossaryLimitsTests
{
    private static readonly Guid Owner = Guid.NewGuid();

    [Fact]
    public void TheTwentiethNoteFits_TheTwentyFirstIsRefused_AndTheMemoryStaysAsItWas()
    {
        var memory = NewMemory();
        for (var i = 0; i < GameMemoryLimits.MaxNotes; i++)
            memory.AddNote($"Nota {i}", Owner);

        var act = () => memory.AddNote("Una di troppo", Owner);

        act.Should().Throw<GameMemoryLimitExceededException>();
        memory.Notes.Should().HaveCount(GameMemoryLimits.MaxNotes);
    }

    [Fact]
    public void ANoteAtTheLimitFits_OneCharacterMoreIsRefused()
    {
        var memory = NewMemory();
        memory.AddNote(new string('a', GameMemoryLimits.MaxNoteLength), Owner);

        memory.Invoking(m => m.AddNote(new string('b', GameMemoryLimits.MaxNoteLength + 1), Owner))
            .Should().Throw<GameMemoryLimitExceededException>();
        memory.Notes.Should().ContainSingle().Which.Content.Should().HaveLength(GameMemoryLimits.MaxNoteLength);
    }

    [Fact]
    public void TheHundredthEntryFits_TheHundredAndFirstIsRefused_AndTheGlossaryStaysAsItWas()
    {
        var memory = NewMemory();
        for (var i = 0; i < GameMemoryLimits.MaxGlossaryEntries; i++)
            memory.AddGlossaryEntry($"Termine {i}", "Definizione", "it", GlossaryEntrySource.UserDefined);

        var act = () => memory.AddGlossaryEntry("Uno di troppo", "Definizione", "it", GlossaryEntrySource.UserDefined);

        act.Should().Throw<GameMemoryLimitExceededException>();
        memory.GlossaryEntries.Should().HaveCount(GameMemoryLimits.MaxGlossaryEntries);
    }

    [Fact]
    public void TheEntryCap_CountsEveryLanguage()
    {
        // The same term under another language is a new entry: the cap is on the row, not on a language.
        var memory = NewMemory();
        for (var i = 0; i < GameMemoryLimits.MaxGlossaryEntries; i++)
            memory.AddGlossaryEntry("Meeple", "Pedina", $"x{i}", GlossaryEntrySource.UserDefined);

        memory.Invoking(m => m.AddGlossaryEntry("Meeple", "Pedina", "it", GlossaryEntrySource.UserDefined))
            .Should().Throw<GameMemoryLimitExceededException>();
    }

    [Fact]
    public void ATermAtTheLimitFits_OneCharacterMoreIsRefused()
    {
        var memory = NewMemory();
        memory.AddGlossaryEntry(new string('a', GameMemoryLimits.MaxTermLength), "Definizione", "it", GlossaryEntrySource.UserDefined);

        memory.Invoking(m => m.AddGlossaryEntry(
                new string('b', GameMemoryLimits.MaxTermLength + 1), "Definizione", "it", GlossaryEntrySource.UserDefined))
            .Should().Throw<GameMemoryLimitExceededException>();
        memory.GlossaryEntries.Should().ContainSingle();
    }

    [Fact]
    public void ADefinitionAtTheLimitFits_OneCharacterMoreIsRefused()
    {
        var memory = NewMemory();
        memory.AddGlossaryEntry("Uno", new string('a', GameMemoryLimits.MaxDefinitionLength), "it", GlossaryEntrySource.UserDefined);

        memory.Invoking(m => m.AddGlossaryEntry(
                "Due", new string('b', GameMemoryLimits.MaxDefinitionLength + 1), "it", GlossaryEntrySource.UserDefined))
            .Should().Throw<GameMemoryLimitExceededException>();
        memory.GlossaryEntries.Should().ContainSingle().Which.Term.Should().Be("Uno");
    }

    [Fact]
    public void ALanguageAtTheLimitFits_OneCharacterMoreIsRefused()
    {
        var memory = NewMemory();
        memory.AddGlossaryEntry("Uno", "Definizione", new string('a', GameMemoryLimits.MaxLanguageLength), GlossaryEntrySource.UserDefined);

        memory.Invoking(m => m.AddGlossaryEntry(
                "Due", "Definizione", new string('b', GameMemoryLimits.MaxLanguageLength + 1), GlossaryEntrySource.UserDefined))
            .Should().Throw<GameMemoryLimitExceededException>();
        memory.GlossaryEntries.Should().ContainSingle().Which.Term.Should().Be("Uno");
    }

    [Fact]
    public void ATermAndADefinition_AreMeasuredAsTheyAreStored_AfterTheTrim()
    {
        // The cap is on what the row holds: the spaces the domain trims away do not count.
        var memory = NewMemory();
        memory.AddGlossaryEntry(
            "  " + new string('a', GameMemoryLimits.MaxTermLength) + "  ",
            "  " + new string('b', GameMemoryLimits.MaxDefinitionLength) + "  ",
            "it",
            GlossaryEntrySource.UserDefined);

        var entry = memory.GlossaryEntries.Should().ContainSingle().Subject;
        entry.Term.Should().HaveLength(GameMemoryLimits.MaxTermLength);
        entry.Definition.Should().HaveLength(GameMemoryLimits.MaxDefinitionLength);
    }

    [Fact]
    public void ADuplicateTerm_IsStillADuplicate_WhenTheGlossaryIsFull()
    {
        // The handler turns a duplicate into a 409, which says more than the cap: the term is there already.
        var memory = NewMemory();
        for (var i = 0; i < GameMemoryLimits.MaxGlossaryEntries; i++)
            memory.AddGlossaryEntry($"Termine {i}", "Definizione", "it", GlossaryEntrySource.UserDefined);

        memory.Invoking(m => m.AddGlossaryEntry("Termine 0", "Altra", "it", GlossaryEntrySource.UserDefined))
            .Should().Throw<InvalidOperationException>().WithMessage("*already exists*");
    }

    [Fact]
    public void ATermWithSpacesAround_IsADuplicateOfTheTermStored()
    {
        // The term is stored trimmed: compared untrimmed, « Meeple » was a second, identical «Meeple».
        var memory = NewMemory();
        memory.AddGlossaryEntry("Meeple", "Pedina", "it", GlossaryEntrySource.UserDefined);

        memory.Invoking(m => m.AddGlossaryEntry(" Meeple  ", "Pedina", "it", GlossaryEntrySource.UserDefined))
            .Should().Throw<InvalidOperationException>().WithMessage("*already exists*");
        memory.GlossaryEntries.Should().ContainSingle();
    }

    [Fact]
    public void AMemoryStoredAboveTheCaps_StillLoads_AndRefusesANewNoteAndANewEntry()
    {
        // Stored before the caps: thirty notes longer than a note may be, and a glossary of 150 entries with long fields.
        var memory = RestoredMemory(
            Enumerable.Range(0, 30).Select(_ => new string('n', GameMemoryLimits.MaxNoteLength + 1000)),
            Enumerable.Range(0, 150).Select(i => ($"Termine {i}", new string('d', GameMemoryLimits.MaxDefinitionLength + 500))));

        memory.Notes.Should().HaveCount(30);
        memory.GlossaryEntries.Should().HaveCount(150);
        memory.Invoking(m => m.AddNote("Nuova", Owner)).Should().Throw<GameMemoryLimitExceededException>();
        memory.Invoking(m => m.AddGlossaryEntry("Nuovo", "Definizione", "it", GlossaryEntrySource.UserDefined))
            .Should().Throw<GameMemoryLimitExceededException>();
        memory.Notes.Should().HaveCount(30);
        memory.GlossaryEntries.Should().HaveCount(150);
    }

    [Fact]
    public void TheRefusal_IsADomainException_NotAnInvalidOperationException()
    {
        // The middleware turns an InvalidOperationException into a 500; a DomainException with its code is a 400.
        var memory = NewMemory();

        memory.Invoking(m => m.AddNote(new string('a', GameMemoryLimits.MaxNoteLength + 1), Owner))
            .Should().Throw<GameMemoryLimitExceededException>()
            .Which.Should().BeAssignableTo<DomainException>()
            .And.NotBeAssignableTo<InvalidOperationException>();
    }

    private static GameMemory NewMemory() => GameMemory.Create(Guid.NewGuid(), Owner);

    /// <summary>
    /// A memory as the repository rebuilds it: through <c>MemoryNote.Restore</c> and <c>GlossaryEntry.Restore</c>, which
    /// check no limit.
    /// </summary>
    private static GameMemory RestoredMemory(IEnumerable<string> notes, IEnumerable<(string Term, string Definition)> entries)
    {
        var memory = NewMemory();
        Field<List<MemoryNote>>(memory, "_notes")
            .AddRange(notes.Select(n => MemoryNote.Restore(n, DateTime.UtcNow, Owner)));
        Field<List<GlossaryEntry>>(memory, "_glossaryEntries")
            .AddRange(entries.Select(e => GlossaryEntry.Restore(e.Term, e.Definition, "it", GlossaryEntrySource.UserDefined, DateTime.UtcNow)));
        return memory;
    }

    private static T Field<T>(GameMemory memory, string name) =>
        (T)typeof(GameMemory).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(memory)!;
}
