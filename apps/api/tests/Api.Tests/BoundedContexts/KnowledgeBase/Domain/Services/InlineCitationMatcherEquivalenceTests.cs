using System.Text;
using Api.BoundedContexts.KnowledgeBase.Domain.Services;
using Api.Models;
using Api.Tests.Constants;
using Api.Tests.Integration.KnowledgeBase;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Domain.Services;

/// <summary>
/// #5398: the matcher finds the matches of the algorithm it replaced (<see cref="InlineCitationMatcherOracle"/>), field
/// by field and in the same order. The references saved with an answer of the game chat follow these matches (#5367,
/// D3), so a faster matcher that matched differently would change what the chat saves.
/// </summary>
/// <remarks>
/// <para>
/// The cases come from a fixed seed, and most of them are positive on purpose: an answer that quotes a passage with a
/// few changes. Answers that quote nothing agree trivially, and the measure behind #5398 had found one fuzzy match in
/// 664 comparisons. The generated set is checked for what it holds, so it cannot drift into agreeing on nothing.
/// </para>
/// <para>
/// The filters in front of the fuzzy step are necessary conditions. The trigram filter is the q-gram lemma: two strings
/// of length P at edit distance k or less share at least P − 2 − 3k trigrams. The second asks that some substring ending
/// where the window ends be within k of the phrase. The cases at their edge are the spaced substitutions, which take
/// exactly three trigrams each; a window that starts inside a surrogate pair, where the lower case of the whole answer
/// and that of the window differ by one character; and a quote one or two edits over the tolerance, which both filters
/// let through and only the Levenshtein that follows them turns down.
/// </para>
/// </remarks>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
public class InlineCitationMatcherEquivalenceTests
{
    private const int Seed = 5398;
    private const int CasesPerKind = 30;

    /// <summary>The matcher's <c>MaxLevenshteinDistanceRatio</c>: the edits a fuzzy match tolerates.</summary>
    private const double MaxDistanceRatio = 0.15;

    /// <summary>
    /// A capital letter of the Deseret alphabet, outside the BMP: a surrogate pair whose lower case changes the low half.
    /// </summary>
    private static readonly string DeseretCapital = char.ConvertFromUtf32(0x10400);

    private static readonly string[] RulebookWords =
    [
        "player", "players", "card", "cards", "turn", "draw", "draws", "deck", "round", "score", "token", "tokens",
        "board", "move", "moves", "each", "the", "of", "and", "must", "may", "at", "end", "game", "point", "points",
        "tile", "tiles", "resource", "trade", "build", "road", "city", "dice", "roll", "hand", "discard", "two", "five",
        "victory", "starting", "phase", "action", "worker", "market", "gold", "pay", "cost", "supply", "next",
    ];

    private static readonly string[] AnswerWords =
    [
        "remember", "usually", "however", "you", "should", "also", "note", "this", "is", "why", "many", "groups",
        "prefer", "check", "again", "before", "then", "simply", "follow", "steps", "short", "answer", "means", "here",
        "in", "practice", "most", "tables", "play", "it", "like", "so", "your", "first", "question", "about",
    ];

    private static readonly string[] FixedSentences =
    [
        QaStreamTestKit.SetupChunkText.TrimEnd('.'),
        QaStreamTestKit.ScoringChunkText.TrimEnd('.'),
        "Il giocatore di turno pesca due carte e ne scarta una a sua scelta",
        "Alla fine della partita vince chi ha più punti vittoria sul tabellone",
        "Se la città è già occupata, il segnalino torna nella riserva comune",
        "Der Startspieler zieht fünf Karten und legt eine davon offen aus",
        "Am Ende des Spiels gewinnt, wer die meisten Siegpunkte besitzt",
        "Die Straße zählt nur, wenn sie an eine eigene Stadt grenzt",
    ];

    /// <summary>Capitals whose lower case is not ASCII, or is not one character of the same kind: İ, Σ, ẞ, Ä.</summary>
    private static readonly string[] NonAsciiCapitalSentences =
    [
        "İSTANBUL ŞEHRİNDE HER OYUNCU İKİ KART ÇEKER VE BİRİNİ ATAR",
        "ΣΤΟ ΤΕΛΟΣ ΤΟΥ ΓΥΡΟΥ ΚΑΘΕ ΠΑΙΚΤΗΣ ΜΕΤΡΑΕΙ ΤΟΥΣ ΠΟΝΤΟΥΣ ΤΟΥ",
        "DIE GROẞE STRAẞE ZÄHLT DOPPELT FÜR JEDEN SPIELER AM TISCH",
        "Die große Straße zählt doppelt für jeden Spieler am Tisch",
    ];

    private const string EditAlphabet = "abcdefghijklmnopqrstuvwxyz àèéìòùäöüß";

    private readonly InlineCitationMatcherService _matcher = new();
    private readonly InlineCitationMatcherOracle _oracle = new();
    private readonly ITestOutputHelper _output;

    public InlineCitationMatcherEquivalenceTests(ITestOutputHelper output) => _output = output;

    /// <summary>The step that found a match, read from its confidence: 1.0 exact, 0.8 fuzzy, 0.65 n-gram.</summary>
    private enum Step
    {
        Exact,
        Fuzzy,
        Ngram,
    }

    private enum CaseKind
    {
        ExactQuote,
        SomeEdits,
        AsManyEditsAsTolerated,
        SpacedSubstitutions,
        Unrelated,
        AnswerLongerThanThePassage,
        NonAsciiCapitals,
        SurrogatePairCutAtTheStart,
        // A guard more than a proof: the window ends on the high half, and lowering changes only the low half. In .NET 10,
        // over every code point outside the BMP, ToLowerInvariant changes the low half of 260 and the high half of none,
        // so the end of a window cannot count wrong; the margin covers it should a later table differ. The start is the
        // case that differs, and is tested apart.
        SurrogatePairCutAtTheEnd,
        WordsInAnotherOrder,
        JustOverTheTolerance,
    }

    private sealed record MatcherCase(CaseKind Kind, int Number, string Answer, IReadOnlyList<Snippet> Snippets)
    {
        public override string ToString() => $"{Kind} #{Number}";
    }

    [Fact]
    public void Match_OnGeneratedAnswersAndPassages_FindsTheMatchesOfTheOracle()
    {
        var cases = GeneratedCases().ToList();
        var mismatches = new List<string>();
        var withFuzzy = new Dictionary<CaseKind, int>();
        var withExact = 0;
        var withNgram = 0;

        foreach (var matcherCase in cases)
        {
            var expected = _oracle.Match(matcherCase.Answer, matcherCase.Snippets);
            var actual = _matcher.Match(matcherCase.Answer, matcherCase.Snippets);

            if (!actual.SequenceEqual(expected))
            {
                mismatches.Add($"{matcherCase}: expected [{string.Join(", ", expected)}], found [{string.Join(", ", actual)}]");
            }

            if (expected.Any(m => StepOf(m) == Step.Fuzzy))
            {
                withFuzzy[matcherCase.Kind] = withFuzzy.GetValueOrDefault(matcherCase.Kind) + 1;
            }

            withExact += expected.Any(m => StepOf(m) == Step.Exact) ? 1 : 0;
            withNgram += expected.Any(m => StepOf(m) == Step.Ngram) ? 1 : 0;
        }

        _output.WriteLine(
            $"{cases.Count} cases: fuzzy matches in {withFuzzy.Values.Sum()} " +
            $"({string.Join(", ", withFuzzy.OrderBy(k => k.Key).Select(k => $"{k.Key} {k.Value}"))}), " +
            $"exact in {withExact}, n-gram in {withNgram}");

        mismatches.Should().BeEmpty("the matches decide the references saved with the answer, so they must not change");

        // What the cases hold: without these, the comparison above could pass on answers that quote nothing.
        withFuzzy.Values.Sum().Should().BeGreaterThanOrEqualTo(
            cases.Count / 3, "most generated answers quote a passage with a few changes: the fuzzy step finds them");
        foreach (var kind in new[]
                 {
                     CaseKind.SomeEdits, CaseKind.SpacedSubstitutions, CaseKind.AnswerLongerThanThePassage,
                     CaseKind.NonAsciiCapitals, CaseKind.SurrogatePairCutAtTheStart, CaseKind.SurrogatePairCutAtTheEnd,
                 })
        {
            withFuzzy.GetValueOrDefault(kind).Should().BeGreaterThanOrEqualTo(
                CasesPerKind / 2, $"the {kind} cases are there to be found by the fuzzy step");
        }

        withExact.Should().BeGreaterThan(0, "exact quotes are among the cases");
        withNgram.Should().BeGreaterThan(0, "the cases reach the n-gram step too");
    }

    [Fact]
    public void Match_AWindowThatStartsInsideASurrogatePair_FindsTheMatchOfTheOracle()
    {
        // The passage begins with the low half of a Deseret capital, and the answer has the whole pair just before the
        // quote. The window that matches starts on that low half: its own lower case leaves it alone, the lower case of
        // the whole answer changes it. On top of that, the quote has as many spaced substitutions as tolerated, so the
        // window shares no trigram more than the lemma asks.
        var sentence = "the next player draws two cards from the market and pays the cost in gold";
        var phrase = DeseretCapital[1] + sentence;
        var maxDistance = (int)(phrase.Length * MaxDistanceRatio);
        var quote = SpacedSubstitutions(phrase, maxDistance);
        var prefix = "In short, you should remember this rule. " + DeseretCapital[0];
        var answer = prefix + quote + " That is all there is to it.";
        var snippets = new[] { new Snippet(phrase + ".", "PDF:6f0f3c3e-0b7a-4c55-9a43-5398aa000001", 4, 0, 0.9f) };

        var expected = _oracle.Match(answer, snippets);

        expected.Should().Contain(
            m => StepOf(m) == Step.Fuzzy && m.StartOffset == prefix.Length,
            "the window that starts on the low half is within the tolerated distance: the case is a match");
        _matcher.Match(answer, snippets).Should().Equal(expected);
    }

    [Fact]
    public void Match_ThePassageWithItsWordsInAnotherOrder_FindsTheMatchOfTheOracle()
    {
        // The same words in another order share almost every trigram, so the trigram filter lets the window through; the
        // edit distance is far over the tolerated one, and what follows that filter must turn it down.
        var phrase = "at the end of the round each player scores one point for every road and city";
        var words = phrase.Split(' ');
        var rotated = string.Join(' ', words.Skip(words.Length / 2).Concat(words.Take(words.Length / 2)));
        var answer = "Here is the short answer. " + rotated + " and nothing else.";
        var snippets = new[] { new Snippet(phrase + ".", "PDF:6f0f3c3e-0b7a-4c55-9a43-5398aa000002", 9, 0, 0.9f) };
        var maxDistance = (int)(phrase.Length * MaxDistanceRatio);

        SharedTrigrams(rotated.ToLowerInvariant(), phrase.ToLowerInvariant()).Should().BeGreaterThanOrEqualTo(
            phrase.Length - 2 - (3 * maxDistance), "the case is one the trigram count alone would accept");
        InlineCitationMatcherOracle.LevenshteinDistance(rotated, phrase).Should().BeGreaterThan(maxDistance);

        var expected = _oracle.Match(answer, snippets);

        expected.Should().NotContain(m => StepOf(m) == Step.Fuzzy, "no window is within the tolerated distance");
        _matcher.Match(answer, snippets).Should().Equal(expected);
    }

    private static Step StepOf(InlineCitationMatch match) =>
        match.Confidence > 0.9 ? Step.Exact : match.Confidence > 0.7 ? Step.Fuzzy : Step.Ngram;

    // ─── Generator ──────────────────────────────────────────────────────────────

#pragma warning disable CA5394 // A seeded Random makes the cases repeatable; nothing here is a secret.
    private static IEnumerable<MatcherCase> GeneratedCases()
    {
        var rng = new Random(Seed);
        var kinds = Enum.GetValues<CaseKind>();
        for (var number = 0; number < CasesPerKind; number++)
        {
            foreach (var kind in kinds)
            {
                yield return Generate(kind, number, rng);
            }
        }
    }

    private static MatcherCase Generate(CaseKind kind, int number, Random rng)
    {
        var sentence = kind switch
        {
            CaseKind.NonAsciiCapitals => NonAsciiCapitalSentences[rng.Next(NonAsciiCapitalSentences.Length)],
            CaseKind.SurrogatePairCutAtTheStart or CaseKind.SurrogatePairCutAtTheEnd => WithDeseretLetters(RandomSentence(rng), rng),
            _ => rng.Next(3) == 0 ? FixedSentences[rng.Next(FixedSentences.Length)] : RandomSentence(rng),
        };

        var phrase = kind switch
        {
            CaseKind.SurrogatePairCutAtTheStart => DeseretCapital[1] + sentence,
            CaseKind.SurrogatePairCutAtTheEnd => sentence + DeseretCapital[0],
            _ => sentence,
        };
        var maxDistance = (int)(phrase.Length * MaxDistanceRatio);

        var quote = kind switch
        {
            CaseKind.ExactQuote => rng.Next(2) == 0 ? phrase : phrase.ToUpperInvariant(),
            CaseKind.SomeEdits => Edited(phrase, rng.Next(1, maxDistance + 1), rng),
            CaseKind.AsManyEditsAsTolerated => Edited(phrase, maxDistance, rng),
            CaseKind.SpacedSubstitutions => SpacedSubstitutions(phrase, maxDistance),
            CaseKind.Unrelated => string.Empty,
            CaseKind.AnswerLongerThanThePassage => Edited(phrase + ".", rng.Next(1, maxDistance + 1), rng),
            CaseKind.NonAsciiCapitals => Edited(rng.Next(2) == 0 ? phrase.ToLowerInvariant() : phrase, rng.Next(0, maxDistance + 1), rng),
            CaseKind.SurrogatePairCutAtTheStart => DeseretCapital[0] + SpacedSubstitutions(phrase, maxDistance),
            CaseKind.SurrogatePairCutAtTheEnd => SpacedSubstitutions(phrase, maxDistance) + DeseretCapital[1],
            CaseKind.WordsInAnotherOrder => Rotated(phrase, rng),
            CaseKind.JustOverTheTolerance => ConsecutiveSubstitutions(phrase, maxDistance + rng.Next(1, 3), rng),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };

        // The passage: the quoted sentence, sometimes with another one around it; the answer: the quote between words of
        // an answer, longer around a passage that is short.
        var passage = kind == CaseKind.AnswerLongerThanThePassage || rng.Next(2) == 0
            ? phrase + "."
            : rng.Next(2) == 0 ? phrase + ". " + RandomSentence(rng) + "." : RandomSentence(rng) + ". " + phrase + ".";
        var fillerAround = kind == CaseKind.AnswerLongerThanThePassage ? 120 : 50;
        var answer = AnswerWordsOf(rng, fillerAround) + " " + quote + " " + AnswerWordsOf(rng, fillerAround);

        var snippets = new List<Snippet> { new(passage, $"PDF:{GuidOf(rng)}", rng.Next(1, 40), 0, 0.9f) };
        if (rng.Next(3) == 0)
        {
            // A second passage, which the answer may or may not quote: the matches of both go through the overlaps.
            var other = rng.Next(2) == 0 ? RandomSentence(rng) : sentence;
            snippets.Insert(rng.Next(2), new Snippet(other + ".", $"PDF:{GuidOf(rng)}", rng.Next(1, 40), 0, 0.8f));
        }

        return new MatcherCase(kind, number, answer, snippets);
    }

    private static string RandomSentence(Random rng)
    {
        var count = rng.Next(6, 13);
        return string.Join(' ', Enumerable.Range(0, count).Select(_ => RulebookWords[rng.Next(RulebookWords.Length)]));
    }

    private static string AnswerWordsOf(Random rng, int maxChars)
    {
        var target = rng.Next(0, maxChars + 1);
        var text = new StringBuilder();
        while (text.Length < target)
        {
            text.Append(text.Length == 0 ? string.Empty : " ").Append(AnswerWords[rng.Next(AnswerWords.Length)]);
        }

        return text.ToString();
    }

    /// <summary>Some letters of the sentence become Deseret letters, capital or small: surrogate pairs inside the text.</summary>
    private static string WithDeseretLetters(string sentence, Random rng)
    {
        var text = new StringBuilder();
        foreach (var c in sentence)
        {
            text.Append(c != ' ' && rng.Next(8) == 0 ? char.ConvertFromUtf32(0x10400 + rng.Next(0x50)) : c.ToString());
        }

        return text.ToString();
    }

    /// <summary><paramref name="count"/> random edits: a substitution, an insertion or a deletion each.</summary>
    private static string Edited(string text, int count, Random rng)
    {
        var edited = new StringBuilder(text);
        for (var i = 0; i < count && edited.Length > 1; i++)
        {
            var at = rng.Next(edited.Length);
            var letter = EditAlphabet[rng.Next(EditAlphabet.Length)];
            switch (rng.Next(3))
            {
                case 0:
                    edited[at] = letter;
                    break;
                case 1:
                    edited.Insert(at, letter);
                    break;
                default:
                    edited.Remove(at, 1);
                    break;
            }
        }

        return edited.ToString();
    }

    /// <summary>
    /// <paramref name="count"/> substitutions three characters apart, from the fourth on, with a character the text does
    /// not have: each one takes three trigrams no other one takes, so the edited text shares exactly the trigrams the
    /// lemma guarantees, P − 2 − 3k.
    /// </summary>
    private static string SpacedSubstitutions(string text, int count)
    {
        var edited = text.ToCharArray();
        for (var i = 1; i <= count && 3 * i < edited.Length; i++)
        {
            edited[3 * i] = '#';
        }

        return new string(edited);
    }

    /// <summary><paramref name="count"/> substitutions in a row: they take few trigrams, so the trigram filter lets them by.</summary>
    private static string ConsecutiveSubstitutions(string text, int count, Random rng)
    {
        var edited = text.ToCharArray();
        var from = rng.Next(0, edited.Length - count + 1);
        for (var i = from; i < from + count; i++)
        {
            edited[i] = '#';
        }

        return new string(edited);
    }

    private static string Rotated(string phrase, Random rng)
    {
        var words = phrase.Split(' ');
        var cut = rng.Next(1, words.Length);
        return string.Join(' ', words.Skip(cut).Concat(words.Take(cut)));
    }

    private static Guid GuidOf(Random rng)
    {
        var bytes = new byte[16];
        rng.NextBytes(bytes);
        return new Guid(bytes);
    }
#pragma warning restore CA5394

    /// <summary>The trigrams two strings share, counted as a multiset.</summary>
    private static int SharedTrigrams(string a, string b)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i + 3 <= b.Length; i++)
        {
            var trigram = b.Substring(i, 3);
            counts[trigram] = counts.GetValueOrDefault(trigram) + 1;
        }

        var shared = 0;
        for (var i = 0; i + 3 <= a.Length; i++)
        {
            var trigram = a.Substring(i, 3);
            if (counts.GetValueOrDefault(trigram) > 0)
            {
                counts[trigram]--;
                shared++;
            }
        }

        return shared;
    }
}
