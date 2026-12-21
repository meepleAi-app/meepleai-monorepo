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
/// intero. Se il seguito riproduce la riga fino alla sua ultima parola, è una riscrittura: il primo passo porta in
/// <see cref="JoinStep.Replace"/> la riga esatta da togliere, e il client la sostituisce con il seguito. Così si
/// recupera anche ciò che il taglio aveva spezzato, come un numero di pagina, e una riga riscritta con un'ultima
/// parola diversa non resta due volte.
/// </para>
/// <para>
/// L'ultima parola è l'unica che il seguito può non riprodurre, perché il taglio può averla spezzata: una
/// sostituzione toglie dallo schermo al più quella. Una riga che il modello riscrive senza una parte già letta, o
/// la voce d'elenco dopo, che comincia come quella tagliata, non sono riscritture: la riga resta. Dopo un a capo il
/// modello considerava la riga finita, e il seguito conta come riscrittura solo se la riproduce intera.
/// </para>
/// <para>
/// Se il seguito non è una riscrittura, si toglie soltanto la sovrapposizione più lunga fra la fine della riga e
/// l'inizio del seguito, purché allineata: comincia a inizio riga, dopo uno spazio, oppure con uno spazio. Non c'è
/// una soglia di lunghezza, perché la sovrapposizione vera può essere di un carattere solo («(»).
/// </para>
/// <para>
/// Per decidere si trattiene l'inizio del seguito finché ripete la riga: per la riscrittura, finché ne riproduce
/// l'inizio; per la sovrapposizione, finché può ancora esserlo. Poi ogni pezzo esce appena arriva. Il trattenuto
/// ripete sempre testo già a schermo, quindi uno stream interrotto non perde niente di nuovo. Nessun testo già
/// mostrato va perso: il client toglie la riga solo se la bolla finisce davvero con quel testo.
/// </para>
/// </remarks>
internal sealed class ContinuationJoiner
{
    /// <summary>
    /// Sotto questa lunghezza la riga senza l'ultima parola non basta a riconoscerla («- **Fase»): il seguito deve
    /// allora riprodurre la riga intera.
    /// </summary>
    private const int MinRewriteStem = 12;

    private readonly string _partial;
    private readonly string _tail;
    private readonly string _tailIndent;

    /// <summary>La riga incompleta senza il rientro e senza gli spazi in fondo.</summary>
    private readonly string _line;

    private readonly string _stem;
    private readonly StringBuilder _delivered = new();
    private string _held = string.Empty;
    private bool _decided;
    private bool _replaced;

    internal ContinuationJoiner(string? partialAnswer)
    {
        _partial = partialAnswer ?? string.Empty;
        _tail = UnfinishedLastLine(partialAnswer);
        var tailBody = _tail.TrimStart();
        _tailIndent = _tail[..(_tail.Length - tailBody.Length)];
        _line = tailBody.TrimEnd();
        _stem = RewriteStem(_line);

        // Una parte che finisce a capo, o con una riga di soli spazi, non ha niente da raccordare.
        _decided = _line.Length == 0;
    }

    /// <summary>
    /// Ciò che il seguito deve riprodurre per contare come riscrittura: la riga senza la sua ultima parola, o la
    /// riga intera se senza di essa resta troppo poco.
    /// </summary>
    private static string RewriteStem(string line)
    {
        var lastBreak = line.Length - 1;
        while (lastBreak >= 0 && !char.IsWhiteSpace(line[lastBreak]))
        {
            lastBreak--;
        }

        var stem = lastBreak < 0 ? string.Empty : line[..lastBreak].TrimEnd();
        return stem.Length >= MinRewriteStem ? stem : line;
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

    /// <summary>
    /// Il testo intero della risposta continuata, cioè quello che il client ha a schermo (#5367): la parte già
    /// consegnata, senza la riga incompleta se il raccordo l'ha sostituita, seguita da <see cref="Delivered"/>. È ciò
    /// che il server salva come risposta del messaggio.
    /// </summary>
    internal string Whole => (_replaced ? _partial[..^_tail.Length] : _partial) + Delivered;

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

        // 1. Il seguito ripete la riga: può ancora diventare la riscrittura. Se lo stream finisce qui, il modello ha
        //    ripetuto la riga, o solo il suo inizio: non c'è niente di nuovo da mostrare, e la riga resta com'era.
        if (_line.StartsWith(body, StringComparison.Ordinal))
        {
            return streamEnded ? Decide(null, string.Empty) : JoinStep.Nothing;
        }

        // 2. Una riscrittura: il seguito riproduce la riga fino alla sua ultima parola, poi va oltre o cambia quella.
        //    Se comincia con un a capo, il modello considerava la riga finita: allora deve riprodurla intera, o è la
        //    voce dopo, anche se è uguale tranne l'ultima parola.
        var afterABreak = _held.AsSpan(0, _held.Length - body.Length).Contains('\n');
        if (body.StartsWith(afterABreak ? _line : _stem, StringComparison.Ordinal))
        {
            return Decide(_tail, _tailIndent + body);
        }

        // 3. Non è una riscrittura: si toglie la sovrapposizione allineata più lunga.
        if (!streamEnded && CouldStillGrowIntoAnOverlap(_held))
        {
            return JoinStep.Nothing;
        }

        return Decide(null, _held[LongestOverlap(_held)..]);
    }

    private JoinStep Decide(string? replace, string text)
    {
        _decided = true;
        _replaced = replace is not null;
        _held = string.Empty;
        _delivered.Append(text);
        return new JoinStep(replace, text);
    }

    /// <summary>
    /// Dove cominciano i suffissi della riga che possono ripetersi all'inizio del seguito: quelli allineati. Si
    /// confrontano sul posto: una risposta senza a capo è una riga sola, e copiarli costava circa n²/2 caratteri a
    /// ogni pezzo trattenuto.
    /// </summary>
    private IEnumerable<int> AlignedSuffixStarts()
    {
        for (var i = 0; i < _tail.Length; i++)
        {
            if (i == 0 || _tail[i - 1] == ' ' || _tail[i] == ' ')
            {
                yield return i;
            }
        }
    }

    private bool CouldStillGrowIntoAnOverlap(string held) =>
        AlignedSuffixStarts().Any(i =>
            _tail.Length - i > held.Length && _tail.AsSpan(i).StartsWith(held, StringComparison.Ordinal));

    private int LongestOverlap(string held) =>
        AlignedSuffixStarts()
            .Where(i => held.AsSpan().StartsWith(_tail.AsSpan(i), StringComparison.Ordinal))
            .Select(i => _tail.Length - i)
            .DefaultIfEmpty(0)
            .Max();
}

