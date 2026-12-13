using Api.Infrastructure;
using Api.SharedKernel.Domain.Validation;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.GameManagement.Application.Queries.GameNights;

/// <summary>
/// The seats of a night's sessions as the anonymous shared summary may name them (#5323).
/// </summary>
/// <remarks>
/// A seat name was written through <c>ForOthers</c> when the server seated the player, so it can still be the part
/// of the address before the «@», which an accepted invitation stores as the name; a typed seat name can be anything.
/// Each seat is read with the address of the user it is linked to (one query, users left-joined by <c>UserId</c>),
/// and <see cref="Seat.PublicName"/> judges it with <see cref="PlayerDisplayNames.ForPublic"/>. A guest has no address:
/// its name is judged by its shape alone.
/// </remarks>
internal static class GameNightSummaryPublicSeats
{
    public static async Task<IReadOnlyList<Seat>> ReadAsync(
        MeepleAiDbContext db, IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken)
    {
        if (sessionIds.Count == 0)
            return Array.Empty<Seat>();

        return await (
                from p in db.SessionTrackingParticipants.AsNoTracking()
                where sessionIds.Contains(p.SessionId)
                join u in db.Users.AsNoTracking() on p.UserId equals (Guid?)u.Id into linked
                from u in linked.DefaultIfEmpty()
                select new Seat(p.Id, p.SessionId, p.DisplayName, p.FinalRank, u == null ? null : u.Email))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>A seat; <paramref name="LinkedUserEmail"/> is null for a guest.</summary>
    internal sealed record Seat(Guid Id, Guid SessionId, string DisplayName, int? FinalRank, string? LinkedUserEmail)
    {
        /// <summary>The seat's name fit for anyone to read; <paramref name="fallback"/> when it is not.</summary>
        public string PublicName(string fallback) =>
            PlayerDisplayNames.ForPublic(DisplayName, LinkedUserEmail, fallback);
    }
}
