using Api.Observability;
using Api.SharedKernel.Exceptions;
using Api.SharedKernel.Services;

#pragma warning disable MA0048 // File name must match type name - the quota rule and what it found
namespace Api.BoundedContexts.KnowledgeBase.Application.SessionAssistant;

/// <summary>
/// Ciò che <see cref="AssistantTurnQuota.CheckAsync"/> ha letto per un host. Il turno lo tiene dalla verifica al
/// conteggio.
/// </summary>
/// <param name="UserId">L'host.</param>
/// <param name="Current">I turni e le dispute già contati oggi, giorno UTC.</param>
/// <param name="Max">Quanti ne prevede il piano: <c>MaxSessionQueries</c>.</param>
/// <param name="Exceeded">La quota è finita: il turno si ferma qui. Mai vero se il contatore non si è letto.</param>
/// <param name="Counts">Falso per chi non ha un limite (admin, editor): il loro contatore non cresce.</param>
/// <param name="ResetsAt">Quando il contatore riparte, in UTC. Nullo per chi non ha un limite.</param>
/// <param name="CounterReadable">Falso se Redis non ha risposto: allora <c>Current</c> è 0 e la quota non ferma.</param>
internal sealed record AssistantTurnQuotaCheck(
    Guid UserId, int Current, int Max, bool Exceeded, bool Counts, DateTime? ResetsAt, bool CounterReadable)
{
    /// <summary>Il 403 <c>tier_limit_exceeded</c> che gli altri limiti del piano usano già.</summary>
    public TierLimitExceededException ToException() => new(AssistantTurnQuota.LimitType, Current, Max);
}

/// <summary>
/// #5420: la quota del piano per i turni dell'assistente in partita. È quella delle query di sessione
/// (<see cref="TierAction.SessionAgentQuery"/>, il campo «Query sessione» dell'editor dei piani), per utente e per
/// giorno UTC, e la condivide l'arbitro delle dispute.
/// </summary>
/// <remarks>
/// La usano il turno, che rifiuta, e il pannello (#4372), che lo dice prima della domanda: con due copie della
/// regola il pannello potrebbe dire «disponibile» a un turno che risponde 403.
/// <para>
/// Il turno si conta quando viene ammesso, non quando la risposta è salvata come fa la chat: un client che si
/// disconnette dopo aver fatto partire le chiamate al modello le ha già fatte pagare. Fra la lettura e il conteggio
/// non c'è un'operazione atomica: due turni dello stesso host in parallelo li ferma prima la politica di
/// concorrenza della rotta (<c>SessionAssistantTurnPolicy</c>), che conta in memoria, per replica.
/// </para>
/// </remarks>
internal sealed class AssistantTurnQuota
{
    /// <summary>Il codice del rifiuto, come lo scrive il 403 e come lo legge il pannello.</summary>
    public const string ExceededCode = "tier_limit_exceeded";

    /// <summary>Il tipo di limite nel 403: quello delle query di sessione.</summary>
    public const string LimitType = nameof(TierAction.SessionAgentQuery);

    private readonly ITierEnforcementService _tiers;
    private readonly ILogger<AssistantTurnQuota> _logger;

    public AssistantTurnQuota(ITierEnforcementService tiers, ILogger<AssistantTurnQuota> logger)
    {
        _tiers = tiers ?? throw new ArgumentNullException(nameof(tiers));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Legge il contatore dell'host. Non lancia e non avvisa: il turno decide di rifiutare, il pannello di dirlo, e
    /// una lettura del pannello con Redis giù non è un turno passato senza verifica.
    /// </summary>
    public async Task<AssistantTurnQuotaCheck> CheckAsync(Guid userId, CancellationToken cancellationToken)
    {
        var usage = await _tiers.CheckUsageAsync(userId, TierAction.SessionAgentQuery, cancellationToken)
            .ConfigureAwait(false);

        return new AssistantTurnQuotaCheck(
            userId, usage.Current, usage.Max, usage.Exceeded, Counts: !usage.IsUnlimited, usage.ResetsAt,
            usage.CounterReadable);
    }

    /// <summary>
    /// Conta un turno ammesso. Non per chi non ha un limite. Se il contatore non si è letto, il turno passa senza
    /// verifica: è qui che lo si dice, una volta per turno.
    /// </summary>
    public async Task CountAdmittedTurnAsync(AssistantTurnQuotaCheck check, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(check);
        if (!check.Counts)
        {
            return;
        }

        if (!check.CounterReadable)
        {
            // Redis non risponde. Il turno passa, come la domanda della chat: la spesa la protegge il tetto del
            // gateway, che invece blocca. Ma non passa in silenzio.
            _logger.LogWarning(
                "The session query quota of user {UserId} could not be read (limit {Max}): the assistant turn goes through unchecked",
                check.UserId, check.Max);
            MeepleAiMetrics.RecordSessionAssistantQuotaUnreadable();
        }

        await _tiers.RecordUsageAsync(check.UserId, TierAction.SessionAgentQuery, cancellationToken).ConfigureAwait(false);
    }
}
