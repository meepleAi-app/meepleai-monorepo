using System.Linq.Expressions;
using Api.Infrastructure.Entities.GameManagement;

namespace Api.BoundedContexts.GameManagement.Application.Services;

/// <summary>
/// Pure static helper that computes outcome fields from EF infrastructure entities.
/// Operates on <see cref="RecordPlayerEntity"/> and <see cref="RecordScoreEntity"/> —
/// no EF queries, no async — safe to call inside any handler mapping.
///
/// Who won a play:
///   "wins"  – a victory flag: when any player of the record has it, Value &gt; 0 marks the winners (#1663).
///   otherwise the highest total wins, as in the live session (#4755): the total is the sum of the player's scores,
///   and a player without scores counts 0. A first place shared by some players is a tie of all of them. When every
///   player is on the same total — a cooperative game with a team score, a solo game, a play nobody scored — there
///   is no winner.
///
/// #4755: #1663 called a play competitive only when it carried "wins", and nothing writes that dimension — not the
/// live session (LiveSessionCompletedEventHandler copies the session's dimensions, by default only "points"), not the
/// manual form. Every play came out cooperative and without a winner, and the statistics counted no win.
/// </summary>
internal static class PlayRecordOutcomeCalculator
{
    private const string WinsDimension = "wins";

    /// <summary>
    /// Returns the IDs of the players who won the play: the ones flagged by "wins" when the record has that
    /// dimension, otherwise the ones on the highest total. Empty when nobody won (see the class summary).
    /// </summary>
    public static IReadOnlyList<Guid> WinnerPlayerIds(IEnumerable<RecordPlayerEntity> players)
    {
        ArgumentNullException.ThrowIfNull(players);

        var seated = players.ToList();
        var winners = HasWinsDimension(seated)
            ? seated.Where(IsFlaggedAsWinner)
            : OnTheHighestTotal(seated);

        return winners.Select(p => p.Id).ToList().AsReadOnly();
    }

    /// <summary>
    /// Returns <c>"competitive"</c> when the record carries the "wins" dimension (whatever its values) or a player won
    /// on the totals; <c>"none"</c> otherwise (cooperative, solo, unscored, everyone on the same total).
    /// </summary>
    public static string OutcomeType(IEnumerable<RecordPlayerEntity> players)
    {
        ArgumentNullException.ThrowIfNull(players);

        var seated = players.ToList();
        return HasWinsDimension(seated) || OnTheHighestTotal(seated).Count > 0 ? "competitive" : "none";
    }

    /// <summary>
    /// Returns <c>true</c> when a player of the record linked to <paramref name="userId"/> is among its winners, a tie
    /// included. #4755: the statistics counted as a win of the user every play that had a winner, whoever it was.
    /// </summary>
    public static bool WonBy(IEnumerable<RecordPlayerEntity> players, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(players);

        var seated = players.ToList();
        var winners = WinnerPlayerIds(seated);
        return seated.Any(p => p.UserId == userId && winners.Contains(p.Id));
    }

    /// <summary>
    /// <see cref="WonBy"/> for the record's creator, written so EF translates it to SQL: the statistics rank every
    /// user on it, and loading every play to judge it in .NET would not scale. It is the same rule, stated so SQL can
    /// say it: a seat on the highest total is one no seat is above, and someone is below it.
    /// <c>PlayRecordOutcomeCalculatorTests.WonByItsCreator_SaysWhatWonBySays</c> holds the two rules together, and
    /// <c>PlayerStatisticsLeaderboardRankPostgresTests</c> runs this one on Postgres.
    /// </summary>
#pragma warning disable CA1304, CA1311, CA1862, MA0011 // ToLower() is EF-translated to SQL lower(); the tests compile it on ASCII names
    public static readonly Expression<Func<PlayRecordEntity, bool>> WonByItsCreator = r =>
        r.Players.Any(p => p.UserId != null && p.UserId == r.CreatedByUserId && (
            (r.Players.Any(q => q.Scores.Any(s => s.Dimension.ToLower() == WinsDimension))
                && p.Scores.Any(s => s.Dimension.ToLower() == WinsDimension && s.Value > 0))
            || (!r.Players.Any(q => q.Scores.Any(s => s.Dimension.ToLower() == WinsDimension))
                && r.Players.All(q =>
                    q.Scores.Where(s => s.Dimension.ToLower() != WinsDimension).Sum(s => s.Value)
                    <= p.Scores.Where(s => s.Dimension.ToLower() != WinsDimension).Sum(s => s.Value))
                && r.Players.Any(q =>
                    q.Scores.Where(s => s.Dimension.ToLower() != WinsDimension).Sum(s => s.Value)
                    < p.Scores.Where(s => s.Dimension.ToLower() != WinsDimension).Sum(s => s.Value)))));
#pragma warning restore CA1304, CA1311, CA1862, MA0011

    /// <summary>
    /// The player's total: the sum of their scores on every dimension but "wins", which is a flag. <c>null</c> when
    /// the player has no such score. #4755: it was the "points" dimension alone, while the live session's total is
    /// the sum of its dimensions.
    /// </summary>
    public static int? TotalScore(RecordPlayerEntity player)
    {
        ArgumentNullException.ThrowIfNull(player);

        var scored = player.Scores.Where(s => !IsWins(s)).ToList();
        return scored.Count == 0 ? null : scored.Sum(s => s.Value);
    }

    private static bool IsWins(RecordScoreEntity score) =>
        string.Equals(score.Dimension, WinsDimension, StringComparison.OrdinalIgnoreCase);

    private static bool HasWinsDimension(IEnumerable<RecordPlayerEntity> players) =>
        players.Any(p => p.Scores.Any(IsWins));

    private static bool IsFlaggedAsWinner(RecordPlayerEntity player) =>
        player.Scores.Any(s => IsWins(s) && s.Value > 0);

    /// <summary>The players on the highest total, provided someone is below it; a player without scores counts 0.</summary>
    private static List<RecordPlayerEntity> OnTheHighestTotal(IReadOnlyList<RecordPlayerEntity> players)
    {
        if (players.Count == 0)
            return [];

        var totals = players.Select(p => (Player: p, Total: TotalScore(p) ?? 0)).ToList();
        var highest = totals.Max(t => t.Total);
        return totals.Min(t => t.Total) == highest
            ? []
            : totals.Where(t => t.Total == highest).Select(t => t.Player).ToList();
    }
}
