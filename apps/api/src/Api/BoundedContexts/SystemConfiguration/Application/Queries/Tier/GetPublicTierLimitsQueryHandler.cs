using Api.BoundedContexts.SystemConfiguration.Application.DTOs;
using Api.Infrastructure;
using Api.SharedKernel.Application.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.SystemConfiguration.Application.Queries.Tier;

/// <summary>
/// #4387: i limiti dei piani che /pricing mostra, cioè quelli che il backend applica
/// (<c>TierEnforcementService</c>), letti dagli stessi <see cref="Domain.Entities.TierDefinition"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Solo <c>free</c> e <c>premium</c>, da un elenco fisso (D1-a).</b> <c>TierDefinition</c> non ha
/// un campo di visibilità: un elenco di tutti i piani metterebbe sulla pagina pubblica anche quello
/// creato dall'admin per prova. Resta fuori anche <c>normal</c>, che l'utente non sceglie e non
/// compra (D2-a). L'elenco è filtrato in un punto solo, la query: l'ordine viene dopo, dalla
/// posizione nell'elenco.
/// </para>
/// <para>
/// <b>Un piano dell'elenco che nel database non c'è non esce</b>, e la risposta resta un 200 con
/// quello che c'è. Non lo si riempie con i default del codice (<c>TierLimits.FreeTier</c>): sarebbero
/// numeri che nessuno ha scelto, e la pagina, senza il piano, non mostra la sua card. Il
/// caso esce nel log come avviso: con il seed all'avvio non dovrebbe capitare.
/// </para>
/// <para>
/// <b>Cache in memoria, <see cref="CacheDuration"/>.</b> La rotta è anonima, e senza cache ogni
/// richiesta leggerebbe il database. Lo stesso modello di <c>TierEnforcementService</c>, che tiene un
/// piano per cinque minuti: <c>UpdateTierDefinitionCommandHandler</c> toglie la chiave quando l'admin
/// cambia un piano, quindi la modifica arriva alla richiesta successiva. Tre limiti, scritti perché
/// la durata è corta apposta e ognuno vale al più una scadenza: la rimozione vale per l'istanza che
/// ha servito la modifica (un'altra istanza resta indietro); la creazione di un piano non toglie la
/// chiave (un <c>free</c> o un <c>premium</c> mancante e poi creato compare dopo); e una lettura
/// partita prima del salvataggio dell'admin, che arriva a <c>Set</c> dopo la rimozione, rimette in
/// cache i numeri vecchi.
/// </para>
/// </remarks>
internal sealed class GetPublicTierLimitsQueryHandler
    : IQueryHandler<GetPublicTierLimitsQuery, IReadOnlyList<PublicTierLimitsDto>>
{
    /// <summary>I piani che la pagina pubblica mostra, nell'ordine delle sue card (D1-a).</summary>
    internal static readonly string[] PublicTierNames = ["free", "premium"];

    /// <summary>
    /// La chiave della risposta in <see cref="IMemoryCache"/>. Non ha la forma
    /// <c>tier_def:{nome}</c> di <c>TierEnforcementService</c>, perché un piano chiamato come questa
    /// chiave non deve poterla sovrascrivere.
    /// </summary>
    internal const string CacheKey = "tier_public_limits";

    internal static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(1);

    private readonly MeepleAiDbContext _db;
    private readonly IMemoryCache _cache;
    private readonly ILogger<GetPublicTierLimitsQueryHandler> _logger;

    public GetPublicTierLimitsQueryHandler(
        MeepleAiDbContext db,
        IMemoryCache cache,
        ILogger<GetPublicTierLimitsQueryHandler> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<IReadOnlyList<PublicTierLimitsDto>> Handle(
        GetPublicTierLimitsQuery request, CancellationToken cancellationToken)
    {
        if (_cache.TryGetValue(CacheKey, out IReadOnlyList<PublicTierLimitsDto>? cached) && cached is not null)
            return cached;

        var tiers = await _db.TierDefinitions
            .AsNoTracking()
            .Where(t => PublicTierNames.Contains(t.Name))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        IReadOnlyList<PublicTierLimitsDto> result = tiers
            .OrderBy(t => Array.IndexOf(PublicTierNames, t.Name))
            .Select(PublicTierLimitsDto.FromEntity)
            .ToList()
            .AsReadOnly();

        var missing = PublicTierNames.Except(tiers.Select(t => t.Name), StringComparer.Ordinal).ToList();
        if (missing.Count > 0)
        {
            _logger.LogWarning(
                "Public tier limits: no plan named {MissingTiers}; /pricing shows no limits for it",
                string.Join(", ", missing));
        }

        _cache.Set(CacheKey, result, CacheDuration);
        return result;
    }
}
