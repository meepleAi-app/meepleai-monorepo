using Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Services.Answering;

/// <summary>
/// #5247: il seguito di «Continua» si raccorda con la parte tagliata. Il prompt chiede al modello di
/// riscrivere l'ultima riga incompleta; se lo fa, la riga si sostituisce; se non lo fa, si toglie solo
/// la sovrapposizione allineata. I casi letterali vengono dalla verifica di #4389 sul modello vero.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
public sealed class ContinuationJoinerTests
{
    /// <summary>
    /// Ciò che l'utente legge: la parte già mostrata, con la riga incompleta tolta se il server lo chiede
    /// e solo se la bolla finisce davvero con quel testo, poi il seguito. È ciò che fanno le due viste.
    /// </summary>
    private static string Screen(string partial, IEnumerable<string> chunks)
    {
        var joiner = new ContinuationJoiner(partial);
        var screen = partial;
        foreach (var chunk in chunks)
        {
            screen = Apply(screen, joiner.Push(chunk));
        }

        // Ciò che esce solo alla fine dello stream era trattenuto, e il trattenuto deve ripetere testo già a
        // schermo: se lo stream si fosse interrotto, non si sarebbe perso niente di nuovo.
        var end = joiner.Complete();
        end.Replace.Should().BeNull("the end of the stream decides nothing new");
        screen.Contains(end.Text.Trim(), StringComparison.Ordinal)
            .Should().BeTrue($"what was held until the end ({end.Text}) repeats text already on screen");
        var result = Apply(screen, end);

        // #5367: il server salva ciò che il client ha a schermo, quindi il testo intero è lo stesso per costruzione.
        joiner.Whole.Should().Be(result);
        return result;
    }

    /// <summary>Il testo intero che il joiner dichiara dopo aver ricevuto il seguito, senza passare dallo schermo.</summary>
    private static string WholeAfter(string partial, IEnumerable<string> chunks)
    {
        var joiner = new ContinuationJoiner(partial);
        foreach (var chunk in chunks)
        {
            joiner.Push(chunk);
        }

        joiner.Complete();
        return joiner.Whole;
    }

    private static string Apply(string screen, JoinStep step)
    {
        if (step.Replace is { } replace && screen.EndsWith(replace, StringComparison.Ordinal))
        {
            screen = screen[..^replace.Length];
        }

        return screen + step.Text;
    }

    /// <summary>Lo stesso seguito in un pezzo solo e un carattere alla volta.</summary>
    private static IEnumerable<string[]> AsChunks(string continuation) =>
        [[continuation], continuation.Select(c => c.ToString()).ToArray()];

    private static void BothWays(string partial, string continuation, string expected)
    {
        foreach (var chunks in AsChunks(continuation))
        {
            Screen(partial, chunks).Should().Be(expected, $"in {chunks.Length} chunk(s)");
        }
    }

    // ─── Il modello riscrive la riga incompleta, come chiede il prompt ─────────

    [Fact]
    public void TheCutInsideABracket_RewrittenByTheModel_LeavesOneBracket()
    {
        BothWays(
            "Punteggio:\n- Quando collochi una piastrella conta tutte le piastrelle collegate (",
            "- Quando collochi una piastrella conta tutte le piastrelle collegate (inclusa quella appena collocata).",
            "Punteggio:\n- Quando collochi una piastrella conta tutte le piastrelle collegate (inclusa quella appena collocata).");
    }

    [Fact]
    public void TheCutInsideAPageReference_RewrittenByTheModel_RecoversThePage()
    {
        BothWays(
            "Movimento:\n- Il segnalino si sposta sopra di essa [Page ",
            "- Il segnalino si sposta sopra di essa [Page 7]\n- Se il segnalino esce dal tracciato, torna all'inizio.",
            "Movimento:\n- Il segnalino si sposta sopra di essa [Page 7]\n- Se il segnalino esce dal tracciato, torna all'inizio.");
    }

    [Fact]
    public void TheCutInsideBold_RewrittenByTheModel_LeavesTheBoldOnce()
    {
        BothWays(
            "Punteggio finale:\n- **10 punti",
            "- **10 punti** per ogni colore completo.",
            "Punteggio finale:\n- **10 punti** per ogni colore completo.");
    }

    [Fact]
    public void ARewriteThatEndsDifferently_ReplacesTheLine()
    {
        // La riga incompleta finisce con «e »; il modello la riscrive con «, poi». Togliendo solo la
        // sovrapposizione esatta la riga resterebbe due volte.
        BothWays(
            "Turno:\n- Il giocatore attivo sceglie una fila e ",
            "- Il giocatore attivo sceglie una fila, poi prende tutte le tessere.",
            "Turno:\n- Il giocatore attivo sceglie una fila, poi prende tutte le tessere.");
    }

    [Fact]
    public void ARewriteAfterALineBreak_ReplacesTheLineInPlace()
    {
        BothWays(
            "Punteggio finale:\n- **10 punti",
            "\n- **10 punti** per ogni colore completo.",
            "Punteggio finale:\n- **10 punti** per ogni colore completo.");
    }

    [Fact]
    public void AShortLineEndingWithASpace_RewrittenWithoutIt_IsReplaced()
    {
        // Una riga corta deve tornare intera, ma lo spazio dopo la sua ultima parola non conta.
        BothWays(
            "Setup:\n- Pesca ",
            "- Pesca\n- Scarta una carta.",
            "Setup:\n- Pesca\n- Scarta una carta.");
    }

    [Fact]
    public void AnIndentedLine_KeepsItsIndentation()
    {
        BothWays(
            "Varianti:\n  - **2 giocatori",
            "- **2 giocatori**: si usa una fila in meno.",
            "Varianti:\n  - **2 giocatori**: si usa una fila in meno.");
    }

    [Fact]
    public void ARewrite_AsksToReplaceExactlyTheUnfinishedLine()
    {
        var joiner = new ContinuationJoiner("Punteggio finale:\n- **10 punti");

        var step = joiner.Push("- **10 punti** per ogni colore.");

        step.Replace.Should().Be("- **10 punti");
        step.Text.Should().Be("- **10 punti** per ogni colore.");
        joiner.Delivered.Should().Be("- **10 punti** per ogni colore.");
    }

    // ─── Il modello non riscrive la riga: si toglie solo la sovrapposizione ────

    [Fact]
    public void TheCutInsideABracket_ContinuedWithoutRewriting_LeavesOneBracket()
    {
        BothWays(
            "- Quando collochi una piastrella conta tutte le piastrelle collegate (",
            "(inclusa quella appena collocata).",
            "- Quando collochi una piastrella conta tutte le piastrelle collegate (inclusa quella appena collocata).");
    }

    [Fact]
    public void TheCutInsideBold_ContinuedFromTheBold_LeavesTheBoldOnce()
    {
        BothWays(
            "Punteggio finale:\n- **10 punti",
            "**10 punti** per ogni colore completo.",
            "Punteggio finale:\n- **10 punti** per ogni colore completo.");
    }

    [Fact]
    public void TheCutInsideAPageReference_ContinuedOnANewItem_IsLeftAsTheModelWroteIt()
    {
        // Nessuna sovrapposizione: senza la riscrittura il numero di pagina non si recupera, e nulla si toglie.
        BothWays(
            "- Il segnalino si sposta sopra di essa [Page ",
            "- Se il segnalino esce dal tracciato, torna all'inizio.",
            "- Il segnalino si sposta sopra di essa [Page - Se il segnalino esce dal tracciato, torna all'inizio.");
    }

    [Fact]
    public void ANewLineThatStartsLikeTheCutOne_IsNotARewrite()
    {
        // Il taglio cade a fine riga e il modello passa alla voce dopo, che comincia allo stesso modo: la riga
        // già letta resta. Riconosciuta la riscrittura dalla sola apertura, la riga del primo giocatore spariva.
        BothWays(
            "Punteggio:\n- **Giocatore 1**: 10 punti",
            "\n- **Giocatore 2**: 8 punti",
            "Punteggio:\n- **Giocatore 1**: 10 punti\n- **Giocatore 2**: 8 punti");
    }

    [Fact]
    public void ANextItemThatDiffersOnlyInTheLastWord_IsNotARewrite()
    {
        // Il taglio cade a fine riga e il modello va a capo con la voce dopo, uguale tranne l'ultima parola. L'a
        // capo dice che la riga era finita: «rossi» non l'ha spezzato il taglio, e la voce letta resta.
        BothWays(
            "Componenti:\n- 4 segnalini rossi",
            "\n- 4 segnalini blu\n- 4 segnalini verdi",
            "Componenti:\n- 4 segnalini rossi\n- 4 segnalini blu\n- 4 segnalini verdi");
    }

    [Fact]
    public void ARewriteAfterALineBreak_CountsOnlyIfItBringsBackTheWholeLine()
    {
        // Il prezzo della regola sopra: dopo un a capo, una riscrittura che cambia l'ultima parola non si
        // riconosce. La riga resta due volte, ma nessun testo letto sparisce.
        BothWays(
            "Turno:\n- Il giocatore attivo sceglie una fila e ",
            "\n- Il giocatore attivo sceglie una fila, poi prende tutte le tessere.",
            "Turno:\n- Il giocatore attivo sceglie una fila e \n- Il giocatore attivo sceglie una fila, poi prende tutte le tessere.");
    }

    [Fact]
    public void AShortLine_WhoseNextItemStartsTheSame_IsNotReplaced()
    {
        // «- **Fase» non basta a riconoscere la riga: una riga corta deve tornare intera, altrimenti la voce dopo
        // prenderebbe il posto di «Fase 1».
        BothWays(
            "Fasi:\n- **Fase 1",
            "- **Fase 2**: si pesca.",
            "Fasi:\n- **Fase 1- **Fase 2**: si pesca.");
    }

    [Fact]
    public void ARewriteThatLeavesOutAWholeWord_DoesNotReplaceTheLine()
    {
        // Il modello riscrive la riga senza una parte già letta: sostituirla la toglierebbe dallo schermo. La riga
        // resta e il seguito si accoda: una ripetizione, ma nessun testo letto perso.
        BothWays(
            "Costo:\n- Paghi 3 monete per ogni carta acquistata, ma solo 2 se hai il Mercante; poi pes",
            "- Paghi 3 monete per ogni carta acquistata, poi pesca una carta.",
            "Costo:\n- Paghi 3 monete per ogni carta acquistata, ma solo 2 se hai il Mercante; poi pes"
            + "- Paghi 3 monete per ogni carta acquistata, poi pesca una carta.");
    }

    [Fact]
    public void AContinuationThatDoesNotOverlap_IsAppendedAsItIs()
    {
        BothWays(
            "Ogni giocatore pesca",
            " due carte e ne scarta una.",
            "Ogni giocatore pesca due carte e ne scarta una.");
    }

    [Fact]
    public void AnOverlapThatStartsWithASpace_IsRemoved()
    {
        BothWays(
            "- Conta le piastrelle collegate (",
            " (inclusa quella appena collocata).",
            "- Conta le piastrelle collegate (inclusa quella appena collocata).");
    }

    [Fact]
    public void AContinuationThatRepeatsTheTrailingSpace_DoesNotDoubleIt()
    {
        BothWays(
            "Ogni giocatore pesca ",
            " due carte e ne scarta una.",
            "Ogni giocatore pesca due carte e ne scarta una.");
    }

    [Fact]
    public void ALongLineWithoutBreaks_IsJoinedWithoutCopyingItsEnds()
    {
        // Una risposta senza a capo è una riga sola, lunga quanto la risposta. Copiare ogni sua fine per cercare la
        // sovrapposizione costava circa n²/2 caratteri a ogni pezzo trattenuto: centinaia di MB su 20.000.
        var partial = string.Concat(Enumerable.Repeat("il giocatore pesca una carta ", 700));
        var joiner = new ContinuationJoiner(partial);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var step = joiner.Push("e poi la scarta.");
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        step.Text.Should().Be("e poi la scarta.");
        allocated.Should().BeLessThan(1_000_000);
    }

    [Fact]
    public void AnOverlapThatIsNotAligned_IsNotRemoved()
    {
        // «sca» chiude «pesca» ma non comincia una parola: non è una ripetizione, è una coincidenza.
        BothWays(
            "Ogni giocatore pesca",
            "scaldandosi le mani.",
            "Ogni giocatore pescascaldandosi le mani.");
    }

    // ─── Bordi ────────────────────────────────────────────────────────────────

    [Fact]
    public void APartialEndingWithALineBreak_HasNothingToJoin()
    {
        BothWays("Setup:\n- Mescola le tessere.\n", "- Pesca due carte.", "Setup:\n- Mescola le tessere.\n- Pesca due carte.");
    }

    [Fact]
    public void ARewriteCutBeforeTheEndOfTheLine_LeavesTheLineAsItWas()
    {
        // Anche il seguito si ferma, a metà della riga riscritta: sostituirla la mostrerebbe più corta di prima.
        BothWays(
            "Costo:\n- Paghi 3 monete per ogni carta acquis",
            "- Paghi 3 monete per ogni carta acq",
            "Costo:\n- Paghi 3 monete per ogni carta acquis");
    }

    [Fact]
    public void AContinuationThatOnlyRepeatsTheStartOfTheLine_AddsNothing()
    {
        BothWays("Punteggio finale:\n- **10 punti", "- **10", "Punteggio finale:\n- **10 punti");
    }

    // ─── Il testo intero: ciò che il server salva e il client ha a schermo (#5367) ─────────

    [Fact]
    public void Whole_AfterARewrite_ReplacesTheUnfinishedLine()
    {
        const string partial = "Punteggio finale:\n- **10 punti";
        const string expected = "Punteggio finale:\n- **10 punti** a chi ha più navi.";

        foreach (var chunks in AsChunks("- **10 punti** a chi ha più navi."))
        {
            WholeAfter(partial, chunks).Should().Be(expected, $"in {chunks.Length} chunk(s)");
        }
    }

    [Fact]
    public void Whole_WithoutARewrite_AppendsAfterThePartial()
    {
        const string partial = "First you";
        const string expected = "First you shuffle the deck.";

        foreach (var chunks in AsChunks(" shuffle the deck."))
        {
            WholeAfter(partial, chunks).Should().Be(expected, $"in {chunks.Length} chunk(s)");
        }
    }

    [Fact]
    public void UnfinishedLastLine_IsTheTextAfterTheLastLineBreak()
    {
        ContinuationJoiner.UnfinishedLastLine("a\nb\n- **10 punti").Should().Be("- **10 punti");
        ContinuationJoiner.UnfinishedLastLine("tutto su una riga").Should().Be("tutto su una riga");
        ContinuationJoiner.UnfinishedLastLine("finisce a capo\n").Should().BeEmpty();
        ContinuationJoiner.UnfinishedLastLine(null).Should().BeEmpty();
    }
}
