using Api.BoundedContexts.GameManagement.Application.Queries.PlayRecords;
using Api.BoundedContexts.GameManagement.Application.Services;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.Infrastructure.Entities.GameManagement;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Api.Tests.Integration.GameManagement;

/// <summary>
/// The rank of the player statistics on Postgres (#4755). The rank counts, for every user, the plays they recorded and
/// won, and it counts them in SQL with <c>PlayRecordOutcomeCalculator.WonByItsCreator</c>: the unit tests run that
/// rule on the InMemory provider, which evaluates it in .NET and so proves neither that EF translates it nor what
/// Postgres does with it (<c>lower()</c>, a sum over no row). Here the same plays go through Postgres.
/// <para>
/// One test: the rank reads every user of the database, so a second test would be ranked against the first one's users.
/// </para>
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "4755")]
public sealed class PlayerStatisticsLeaderboardRankPostgresTests(PlayRecordMigratedDatabase database)
    : IClassFixture<PlayRecordMigratedDatabase>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task LeaderboardRank_CountsInPostgresThePlaysEachUserWon()
    {
        // Arrange — the caller won one play; four users won two each, in the four ways a play is won; three users
        // won none, in the three ways a play has no winner of theirs.
        var caller = await database.SeedUserAsync();
        var onTotals = await database.SeedUserAsync();
        var flagged = await database.SeedUserAsync();
        var sharingFirst = await database.SeedUserAsync();
        var overAnEmptySeat = await database.SeedUserAsync();
        var lost = await database.SeedUserAsync();
        var allEven = await database.SeedUserAsync();
        var alone = await database.SeedUserAsync();

        await using (var context = database.CreateDbContext())
        {
            context.PlayRecords.Add(Play(caller, Seat(caller, ("points", 30)), Guest(("points", 20))));
            for (var i = 0; i < 2; i++)
            {
                context.PlayRecords.Add(Play(onTotals, Seat(onTotals, ("points", 40), ("bonus", 5)), Guest(("points", 44))));
                context.PlayRecords.Add(Play(flagged, Seat(flagged, ("Wins", 1), ("points", 1)), Guest(("Wins", 0), ("points", 90))));
                context.PlayRecords.Add(Play(sharingFirst, Seat(sharingFirst, ("points", 50)), Guest(("points", 50)), Guest(("points", 10))));
                // A seat without scores counts zero: a win only if Postgres sums no row as 0, not as NULL.
                context.PlayRecords.Add(Play(overAnEmptySeat, Seat(overAnEmptySeat, ("points", 5)), Guest()));
            }

            for (var i = 0; i < 3; i++)
            {
                context.PlayRecords.Add(Play(lost, Seat(lost, ("points", 10)), Guest(("points", 40))));
                context.PlayRecords.Add(Play(allEven, Seat(allEven, ("points", 12)), Guest(("points", 12))));
                context.PlayRecords.Add(Play(alone, Seat(alone, ("points", 80))));
            }

            await context.SaveChangesAsync(Ct);
        }

        // Act
        await using var read = database.CreateDbContext();
        var handler = new GetPlayerStatisticsQueryHandler(read, new KeyRecordingHybridCache());
        var result = await handler.Handle(new GetPlayerStatisticsQuery(caller), Ct);

        // Assert — the plays each user won, as Postgres counts them: the rank alone could hide two errors that cancel out
        var wonInSql = await read.PlayRecords
            .Where(PlayRecordOutcomeCalculator.WonByItsCreator)
            .GroupBy(r => r.CreatedByUserId!.Value)
            .Select(g => new { UserId = g.Key, Plays = g.Count() })
            .ToDictionaryAsync(x => x.UserId, x => x.Plays, Ct);
        wonInSql.Should().BeEquivalentTo(new Dictionary<Guid, int>
        {
            [caller] = 1,
            [onTotals] = 2,
            [flagged] = 2,
            [sharingFirst] = 2,
            [overAnEmptySeat] = 2,
        });

        // The four users with two wins are ahead; the three with none are not
        result.TotalWins.Should().Be(1);
        result.LeaderboardRank.Should().Be(5);
    }

    private PlayRecordEntity Play(Guid creator, params RecordPlayerEntity[] players)
    {
        var now = database.Time.UtcNow;
        var record = new PlayRecordEntity
        {
            Id = Guid.NewGuid(),
            GameName = "Gioco libero",
            CreatedByUserId = creator,
            Visibility = (int)PlayRecordVisibility.Private,
            SessionDate = now.AddDays(-1),
            Status = (int)PlayRecordStatus.Completed,
            ScoringConfigJson = """{"Dimensions":["points"],"Units":{"points":"pts"}}""",
            CreatedAt = now,
            UpdatedAt = now,
        };

        foreach (var player in players)
        {
            player.PlayRecordId = record.Id;
            record.Players.Add(player);
        }

        return record;
    }

    private static RecordPlayerEntity Seat(Guid userId, params (string Dimension, int Value)[] scores)
    {
        var seat = Guest(scores);
        seat.UserId = userId;
        return seat;
    }

    private static RecordPlayerEntity Guest(params (string Dimension, int Value)[] scores)
    {
        var id = Guid.NewGuid();
        return new RecordPlayerEntity
        {
            Id = id,
            DisplayName = $"Giocatore {id:N}",
            Scores = scores.Select(s => new RecordScoreEntity
            {
                Id = Guid.NewGuid(),
                RecordPlayerId = id,
                Dimension = s.Dimension,
                Value = s.Value,
            }).ToList(),
        };
    }
}
