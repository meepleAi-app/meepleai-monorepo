using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.GameManagement;
using Api.Infrastructure.Entities.SessionTracking;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Migrations;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.Integration.GameManagement;

/// <summary>
/// #5383 — the migration <see cref="RenameAddressLikeNameCopies"/>, the very SQL it runs, on Postgres. A copy of a
/// user's name with an «@» — a seat at a live game, a participant of a tracking session, a player of a play record —
/// takes the user's profile name, cut to the domain's limit, unique in its game; «Giocatore» when the profile still has
/// an «@». The guests keep theirs.
/// </summary>
[Collection("Integration-GroupB")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5383")]
public sealed class RenameAddressLikeNameCopiesIntegrationTests : IAsyncLifetime
{
    /// <summary>Where a copy of the name lives.</summary>
    public enum Copy
    {
        Seat,
        Participant,
        RecordPlayer,
    }

    private readonly SharedTestcontainersFixture _fixture;
    private string _databaseName = string.Empty;
    private ServiceProvider? _serviceProvider;
    private Guid _ownerId;
    private Guid _sharedGameId;
    private int _joinOrder;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public RenameAddressLikeNameCopiesIntegrationTests(SharedTestcontainersFixture fixture) => _fixture = fixture;

    public static TheoryData<Copy> Copies => new() { Copy.Seat, Copy.Participant, Copy.RecordPlayer };

    public async ValueTask InitializeAsync()
    {
        _databaseName = $"test_copies5383_{Guid.NewGuid():N}";
        var connectionString = await _fixture.CreateIsolatedDatabaseAsync(_databaseName);
        _serviceProvider = IntegrationServiceCollectionBuilder.CreateBase(connectionString).BuildServiceProvider();

        // The migrations run the rename too, on empty tables: the block has to parse and run as a migration.
        await using (var scope = _serviceProvider.CreateAsyncScope())
        {
            await TestMigrationHelper.MigrateWithRetryAsync(scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>(), Ct);
        }

        _ownerId = await InsertUserAsync("Owner");

        // A tracking session needs a game of the catalog (game_id is NOT NULL).
        await using (var scope = _serviceProvider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            _sharedGameId = Guid.NewGuid();
            db.SharedGames.Add(new SharedGameEntity
            {
                Id = _sharedGameId,
                Title = "Brass",
                YearPublished = 2018,
                MinPlayers = 2,
                MaxPlayers = 4,
                PlayingTimeMinutes = 120,
                MinAge = 14,
                ImageUrl = string.Empty,
                ThumbnailUrl = string.Empty,
                Description = string.Empty,
                CreatedBy = _ownerId,
                CreatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync(Ct);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_serviceProvider is not null)
            await _serviceProvider.DisposeAsync();
        try { await _fixture.DropIsolatedDatabaseAsync(_databaseName); }
        catch { /* ignore cleanup errors */ }
    }

    [Theory]
    [MemberData(nameof(Copies))]
    public async Task ALinkedCopyWithAnAt_TakesTheProfileName(Copy copy)
    {
        var game = await InsertGameAsync(copy);
        var userId = await InsertUserAsync("Marta Rossi");
        var row = await InsertCopyAsync(copy, game, userId, "marta.rossi@vecchio.it");

        await RenameAsync();

        (await ReadNameAsync(copy, row)).Should().Be("Marta Rossi");
    }

    [Theory]
    [MemberData(nameof(Copies))]
    public async Task AGuestWithAnAt_KeepsIt(Copy copy)
    {
        // A guest's name is what they typed, and the close of a night finds their seat by it.
        var game = await InsertGameAsync(copy);
        var row = await InsertCopyAsync(copy, game, userId: null, "ospite@casa.it");

        await RenameAsync();

        (await ReadNameAsync(copy, row)).Should().Be("ospite@casa.it");
    }

    [Theory]
    [MemberData(nameof(Copies))]
    public async Task ALinkedCopyWithoutAnAt_Stays(Copy copy)
    {
        var game = await InsertGameAsync(copy);
        var userId = await InsertUserAsync("Marta Rossi");
        var row = await InsertCopyAsync(copy, game, userId, "Marta");

        await RenameAsync();

        (await ReadNameAsync(copy, row)).Should().Be("Marta");
    }

    [Theory]
    [MemberData(nameof(Copies))]
    public async Task TheAtsDrawnAsOne_AreCopiesWithAnAtToo(Copy copy)
    {
        var game = await InsertGameAsync(copy);
        var fullwidth = await InsertCopyAsync(copy, game, await InsertUserAsync("Anna"), "anna" + Cp(0xFF20) + "casa.it");
        var small = await InsertCopyAsync(copy, game, await InsertUserAsync("Luca"), "luca" + Cp(0xFE6B) + "casa.it");

        await RenameAsync();

        (await ReadNameAsync(copy, fullwidth)).Should().Be("Anna");
        (await ReadNameAsync(copy, small)).Should().Be("Luca");
    }

    [Theory]
    [MemberData(nameof(Copies))]
    public async Task AProfileThatStillHasAnAt_OrIsBlank_GivesGiocatore(Copy copy)
    {
        var game = await InsertGameAsync(copy);
        var withAnAt = await InsertCopyAsync(copy, game, await InsertUserAsync("old@provider.it"), "old@provider.it");
        var blank = await InsertCopyAsync(copy, game, await InsertUserAsync("   "), "blank@provider.it");

        await RenameAsync();

        // Both fall back to the same name in one game: the second takes the suffix.
        new[] { await ReadNameAsync(copy, withAnAt), await ReadNameAsync(copy, blank) }
            .Should().BeEquivalentTo("Giocatore", "Giocatore (2)");
    }

    [Theory]
    [MemberData(nameof(Copies))]
    public async Task AProfileWithAnAtDrawnAsOne_OrOfWhiteSpaceOnly_GivesGiocatore(Copy copy)
    {
        // White space as .NET trims it: a tab and a no-break space leave nothing, as LiveSessionPlayer would see it.
        var game = await InsertGameAsync(copy);
        var fullwidth = await InsertCopyAsync(copy, game, await InsertUserAsync("anna" + Cp(0xFF20) + "casa.it"), "anna@casa.it");
        var white = await InsertCopyAsync(copy, game, await InsertUserAsync("\t" + Cp(0xA0) + Cp(0x3000)), "luca@casa.it");

        await RenameAsync();

        new[] { await ReadNameAsync(copy, fullwidth), await ReadNameAsync(copy, white) }
            .Should().BeEquivalentTo("Giocatore", "Giocatore (2)");
    }

    [Theory]
    [MemberData(nameof(Copies))]
    public async Task AProfileEndingInANoBreakSpace_IsTrimmed_AndMeetsTheSameNameInTheGame(Copy copy)
    {
        // PlayRecord.AddPlayer trims with String.Trim(): «Marta» with a no-break space around it is «Marta», in the profile
        // and in the name already at the table.
        var game = await InsertGameAsync(copy);
        await InsertCopyAsync(copy, game, userId: null, "Marta" + Cp(0xA0));
        var row = await InsertCopyAsync(copy, game, await InsertUserAsync(Cp(0xA0) + "Marta" + Cp(0xA0)), "marta@casa.it");

        await RenameAsync();

        (await ReadNameAsync(copy, row)).Should().Be("Marta (2)");
    }

    [Theory]
    [MemberData(nameof(Copies))]
    public async Task ANameTakenInTheSameGame_GetsTheNextSuffix_IgnoringCaseAndOuterSpaces(Copy copy)
    {
        // PlayRecord.AddPlayer refuses a second player of the same name: a duplicate would fail the close of the live
        // game, and its record would not be made.
        var game = await InsertGameAsync(copy);
        await InsertCopyAsync(copy, game, userId: null, "  marta rossi ");
        await InsertCopyAsync(copy, game, userId: null, "Marta Rossi (2)");
        var row = await InsertCopyAsync(copy, game, await InsertUserAsync("Marta Rossi"), "marta.rossi@vecchio.it");

        await RenameAsync();

        (await ReadNameAsync(copy, row)).Should().Be("Marta Rossi (3)");
    }

    [Theory]
    [MemberData(nameof(Copies))]
    public async Task TheSameNameInAnotherGame_DoesNotCount(Copy copy)
    {
        var other = await InsertGameAsync(copy);
        await InsertCopyAsync(copy, other, userId: null, "Marta Rossi");
        var game = await InsertGameAsync(copy);
        var row = await InsertCopyAsync(copy, game, await InsertUserAsync("Marta Rossi"), "marta.rossi@vecchio.it");

        await RenameAsync();

        (await ReadNameAsync(copy, row)).Should().Be("Marta Rossi");
    }

    [Theory]
    [InlineData(Copy.Seat, 50)]
    [InlineData(Copy.Participant, 50)]
    [InlineData(Copy.RecordPlayer, 255)]
    public async Task ALongProfileName_IsCutToTheDomainLimit_InUtf16Units_WithoutHalfACharacter(Copy copy, int limit)
    {
        // A seat over 50 would make LiveSessionPlayer refuse it when the game is read again. An emoji counts two, as
        // .NET counts it; Postgres counts it one.
        var die = Cp(0x1F3B2);
        var profile = "M" + string.Concat(Enumerable.Repeat(die, 64)) + "!";
        var game = await InsertGameAsync(copy);
        var row = await InsertCopyAsync(copy, game, await InsertUserAsync(profile), "marta.rossi@vecchio.it");

        await RenameAsync();

        var expected = limit >= profile.Length ? profile : "M" + string.Concat(Enumerable.Repeat(die, (limit - 1) / 2));
        (await ReadNameAsync(copy, row)).Should().Be(expected);
    }

    [Fact]
    public async Task ASuffix_CutsTheNameBeforeIt_SoTheWholeStaysWithinTheLimit()
    {
        var name = new string('m', 50);
        var game = await InsertGameAsync(Copy.Seat);
        await InsertCopyAsync(Copy.Seat, game, userId: null, name);
        var row = await InsertCopyAsync(Copy.Seat, game, await InsertUserAsync(name), "marta.rossi@vecchio.it");

        await RenameAsync();

        (await ReadNameAsync(Copy.Seat, row)).Should().Be(new string('m', 46) + " (2)");
    }

    [Fact]
    public async Task ACutThatEndsOnASpace_LeavesNoSpaceAtTheEnd()
    {
        var profile = new string('a', 49) + " " + new string('b', 10);
        var game = await InsertGameAsync(Copy.Seat);
        var row = await InsertCopyAsync(Copy.Seat, game, await InsertUserAsync(profile), "marta.rossi@vecchio.it");

        await RenameAsync();

        (await ReadNameAsync(Copy.Seat, row)).Should().Be(new string('a', 49));
    }

    [Fact]
    public async Task ASuffix_NeverCutsACharacterInHalf()
    {
        // 46 units beside « (2)»: «M» and 22 dice are 45, a 23rd die would be 47.
        var die = Cp(0x1F3B2);
        var profile = "M" + string.Concat(Enumerable.Repeat(die, 30));
        var firstCut = "M" + string.Concat(Enumerable.Repeat(die, 24));
        var game = await InsertGameAsync(Copy.Seat);
        await InsertCopyAsync(Copy.Seat, game, userId: null, firstCut);
        var row = await InsertCopyAsync(Copy.Seat, game, await InsertUserAsync(profile), "marta.rossi@vecchio.it");

        await RenameAsync();

        (await ReadNameAsync(Copy.Seat, row)).Should().Be("M" + string.Concat(Enumerable.Repeat(die, 22)) + " (2)");
    }

    [Fact]
    public async Task EveryCopyOfOneUser_IsRenamed_AndASecondRunChangesNothing()
    {
        var userId = await InsertUserAsync("Marta Rossi");
        var seat = await InsertCopyAsync(Copy.Seat, await InsertGameAsync(Copy.Seat), userId, "marta.rossi@vecchio.it");
        var participant = await InsertCopyAsync(Copy.Participant, await InsertGameAsync(Copy.Participant), userId, "Marta (marta.rossi@vecchio.it)");
        var player = await InsertCopyAsync(Copy.RecordPlayer, await InsertGameAsync(Copy.RecordPlayer), userId, "marta.rossi@vecchio.it");
        var sameGame = await InsertGameAsync(Copy.Seat);
        var first = await InsertCopyAsync(Copy.Seat, sameGame, await InsertUserAsync("old@provider.it"), "old@provider.it");
        var second = await InsertCopyAsync(Copy.Seat, sameGame, await InsertUserAsync("old2@provider.it"), "old2@provider.it");

        await RenameAsync();
        var afterFirstRun = await ReadAllAsync();
        await RenameAsync();

        afterFirstRun[..3].Should().Equal("Marta Rossi", "Marta Rossi", "Marta Rossi");
        // Which of the two takes the suffix depends on the order of their ids.
        afterFirstRun[3..].Should().BeEquivalentTo("Giocatore", "Giocatore (2)");
        (await ReadAllAsync()).Should().Equal(afterFirstRun);

        async Task<string[]> ReadAllAsync() =>
        [
            await ReadNameAsync(Copy.Seat, seat),
            await ReadNameAsync(Copy.Participant, participant),
            await ReadNameAsync(Copy.RecordPlayer, player),
            await ReadNameAsync(Copy.Seat, first),
            await ReadNameAsync(Copy.Seat, second),
        ];
    }

    private static string Cp(int codePoint) => char.ConvertFromUtf32(codePoint);

    private async Task RenameAsync()
    {
        await using var scope = _serviceProvider!.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>().Database
            .ExecuteSqlRawAsync(RenameAddressLikeNameCopies.RenameSql, Ct);
    }

    private async Task<Guid> InsertGameAsync(Copy copy)
    {
        var id = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await using var scope = _serviceProvider!.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        switch (copy)
        {
            case Copy.Seat:
                db.LiveGameSessions.Add(new LiveGameSessionEntity
                {
                    Id = id,
                    SessionCode = id.ToString("N")[..6].ToUpperInvariant(),
                    GameName = "Partita di prova",
                    CreatedByUserId = _ownerId,
                    CreatedAt = now,
                    UpdatedAt = now,
                    ScoringConfigJson = """{"enabledDimensions":["points"],"dimensionUnits":{"points":"pts"}}""",
                });
                break;
            case Copy.Participant:
                db.Set<SessionEntity>().Add(new SessionEntity
                {
                    Id = id,
                    UserId = _ownerId,
                    GameId = _sharedGameId,
                    SessionCode = id.ToString("N")[..6].ToUpperInvariant(),
                    SessionType = "Standard",
                    Status = "Active",
                    SessionDate = now,
                    CreatedAt = now,
                    CreatedBy = _ownerId,
                });
                break;
            default:
                db.PlayRecords.Add(new PlayRecordEntity
                {
                    Id = id,
                    CreatedByUserId = _ownerId,
                    GameName = "Partita di prova",
                    SessionDate = now,
                    Status = 2,
                    ScoringConfigJson = "{}",
                    CreatedAt = now,
                    UpdatedAt = now,
                });
                break;
        }

        await db.SaveChangesAsync(Ct);
        return id;
    }

    private async Task<Guid> InsertCopyAsync(Copy copy, Guid game, Guid? userId, string displayName)
    {
        var id = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await using var scope = _serviceProvider!.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        switch (copy)
        {
            case Copy.Seat:
                db.SessionPlayers.Add(new SessionPlayerEntity
                {
                    Id = id,
                    LiveGameSessionId = game,
                    UserId = userId,
                    DisplayName = displayName,
                    Color = "Red",
                    Role = userId is null ? "Player" : "Host",
                    JoinedAt = now,
                    IsActive = true,
                });
                break;
            case Copy.Participant:
                db.Set<ParticipantEntity>().Add(new ParticipantEntity
                {
                    Id = id,
                    SessionId = game,
                    UserId = userId,
                    DisplayName = displayName,
                    JoinOrder = ++_joinOrder,
                    CreatedAt = now,
                });
                break;
            default:
                db.RecordPlayers.Add(new RecordPlayerEntity
                {
                    Id = id,
                    PlayRecordId = game,
                    UserId = userId,
                    DisplayName = displayName,
                });
                break;
        }

        await db.SaveChangesAsync(Ct);
        return id;
    }

    private async Task<string> ReadNameAsync(Copy copy, Guid id)
    {
        await using var scope = _serviceProvider!.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return copy switch
        {
            Copy.Seat => await db.SessionPlayers.AsNoTracking().Where(p => p.Id == id).Select(p => p.DisplayName).SingleAsync(Ct),
            Copy.Participant => await db.Set<ParticipantEntity>().AsNoTracking().Where(p => p.Id == id).Select(p => p.DisplayName).SingleAsync(Ct),
            _ => await db.RecordPlayers.AsNoTracking().Where(p => p.Id == id).Select(p => p.DisplayName).SingleAsync(Ct),
        };
    }

    private async Task<Guid> InsertUserAsync(string displayName)
    {
        var id = Guid.NewGuid();
        await using var scope = _serviceProvider!.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        db.Users.Add(new UserEntity
        {
            Id = id,
            Email = $"{id:N}@example.com",
            DisplayName = displayName,
            Role = "user",
            Tier = "free",
            CreatedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(Ct);
        return id;
    }
}
