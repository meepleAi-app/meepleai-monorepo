using Api.Infrastructure;
using Api.SharedKernel.Domain.Validation;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.GameManagement.Application.Queries.GameNights;

/// <summary>
/// The seats of a night's sessions as the anonymous shared summary may name them (#5323, #5338).
/// </summary>
/// <remarks>
/// A seat linked to an account is named by the account's profile, not by the name on the seat: a host adding a player
/// at the live table of the night links any account and writes any name, which the tracking session follows, and
/// judged against the account's address that name made the summary an oracle on the part before the «@». Each seat is
/// read with the account it is linked to (one query, users left-joined by <c>UserId</c>), and
/// <see cref="Seat.PublicName"/> names it with <see cref="PlayerDisplayNames.ForPublicSeat(string?, Guid?, PlayerDisplayNames.LinkedAccount?, string)"/>.
/// A guest keeps its own name, judged by its shape alone.
/// </remarks>
internal static class GameNightSummaryPublicSeats
{
    public static async Task<IReadOnlyList<Seat>> ReadAsync(
        MeepleAiDbContext db, IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken)
    {
        if (sessionIds.Count == 0)
            return Array.Empty<Seat>();

        var rows = await (
                from p in db.SessionTrackingParticipants.AsNoTracking()
                where sessionIds.Contains(p.SessionId)
                join u in db.Users.AsNoTracking() on p.UserId equals (Guid?)u.Id into linked
                from u in linked.DefaultIfEmpty()
                select new
                {
                    p.Id,
                    p.SessionId,
                    p.DisplayName,
                    p.FinalRank,
                    p.UserId,
                    HasAccount = u != null,
                    AccountName = u == null ? null : u.DisplayName,
                    AccountEmail = u == null ? null : u.Email,
                })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var awaiting = await AwaitingConfirmationAsync(db, sessionIds, cancellationToken).ConfigureAwait(false);

        return rows
            .Select(r => new Seat(
                r.Id,
                r.SessionId,
                r.DisplayName,
                r.FinalRank,
                r.UserId,
                r.HasAccount ? new PlayerDisplayNames.LinkedAccount(r.AccountName, r.AccountEmail) : null,
                r.UserId is null && awaiting.Contains((r.SessionId, r.DisplayName))))
            .ToList();
    }

    /// <summary>
    /// #5368: the guests of these tracking sessions whose live seat is proposed to an account that has not answered, by
    /// tracking session and name. A seat added at the live table of a night joins the tracking session as a guest under
    /// the same name (<c>AddPlayerToLiveSessionCommandHandler</c>), and acceptance finds it again by that name
    /// (<c>LinkGuestParticipantCommand</c>): the same match tells which guest is still waiting.
    /// </summary>
    private static async Task<HashSet<(Guid SessionId, string DisplayName)>> AwaitingConfirmationAsync(
        MeepleAiDbContext db, IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken)
    {
        var rows = await (
                from live in db.LiveGameSessions.AsNoTracking()
                where live.TrackingSessionId != null && sessionIds.Contains(live.TrackingSessionId.Value)
                from seat in live.Players
                where seat.IsActive && seat.ProposedUserId != null
                select new { SessionId = live.TrackingSessionId!.Value, seat.DisplayName })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return rows.Select(r => (r.SessionId, r.DisplayName)).ToHashSet();
    }

    /// <summary>
    /// A seat; <paramref name="UserId"/> is null for a guest, and <paramref name="Account"/> is the account it is linked
    /// to, null for a guest and for an account that is gone. <paramref name="AwaitsConfirmation"/>: a guest whose live
    /// seat is proposed to an account that has not answered (#5368).
    /// </summary>
    internal sealed record Seat(
        Guid Id,
        Guid SessionId,
        string DisplayName,
        int? FinalRank,
        Guid? UserId,
        PlayerDisplayNames.LinkedAccount? Account,
        bool AwaitsConfirmation = false)
    {
        /// <summary>
        /// The seat's name fit for anyone to read; <paramref name="fallback"/> when there is none. A seat awaiting
        /// confirmation shows <see cref="PlayerDisplayNames.AwaitingConfirmation"/>: its name is the host's text, usually
        /// the profile name of the person proposed (#5368).
        /// </summary>
        public string PublicName(string fallback) =>
            AwaitsConfirmation
                ? PlayerDisplayNames.AwaitingConfirmation
                : PlayerDisplayNames.ForPublicSeat(DisplayName, UserId, Account, fallback);
    }
}
