using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.Models;

namespace Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;

/// <summary>
/// #5367 (D3): quali riferimenti al manuale porta una risposta della chat del gioco. È una funzione pura: chi la
/// chiama le dà ciò che il pipeline ha già in mano (le corrispondenze in linea e i passaggi del prompt) e l'insieme dei
/// PDF che chi chiede può leggere, e riceve ciò che il messaggio salva.
/// </summary>
/// <remarks>
/// <para>
/// Le regole, in quest'ordine: una risposta vuota o una rinuncia non porta riferimenti; poi le corrispondenze in linea,
/// nell'ordine in cui compaiono nel testo; se non ne resta nessuna, i passaggi nel loro ordine, al più
/// <see cref="MaxPassageReferences"/>. Ovunque, un riferimento è un PDF che chi chiede legge e una pagina, e due
/// riferimenti allo stesso PDF e alla stessa pagina sono uno.
/// </para>
/// <para>
/// Una fonte che non è l'id di un PDF (la ricaduta sull'id vettoriale, un testo qualunque) cade senza errore: lo
/// stesso vale per un id che chi chiede non legge: l'insieme dei PDF leggibili è l'unico arbitro.
/// </para>
/// </remarks>
internal static class AnswerReferences
{
    /// <summary>Il massimo di riferimenti presi dai passaggi. Non vale per le corrispondenze in linea.</summary>
    internal const int MaxPassageReferences = 3;

    /// <summary>Il prefisso con cui un passaggio dichiara il PDF di cui fa parte: <c>PDF:{id}</c>.</summary>
    private const string PdfSourcePrefix = "PDF:";

    /// <summary>
    /// Ogni PDF che le corrispondenze in linea e i passaggi nominano, letto o no: è ciò che si chiede al repository per
    /// sapere quali di loro chi chiede può leggere.
    /// </summary>
    internal static IReadOnlySet<Guid> CandidatePdfIds(
        IReadOnlyList<InlineCitationMatch> inline,
        IReadOnlyList<Snippet> passages)
    {
        var candidates = new HashSet<Guid>();

        foreach (var match in inline)
        {
            if (TryReadPdfId(match.PdfDocumentId, out var pdfId))
            {
                candidates.Add(pdfId);
            }
        }

        foreach (var passage in passages)
        {
            if (TryReadPdfId(passage.source, out var pdfId))
            {
                candidates.Add(pdfId);
            }
        }

        return candidates;
    }

    /// <summary>I riferimenti che la risposta salva, nell'ordine in cui il client li mostra.</summary>
    internal static IReadOnlyList<AnswerReference> Select(
        string answer,
        IReadOnlyList<InlineCitationMatch> inline,
        IReadOnlyList<Snippet> passages,
        IReadOnlySet<Guid> readablePdfIds)
    {
        if (string.IsNullOrWhiteSpace(answer) || RulebookRefusal.IsRefusal(answer))
        {
            return [];
        }

        var fromInline = Readable(
            inline.OrderBy(match => match.StartOffset).Select(match => (Source: match.PdfDocumentId, Page: match.PageNumber)),
            readablePdfIds);
        if (fromInline.Count > 0)
        {
            return fromInline;
        }

        return Readable(passages.Select(passage => (Source: passage.source, Page: passage.page)), readablePdfIds)
            .Take(MaxPassageReferences)
            .ToList();
    }

    /// <summary>Le fonti che sono un PDF leggibile, nel loro ordine e senza ripetere la stessa pagina dello stesso PDF.</summary>
    private static List<AnswerReference> Readable(
        IEnumerable<(string Source, int? Page)> sources,
        IReadOnlySet<Guid> readablePdfIds)
    {
        var references = new List<AnswerReference>();

        foreach (var (source, page) in sources)
        {
            if (!TryReadPdfId(source, out var pdfId) || !readablePdfIds.Contains(pdfId))
            {
                continue;
            }

            // La pagina la normalizza il riferimento (sotto 1 è nessuna pagina): il confronto è sul valore normalizzato.
            var reference = new AnswerReference(pdfId, page);
            if (!references.Contains(reference))
            {
                references.Add(reference);
            }
        }

        return references;
    }

    /// <summary>L'id di un PDF da una fonte: <c>PDF:{id}</c> dei passaggi, o l'id nudo delle corrispondenze in linea.</summary>
    private static bool TryReadPdfId(string? source, out Guid pdfId)
    {
        pdfId = Guid.Empty;
        if (string.IsNullOrWhiteSpace(source))
        {
            return false;
        }

        var id = source.StartsWith(PdfSourcePrefix, StringComparison.Ordinal) ? source[PdfSourcePrefix.Length..] : source;
        return Guid.TryParse(id, out pdfId);
    }
}
