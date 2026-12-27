using Api.BoundedContexts.SharedGameCatalog.Application.Queries;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Api.Tests.BoundedContexts.SharedGameCatalog.Application.Queries;

/// <summary>
/// #5515, gruppo H: un gioco in attesa di approvazione senza autore (l'ha messo il sistema, o chi l'ha proposto ha
/// cancellato l'account) resta nella coda, con autore, nome ed email null, perché un admin lo approvi o lo rifiuti. Il
/// filtro per autore non lo trova: un autore assente non è nessuno.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SharedGameCatalog")]
[Trait("Issue", "5515")]
public sealed class GetApprovalQueueDeletedAuthorTests : IDisposable
{
    private readonly MeepleAiDbContext _db = TestDbContextFactory.CreateInMemoryDbContext();
    private readonly Guid _proposerId = Guid.NewGuid();

    public void Dispose() => _db.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task APendingGameWithoutAnAuthor_StaysInTheQueue_WithNullAuthorNameAndEmail()
    {
        var (withAuthor, withoutAuthor) = await SeedAsync();

        var queue = await Handler().Handle(new GetApprovalQueueQuery(), Ct);

        queue.Select(i => i.GameId).Should().BeEquivalentTo([withAuthor, withoutAuthor]);
        var orphan = queue.Single(i => i.GameId == withoutAuthor);
        orphan.SubmittedBy.Should().BeNull();
        orphan.SubmittedByName.Should().BeNull("a name the backend has no user for is null, not an empty string");
        orphan.SubmittedByEmail.Should().BeNull();
        orphan.Title.Should().Be("Carcassonne");

        var proposed = queue.Single(i => i.GameId == withAuthor);
        proposed.SubmittedBy.Should().Be(_proposerId);
        proposed.SubmittedByName.Should().Be("Giulia");
        proposed.SubmittedByEmail.Should().Be("giulia@test.local");
    }

    [Fact]
    public async Task TheSubmitterFilter_FindsOnlyTheProposersGame_NeverTheOneWithoutAnAuthor()
    {
        var (withAuthor, _) = await SeedAsync();

        (await Handler().Handle(new GetApprovalQueueQuery(Submitter: _proposerId), Ct))
            .Select(i => i.GameId).Should().Equal(withAuthor);
        (await Handler().Handle(new GetApprovalQueueQuery(Submitter: Guid.NewGuid()), Ct))
            .Should().BeEmpty("an author who is not there is nobody");
    }

    private GetApprovalQueueQueryHandler Handler() => new(_db, NullLogger<GetApprovalQueueQueryHandler>.Instance);

    private async Task<(Guid WithAuthor, Guid WithoutAuthor)> SeedAsync()
    {
        _db.Users.Add(new UserEntity
        {
            Id = _proposerId,
            Email = "giulia@test.local",
            DisplayName = "Giulia",
            CreatedAt = DateTime.UtcNow,
        });
        var withAuthor = Game("Catan", _proposerId, daysAgo: 3);
        var withoutAuthor = Game("Carcassonne", createdBy: null, daysAgo: 9);
        _db.SharedGames.AddRange(withAuthor, withoutAuthor);
        await _db.SaveChangesAsync(Ct);
        _db.ChangeTracker.Clear();
        return (withAuthor.Id, withoutAuthor.Id);
    }

    private static SharedGameEntity Game(string title, Guid? createdBy, int daysAgo) => new()
    {
        Id = Guid.NewGuid(),
        Title = title,
        YearPublished = 2000,
        Description = "In attesa",
        MinPlayers = 2,
        MaxPlayers = 4,
        PlayingTimeMinutes = 45,
        MinAge = 8,
        Status = (int)GameStatus.PendingApproval,
        CreatedBy = createdBy,
        CreatedAt = DateTime.UtcNow.AddDays(-daysAgo),
    };
}
