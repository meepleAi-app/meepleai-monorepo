using System.Reflection;
using Api.BoundedContexts.AgentMemory.Domain.Entities;
using Api.BoundedContexts.AgentMemory.Domain.Enums;
using Api.BoundedContexts.AgentMemory.Domain.Models;
using Api.BoundedContexts.AgentMemory.Infrastructure.Persistence;
using Api.Infrastructure;
using Api.SharedKernel.Application.Services;
using Api.Tests.Constants;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.AgentMemory.Infrastructure.Persistence;

/// <summary>
/// #5421 — a row stored before the caps on notes and glossary still loads: the repository rebuilds notes and entries
/// through <c>Restore</c>, which checks no limit. Through <c>Create</c> every read of such a row, the live assistant's
/// included, would be refused.
/// </summary>
/// <remarks>
/// <c>RepositoryReconstitutionArchitectureTests</c> does not see this one: <c>MemoryNote</c> and <c>GlossaryEntry</c> have
/// no id, so their <c>Create</c> is not a factory it flags.
/// </remarks>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "AgentMemory")]
[Trait("Issue", "5421")]
public sealed class GameMemoryRepositoryAboveTheCapsTests : IDisposable
{
    private readonly MeepleAiDbContext _db;
    private readonly GameMemoryRepository _repo;

    public GameMemoryRepositoryAboveTheCapsTests()
    {
        var options = new DbContextOptionsBuilder<MeepleAiDbContext>()
            .UseInMemoryDatabase($"GameMemoryAboveTheCaps_{Guid.NewGuid()}")
            .Options;
        _db = new MeepleAiDbContext(
            options,
            new Mock<IMediator>().Object,
            new Mock<IDomainEventCollector>().Object);
        _repo = new GameMemoryRepository(_db, new Mock<IDomainEventCollector>().Object);
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task ARowStoredAboveTheCaps_LoadsAsItIs()
    {
        var ct = TestContext.Current.CancellationToken;
        var gameId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var stored = GameMemory.Create(gameId, ownerId);
        var longNote = new string('n', GameMemoryLimits.MaxNoteLength + 1000);
        var longDefinition = new string('d', GameMemoryLimits.MaxDefinitionLength + 500);
        Field<List<MemoryNote>>(stored, "_notes")
            .AddRange(Enumerable.Range(0, 30).Select(_ => MemoryNote.Restore(longNote, DateTime.UtcNow, ownerId)));
        Field<List<GlossaryEntry>>(stored, "_glossaryEntries")
            .AddRange(Enumerable.Range(0, 150).Select(i =>
                GlossaryEntry.Restore($"Termine {i}", longDefinition, "it", GlossaryEntrySource.UserDefined, DateTime.UtcNow)));
        await _repo.AddAsync(stored, ct);
        await _db.SaveChangesAsync(ct);

        var loaded = await _repo.GetByGameAndOwnerAsync(gameId, ownerId, ct);

        loaded.Should().NotBeNull();
        loaded!.Notes.Should().HaveCount(30).And.OnlyContain(n => n.Content == longNote);
        loaded.GlossaryEntries.Should().HaveCount(150).And.OnlyContain(e => e.Definition == longDefinition);
    }

    private static T Field<T>(GameMemory memory, string name) =>
        (T)typeof(GameMemory).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(memory)!;
}
