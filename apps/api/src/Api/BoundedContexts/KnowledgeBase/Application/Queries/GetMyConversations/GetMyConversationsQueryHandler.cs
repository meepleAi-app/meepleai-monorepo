using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.BoundedContexts.SharedGameCatalog.Domain.Services;
using Api.Infrastructure;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Entities.UserLibrary;
using Api.Services.Pdf;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.Covers;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.KnowledgeBase.Application.Queries.GetMyConversations;

/// <summary>
/// #5367 (D9): «Le tue conversazioni». Le righe vengono dal repository dei thread; i giochi si leggono in blocco,
/// una query per il catalogo, una per le voci di libreria del chiamante e una per i giochi privati.
/// </summary>
/// <remarks>
/// La copertina e la tinta di un gioco del catalogo sono quelle della card della libreria: la copertina passa da
/// <see cref="CoverUrlResolver"/> con la voce di libreria dell'utente, la tinta da <see cref="GameTintPicker"/>. Un
/// gioco privato non ha una copertina nel nostro storage né una tinta calcolata: mostra la sua immagine e la tinta
/// della casa, come <c>PrivateGameDto</c> (#5305).
/// </remarks>
internal sealed class GetMyConversationsQueryHandler : IQueryHandler<GetMyConversationsQuery, ChatConversationListDto>
{
    private const int MaxPageSize = 100;

    private readonly IChatThreadRepository _threads;
    private readonly MeepleAiDbContext _db;
    private readonly IBlobStorageService _blobStorage;

    public GetMyConversationsQueryHandler(
        IChatThreadRepository threads,
        MeepleAiDbContext db,
        IBlobStorageService blobStorage)
    {
        _threads = threads ?? throw new ArgumentNullException(nameof(threads));
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _blobStorage = blobStorage ?? throw new ArgumentNullException(nameof(blobStorage));
    }

    public async Task<ChatConversationListDto> Handle(GetMyConversationsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, MaxPageSize);

        var (rows, totalCount) = await _threads
            .FindConversationsAsync(query.UserId, page, pageSize, cancellationToken)
            .ConfigureAwait(false);

        var sharedGameIds = rows.Where(r => r.SharedGameId.HasValue).Select(r => r.SharedGameId!.Value).Distinct().ToList();
        var privateGameIds = rows.Where(r => r.PrivateGameId.HasValue).Select(r => r.PrivateGameId!.Value).Distinct().ToList();

        // Le assegnazioni dell'admin servono al contesto Card del risolutore; i valori sono l'entità intera, quindi
        // l'Include vale.
        var sharedGames = await _db.SharedGames
            .AsNoTracking()
            .Include(g => g.CoverAssignments)
            .Where(g => sharedGameIds.Contains(g.Id) && !g.IsDeleted)
            .ToDictionaryAsync(g => g.Id, cancellationToken)
            .ConfigureAwait(false);

        // La voce di libreria del chiamante, una per gioco: tiene la riga (#5400), e la sua copertina (L3) vince su
        // quella dell'admin.
        var libraryEntries = await _db.UserLibraryEntries
            .AsNoTracking()
            .Where(e => e.UserId == query.UserId && e.SharedGameId != null && sharedGameIds.Contains(e.SharedGameId.Value))
            .ToDictionaryAsync(e => e.SharedGameId!.Value, cancellationToken)
            .ConfigureAwait(false);

        var privateGames = await _db.PrivateGames
            .AsNoTracking()
            .Where(p => privateGameIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, cancellationToken)
            .ConfigureAwait(false);

        var items = new List<ChatConversationDto>(rows.Count);
        foreach (var row in rows)
        {
            var game = await GameOfAsync(row, sharedGames, libraryEntries, privateGames).ConfigureAwait(false);

            // Il gioco cancellato, o il gioco del catalogo uscito dalla libreria del chiamante (#5400), fra la lettura
            // delle righe e quella dei giochi: la riga non si può più riaprire.
            if (game is null)
            {
                continue;
            }

            items.Add(new ChatConversationDto(row.Id, row.Title, row.FirstQuestion, row.LastMessageAt, game));
        }

        return new ChatConversationListDto(items, totalCount, page, pageSize);
    }

    private async Task<ChatConversationGameDto?> GameOfAsync(
        ConversationRow row,
        Dictionary<Guid, SharedGameEntity> sharedGames,
        Dictionary<Guid, UserLibraryEntryEntity> libraryEntries,
        Dictionary<Guid, PrivateGameEntity> privateGames)
    {
        if (row.SharedGameId is { } sharedGameId)
        {
            // Il repository chiede la voce del chiamante (#5400); qui manca se il gioco è uscito dalla libreria dopo.
            if (!sharedGames.TryGetValue(sharedGameId, out var game)
                || !libraryEntries.TryGetValue(sharedGameId, out var entry))
            {
                return null;
            }

            var coverUrl = await CoverUrlResolver
                .ResolveForUserAsync(game, entry, CoverContext.Card, _blobStorage)
                .ConfigureAwait(false);

            return new ChatConversationGameDto(
                game.Id,
                IsPrivate: false,
                game.Title,
                GameTintPicker.Effective(game.TintOverride, game.TintAuto),
                coverUrl);
        }

        if (row.PrivateGameId is { } privateGameId && privateGames.TryGetValue(privateGameId, out var privateGame))
        {
            return new ChatConversationGameDto(
                privateGame.Id,
                IsPrivate: true,
                privateGame.Title,
                GameTint.Terracotta,
                privateGame.ImageUrl ?? privateGame.ThumbnailUrl);
        }

        return null;
    }
}
