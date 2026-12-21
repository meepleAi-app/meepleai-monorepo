using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.Infrastructure;
using Api.SharedKernel.Application.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;

/// <summary>
/// Handles <see cref="GetMyPlayActivityByGameQuery"/>. #5464: una proiezione senza tracciamento su
/// <c>live_game_sessions</c>, raggruppata per gioco, sulle sole partite create dall'utente
/// (<see cref="LiveSessionParticipation.CreatedBy"/>). Le due colonne sono le stesse due letture di
/// <see cref="GetGamePlaySummaryQueryHandler"/>: «Ultima partita» è il massimo <c>CompletedAt</c> delle partite
/// <c>Completed</c> che ne hanno uno, «Riprendi» è l'esistenza di una partita in
/// <see cref="LiveSessionStatusSets.Unfinished"/>. Il gioco privato non si controlla qui: le partite sono già solo
/// quelle dell'utente, e il riepilogo di un gioco privato altrui non passa da questa query.
/// </summary>
internal sealed class GetMyPlayActivityByGameQueryHandler
    : IQueryHandler<GetMyPlayActivityByGameQuery, IReadOnlyList<GamePlayActivityDto>>
{
    private readonly MeepleAiDbContext _db;

    public GetMyPlayActivityByGameQueryHandler(MeepleAiDbContext db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    public async Task<IReadOnlyList<GamePlayActivityDto>> Handle(
        GetMyPlayActivityByGameQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        // Una partita a nome libero ha entrambi gli id null (check ck_live_game_sessions_single_game_source: mai
        // entrambi valorizzati): non è di nessun gioco, e raggrupparla darebbe una riga senza gioco.
        var rows = await _db.LiveGameSessions
            .AsNoTracking()
            .CreatedBy(query.UserId)
            .Where(s => s.GameId != null || s.PrivateGameId != null)
            .GroupBy(s => new { s.GameId, s.PrivateGameId })
            .Select(group => new
            {
                group.Key.GameId,
                group.Key.PrivateGameId,
                LastCompletedAt = group
                    .Where(s => s.Status == (int)LiveSessionStatus.Completed && s.CompletedAt != null)
                    .Max(s => s.CompletedAt),
                HasUnfinished = group.Any(s => LiveSessionStatusSets.Unfinished.Contains(s.Status)),
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return rows
            .Select(row => new GamePlayActivityDto(row.GameId, row.PrivateGameId, row.LastCompletedAt, row.HasUnfinished))
            .ToList();
    }
}
