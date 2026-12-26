using System.Text.Json;
using Api.BoundedContexts.AgentMemory.Application.Queries;
using Api.BoundedContexts.AgentMemory.Domain.Entities;
using Api.BoundedContexts.AgentMemory.Domain.Models;
using Api.BoundedContexts.AgentMemory.Infrastructure.Entities;
using Api.BoundedContexts.AgentMemory.Infrastructure.Persistence;
using Api.Infrastructure;
using Api.SharedKernel.Application.Services;
using Api.Tests.Constants;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.AgentMemory.Domain.Entities;

/// <summary>
/// #5515, gruppo C2: la memoria del gruppo resta ai membri quando chi l'ha creata cancella l'account. La chiave SET
/// NULL mette il creatore a NULL: la ricostruzione dalla riga lo accetta, un gruppo nuovo lo vuole ancora, e un
/// creatore assente non fa entrare nessuno che non sia membro.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "AgentMemory")]
[Trait("Issue", "5515")]
public sealed class GroupMemoryDeletedCreatorTests
{
    private static readonly DateTime CreatedAt = new(2026, 11, 2, 18, 30, 0, DateTimeKind.Utc);

    [Fact]
    public void Restore_KeepsAGroupWhoseCreatorIsGone_WithTheSavedValues()
    {
        var id = Guid.NewGuid();
        var lastEvent = Guid.NewGuid();

        var group = GroupMemory.Restore(id, creatorId: null, "Giovedì", CreatedAt, lastEvent);

        group.Id.Should().Be(id);
        group.CreatorId.Should().BeNull();
        group.Name.Should().Be("Giovedì");
        group.CreatedAt.Should().Be(CreatedAt);
        group.LastProcessedEventId.Should().Be(lastEvent);
        group.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void Create_ANewGroup_StillNeedsItsCreator()
    {
        var act = () => GroupMemory.Create(Guid.Empty, "Giovedì");

        act.Should().Throw<ArgumentException>().WithParameterName("creatorId");
    }

    [Fact]
    public void IsMemberOrCreator_CreatorGone_LetsTheMembersIn_AndNobodyElse()
    {
        var member = Guid.NewGuid();
        var group = GroupMemory.Restore(Guid.NewGuid(), creatorId: null, "Giovedì", CreatedAt, null);
        group.AddMember(member);
        group.AddGuestMember("Ospite");

        group.IsMemberOrCreator(member).Should().BeTrue("the group stays with its members");
        group.IsMemberOrCreator(Guid.NewGuid()).Should().BeFalse("a missing creator lets nobody in");
        group.IsMemberOrCreator(Guid.Empty).Should().BeFalse();
    }

    [Fact]
    public async Task GetGroupMemory_CreatorGone_AMemberReadsIt_AStrangerDoesNot()
    {
        var member = Guid.NewGuid();
        var group = GroupMemory.Restore(Guid.NewGuid(), creatorId: null, "Giovedì", CreatedAt, null);
        group.AddMember(member);
        var repository = new Mock<Api.BoundedContexts.AgentMemory.Domain.Repositories.IGroupMemoryRepository>();
        repository.Setup(r => r.GetByIdAsync(group.Id, It.IsAny<CancellationToken>())).ReturnsAsync(group);
        var handler = new GetGroupMemoryQueryHandler(repository.Object);

        var forMember = await handler.Handle(new GetGroupMemoryQuery(group.Id, member), CancellationToken.None);
        var forStranger = await handler.Handle(new GetGroupMemoryQuery(group.Id, Guid.NewGuid()), CancellationToken.None);

        forMember.Should().NotBeNull();
        forMember!.Name.Should().Be("Giovedì");
        forStranger.Should().BeNull("a stranger gets the same 404 as for a group that does not exist");
    }

    [Fact]
    public async Task Repository_ReadsAGroupWhoseCreatorIsGone_AndAMemberChangeKeepsItWithoutCreator()
    {
        var ct = TestContext.Current.CancellationToken;
        var options = new DbContextOptionsBuilder<MeepleAiDbContext>()
            .UseInMemoryDatabase($"GroupDeletedCreator_{Guid.NewGuid()}")
            .Options;
        var groupId = Guid.NewGuid();
        var member = Guid.NewGuid();
        await using (var seed = NewContext(options))
        {
            seed.GroupMemories.Add(new GroupMemoryEntity
            {
                Id = groupId,
                Name = "Giovedì",
                CreatorId = null,
                CreatedAt = CreatedAt,
                MembersJson = JsonSerializer.Serialize(new[] { new { UserId = (Guid?)member, GuestName = (string?)null, JoinedAt = CreatedAt } }),
            });
            await seed.SaveChangesAsync(ct);
        }

        await using (var db = NewContext(options))
        {
            var repository = new GroupMemoryRepository(db, Mock.Of<IDomainEventCollector>());
            var read = await repository.GetByIdAsync(groupId, ct);
            read!.CreatorId.Should().BeNull();
            read.Id.Should().Be(groupId);
            read.CreatedAt.Should().Be(CreatedAt);
            read.IsMemberOrCreator(member).Should().BeTrue();

            read.UpdatePreferences(new GroupPreferences { CustomNotes = "Niente giochi da sei ore" });
            await repository.UpdateAsync(read, ct);
            await db.SaveChangesAsync(ct);
        }

        await using var check = NewContext(options);
        var stored = await check.GroupMemories.SingleAsync(g => g.Id == groupId, ct);
        stored.CreatorId.Should().BeNull();
        stored.PreferencesJson.Should().Contain("Niente giochi da sei ore");
    }

    private static MeepleAiDbContext NewContext(DbContextOptions<MeepleAiDbContext> options) =>
        new(options, new Mock<IMediator>().Object, new Mock<IDomainEventCollector>().Object);
}
