using Api.BoundedContexts.GameManagement.Application.Commands.Whiteboard;
using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Entities.WhiteboardState;
using Api.BoundedContexts.GameManagement.Domain.ValueObjects;
using Api.BoundedContexts.GameManagement.Infrastructure.Persistence;
using Api.BoundedContexts.GameManagement.Infrastructure.Persistence.Mappers;
using Api.Infrastructure;
using Api.Infrastructure.Entities.GameManagement;
using Api.SharedKernel.Application.Services;
using Api.Tests.Constants;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.GameManagement.Domain;

/// <summary>
/// #5515, gruppo C2: le voci del diario della partita live e la lavagna restano agli altri quando chi le ha scritte
/// cancella l'account. La chiave SET NULL mette l'autore a NULL: la ricostruzione dalla riga lo accetta, una voce o
/// una lavagna nuova lo vuole ancora.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5515")]
public sealed class DeletedAuthorDiaryAndWhiteboardTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 26, 20, 0, 0, TimeSpan.Zero);

    // ---- Diario ----

    [Fact]
    public void DiaryEntry_Restore_KeepsAnEntryWhoseAuthorIsGone()
    {
        var id = Guid.NewGuid();

        var entry = DiaryEntry.Restore(id, authorId: null, At, "  Abbiamo cominciato alle otto  ");

        entry.Id.Should().Be(id);
        entry.AuthorId.Should().BeNull();
        entry.CreatedAt.Should().Be(At);
        entry.Text.Should().Be("Abbiamo cominciato alle otto");
    }

    [Fact]
    public void DiaryEntry_Restore_KeepsTheAuthorOfAnEntryWhoseAuthorIsStillThere()
    {
        var author = Guid.NewGuid();

        DiaryEntry.Restore(Guid.NewGuid(), author, At, "testo").AuthorId.Should().Be(author);
    }

    [Fact]
    public void DiaryEntry_ANewEntry_StillNeedsItsAuthor()
    {
        var act = () => new DiaryEntry(Guid.NewGuid(), Guid.Empty, At, "testo");

        act.Should().Throw<ArgumentException>().WithParameterName("authorId");
    }

    [Fact]
    public void Mapper_ReadsADiaryEntryWhoseAuthorIsGone_AndWritesItBackWithoutAuthor()
    {
        var author = Guid.NewGuid();
        var session = LiveGameSession.Create(Guid.NewGuid(), Guid.NewGuid(), "Mage Knight");
        session.AddDiaryEntry(author, "La voce di chi se ne va");
        session.AddDiaryEntry(Guid.NewGuid(), "La voce di chi resta");
        var entity = LiveGameSessionMapper.ToEntity(session);
        // What the key does when the author deletes the account.
        entity.DiaryEntries.Single(d => d.AuthorId == author).AuthorId = null;

        var read = LiveGameSessionMapper.ToDomain(entity);

        read.DiaryEntries.Should().HaveCount(2, "the entry stays in the diary");
        var orphan = read.DiaryEntries.Single(e => e.Text == "La voce di chi se ne va");
        orphan.AuthorId.Should().BeNull();
        read.DiaryEntries.Single(e => e.Text == "La voce di chi resta").AuthorId.Should().NotBeNull();
        LiveGameSessionMapper.ToEntity(read).DiaryEntries
            .Single(d => d.Id == orphan.Id).AuthorId.Should().BeNull("an id the key removed is not written back");
    }

    // ---- Lavagna ----

    [Fact]
    public void Whiteboard_Restore_KeepsAWhiteboardWhoseLastEditorIsGone()
    {
        var whiteboard = WhiteboardState.Restore(
            Guid.NewGuid(), Guid.NewGuid(), [new WhiteboardStroke("s1", "{}")], "{}", lastModifiedBy: null,
            At.UtcDateTime, At.UtcDateTime);

        whiteboard.LastModifiedBy.Should().BeNull();
        whiteboard.Strokes.Should().ContainSingle();
        WhiteboardMapper.ToDto(whiteboard).LastModifiedBy.Should().BeNull();
    }

    [Fact]
    public void Whiteboard_ANewWhiteboard_StillNeedsWhoCreatedIt()
    {
        var act = () => new WhiteboardState(Guid.NewGuid(), Guid.NewGuid(), Guid.Empty);

        act.Should().Throw<ArgumentException>().WithParameterName("createdByUserId");
    }

    [Fact]
    public async Task WhiteboardRepository_ReadsAWhiteboardWhoseLastEditorIsGone_AndTheNextChangeSignsIt()
    {
        var ct = TestContext.Current.CancellationToken;
        var options = new DbContextOptionsBuilder<MeepleAiDbContext>()
            .UseInMemoryDatabase($"WhiteboardDeletedAuthor_{Guid.NewGuid()}")
            .Options;
        var sessionId = Guid.NewGuid();
        var whoStays = Guid.NewGuid();
        await using (var seed = NewContext(options))
        {
            seed.WhiteboardStates.Add(new WhiteboardStateEntity
            {
                Id = Guid.NewGuid(),
                SessionId = sessionId,
                StrokesJson = """[{"Id":"s1","DataJson":"{}"}]""",
                StructuredJson = "{}",
                LastModifiedBy = null,
            });
            await seed.SaveChangesAsync(ct);
        }

        await using (var db = NewContext(options))
        {
            var repository = new WhiteboardStateRepository(db, Mock.Of<IDomainEventCollector>());
            var read = await repository.GetBySessionIdAsync(sessionId, ct);
            read!.LastModifiedBy.Should().BeNull();
            read.Strokes.Should().ContainSingle();

            read.AddStroke("s2", "{}", whoStays);
            await repository.UpdateAsync(read, ct);
            await db.SaveChangesAsync(ct);
        }

        await using var check = NewContext(options);
        var stored = await check.WhiteboardStates.SingleAsync(w => w.SessionId == sessionId, ct);
        stored.LastModifiedBy.Should().Be(whoStays);
    }

    private static MeepleAiDbContext NewContext(DbContextOptions<MeepleAiDbContext> options) =>
        new(options, new Mock<IMediator>().Object, new Mock<IDomainEventCollector>().Object);
}
