using Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;
using Api.BoundedContexts.KnowledgeBase.Application.Queries.GetRulesReadyGameIds;
using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.BoundedContexts.SharedGameCatalog.Domain.Services;
using Api.Infrastructure;
using Api.Services.Pdf;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.Covers;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.UserLibrary.Application.Queries.GetLibraryHome;

/// <summary>
/// Handles <see cref="GetLibraryHomeQuery"/>. #5464: i giochi si leggono dal database in due query, le voci di
/// libreria del chiamante col gioco del catalogo (e le sue assegnazioni di copertina) e i suoi giochi privati;
/// «regole pronte» e «attività di gioco» sono di altri due contesti e si chiedono al mediator, una <c>Send</c>
/// ciascuna con tutti gli id (ADR-090: mai i loro servizi).
/// </summary>
/// <remarks>
/// Un gioco del catalogo è in elenco se il chiamante ha la voce e il gioco non è cancellato, come in
/// <c>GetUserLibraryQueryHandler</c>; la sua copertina e la sua tinta sono quelle della card della libreria (come in
/// <c>GetMyConversationsQueryHandler</c>). Un gioco privato non ha una copertina nel nostro storage né una tinta
/// calcolata: mostra la sua immagine, o la miniatura, e la tinta della casa. La riga delle regole pronte e quella
/// dell'attività di un gioco privato stanno sotto il suo id, come quelle del catalogo sotto il suo.
/// </remarks>
internal sealed class GetLibraryHomeQueryHandler : IQueryHandler<GetLibraryHomeQuery, LibraryHomeDto>
{
    private readonly MeepleAiDbContext _db;
    private readonly IBlobStorageService _blobStorage;
    private readonly IMediator _mediator;

    public GetLibraryHomeQueryHandler(MeepleAiDbContext db, IBlobStorageService blobStorage, IMediator mediator)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _blobStorage = blobStorage ?? throw new ArgumentNullException(nameof(blobStorage));
        _mediator = mediator ?? throw new ArgumentNullException(nameof(mediator));
    }

    public async Task<LibraryHomeDto> Handle(GetLibraryHomeQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var entries = await _db.UserLibraryEntries
            .AsNoTracking()
            .Where(e => e.UserId == query.UserId && e.SharedGameId != null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var sharedGameIds = entries.Select(e => e.SharedGameId!.Value).ToList();

        // Le assegnazioni dell'admin servono al contesto Card del risolutore; i valori sono l'entità intera, quindi
        // l'Include vale.
        var sharedGames = await _db.SharedGames
            .AsNoTracking()
            .Include(g => g.CoverAssignments)
            .Where(g => sharedGameIds.Contains(g.Id) && !g.IsDeleted)
            .ToDictionaryAsync(g => g.Id, cancellationToken)
            .ConfigureAwait(false);

        var privateGames = await _db.PrivateGames
            .AsNoTracking()
            .Where(p => p.OwnerId == query.UserId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // Il gioco cancellato non è in elenco, e non si chiede di lui.
        var catalogEntries = entries.Where(e => sharedGames.ContainsKey(e.SharedGameId!.Value)).ToList();

        // Una Send per contesto, con tutti gli id, e in fila: le due letture dell'altro contesto usano il contesto
        // dati di questa richiesta.
        var rulesReady = await _mediator
            .Send(
                new GetRulesReadyGameIdsQuery(
                    query.UserId,
                    query.UserRole,
                    catalogEntries.Select(e => e.SharedGameId!.Value).ToList(),
                    privateGames.Select(p => p.Id).ToList()),
                cancellationToken)
            .ConfigureAwait(false);
        var activity = await _mediator
            .Send(new GetMyPlayActivityByGameQuery(query.UserId), cancellationToken)
            .ConfigureAwait(false);

        // Una riga per gioco: il catalogo sta sotto GameId, un gioco privato sotto PrivateGameId.
        var catalogActivity = activity
            .Where(a => a.GameId is not null)
            .ToDictionary(a => a.GameId!.Value);
        var privateActivity = activity
            .Where(a => a.PrivateGameId is not null)
            .ToDictionary(a => a.PrivateGameId!.Value);

        var games = new List<LibraryHomeGameDto>(catalogEntries.Count + privateGames.Count);

        foreach (var entry in catalogEntries)
        {
            var game = sharedGames[entry.SharedGameId!.Value];
            catalogActivity.TryGetValue(game.Id, out var played);

            // La copertina della card per questo utente: la sua (L3) vince su quella dell'admin.
            var coverUrl = await CoverUrlResolver
                .ResolveForUserAsync(game, entry, CoverContext.Card, _blobStorage)
                .ConfigureAwait(false);

            games.Add(new LibraryHomeGameDto(
                game.Id,
                IsPrivate: false,
                game.Title,
                GameTintPicker.Effective(game.TintOverride, game.TintAuto),
                coverUrl,
                game.MinPlayers,
                game.MaxPlayers,
                RulesReady: rulesReady.Contains(game.Id),
                played?.LastCompletedAt,
                InProgress: played?.HasUnfinished ?? false));
        }

        foreach (var game in privateGames)
        {
            privateActivity.TryGetValue(game.Id, out var played);

            games.Add(new LibraryHomeGameDto(
                game.Id,
                IsPrivate: true,
                game.Title,
                GameTint.Terracotta,
                game.ImageUrl ?? game.ThumbnailUrl,
                game.MinPlayers,
                game.MaxPlayers,
                RulesReady: rulesReady.Contains(game.Id),
                played?.LastCompletedAt,
                InProgress: played?.HasUnfinished ?? false));
        }

        return new LibraryHomeDto(games);
    }
}
