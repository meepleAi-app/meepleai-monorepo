using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Persistence;
using Api.SharedKernel.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.SharedGameCatalog.Application.Services;

/// <summary>
/// #5280: keeps <c>shared_games.has_knowledge_base</c> equal to its source. A catalog game has a KB when one of its
/// PDFs, not tied to a private game and public, has a searchable index (<see cref="KbIndex"/>). Public because the flag
/// is one for everyone, like the badge and the «AI ready» filter that read it (ADR-101): another user's private upload
/// answers only them, and the demo seed's PDFs without an index answer nobody.
/// </summary>
/// <remarks>
/// <para>
/// The writers used to set the flag to <c>true</c> and never back, and only from a <c>Ready</c> PDF: a game whose only
/// PDF was a user's private upload, or a seed row with no index, was «AI ready» for everyone and answered nothing.
/// Every write here recomputes the flag from the source inside the UPDATE, in both directions, so the order in which
/// the events arrive does not matter: the last statement reads the last committed source.
/// </para>
/// <para>
/// A recompute evicts the catalog caches that carry the flag — the list (<c>search-games</c>), the rails and the game's
/// detail — through <see cref="ISharedGameCacheInvalidator"/>, best effort: the flag is already written. Every time, not
/// only when the flag flips: each <c>KbsCount</c> of the catalog reads the same rule (#5288), so a change that keeps the
/// flag can still change the count those caches show.
/// </para>
/// </remarks>
internal interface ICatalogKbFlagProjection
{
    /// <summary>
    /// Recomputes one game's flag from the source in a single UPDATE, in both directions, and evicts the catalog caches
    /// every time: the KB counts they show read the same rule, and can change while the flag does not (#5288).
    /// </summary>
    /// <returns>The new value when it changed; <c>null</c> when it did not, or the game does not exist.</returns>
    Task<bool?> RecomputeAsync(Guid sharedGameId, CancellationToken cancellationToken);

    /// <summary>
    /// Recomputes the games whose flag differs from the source, at most <paramref name="maxGamesPerDirection"/> raised
    /// and as many lowered, and evicts the catalog caches of the games it looked at. A raise needs an index older than
    /// <see cref="CatalogKbFlagProjection.RaiseGracePeriod"/>: a fresh one is the indexing event's to raise.
    /// </summary>
    Task<CatalogKbFlagReconciliation> ReconcileAsync(int maxGamesPerDirection, CancellationToken cancellationToken);
}

/// <summary>What a reconciliation found and changed.</summary>
/// <param name="RaisedGameIds">The games found with the flag down and a settled public index.</param>
/// <param name="Raised">How many of them the UPDATE raised: fewer when another writer got there first.</param>
/// <param name="LoweredGameIds">The games found with the flag up and no public index.</param>
/// <param name="Lowered">How many of them the UPDATE lowered.</param>
internal sealed record CatalogKbFlagReconciliation(
    IReadOnlyList<Guid> RaisedGameIds,
    int Raised,
    IReadOnlyList<Guid> LoweredGameIds,
    int Lowered)
{
    public static CatalogKbFlagReconciliation None { get; } = new([], 0, [], 0);
}

internal sealed class CatalogKbFlagProjection : ICatalogKbFlagProjection
{
    /// <summary>
    /// How old an index must be before the reconciliation raises a flag for it. The indexing pipeline commits the
    /// completed index and only then publishes the event whose handler raises the flag, with other handlers and a cache
    /// call in between: a reconciliation running in that window would raise the flag itself and report a broken event
    /// chain that is not broken (review of #5280).
    /// </summary>
    internal static readonly TimeSpan RaiseGracePeriod = TimeSpan.FromMinutes(5);

    private readonly MeepleAiDbContext _db;
    private readonly ISharedGameCacheInvalidator _caches;
    private readonly TimeProvider _time;

    public CatalogKbFlagProjection(MeepleAiDbContext db, ISharedGameCacheInvalidator caches, TimeProvider time)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _caches = caches ?? throw new ArgumentNullException(nameof(caches));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    public async Task<bool?> RecomputeAsync(Guid sharedGameId, CancellationToken cancellationToken)
    {
        var pdfs = PublicIndexedCatalogPdfs();

        var changed = await _db.SharedGames
            .Where(g => g.Id == sharedGameId && g.HasKnowledgeBase != pdfs.Any(p => p.SharedGameId == g.Id))
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(g => g.HasKnowledgeBase, g => pdfs.Any(p => p.SharedGameId == g.Id)),
                cancellationToken)
            .ConfigureAwait(false);
        // #5288: every KbsCount of the catalog is this rule, so a change that keeps the flag can still change the count
        // the list and the detail show (a second public PDF, one of two made private or taken out of the search): the
        // caches go every time. The source is written: the eviction does not depend on the caller (same reason as
        // SharedGameCacheInvalidator), and it comes before the read below, which may fail (review of #5280).
        await _caches.EvictDetailAndListAsync(sharedGameId, CancellationToken.None).ConfigureAwait(false);
        if (changed == 0)
        {
            return null;
        }

        return await _db.SharedGames
            .AsNoTracking()
            .Where(g => g.Id == sharedGameId)
            .Select(g => (bool?)g.HasKnowledgeBase)
            .FirstOrDefaultAsync(CancellationToken.None)
            .ConfigureAwait(false);
    }

    public async Task<CatalogKbFlagReconciliation> ReconcileAsync(int maxGamesPerDirection, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxGamesPerDirection);
        var pdfs = PublicIndexedCatalogPdfs();
        // A raise is for an index older than the grace period: a fresh one is still the inline handler's to raise.
        var settledPdfs = PublicIndexedCatalogPdfs(_time.GetUtcNow().UtcDateTime - RaiseGracePeriod);

        var toRaise = await _db.SharedGames
            .AsNoTracking()
            .Where(g => !g.HasKnowledgeBase && settledPdfs.Any(p => p.SharedGameId == g.Id))
            .OrderBy(g => g.Id)
            .Select(g => g.Id)
            .Take(maxGamesPerDirection)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var toLower = await _db.SharedGames
            .AsNoTracking()
            .Where(g => g.HasKnowledgeBase && !pdfs.Any(p => p.SharedGameId == g.Id))
            .OrderBy(g => g.Id)
            .Select(g => g.Id)
            .Take(maxGamesPerDirection)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (toRaise.Count == 0 && toLower.Count == 0)
        {
            return CatalogKbFlagReconciliation.None;
        }

        // One UPDATE per direction, each with the predicate inside: a game another writer fixed in between is not
        // touched, and the counts say what this run changed. The ids are the games found, which the evictions cover:
        // also when the second UPDATE fails after the first one wrote.
        var raised = 0;
        var lowered = 0;
        try
        {
            if (toRaise.Count > 0)
            {
                raised = await _db.SharedGames
                    .Where(g => toRaise.Contains(g.Id) && !g.HasKnowledgeBase && pdfs.Any(p => p.SharedGameId == g.Id))
                    .ExecuteUpdateAsync(setters => setters.SetProperty(g => g.HasKnowledgeBase, true), cancellationToken)
                    .ConfigureAwait(false);
            }

            if (toLower.Count > 0)
            {
                lowered = await _db.SharedGames
                    .Where(g => toLower.Contains(g.Id) && g.HasKnowledgeBase && !pdfs.Any(p => p.SharedGameId == g.Id))
                    .ExecuteUpdateAsync(setters => setters.SetProperty(g => g.HasKnowledgeBase, false), cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            await _caches.EvictDetailsAndListAsync([.. toRaise, .. toLower], CancellationToken.None).ConfigureAwait(false);
        }

        return new CatalogKbFlagReconciliation(toRaise, raised, toLower, lowered);
    }

    /// <summary>
    /// The PDFs that give their catalog game a KB (<see cref="KbIndex.PublicCatalogPdfs"/>, the rule the catalog's
    /// <c>KbsCount</c> also reads).
    /// </summary>
    /// <param name="indexedBefore">When set, only an index that was already searchable at that time counts.</param>
    private IQueryable<PdfDocumentEntity> PublicIndexedCatalogPdfs(DateTime? indexedBefore = null) =>
        KbIndex.PublicCatalogPdfs(_db, indexedBefore);
}
