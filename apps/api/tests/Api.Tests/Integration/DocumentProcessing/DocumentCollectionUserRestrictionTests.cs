using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Entities.Authentication;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Api.Tests.Integration.DocumentProcessing;

/// <summary>
/// Integration tests for the DocumentCollection → user foreign key.
/// The key was RESTRICT, hence the class name; since #5369 it is CASCADE: a collection is its creator's own data,
/// and goes with the account.
/// </summary>
[Trait("Category", TestCategories.Integration)]
[Collection("Integration-GroupA")]
public class DocumentCollectionUserRestrictionTests : IAsyncLifetime
{
    private readonly SharedTestcontainersFixture _fixture;
    private MeepleAiDbContext? _dbContext;
    private string? _connectionString;
    private readonly string _databaseName = $"test_doccol_user_{Guid.NewGuid():N}";

    public DocumentCollectionUserRestrictionTests(SharedTestcontainersFixture fixture)
    {
        _fixture = fixture;
    }

    public async ValueTask InitializeAsync()
    {
        _connectionString = await _fixture.CreateIsolatedDatabaseAsync(_databaseName);
        await TestcontainersWaitHelpers.WaitForPostgresReadyAsync(_connectionString);
        _dbContext = await Api.Tests.Infrastructure.TestHelpers.CreateDbContextAndMigrateAsync(_connectionString);
    }

    public async ValueTask DisposeAsync()
    {
        if (_dbContext != null) await _dbContext.DisposeAsync();
        await _fixture.DropIsolatedDatabaseAsync(_databaseName);
    }

    [Fact]
    public async Task DeleteUser_WithCreatedDocumentCollections_DeletesThemWithTheAccount()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var user = new UserEntity { Id = userId, Email = "creator@test.com", DisplayName = "Creator", Role = "User" };
        var gameId = Guid.NewGuid();
        var game = new SharedGameEntity { Id = gameId, Title = "Gloomhaven" };

        _dbContext!.Users.Add(user);
        _dbContext.SharedGames.Add(game);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        var collectionId = Guid.NewGuid();
        var collection = new DocumentCollectionEntity
        {
            Id = collectionId,
            SharedGameId = gameId, // FK_document_collections_shared_games_SharedGameId (IsRequired)
            Name = "Gloomhaven Campaign Rules",
            Description = "User-created collection",
            CreatedByUserId = userId,
            DocumentsJson = "[\"doc1.pdf\", \"doc2.pdf\"]"
        };
        _dbContext.DocumentCollections.Add(collection);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // #5369: la regola si misura nel database, non nel tracker di EF: si stacca tutto e si cancella la riga.
        _dbContext.ChangeTracker.Clear();
        await _dbContext.Users.IgnoreQueryFilters()
            .Where(u => u.Id == userId)
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);

        // Assert - the collection goes with its creator, the game stays
        (await _dbContext.DocumentCollections.AsNoTracking()
            .AnyAsync(c => c.Id == collectionId, TestContext.Current.CancellationToken))
            .Should().BeFalse();
        (await _dbContext.SharedGames.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(g => g.Id == gameId, TestContext.Current.CancellationToken))
            .Should().BeTrue();
    }

    [Fact]
    public async Task DeleteUser_WithMultipleCreatedCollections_DeletesAllOfThem()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var user = new UserEntity { Id = userId, Email = "prolific@test.com", DisplayName = "Prolific", Role = "User" };
        var game1Id = Guid.NewGuid();
        var game1 = new SharedGameEntity { Id = game1Id, Title = "Terraforming Mars" };
        var game2Id = Guid.NewGuid();
        var game2 = new SharedGameEntity { Id = game2Id, Title = "Spirit Island" };

        _dbContext!.Users.Add(user);
        _dbContext.SharedGames.AddRange(game1, game2);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        var collection1 = new DocumentCollectionEntity { Id = Guid.NewGuid(), SharedGameId = game1Id, Name = "TM Collection 1", CreatedByUserId = userId, DocumentsJson = "[]" };
        var collection2 = new DocumentCollectionEntity { Id = Guid.NewGuid(), SharedGameId = game2Id, Name = "SI Collection 1", CreatedByUserId = userId, DocumentsJson = "[]" };
        var collection3 = new DocumentCollectionEntity { Id = Guid.NewGuid(), SharedGameId = game1Id, Name = "TM Collection 2", CreatedByUserId = userId, DocumentsJson = "[]" };

        _dbContext.DocumentCollections.AddRange(collection1, collection2, collection3);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // #5369: la regola si misura nel database, non nel tracker di EF: si stacca tutto e si cancella la riga.
        _dbContext.ChangeTracker.Clear();
        await _dbContext.Users.IgnoreQueryFilters()
            .Where(u => u.Id == userId)
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);

        // Assert
        (await _dbContext.DocumentCollections.AsNoTracking()
            .CountAsync(c => c.CreatedByUserId == userId, TestContext.Current.CancellationToken))
            .Should().Be(0);
    }

    [Fact]
    public async Task DeleteUser_WithNoDocumentCollections_Succeeds()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var user = new UserEntity { Id = userId, Email = "nocollections@test.com", DisplayName = "No Collections", Role = "User" };

        _dbContext!.Users.Add(user);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Act - Delete user with no collections
        _dbContext.Users.Remove(user);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Assert
        var deletedUser = await _dbContext.Users.FindAsync(userId);
        deletedUser.Should().BeNull();
    }

    [Fact]
    public async Task DeleteDocumentCollection_ThenDeleteUser_Succeeds()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var user = new UserEntity { Id = userId, Email = "cleanup@test.com", DisplayName = "Cleanup", Role = "User" };
        var gameId = Guid.NewGuid();
        // DocumentCollection.SharedGameId FKs to shared_games (not games), so seed a SharedGameEntity.
        var sharedGame = new Api.Infrastructure.Entities.SharedGameCatalog.SharedGameEntity
        {
            Id = gameId,
            Title = "Pandemic",
        };

        _dbContext!.Users.Add(user);
        _dbContext.SharedGames.Add(sharedGame);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        var collectionId = Guid.NewGuid();
        var collection = new DocumentCollectionEntity
        {
            Id = collectionId,
            SharedGameId = sharedGame.Id, // FK_document_collections_shared_games_SharedGameId (IsRequired)
            Name = "Pandemic Rules",
            CreatedByUserId = userId,
            DocumentsJson = "[]"
        };
        _dbContext.DocumentCollections.Add(collection);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Act - Delete collection first, then user
        _dbContext.DocumentCollections.Remove(collection);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        _dbContext.Users.Remove(user);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Assert - Both deleted successfully
        var deletedCollection = await _dbContext.DocumentCollections.FindAsync(collectionId);
        deletedCollection.Should().BeNull();

        var deletedUser = await _dbContext.Users.FindAsync(userId);
        deletedUser.Should().BeNull();
    }

    [Fact]
    public async Task GetDocumentCollections_ByCreatedByUserId_ReturnsUserCollections()
    {
        // Arrange
        var user1Id = Guid.NewGuid();
        var user1 = new UserEntity { Id = user1Id, Email = "user1@test.com", DisplayName = "User 1", Role = "User" };
        var user2Id = Guid.NewGuid();
        var user2 = new UserEntity { Id = user2Id, Email = "user2@test.com", DisplayName = "User 2", Role = "User" };
        var gameId = Guid.NewGuid();
        var game = new SharedGameEntity { Id = gameId, Title = "Root" };

        _dbContext!.Users.AddRange(user1, user2);
        _dbContext.SharedGames.Add(game);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        var user1Collection = new DocumentCollectionEntity { Id = Guid.NewGuid(), SharedGameId = gameId, Name = "User1 Collection", CreatedByUserId = user1Id, DocumentsJson = "[]" };
        var user2Collection = new DocumentCollectionEntity { Id = Guid.NewGuid(), SharedGameId = gameId, Name = "User2 Collection", CreatedByUserId = user2Id, DocumentsJson = "[]" };

        _dbContext.DocumentCollections.AddRange(user1Collection, user2Collection);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Act
        var user1Collections = await _dbContext.DocumentCollections
            .Where(dc => dc.CreatedByUserId == user1Id)
            .ToListAsync(TestContext.Current.CancellationToken);

        // Assert
        user1Collections.Should().HaveCount(1);
        user1Collections.First().Name.Should().Be("User1 Collection");
    }
}
