using Api.BoundedContexts.GameManagement.Application.DTOs.LiveSessions;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.BoundedContexts.SharedGameCatalog.Domain.Services;
using Api.Infrastructure;
using Api.Services.Pdf;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.Covers;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;

/// <summary>
/// Handles <see cref="GetInProgressLiveSessionQuery"/>. #5464: una proiezione senza tracciamento su
/// <c>live_game_sessions</c>, ristretta alle partite create dall'utente (<see cref="LiveSessionParticipation.CreatedBy"/>)
/// in <see cref="LiveSessionStatusSets.Started"/>; fra più d'una vince la toccata per ultima, con lo stesso ordine di
/// <see cref="GetGamePlaySummaryQueryHandler"/> (<c>UpdatedAt</c>, poi <c>CreatedAt</c> decrescenti, poi <c>Id</c>), e i
/// giocatori si contano con la sua stessa regola. Il gioco si legge a parte, in una o due query.
/// </summary>
/// <remarks>
/// La copertina e la tinta di un gioco del catalogo sono quelle della card della libreria: la copertina passa da
/// <see cref="CoverUrlResolver"/> con la voce di libreria dell'utente, se c'è, la tinta da <see cref="GameTintPicker"/>
/// (come <c>GetMyConversationsQueryHandler</c>). Un gioco privato non ha una copertina nel nostro storage né una tinta
/// calcolata: mostra la sua immagine, o la miniatura, e la tinta della casa. Nessun indirizzo BGG arriva al browser
/// (ADR-059 §5): <see cref="CoverUrlResolver"/> non ne produce, e le immagini di un gioco privato non vengono dal
/// catalogo. Un gioco che non si può leggere non fa un 500: la partita porta con sé il nome (<c>GameName</c>), e la
/// barra mostra quello.
/// </remarks>
internal sealed class GetInProgressLiveSessionQueryHandler
    : IQueryHandler<GetInProgressLiveSessionQuery, InProgressLiveSessionDto?>
{
    private readonly MeepleAiDbContext _db;
    private readonly IBlobStorageService _blobStorage;

    public GetInProgressLiveSessionQueryHandler(MeepleAiDbContext db, IBlobStorageService blobStorage)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _blobStorage = blobStorage ?? throw new ArgumentNullException(nameof(blobStorage));
    }

    public async Task<InProgressLiveSessionDto?> Handle(
        GetInProgressLiveSessionQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var session = await _db.LiveGameSessions
            .AsNoTracking()
            .CreatedBy(query.UserId)
            .Where(s => LiveSessionStatusSets.Started.Contains(s.Status) && s.StartedAt != null)
            .OrderByDescending(s => s.UpdatedAt)
            .ThenByDescending(s => s.CreatedAt)
            .ThenBy(s => s.Id)
            .Select(s => new
            {
                s.Id,
                s.Status,
                StartedAt = s.StartedAt!.Value,
                s.PausedAt,
                PlayerCount = s.Players.Count(p => p.IsActive && p.Role != LiveSessionParticipation.SpectatorRole),
                s.GameId,
                s.PrivateGameId,
                s.GameName,
            })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (session is null)
        {
            return null;
        }

        var game = await GameOfAsync(session.GameId, session.PrivateGameId, session.GameName, query.UserId, cancellationToken)
            .ConfigureAwait(false);

        return new InProgressLiveSessionDto(
            session.Id,
            ((LiveSessionStatus)session.Status).ToString(),
            session.StartedAt,
            session.PausedAt,
            session.PlayerCount,
            game);
    }

    private async Task<InProgressGameDto> GameOfAsync(
        Guid? gameId,
        Guid? privateGameId,
        string sessionName,
        Guid userId,
        CancellationToken cancellationToken)
    {
        if (gameId is { } sharedGameId)
        {
            // Le assegnazioni dell'admin servono al contesto Card del risolutore.
            var game = await _db.SharedGames
                .AsNoTracking()
                .Include(g => g.CoverAssignments)
                .FirstOrDefaultAsync(g => g.Id == sharedGameId && !g.IsDeleted, cancellationToken)
                .ConfigureAwait(false);

            if (game is not null)
            {
                // La voce di libreria del chiamante: la sua copertina (L3) vince su quella dell'admin.
                var entry = await _db.UserLibraryEntries
                    .AsNoTracking()
                    .FirstOrDefaultAsync(e => e.UserId == userId && e.SharedGameId == sharedGameId, cancellationToken)
                    .ConfigureAwait(false);

                var coverUrl = await CoverUrlResolver
                    .ResolveForUserAsync(game, entry, CoverContext.Card, _blobStorage)
                    .ConfigureAwait(false);

                return new InProgressGameDto(
                    game.Id,
                    IsPrivate: false,
                    game.Title,
                    GameTintPicker.Effective(game.TintOverride, game.TintAuto),
                    coverUrl);
            }
        }
        else if (privateGameId is { } privateId)
        {
            // Solo il gioco privato del chiamante: la partita l'ha creata lui, ma il gioco di un altro non è suo da
            // leggere.
            var privateGame = await _db.PrivateGames
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == privateId && p.OwnerId == userId && !p.IsDeleted, cancellationToken)
                .ConfigureAwait(false);

            if (privateGame is not null)
            {
                return new InProgressGameDto(
                    privateGame.Id,
                    IsPrivate: true,
                    privateGame.Title,
                    GameTint.Terracotta,
                    privateGame.ImageUrl ?? privateGame.ThumbnailUrl);
            }
        }

        // A nome libero, o il gioco è cancellato (o uscito dalla lettura): resta il nome della partita. Un gioco privato
        // cancellato davvero ha già perso l'id (ON DELETE SET NULL), e qui non si distingue da un nome libero.
        return new InProgressGameDto(
            Id: null,
            IsPrivate: privateGameId is not null,
            sessionName,
            GameTint.Terracotta,
            CoverUrl: null);
    }
}
