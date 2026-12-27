using Api.BoundedContexts.SharedGameCatalog.Domain.Aggregates;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Domain.Events;
using Api.BoundedContexts.SharedGameCatalog.Infrastructure.Repositories;
using Api.Infrastructure;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.SharedKernel.Application.Services;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.SharedGameCatalog.Domain;

/// <summary>
/// #5515, gruppo H: il gioco del catalogo resta quando chi l'ha creato o proposto cancella l'account. La chiave SET NULL
/// mette l'autore a NULL, e NULL è anche il sistema (il seed senza un admin, l'import da BGG in coda di un admin che non
/// c'è più). La ricostruzione dalla riga lo accetta, un admin approva o rifiuta ancora il gioco in attesa, e il
/// salvataggio lo riscrive NULL; un id vuoto resta rifiutato, perché non è nessuno.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SharedGameCatalog")]
[Trait("Issue", "5515")]
public sealed class DeletedSharedGameCreatorTests : IDisposable
{
    private readonly MeepleAiDbContext _db = TestDbContextFactory.CreateInMemoryDbContext();

    public void Dispose() => _db.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public enum Decision
    {
        Approve,
        Reject,
    }

    // ---- creazione ----

    [Fact]
    public void Create_WithoutAnAuthor_IsTheSystem_AndTheEventCarriesNoAuthor()
    {
        var game = NewGame(createdBy: null);

        game.CreatedBy.Should().BeNull("the system creates the game, and the system is null");
        game.DomainEvents.OfType<SharedGameCreatedEvent>().Single().CreatedBy.Should().BeNull();
    }

    [Fact]
    public void Create_WithTheEmptyId_IsStillRefused_ItIsNobody()
    {
        var act = () => NewGame(createdBy: Guid.Empty);

        act.Should().Throw<ArgumentException>().WithParameterName("createdBy");
    }

    [Fact]
    public void CreateSkeleton_StillNeedsItsAuthor()
    {
        var act = () => SharedGame.CreateSkeleton("Catan", Guid.Empty, TimeProvider.System);

        act.Should().Throw<ArgumentException>().WithParameterName("createdBy");
    }

    // ---- ricostruzione dalla riga e salvataggio ----

    [Theory]
    [InlineData(Decision.Approve)]
    [InlineData(Decision.Reject)]
    public async Task APendingGameWithoutItsAuthor_IsRestored_DecidedByAnAdmin_AndSavedWithoutAnAuthor(Decision decision)
    {
        var gameId = await SeedGameWithoutAuthorAsync(GameStatus.PendingApproval);
        var admin = Guid.NewGuid();
        var repository = new SharedGameRepository(_db, Mock.Of<IDomainEventCollector>());

        var game = await repository.GetByIdAsync(gameId, Ct);

        game.Should().NotBeNull();
        game!.CreatedBy.Should().BeNull("a NULL read into a Guid would turn into Guid.Empty, and the key would refuse it");
        if (decision == Decision.Approve)
        {
            game.ApprovePublication(admin);
        }
        else
        {
            game.RejectPublication(admin, "Mancano le regole");
        }

        repository.Update(game);
        await _db.SaveChangesAsync(Ct);
        _db.ChangeTracker.Clear();

        var saved = await _db.SharedGames.AsNoTracking()
            .Where(g => g.Id == gameId)
            .Select(g => new { g.Status, g.CreatedBy, g.ModifiedBy })
            .SingleAsync(Ct);
        saved.Status.Should().Be((int)(decision == Decision.Approve ? GameStatus.Published : GameStatus.Draft));
        saved.CreatedBy.Should().BeNull("the author is still gone");
        saved.ModifiedBy.Should().Be(admin);
    }

    private async Task<Guid> SeedGameWithoutAuthorAsync(GameStatus status)
    {
        var id = Guid.NewGuid();
        _db.SharedGames.Add(new SharedGameEntity
        {
            Id = id,
            Title = "Catan",
            YearPublished = 1995,
            Description = "Si commercia e si costruisce",
            MinPlayers = 3,
            MaxPlayers = 4,
            PlayingTimeMinutes = 90,
            MinAge = 10,
            Status = (int)status,
            CreatedBy = null,
            CreatedAt = new DateTime(2026, 11, 2, 18, 30, 0, DateTimeKind.Utc),
        });
        await _db.SaveChangesAsync(Ct);
        _db.ChangeTracker.Clear();
        return id;
    }

    private static SharedGame NewGame(Guid? createdBy) => SharedGame.Create(
        "Catan", 1995, "Si commercia e si costruisce", 3, 4, 90, 10, 2.3m, 7.1m,
        "https://example.com/catan.jpg", "https://example.com/catan-thumb.jpg", rules: null, createdBy);
}
