using System.Text;

namespace Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;

/// <summary>
/// #5247: raccorda il seguito di «Continua» con la parte già mostrata. Il taglio per lunghezza cade spesso a metà
/// riga, e il modello ripartiva dall'inizio della riga o della parola: a schermo restavano pezzi ripetuti,
/// riferimenti di pagina spezzati e Markdown rotto.
/// </summary>
/// <remarks>
/// <para>
/// Il prompt passa a parte l'ultima riga incompleta (<see cref="UnfinishedLastLine"/>) e chiede di riscriverla per
/// intero. Se il seguito comincia riproducendo l'apertura di quella riga, è una riscrittura: il primo passo porta
/// in <see cref="JoinStep.Replace"/> la riga esatta da togliere, e il client la sostituisce con il seguito. Così si
/// recupera anche ciò che il taglio aveva spezzato, come un numero di pagina, e una riga riscritta con una fine
/// diversa non resta due volte.
/// </para>
/// <para>
/// Se il seguito non è una riscrittura, si toglie soltanto la sovrapposizione più lunga fra la fine della riga e
/// l'inizio del seguito, purché allineata: comincia a inizio riga, dopo uno spazio, oppure con uno spazio. Non c'è
/// una soglia di lunghezza, perché la sovrapposizione vera può essere di un carattere solo («(»).
/// </para>
/// <para>
/// Per decidere si trattiene l'inizio del seguito: al più l'apertura della riga per la riscrittura, al più la riga
/// intera per la sovrapposizione. Poi ogni pezzo esce appena arriva. Nessun testo già mostrato va perso: il client
/// toglie la riga solo se la bolla finisce davvero con quel testo.
/// </para>
/// </remarks>
internal sealed class ContinuationJoiner
{
    /// <summary>
    /// Quanta parte dell'apertura della riga il seguito deve riprodurre per contare come riscrittura: metà della
    /// riga, almeno 12 caratteri e non più di 40, o la riga intera se è più corta.
    /// </summary>
    private const int MinRewriteOpening = 12;

    private const int MaxRewriteOpening = 40;

    private readonly string _tail;
    private readonly string _tailBody;
    private readonly string _tailIndent;
    private readonly int _opening;
    private readonly StringBuilder _delivered = new();
    private string _held = string.Empty;
    private bool _decided;

    internal ContinuationJoiner(string? partialAnswer)
    {
        _tail = UnfinishedLastLine(partialAnswer);
        _tailBody = _tail.TrimStart();
        _tailIndent = _tail[..(_tail.Length - _tailBody.Length)];
        _opening = Math.Min(
            _tailBody.Length,
            Math.Max(MinRewriteOpening, Math.Min(MaxRewriteOpening, _tailBody.Length / 2)));

        // Una parte che finisce a capo, o con una riga di soli spazi, non ha niente da raccordare.
        _decided = _tailBody.Trim().Length == 0;
    }

    /// <summary>L'ultima riga della parte già mostrata: il testo dopo l'ultimo a capo, vuoto se finisce a capo.</summary>
    internal static string UnfinishedLastLine(string? partialAnswer)
    {
        if (string.IsNullOrEmpty(partialAnswer))
        {
            return string.Empty;
        }

        return partialAnswer[(partialAnswer.LastIndexOf('\n') + 1)..];
    }

    /// <summary>Il testo del seguito che è uscito, cioè ciò che si accoda dopo l'eventuale sostituzione.</summary>
    internal string Delivered => _delivered.ToString();

    /// <summary>Un pezzo del seguito; ritorna ciò che si può mostrare adesso, anche niente.</summary>
    internal JoinStep Push(string chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);

        if (_decided)
        {
            _delivered.Append(chunk);
            return new JoinStep(null, chunk);
        }

        _held += chunk;
        return TryDecide(streamEnded: false);
    }

    /// <summary>Lo stream è finito: decide su ciò che era ancora trattenuto.</summary>
    internal JoinStep Complete() => _decided ? JoinStep.Nothing : TryDecide(streamEnded: true);

    private JoinStep TryDecide(bool streamEnded)
    {
        var body = _held.TrimStart();

        // 1. Una riscrittura: il seguito riproduce l'apertura della riga incompleta.
        if (body.Length >= _opening)
        {
            if (body.StartsWith(_tailBody[.._opening], StringComparison.Ordinal))
            {
                return Decide(_tail, _tailIndent + body);
            }
        }
        else if (_tailBody.StartsWith(body, StringComparison.Ordinal))
        {
            // Può ancora diventare la riscrittura. Se lo stream finisce qui, il modello ha ripetuto solo l'inizio
            // della riga: non c'è niente di nuovo da mostrare.
            return streamEnded ? Decide(null, string.Empty) : JoinStep.Nothing;
        }

        // 2. Non è una riscrittura: si toglie la sovrapposizione allineata più lunga.
        if (!streamEnded && CouldStillGrowIntoAnOverlap(_held))
        {
            return JoinStep.Nothing;
        }

        return Decide(null, _held[LongestOverlap(_held)..]);
    }

    private JoinStep Decide(string? replace, string text)
    {
        _decided = true;
        _held = string.Empty;
        _delivered.Append(text);
        return new JoinStep(replace, text);
    }

    /// <summary>I suffissi della riga che possono ripetersi all'inizio del seguito: allineati, e non solo spazi.</summary>
    private IEnumerable<string> AlignedSuffixes()
    {
        for (var i = 0; i < _tail.Length; i++)
        {
            var aligned = i == 0 || _tail[i - 1] == ' ' || _tail[i] == ' ';
            var suffix = _tail[i..];
            if (aligned && suffix.Trim().Length > 0)
            {
                yield return suffix;
            }
        }
    }

    private bool CouldStillGrowIntoAnOverlap(string held) =>
        AlignedSuffixes().Any(s => s.Length > held.Length && s.StartsWith(held, StringComparison.Ordinal));

    private int LongestOverlap(string held) =>
        AlignedSuffixes()
            .Where(s => held.StartsWith(s, StringComparison.Ordinal))
            .Select(s => s.Length)
            .DefaultIfEmpty(0)
            .Max();
}

