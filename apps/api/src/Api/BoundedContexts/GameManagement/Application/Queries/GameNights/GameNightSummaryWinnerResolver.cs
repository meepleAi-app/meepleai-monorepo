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
    /// <see cref="BuildAsync"/> for the anonymous shared summary (#5323): a winner whose seat name is not fit for
    /// anyone to read (<see cref="GameNightSummaryPublicSeats"/>) resolves to null, not to a neutral name, because
    /// the MVP groups the winners by name and would merge different people under one «Giocatore».
    /// </summary>
    public static async Task<Func<GameNightSession, string?>> BuildForPublicAsync(
        MeepleAiDbContext db, GameNightEvent night, CancellationToken cancellationToken)
    {
        var sessionIds = night.Sessions.Select(s => s.SessionId).ToList();
        var seats = await GameNightSummaryPublicSeats
            .ReadAsync(db, sessionIds, cancellationToken)
            .ConfigureAwait(false);

        return Resolve(seats
            .Select(s => new ParticipantRef(s.Id, s.SessionId, NullIfEmpty(s.PublicName(string.Empty))))
            .ToList());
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
