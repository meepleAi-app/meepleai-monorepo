using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Persistence;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.KnowledgeBase.Application.Queries.GetRulesReadyGameIds;

/// <summary>
/// Handles <see cref="GetRulesReadyGameIdsQuery"/>: the rule of <see cref="GetKnowledgeBaseStatusQueryHandler"/> for many
/// games at once, so the library can mark them without asking the status of each one.
/// </summary>
/// <remarks>
/// <para>
/// A game is ready when all three hold, which are the three things the band reads (#5280):
/// (a) the caller may ask about it (<see cref="IRagAccessService.CanAccessRagAsync"/>: an admin always; a catalog game
/// that is public or whose ownership the caller declared; their own private game);
/// (b) no PDF the caller reads blocks the answer (<see cref="DocumentReadiness.OfFacts"/>: none still in progress, not
/// all failed, a searchable index counts as done — #5288);
/// (c) at least one PDF they may read has a searchable index, on the PDFs the status counts: for a catalog game those
/// with <c>SharedGameId</c> and no <c>PrivateGameId</c>, for a private game those with <c>PrivateGameId</c>.
/// </para>
/// <para>
/// Access costs one read per kind of game (the catalog ids <see cref="IRagAccessService.GetAccessibleGameIdsAsync"/> lists,
/// the caller's private games), none for an admin; the PDFs of all the games are one more read, each with the facts the
/// rule reads and whether it has a searchable index, the facts (b) and (c) share — never one per game. The PDFs are read for the caller
/// (<see cref="PdfViewer.Of"/>): the role opens the access check and does not widen what the answers read (ADR-101).
/// </para>
/// </remarks>
internal sealed class GetRulesReadyGameIdsQueryHandler : IQueryHandler<GetRulesReadyGameIdsQuery, IReadOnlySet<Guid>>
{
    private readonly MeepleAiDbContext _dbContext;
    private readonly IRagAccessService _ragAccessService;

    public GetRulesReadyGameIdsQueryHandler(MeepleAiDbContext dbContext, IRagAccessService ragAccessService)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _ragAccessService = ragAccessService ?? throw new ArgumentNullException(nameof(ragAccessService));
    }

    public async Task<IReadOnlySet<Guid>> Handle(GetRulesReadyGameIdsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var sharedAsked = query.SharedGameIds.Distinct().ToList();
        var privateAsked = query.PrivateGameIds.Distinct().ToList();
        if (sharedAsked.Count == 0 && privateAsked.Count == 0)
        {
            return new HashSet<Guid>();
        }

        // The role as the status handler reads it.
        var role = Enum.TryParse<UserRole>(query.UserRole, ignoreCase: true, out var parsedRole)
            ? parsedRole
            : UserRole.User;

        // (a) access.
        var sharedAllowed = await AllowedCatalogGamesAsync(query.UserId, role, sharedAsked, cancellationToken).ConfigureAwait(false);
        var privateAllowed = await AllowedPrivateGamesAsync(query.UserId, role, privateAsked, cancellationToken).ConfigureAwait(false);
        if (sharedAllowed.Count == 0 && privateAllowed.Count == 0)
        {
            return new HashSet<Guid>();
        }

        // (b) and (c): the PDFs of every game that passed, in one read — by either column, as the status reads them.
        var viewer = PdfViewer.Of(query.UserId);
        var indexed = KbIndex.IndexedPdfIds(_dbContext);
        var wanted = sharedAllowed.Concat(privateAllowed).Distinct().ToList();
        var rows = await _dbContext.PdfDocuments
            .AsNoTracking()
            .Where(p => (p.SharedGameId != null && wanted.Contains(p.SharedGameId.Value))
                || (p.PrivateGameId != null && wanted.Contains(p.PrivateGameId.Value)))
            .Select(p => new PdfRow(
                p.SharedGameId, p.PrivateGameId, p.IsPublic, p.UploadedByUserId, p.ProcessingState, p.IsActiveForRag,
                indexed.Contains(p.Id)))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var byGame = new Dictionary<Guid, List<PdfRow>>();
        foreach (var row in rows)
        {
            Index(byGame, row.SharedGameId, row);
            Index(byGame, row.PrivateGameId, row);
        }

        var ready = new HashSet<Guid>();
        foreach (var game in sharedAllowed)
        {
            if (byGame.TryGetValue(game, out var gameRows)
                && IsReady(gameRows, viewer, row => row.SharedGameId == game && row.PrivateGameId is null))
            {
                ready.Add(game);
            }
        }

        foreach (var game in privateAllowed)
        {
            if (byGame.TryGetValue(game, out var gameRows)
                && IsReady(gameRows, viewer, row => row.PrivateGameId == game))
            {
                ready.Add(game);
            }
        }

        return ready;
    }

    /// <summary>
    /// The catalog games among <paramref name="asked"/> the caller may ask about: all of them for an admin
    /// (<see cref="IRagAccessService.CanAccessRagAsync"/> rule 1), otherwise those <see cref="IRagAccessService.GetAccessibleGameIdsAsync"/> lists.
    /// </summary>
    private async Task<List<Guid>> AllowedCatalogGamesAsync(
        Guid userId, UserRole role, List<Guid> asked, CancellationToken cancellationToken)
    {
        if (asked.Count == 0 || IsAdmin(role))
        {
            return asked;
        }

        var accessible = (await _ragAccessService.GetAccessibleGameIdsAsync(userId, role, cancellationToken).ConfigureAwait(false))
            .ToHashSet();
        return asked.Where(accessible.Contains).ToList();
    }

    /// <summary>
    /// The private games among <paramref name="asked"/> the caller may ask about: all of them for an admin, otherwise
    /// their own (<see cref="IRagAccessService.CanAccessRagAsync"/> rule 4). A soft-deleted game is out by the global
    /// query filter.
    /// </summary>
    private async Task<List<Guid>> AllowedPrivateGamesAsync(
        Guid userId, UserRole role, List<Guid> asked, CancellationToken cancellationToken)
    {
        if (asked.Count == 0 || IsAdmin(role))
        {
            return asked;
        }

        return await _dbContext.PrivateGames
            .AsNoTracking()
            .Where(g => asked.Contains(g.Id) && g.OwnerId == userId)
            .Select(g => g.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private static bool IsAdmin(UserRole role) => role is UserRole.Admin or UserRole.SuperAdmin;

    private static void Index(Dictionary<Guid, List<PdfRow>> byGame, Guid? game, PdfRow row)
    {
        if (game is not { } id)
        {
            return;
        }

        if (!byGame.TryGetValue(id, out var list))
        {
            byGame[id] = list = [];
        }

        list.Add(row);
    }

    /// <summary>
    /// (b) and (c) on the PDFs of one game: nothing the caller reads blocks the answer, and one of the PDFs the status
    /// counts for this kind of game is visible to them with a searchable index.
    /// </summary>
    private static bool IsReady(List<PdfRow> gameRows, PdfViewer viewer, Func<PdfRow, bool> countedByStatus)
    {
        var facts = gameRows
            .Select(r => new PdfReadinessFacts(
                r.IsPublic,
                r.UploadedByUserId,
                GetKnowledgeBaseStatusQueryHandler.ParseState(r.ProcessingState),
                r.IsActiveForRag,
                r.HasSearchableIndex))
            .ToList();
        if (DocumentReadiness.OfFacts(facts, viewer).ErrorCode is not null)
        {
            return false;
        }

        return gameRows.Any(r =>
            countedByStatus(r)
            && r.HasSearchableIndex
            && PdfVisibility.IsVisibleTo(r.IsPublic, r.UploadedByUserId, viewer));
    }

    private sealed record PdfRow(
        Guid? SharedGameId,
        Guid? PrivateGameId,
        bool IsPublic,
        Guid? UploadedByUserId,
        string? ProcessingState,
        bool IsActiveForRag,
        bool HasSearchableIndex);
}
