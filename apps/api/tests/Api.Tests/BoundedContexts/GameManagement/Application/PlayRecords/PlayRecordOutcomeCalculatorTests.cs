using Api.BoundedContexts.GameManagement.Application.Services;
using Api.Infrastructure.Entities.GameManagement;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.GameManagement.Application.PlayRecords;

/// <summary>
/// Unit tests for <see cref="PlayRecordOutcomeCalculator"/>.
/// Tests the pure static helper that computes outcome fields from EF entities.
/// Issue #1663: Phase 1 – reskin-required fields computed on read.
/// #4755: without a "wins" dimension — which neither the live session nor the manual form writes — the winner is the
/// highest total, as in the live session. #1663 called those plays cooperative, and its tests said so.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "1663")]
[Trait("Issue", "4755")]
public class PlayRecordOutcomeCalculatorTests
{
    #region WinnerPlayerIds

    [Fact]
    public void WinnerPlayerIds_OnePlayerWithWins1_ReturnsOnlyThatPlayer()
    {
        // Arrange
        var winner = MakePlayer(Guid.NewGuid(), ("wins", 1));
        var loser = MakePlayer(Guid.NewGuid(), ("wins", 0));
        var noScore = MakePlayer(Guid.NewGuid());

        // Act
        var result = PlayRecordOutcomeCalculator.WinnerPlayerIds([winner, loser, noScore]);

        // Assert
        result.Should().ContainSingle().Which.Should().Be(winner.Id);
    }

    [Fact]
    public void WinnerPlayerIds_TwoPlayersWithWins1_ReturnsBothIds()
    {
        // Arrange — tie: two winners
        var player1 = MakePlayer(Guid.NewGuid(), ("wins", 1));
        var player2 = MakePlayer(Guid.NewGuid(), ("wins", 1));

        // Act
        var result = PlayRecordOutcomeCalculator.WinnerPlayerIds([player1, player2]);

        // Assert
        result.Should().HaveCount(2)
            .And.Contain(player1.Id)
            .And.Contain(player2.Id);
    }

    [Fact]
    public void WinnerPlayerIds_WithoutWins_TheHighestTotalWins()
    {
        // Arrange — #4755: the play a live session or the manual form records, points only
        var player1 = MakePlayer(Guid.NewGuid(), ("points", 42));
        var player2 = MakePlayer(Guid.NewGuid(), ("points", 30));

        // Act
        var result = PlayRecordOutcomeCalculator.WinnerPlayerIds([player1, player2]);

        // Assert
        result.Should().ContainSingle().Which.Should().Be(player1.Id);
    }

    [Fact]
    public void WinnerPlayerIds_WithoutWins_TheFirstPlaceSharedIsATieOfItsPlayers()
    {
        var first1 = MakePlayer(Guid.NewGuid(), ("points", 10));
        var first2 = MakePlayer(Guid.NewGuid(), ("points", 10));
        var third = MakePlayer(Guid.NewGuid(), ("points", 7));

        var result = PlayRecordOutcomeCalculator.WinnerPlayerIds([first1, third, first2]);

        result.Should().HaveCount(2).And.Contain(first1.Id).And.Contain(first2.Id);
    }

    [Fact]
    public void WinnerPlayerIds_WithoutWins_EveryoneOnTheSameTotalHasNoWinner()
    {
        // Arrange — a cooperative game with a team score, or a tie of everyone: nothing tells them apart
        var player1 = MakePlayer(Guid.NewGuid(), ("points", 12));
        var player2 = MakePlayer(Guid.NewGuid(), ("points", 12));

        var result = PlayRecordOutcomeCalculator.WinnerPlayerIds([player1, player2]);

        result.Should().BeEmpty();
    }

    [Fact]
    public void WinnerPlayerIds_WithoutWins_AllZeroHasNoWinner()
    {
        var player1 = MakePlayer(Guid.NewGuid(), ("points", 0));
        var player2 = MakePlayer(Guid.NewGuid(), ("points", 0));

        var result = PlayRecordOutcomeCalculator.WinnerPlayerIds([player1, player2]);

        result.Should().BeEmpty();
    }

    [Fact]
    public void WinnerPlayerIds_WithoutWins_ASolePlayerHasNoWinner()
    {
        var solo = MakePlayer(Guid.NewGuid(), ("points", 80));

        var result = PlayRecordOutcomeCalculator.WinnerPlayerIds([solo]);

        result.Should().BeEmpty();
    }

    [Fact]
    public void WinnerPlayerIds_WithoutWins_APlayerWithoutScoresCountsZero()
    {
        // Arrange — as in the live session, where every seated player has a total, 0 when nothing was scored
        var scorer = MakePlayer(Guid.NewGuid(), ("points", 5));
        var silent = MakePlayer(Guid.NewGuid());

        var result = PlayRecordOutcomeCalculator.WinnerPlayerIds([silent, scorer]);

        result.Should().ContainSingle().Which.Should().Be(scorer.Id);
    }

    [Fact]
    public void WinnerPlayerIds_WithoutAnyScore_HasNoWinner()
    {
        var player1 = MakePlayer(Guid.NewGuid());
        var player2 = MakePlayer(Guid.NewGuid());

        var result = PlayRecordOutcomeCalculator.WinnerPlayerIds([player1, player2]);

        result.Should().BeEmpty();
    }

    [Fact]
    public void WinnerPlayerIds_WithoutWins_NegativeTotalsStillHaveAHighest()
    {
        var less = MakePlayer(Guid.NewGuid(), ("points", -5));
        var more = MakePlayer(Guid.NewGuid(), ("points", -3));

        var result = PlayRecordOutcomeCalculator.WinnerPlayerIds([less, more]);

        result.Should().ContainSingle().Which.Should().Be(more.Id);
    }

    [Fact]
    public void WinnerPlayerIds_WithoutWins_TheTotalIsTheSumOfTheDimensions()
    {
        // Arrange — 30 + 25 against 50: the live session ranks on the sum of every dimension
        var twoDimensions = MakePlayer(Guid.NewGuid(), ("points", 30), ("bonus", 25));
        var oneDimension = MakePlayer(Guid.NewGuid(), ("points", 50));

        var result = PlayRecordOutcomeCalculator.WinnerPlayerIds([oneDimension, twoDimensions]);

        result.Should().ContainSingle().Which.Should().Be(twoDimensions.Id);
    }

    [Fact]
    public void WinnerPlayerIds_WinsDimensionPresent_DecidesOverTheTotals()
    {
        // Arrange — a record that says who won keeps saying it, whatever the points
        var flagged = MakePlayer(Guid.NewGuid(), ("wins", 1), ("points", 10));
        var higher = MakePlayer(Guid.NewGuid(), ("wins", 0), ("points", 100));

        var result = PlayRecordOutcomeCalculator.WinnerPlayerIds([higher, flagged]);

        result.Should().ContainSingle().Which.Should().Be(flagged.Id);
    }

    [Fact]
    public void WinnerPlayerIds_WinsDimensionExistsButValue0_NotIncluded()
    {
        // Arrange — "wins" dimension present but value = 0 (did not win)
        var player = MakePlayer(Guid.NewGuid(), ("wins", 0));

        // Act
        var result = PlayRecordOutcomeCalculator.WinnerPlayerIds([player]);

        // Assert
        result.Should().BeEmpty();
    }

    [Fact]
    public void WinnerPlayerIds_WinsDimensionCaseInsensitive_Detected()
    {
        // Arrange — dimension stored as "Wins" (mixed case)
        var player = MakePlayerWithRawDimension(Guid.NewGuid(), "Wins", 1);

        // Act
        var result = PlayRecordOutcomeCalculator.WinnerPlayerIds([player]);

        // Assert — must be detected regardless of casing
        result.Should().ContainSingle().Which.Should().Be(player.Id);
    }

    [Fact]
    public void WinnerPlayerIds_EmptyPlayerList_ReturnsEmpty()
    {
        // Act
        var result = PlayRecordOutcomeCalculator.WinnerPlayerIds([]);

        // Assert
        result.Should().BeEmpty();
    }

    [Fact]
    public void WinnerPlayerIds_NullArgument_ThrowsArgumentNullException()
    {
        // Act & Assert
        var act = () => PlayRecordOutcomeCalculator.WinnerPlayerIds(null!);
        act.Should().Throw<ArgumentNullException>();
    }

    #endregion

    #region OutcomeType

    [Fact]
    public void OutcomeType_AnyPlayerHasWinsDimension_ReturnsCompetitive()
    {
        // Arrange — presence of "wins" dimension = competitive game, regardless of value
        var player1 = MakePlayer(Guid.NewGuid(), ("wins", 1));
        var player2 = MakePlayer(Guid.NewGuid(), ("wins", 0));

        // Act
        var result = PlayRecordOutcomeCalculator.OutcomeType([player1, player2]);

        // Assert
        result.Should().Be("competitive");
    }

    [Fact]
    public void OutcomeType_WithoutWins_AWinnerByTotalIsCompetitive()
    {
        // Arrange — #4755: every live play showed «Cooperativa» for this
        var player1 = MakePlayer(Guid.NewGuid(), ("points", 10));
        var player2 = MakePlayer(Guid.NewGuid());

        // Act
        var result = PlayRecordOutcomeCalculator.OutcomeType([player1, player2]);

        // Assert
        result.Should().Be("competitive");
    }

    [Fact]
    public void OutcomeType_WithoutWins_EveryoneOnTheSameTotalIsNone()
    {
        var player1 = MakePlayer(Guid.NewGuid(), ("points", 12));
        var player2 = MakePlayer(Guid.NewGuid(), ("points", 12));

        var result = PlayRecordOutcomeCalculator.OutcomeType([player1, player2]);

        result.Should().Be("none");
    }

    [Fact]
    public void OutcomeType_WithoutWins_ASolePlayerIsNone()
    {
        var solo = MakePlayer(Guid.NewGuid(), ("points", 80));

        var result = PlayRecordOutcomeCalculator.OutcomeType([solo]);

        result.Should().Be("none");
    }

    [Fact]
    public void OutcomeType_WinsDimensionOnOnlyOnePlayer_ReturnsCompetitive()
    {
        // Arrange — only one player has the "wins" dimension (enough to mark as competitive)
        var winner = MakePlayer(Guid.NewGuid(), ("wins", 1));
        var noScore = MakePlayer(Guid.NewGuid());

        // Act
        var result = PlayRecordOutcomeCalculator.OutcomeType([winner, noScore]);

        // Assert
        result.Should().Be("competitive");
    }

    [Fact]
    public void OutcomeType_EmptyPlayerList_ReturnsNone()
    {
        // Act
        var result = PlayRecordOutcomeCalculator.OutcomeType([]);

        // Assert
        result.Should().Be("none");
    }

    [Fact]
    public void OutcomeType_InProgressRecordNoWinsDimension_ReturnsNone()
    {
        // Arrange — in-progress record: players exist but no wins dimension yet
        var player1 = MakePlayer(Guid.NewGuid());
        var player2 = MakePlayer(Guid.NewGuid());

        // Act
        var result = PlayRecordOutcomeCalculator.OutcomeType([player1, player2]);

        // Assert
        result.Should().Be("none");
    }

    [Fact]
    public void OutcomeType_NullArgument_ThrowsArgumentNullException()
    {
        // Act & Assert
        var act = () => PlayRecordOutcomeCalculator.OutcomeType(null!);
        act.Should().Throw<ArgumentNullException>();
    }

    #endregion

    #region TotalScore

    [Fact]
    public void TotalScore_PlayerHasPointsDimension_ReturnsValue()
    {
        // Arrange
        var player = MakePlayer(Guid.NewGuid(), ("points", 42));

        // Act
        var result = PlayRecordOutcomeCalculator.TotalScore(player);

        // Assert
        result.Should().Be(42);
    }

    [Fact]
    public void TotalScore_PlayerHasOnlyWins_ReturnsNull()
    {
        // Arrange — player has "wins" but no score: "wins" is a flag, not part of the total
        var player = MakePlayer(Guid.NewGuid(), ("wins", 1));

        // Act
        var result = PlayRecordOutcomeCalculator.TotalScore(player);

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public void TotalScore_PlayerHasNoScores_ReturnsNull()
    {
        // Arrange
        var player = MakePlayer(Guid.NewGuid());

        // Act
        var result = PlayRecordOutcomeCalculator.TotalScore(player);

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public void TotalScore_PointsDimensionCaseInsensitive_ReturnsValue()
    {
        // Arrange — dimension stored as "Points" (mixed case)
        var player = MakePlayerWithRawDimension(Guid.NewGuid(), "Points", 99);

        // Act
        var result = PlayRecordOutcomeCalculator.TotalScore(player);

        // Assert
        result.Should().Be(99);
    }

    [Fact]
    public void TotalScore_SumsEveryDimensionButWins()
    {
        // Arrange — #4755: the live session's total is the sum of its dimensions
        var player = MakePlayer(Guid.NewGuid(), ("points", 30), ("bonus", 25), ("wins", 1));

        var result = PlayRecordOutcomeCalculator.TotalScore(player);

        result.Should().Be(55);
    }

    [Fact]
    public void TotalScore_ADimensionThatIsNotPoints_IsTheTotal()
    {
        // Arrange — the wizard before #4156 scored on «Punti»
        var player = MakePlayerWithRawDimension(Guid.NewGuid(), "Punti", 64);

        var result = PlayRecordOutcomeCalculator.TotalScore(player);

        result.Should().Be(64);
    }

    [Fact]
    public void TotalScore_PlayerHasBothWinsAndPoints_ReturnsPointsValue()
    {
        // Arrange
        var player = MakePlayer(Guid.NewGuid(), ("wins", 1), ("points", 42));

        // Act
        var result = PlayRecordOutcomeCalculator.TotalScore(player);

        // Assert
        result.Should().Be(42);
    }

    [Fact]
    public void TotalScore_NullArgument_ThrowsArgumentNullException()
    {
        // Act & Assert
        var act = () => PlayRecordOutcomeCalculator.TotalScore(null!);
        act.Should().Throw<ArgumentNullException>();
    }

    #endregion

    #region WonBy

    [Fact]
    public void WonBy_TheUserOfTheWinningPlayer_ReturnsTrue()
    {
        var userId = Guid.NewGuid();
        var winner = MakePlayer(Guid.NewGuid(), ("points", 40));
        winner.UserId = userId;
        var other = MakePlayer(Guid.NewGuid(), ("points", 20));

        PlayRecordOutcomeCalculator.WonBy([other, winner], userId).Should().BeTrue();
    }

    [Fact]
    public void WonBy_AnotherPlayerWon_ReturnsFalse()
    {
        // Arrange — #4755: the statistics counted a play with a winner as a win of the user, whoever had won
        var userId = Guid.NewGuid();
        var user = MakePlayer(Guid.NewGuid(), ("points", 20));
        user.UserId = userId;
        var winner = MakePlayer(Guid.NewGuid(), ("points", 40));

        PlayRecordOutcomeCalculator.WonBy([user, winner], userId).Should().BeFalse();
    }

    [Fact]
    public void WonBy_ATieOfTheUser_ReturnsTrue()
    {
        var userId = Guid.NewGuid();
        var user = MakePlayer(Guid.NewGuid(), ("points", 40));
        user.UserId = userId;
        var tied = MakePlayer(Guid.NewGuid(), ("points", 40));
        var last = MakePlayer(Guid.NewGuid(), ("points", 10));

        PlayRecordOutcomeCalculator.WonBy([user, tied, last], userId).Should().BeTrue();
    }

    [Fact]
    public void WonBy_NoWinner_ReturnsFalse()
    {
        var userId = Guid.NewGuid();
        var user = MakePlayer(Guid.NewGuid(), ("points", 12));
        user.UserId = userId;
        var other = MakePlayer(Guid.NewGuid(), ("points", 12));

        PlayRecordOutcomeCalculator.WonBy([user, other], userId).Should().BeFalse();
    }

    [Fact]
    public void WonBy_TheUserIsNotAPlayer_ReturnsFalse()
    {
        var winner = MakePlayer(Guid.NewGuid(), ("wins", 1));
        winner.UserId = Guid.NewGuid();

        PlayRecordOutcomeCalculator.WonBy([winner], Guid.NewGuid()).Should().BeFalse();
    }

    [Fact]
    public void WonBy_NullArgument_ThrowsArgumentNullException()
    {
        var act = () => PlayRecordOutcomeCalculator.WonBy(null!, Guid.NewGuid());
        act.Should().Throw<ArgumentNullException>();
    }

    #endregion

    #region WonByItsCreator

    /// <summary>
    /// The rule of <see cref="PlayRecordOutcomeCalculator.WonBy"/> written for SQL: the statistics rank the users with
    /// it. Each case says who won, and both rules must say it: the SQL one cannot drift from the one the pages show.
    /// The Postgres translation is proved by <c>PlayerStatisticsLeaderboardRankPostgresTests</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(CreatorCaseNames))]
    public void WonByItsCreator_SaysWhatWonBySays(string name)
    {
        var creator = Guid.NewGuid();
        var (build, creatorWon) = CreatorCases[name];
        var record = build(creator);

        PlayRecordOutcomeCalculator.WonBy(record.Players, creator).Should().Be(creatorWon, name);
        WonByItsCreator(record).Should().Be(creatorWon, $"the rule the rank runs in SQL says what the pages show: {name}");
    }

    private static readonly Func<PlayRecordEntity, bool> WonByItsCreator = PlayRecordOutcomeCalculator.WonByItsCreator.Compile();

    private static readonly Dictionary<string, (Func<Guid, PlayRecordEntity> Build, bool CreatorWon)> CreatorCases = new(StringComparer.Ordinal)
    {
        ["wins flags the creator"] = (c => Record(c, Seat(c, ("wins", 1)), Other(("wins", 0))), true),
        ["wins flags another player"] = (c => Record(c, Seat(c, ("wins", 0), ("points", 100)), Other(("wins", 1), ("points", 1))), false),
        ["Wins in another case"] = (c => Record(c, Seat(c, ("Wins", 1)), Other(("Wins", 0))), true),
        ["the highest total"] = (c => Record(c, Seat(c, ("points", 30)), Other(("points", 20))), true),
        ["a lower total"] = (c => Record(c, Seat(c, ("points", 10)), Other(("points", 20))), false),
        ["a first place shared"] = (c => Record(c, Seat(c, ("points", 50)), Other(("points", 50)), Other(("points", 10))), true),
        ["everyone on the same total"] = (c => Record(c, Seat(c, ("points", 12)), Other(("points", 12))), false),
        ["a sole player"] = (c => Record(c, Seat(c, ("points", 80))), false),
        ["nobody scored"] = (c => Record(c, Seat(c), Other()), false),
        ["a seat without scores counts zero"] = (c => Record(c, Seat(c, ("points", 5)), Other()), true),
        ["negative totals"] = (c => Record(c, Seat(c, ("points", -3)), Other(("points", -5))), true),
        ["the sum of the dimensions"] = (c => Record(c, Seat(c, ("points", 30), ("bonus", 25)), Other(("points", 50))), true),
        ["the creator is not seated"] = (c => Record(c, Other(("points", 30)), Other(("points", 20))), false),
        ["another account on top"] = (c => Record(c, Seat(c, ("points", 20)), Seat(Guid.NewGuid(), ("points", 40))), false),
    };

    public static TheoryData<string> CreatorCaseNames => new(CreatorCases.Keys);

    private static PlayRecordEntity Record(Guid creator, params RecordPlayerEntity[] players)
    {
        var record = new PlayRecordEntity { Id = Guid.NewGuid(), CreatedByUserId = creator, GameName = "Game" };
        foreach (var player in players)
        {
            player.PlayRecordId = record.Id;
            record.Players.Add(player);
        }

        return record;
    }

    private static RecordPlayerEntity Seat(Guid userId, params (string Dimension, int Value)[] scores)
    {
        var seat = MakePlayer(Guid.NewGuid(), scores);
        seat.UserId = userId;
        return seat;
    }

    private static RecordPlayerEntity Other(params (string Dimension, int Value)[] scores) => MakePlayer(Guid.NewGuid(), scores);

    #endregion

    #region Scenario: Competitive vs Non-competitive combinations

    [Fact]
    public void Scenario_CompetitiveGame_WinnerAndNonWinner()
    {
        // Arrange: player A wins (wins=1), player B does not (wins=0), both have points
        var playerA = MakePlayer(Guid.NewGuid(), ("wins", 1), ("points", 100));
        var playerB = MakePlayer(Guid.NewGuid(), ("wins", 0), ("points", 60));

        // Act
        var winnerIds = PlayRecordOutcomeCalculator.WinnerPlayerIds([playerA, playerB]);
        var outcomeType = PlayRecordOutcomeCalculator.OutcomeType([playerA, playerB]);
        var scoreA = PlayRecordOutcomeCalculator.TotalScore(playerA);
        var scoreB = PlayRecordOutcomeCalculator.TotalScore(playerB);

        // Assert
        winnerIds.Should().ContainSingle().Which.Should().Be(playerA.Id);
        outcomeType.Should().Be("competitive");
        scoreA.Should().Be(100);
        scoreB.Should().Be(60);
    }

    [Fact]
    public void Scenario_FreeFormGame_NullGameId_NoWinsDimension()
    {
        // Arrange: free-form game — no "wins" dimension for any player; #4755: the higher total wins
        var player1 = MakePlayer(Guid.NewGuid(), ("points", 30));
        var player2 = MakePlayer(Guid.NewGuid(), ("points", 45));

        // Act
        var winnerIds = PlayRecordOutcomeCalculator.WinnerPlayerIds([player1, player2]);
        var outcomeType = PlayRecordOutcomeCalculator.OutcomeType([player1, player2]);

        // Assert
        winnerIds.Should().ContainSingle().Which.Should().Be(player2.Id);
        outcomeType.Should().Be("competitive");
    }

    #endregion

    #region Test Helpers

    /// <summary>
    /// Creates a <see cref="RecordPlayerEntity"/> with named score dimensions.
    /// Each tuple is (dimension, value).
    /// </summary>
    private static RecordPlayerEntity MakePlayer(Guid id, params (string Dimension, int Value)[] scores)
    {
        var player = new RecordPlayerEntity
        {
            Id = id,
            PlayRecordId = Guid.NewGuid(),
            DisplayName = $"Player-{id:N}",
            Scores = scores.Select(s => new RecordScoreEntity
            {
                Id = Guid.NewGuid(),
                RecordPlayerId = id,
                Dimension = s.Dimension,
                Value = s.Value
            }).ToList()
        };
        return player;
    }

    /// <summary>
    /// Creates a player with a single score using a raw dimension string (for case-insensitivity tests).
    /// </summary>
    private static RecordPlayerEntity MakePlayerWithRawDimension(Guid id, string dimension, int value)
    {
        return new RecordPlayerEntity
        {
            Id = id,
            PlayRecordId = Guid.NewGuid(),
            DisplayName = $"Player-{id:N}",
            Scores = new List<RecordScoreEntity>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    RecordPlayerId = id,
                    Dimension = dimension,
                    Value = value
                }
            }
        };
    }

    #endregion
}
