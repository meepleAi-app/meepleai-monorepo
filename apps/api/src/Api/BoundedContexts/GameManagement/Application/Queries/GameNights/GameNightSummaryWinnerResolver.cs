using Api.BoundedContexts.GameManagement.Application.DTOs.GameNights;
using Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent;
using Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.GameManagement.Application.Queries.GameNights;

/// <summary>
/// Builds a per-session winner-name resolver from a cross-BC SessionTracking participant read,
/// scoped to a night's sessions — Issue #2702 (shared by the summary + share-token handlers).
/// A stray/foreign participant id fails closed to null rather than resolving a wrong name.
/// </summary>
internal static class GameNightSummaryWinnerResolver
{
    public static async Task<Func<GameNightSession, string?>> BuildAsync(
        MeepleAiDbContext db, GameNightEvent night, CancellationToken cancellationToken)
    {
        var sessionIds = night.Sessions.Select(s => s.SessionId).ToList();
        var participants = sessionIds.Count == 0
            ? new List<ParticipantRef>()
            : await db.SessionTrackingParticipants.AsNoTracking()
                .Where(p => sessionIds.Contains(p.SessionId))
                .Select(p => new ParticipantRef(p.Id, p.SessionId, p.DisplayName))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

        return Resolve(participants);
    }

    /// <summary>
    /// <see cref="BuildAsync"/> for the anonymous shared summary (#5323), over the seats read once by the handler: a
    /// winner whose seat name is not fit for anyone to read (<see cref="GameNightSummaryPublicSeats"/>) resolves to
    /// null, not to a neutral name, because the MVP groups the winners by name and would merge different people under
    /// one «Giocatore».
    /// </summary>
    public static Func<GameNightSession, string?> ForPublic(IReadOnlyList<GameNightSummaryPublicSeats.Seat> seats)
    {
        ArgumentNullException.ThrowIfNull(seats);

        return Resolve(seats
            .Select(s => new ParticipantRef(s.Id, s.SessionId, NullIfEmpty(s.PublicName(string.Empty))))
            .ToList());
    }

    /// <summary>
    /// The MVP of the anonymous shared summary (#5323, #5338): the player with the most wins, and the first of them, in
    /// the order of the night's games, whose name is fit for anyone to read. Null when none is. A player is the account
    /// a winning seat is linked to, or, for a guest, the seat's name.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Counting the shown names instead would drop the wins of a hidden winner and crown whoever comes next: with
    /// «paolo.neri» winning two games and «Anna» one, the public page would read «Anna, 1 win».
    /// </para>
    /// <para>
    /// #5338: a linked seat shows the account's profile name (<see cref="GameNightSummaryPublicSeats"/>), so its wins
    /// are counted on the account, not on the seat names the participants' summary counts
    /// (<see cref="GameNightSummaryMapper"/>). Counted on those, one account seated under three names won «1» three
    /// times, two accounts seated as «Luca» shared their wins under the first one's profile, and a hidden account
    /// seated under two names stopped holding the most wins.
    /// </para>
    /// </remarks>
    public static GameNightMvpDto? PublicMvp(
        GameNightEvent night, IReadOnlyList<GameNightSummaryPublicSeats.Seat> seats)
    {
        ArgumentNullException.ThrowIfNull(night);
        ArgumentNullException.ThrowIfNull(seats);

        var winners = night.Sessions
            .Where(s => s.WinnerId is not null)
            .Select(s => seats.FirstOrDefault(p => p.SessionId == s.SessionId && p.Id == s.WinnerId))
            .OfType<GameNightSummaryPublicSeats.Seat>()
            .Where(p => !string.IsNullOrEmpty(p.DisplayName))
            .GroupBy(p => (p.UserId, Guest: p.UserId is null ? p.DisplayName : null))
            .ToList();
        if (winners.Count == 0)
            return null;

        var most = winners.Max(g => g.Count());
        return winners
            .Where(g => g.Count() == most)
            .Select(g => g.Select(p => p.PublicName(string.Empty)).ToList())
            .Where(names => names.TrueForAll(n => n.Length > 0))
            .Select(names => new GameNightMvpDto(names[0], most))
            .FirstOrDefault();
    }

    private static Func<GameNightSession, string?> Resolve(List<ParticipantRef> participants) =>
        session =>
            session.WinnerId is { } winnerId
                ? participants
                    .Where(p => p.SessionId == session.SessionId && p.Id == winnerId)
                    .Select(p => p.DisplayName)
                    .FirstOrDefault()
                : null;

    private static string? NullIfEmpty(string name) => name.Length == 0 ? null : name;

    private sealed record ParticipantRef(Guid Id, Guid SessionId, string? DisplayName);
}
