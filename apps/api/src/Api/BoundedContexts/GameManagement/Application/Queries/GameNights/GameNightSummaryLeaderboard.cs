using Api.BoundedContexts.GameManagement.Application.DTOs.GameNights;
using Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent;
using Api.Infrastructure;
using Api.SharedKernel.Domain.Validation;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.GameManagement.Application.Queries.GameNights;

/// <summary>
/// Builds a per-session top-N leaderboard (by <c>FinalRank</c>) from the cross-BC SessionTracking
/// participants — Issue #2722. Rank is universal across the polymorphic scoring types
/// (Points/BinaryWin/Objectives/Ranking), so a numeric score is intentionally omitted here.
/// </summary>
internal static class GameNightSummaryLeaderboard
{
    private const int TopN = 3;

    public static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<GameNightRecapPlayerDto>>> BuildAsync(
        MeepleAiDbContext db, GameNightEvent night, CancellationToken cancellationToken)
    {
        var sessionIds = night.Sessions.Select(s => s.SessionId).ToList();
        if (sessionIds.Count == 0)
            return new Dictionary<Guid, IReadOnlyList<GameNightRecapPlayerDto>>();

        var participants = await db.SessionTrackingParticipants
            .AsNoTracking()
            .Where(p => sessionIds.Contains(p.SessionId))
            .Select(p => new RankedSeat(p.SessionId, p.DisplayName, p.FinalRank))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return TopPerSession(participants);
    }

    /// <summary>
    /// <see cref="BuildAsync"/> for the anonymous shared summary (#5323): a seat name not fit for anyone to read
    /// (<see cref="GameNightSummaryPublicSeats"/>) is shown as <see cref="PlayerDisplayNames.Player"/>. The row and
    /// its rank stay.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<GameNightRecapPlayerDto>>> BuildForPublicAsync(
        MeepleAiDbContext db, GameNightEvent night, CancellationToken cancellationToken)
    {
        var sessionIds = night.Sessions.Select(s => s.SessionId).ToList();
        var seats = await GameNightSummaryPublicSeats
            .ReadAsync(db, sessionIds, cancellationToken)
            .ConfigureAwait(false);

        return TopPerSession(seats
            .Select(s => new RankedSeat(s.SessionId, s.PublicName(PlayerDisplayNames.Player), s.FinalRank))
            .ToList());
    }

    private static Dictionary<Guid, IReadOnlyList<GameNightRecapPlayerDto>> TopPerSession(List<RankedSeat> seats) =>
        seats
            .GroupBy(p => p.SessionId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<GameNightRecapPlayerDto>)group
                    .OrderBy(p => p.FinalRank ?? int.MaxValue)
                    .Take(TopN)
                    .Select(p => new GameNightRecapPlayerDto(p.DisplayName, p.FinalRank))
                    .ToList());

    private sealed record RankedSeat(Guid SessionId, string DisplayName, int? FinalRank);
}
