using Api.BoundedContexts.SessionTracking.Infrastructure.Persistence;
using Api.Infrastructure.Entities.SessionTracking;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.SessionTracking.Infrastructure;

/// <summary>
/// #5515: <c>session_checkpoints.CreatedBy</c> ha una chiave <c>SET NULL</c> verso <c>users</c>. Il checkpoint di un
/// giocatore che ha cancellato l'account resta alla sessione senza autore. Il mapper lo leggeva con
/// <c>GetValueOrDefault()</c>: l'autore diventava <c>Guid.Empty</c>, la lista lo restituiva come id vero, e un
/// <c>UpdateAsync</c> l'avrebbe riscritto, contro la chiave (23503).
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SessionTracking")]
[Trait("Issue", "5515")]
public sealed class SessionCheckpointMapperTests
{
    [Fact]
    public void ACheckpointWhoseAuthorIsGone_ReadsWithoutAnAuthor_AndIsWrittenBackWithout()
    {
        var entity = Entity(createdBy: null);

        var domain = SessionCheckpointMapper.ToDomain(entity);

        domain.CreatedBy.Should().BeNull("the author is gone; an empty id would read as a user");
        SessionCheckpointMapper.ToEntity(domain).CreatedBy.Should().BeNull(
            "written back, the row keeps NULL: Guid.Empty would break the key to users");
    }

    [Fact]
    public void ACheckpointWithItsAuthor_KeepsIt()
    {
        var author = Guid.NewGuid();

        var domain = SessionCheckpointMapper.ToDomain(Entity(createdBy: author));

        domain.CreatedBy.Should().Be(author);
        SessionCheckpointMapper.ToEntity(domain).CreatedBy.Should().Be(author);
    }

    private static SessionCheckpointEntity Entity(Guid? createdBy) => new()
    {
        Id = Guid.NewGuid(),
        SessionId = Guid.NewGuid(),
        Name = "Before the last round",
        Timestamp = DateTime.UtcNow,
        SnapshotData = "{}",
        DiaryEventCount = 3,
        CreatedBy = createdBy,
    };
}
