using Api.BoundedContexts.GameManagement.Application.DTOs.LiveSessions;
using Api.Infrastructure;
using Api.SharedKernel.Application.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;

/// <summary>
/// Handles <see cref="GetRecentCompanionsQuery"/>. #5315: una proiezione senza tracciamento dei posti delle partite
/// live recenti create dall'utente (<see cref="LiveSessionParticipation.CreatedBy"/>, decisione del 2026-12-13),
/// raggruppati qui. Chi ha un account è uno per <c>UserId</c>, col nome del suo profilo
/// (<see cref="LiveSessionParticipation.SeatName"/>); un ospite è uno per nome, senza maiuscole e spazi in più
/// («Marco » e «marco» sono la stessa persona), col nome dell'ultima partita insieme.
/// </summary>
internal sealed class GetRecentCompanionsQueryHandler
    : IQueryHandler<GetRecentCompanionsQuery, IReadOnlyList<RecentCompanionDto>>
{
    /// <summary>Quanto indietro si guarda, dall'inizio della partita (o dalla creazione, se non è iniziata).</summary>
    internal static readonly TimeSpan Window = TimeSpan.FromDays(90);

    /// <summary>Quanti compagni propone il foglio «Chi gioca?».</summary>
    internal const int MaxCompanions = 8;

    private readonly MeepleAiDbContext _db;
    private readonly TimeProvider _timeProvider;

    public GetRecentCompanionsQueryHandler(MeepleAiDbContext db, TimeProvider timeProvider)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<IReadOnlyList<RecentCompanionDto>> Handle(
        GetRecentCompanionsQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var userId = query.UserId;
        var since = _timeProvider.GetUtcNow().UtcDateTime - Window;

        // Gli altri posti di quelle partite: chi giocava (attivo, non spettatore), escluso l'utente stesso. Per un
        // account anche il nome del profilo e l'indirizzo (un join su users): il nome prende il posto dell'etichetta,
        // l'indirizzo dice se quel nome si può mostrare.
        var rows = await _db.LiveGameSessions
            .AsNoTracking()
            .CreatedBy(userId)
            .Where(s => (s.StartedAt ?? s.CreatedAt) >= since)
            .SelectMany(s => s.Players
                .Where(p => p.IsActive
                    && p.Role != LiveSessionParticipation.SpectatorRole
                    && (p.UserId == null || p.UserId != userId))
                .Select(p => new
                {
                    p.UserId,
                    SeatLabel = p.DisplayName,
                    ProfileName = p.User != null ? p.User.DisplayName : null,
                    Email = p.User != null ? p.User.Email : null,
                    PlayedAt = s.StartedAt ?? s.CreatedAt,
                }))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var seats = rows.Select(row => new
        {
            row.UserId,
            DisplayName = LiveSessionParticipation.SeatName(row.ProfileName, row.Email, row.SeatLabel),
            row.PlayedAt,
        });

        return seats
            .GroupBy(seat => (seat.UserId, GuestKey: seat.UserId is null ? NormalizeGuestName(seat.DisplayName) : null))
            .Select(person => person
                .OrderByDescending(seat => seat.PlayedAt)
                .ThenBy(seat => seat.DisplayName, StringComparer.Ordinal)
                .First())
            .OrderByDescending(latest => latest.PlayedAt)
            .ThenBy(latest => latest.DisplayName, StringComparer.Ordinal)
            .Take(MaxCompanions)
            .Select(latest => new RecentCompanionDto(latest.UserId, CollapseSpaces(latest.DisplayName), latest.PlayedAt))
            .ToList();
    }

    /// <summary>Il nome di un ospite come chiave: minuscolo, spazi compressi e tolti ai lati.</summary>
    private static string NormalizeGuestName(string displayName) =>
        CollapseSpaces(displayName).ToLowerInvariant();

    private static string CollapseSpaces(string displayName) =>
        string.Join(' ', displayName.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
