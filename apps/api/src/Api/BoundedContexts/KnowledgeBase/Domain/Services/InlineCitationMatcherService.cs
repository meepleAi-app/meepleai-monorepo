using Api.Models;

namespace Api.BoundedContexts.KnowledgeBase.Domain.Services;

/// <summary>
/// Matches LLM response text against RAG snippets to find inline citation positions.
/// Supports exact, fuzzy (Levenshtein), and n-gram overlap matching strategies.
/// </summary>
internal sealed class InlineCitationMatcherService
{
    private const double ExactMatchConfidence = 1.0;
    private const double FuzzyMatchConfidence = 0.8;
    private const double NgramMatchConfidence = 0.65;
    private const double MaxLevenshteinDistanceRatio = 0.15;
    private const double MinNgramOverlap = 0.6;
    private const int NgramSize = 3;
    private const int MinPhraseWords = 5;

    /// <summary>
    /// #5398: what the filters of the fuzzy step may count wrong, one trigram and one edit at each end of a window that
    /// cuts a surrogate pair (see <see cref="TryFuzzyMatch"/>).
    /// </summary>
    private const int SurrogateMargin = 2;

    /// <summary>#5398: the length of the q-grams the filter of the fuzzy step counts.</summary>
    private const int TrigramLength = 3;

    private static readonly char[] SentenceDelimiters = { '.', '!', '?' };
    private static readonly char[] WordDelimiters = { ' ', '\t' };

    /// <summary>
    /// Matches significant phrases from snippets against the answer text.
    /// Returns non-overlapping matches ordered by position.
    /// </summary>
    public IReadOnlyList<InlineCitationMatch> Match(string answer, IReadOnlyList<Snippet> snippets)
    {
        if (string.IsNullOrWhiteSpace(answer) || snippets == null || snippets.Count == 0)
            return Array.Empty<InlineCitationMatch>();

        var allMatches = new List<InlineCitationMatch>();

        // #5398: lowered once per answer, for the trigram filter of the fuzzy step.
        var answerLower = answer.ToLowerInvariant();

        for (int snippetIndex = 0; snippetIndex < snippets.Count; snippetIndex++)
        {
            var snippet = snippets[snippetIndex];
            if (string.IsNullOrWhiteSpace(snippet.text))
                continue;

            var pdfDocumentId = ExtractPdfDocumentId(snippet.source);
            var phrases = ExtractSignificantPhrases(snippet.text);

            // Try matching each phrase
            foreach (var phrase in phrases)
            {
                var match = TryMatch(answer, answerLower, phrase, snippetIndex, snippet.page, pdfDocumentId);
                if (match != null)
                    allMatches.Add(match);
            }

            // Also try matching full snippet text
            var fullMatch = TryMatch(answer, answerLower, snippet.text, snippetIndex, snippet.page, pdfDocumentId);
            if (fullMatch != null)
                allMatches.Add(fullMatch);
        }

        return ResolveOverlaps(allMatches);
    }

    private InlineCitationMatch? TryMatch(string answer, string answerLower, string phrase, int snippetIndex, int? pageNumber, string pdfDocumentId)
    {
        // Strategy 1: Exact substring match
        var exactIndex = answer.IndexOf(phrase, StringComparison.OrdinalIgnoreCase);
        if (exactIndex >= 0)
        {
            return new InlineCitationMatch(
                exactIndex, exactIndex + phrase.Length, snippetIndex, pageNumber, pdfDocumentId, ExactMatchConfidence);
        }

        // Strategy 2: Fuzzy match via Levenshtein distance
        var fuzzyMatch = TryFuzzyMatch(answer, answerLower, phrase, snippetIndex, pageNumber, pdfDocumentId);
        if (fuzzyMatch != null)
            return fuzzyMatch;

        // Strategy 3: N-gram overlap
        var ngramMatch = TryNgramMatch(answer, phrase, snippetIndex, pageNumber, pdfDocumentId);
        if (ngramMatch != null)
            return ngramMatch;

        return null;
    }

    /// <summary>
    /// The first window of the answer, as long as the phrase, within <see cref="MaxLevenshteinDistanceRatio"/> of it
    /// (case aside).
    /// </summary>
    /// <remarks>
    /// <para>
    /// #5398: a full Levenshtein at every position cost O(answer × phrase²) per phrase, and the phrases include the whole
    /// passages: seconds between the last token of an answer and its <c>Complete</c>. Two filters now run first, and the
    /// Levenshtein only on the windows both let through. Both are necessary conditions, so no window within the distance
    /// is turned away, the first one found is the one found before, and the result does not change.
    /// </para>
    /// <para>
    /// The first is the q-gram lemma: two strings of length P at edit distance k or less share at least P − 2 − 3k
    /// trigrams, counted as a multiset, because an edit takes away at most three. The count moves with the window, one
    /// trigram out and one in, so a position costs O(1). It turns away the windows of an answer that does not restate
    /// the phrase. On an answer that restates the passage in its own language, though, the whole passage is a long
    /// phrase with k at 15 % of it, and most of its windows get through (measured in #5398).
    /// </para>
    /// <para>
    /// The second takes over there: a window within k of the phrase is a substring within k of it, so some substring
    /// ending where the window ends is within k. Which ends have one is a single pass over the answer
    /// (<see cref="CloseSubstringEndsAt"/>), done only when a window passes the first filter.
    /// </para>
    /// <para>
    /// Both are taken on the answer lowered once, while the check lowers the window on its own, as before. The two differ
    /// only where the window cuts a surrogate pair: a lone half is not lowered, and in the whole answer it is. That
    /// changes a character at either end of the window, so at most two trigrams and two edits: <see cref="SurrogateMargin"/>.
    /// </para>
    /// </remarks>
    private static InlineCitationMatch? TryFuzzyMatch(string answer, string answerLower, string phrase, int snippetIndex, int? pageNumber, string pdfDocumentId)
    {
        if (phrase.Length < 10) // Too short for meaningful fuzzy matching
            return null;

        var maxDistance = (int)(phrase.Length * MaxLevenshteinDistanceRatio);
        var windowSize = phrase.Length;
        if (answer.Length < windowSize) // No window fits
            return null;

        var phraseLower = phrase.ToLowerInvariant();
        var trigrams = new SharedTrigrams(phraseLower);
        var minShared = windowSize - (TrigramLength - 1) - (TrigramLength * maxDistance) - SurrogateMargin;

        bool[]? closeSubstringEndsAt = null;

        for (int at = 0; at + TrigramLength <= windowSize; at++)
            trigrams.Enter(answerLower, at);

        // Slide window across answer
        for (int i = 0; i <= answer.Length - windowSize; i++)
        {
            if (i > 0)
            {
                // The window moved one character on: its first trigram left, the one after its last entered.
                trigrams.Leave(answerLower, i - 1);
                trigrams.Enter(answerLower, i + windowSize - TrigramLength);
            }

            if (trigrams.Shared < minShared)
                continue;

            closeSubstringEndsAt ??= CloseSubstringEndsAt(answerLower, phraseLower, maxDistance + SurrogateMargin);
            if (!closeSubstringEndsAt[i + windowSize - 1])
                continue;

            var window = answer.Substring(i, windowSize);
            var distance = LevenshteinDistance(window.ToLowerInvariant(), phraseLower);

            if (distance <= maxDistance)
            {
                return new InlineCitationMatch(
                    i, i + windowSize, snippetIndex, pageNumber, pdfDocumentId, FuzzyMatchConfidence);
            }
        }

        return null;
    }

    private static InlineCitationMatch? TryNgramMatch(string answer, string phrase, int snippetIndex, int? pageNumber, string pdfDocumentId)
    {
        if (phrase.Length < NgramSize * 2) // Too short for n-gram analysis
            return null;

        var phraseNgrams = GetNgrams(phrase.ToLowerInvariant(), NgramSize);
        if (phraseNgrams.Count == 0)
            return null;

        var windowSize = phrase.Length;
        var bestOverlap = 0.0;
        var bestStart = -1;

        // Slide window across answer with step size for efficiency
        var step = Math.Max(1, windowSize / 4);
        for (int i = 0; i <= answer.Length - windowSize; i += step)
        {
            var window = answer.Substring(i, Math.Min(windowSize, answer.Length - i));
            var windowNgrams = GetNgrams(window.ToLowerInvariant(), NgramSize);

            if (windowNgrams.Count == 0)
                continue;

            var intersection = phraseNgrams.Intersect(windowNgrams, StringComparer.Ordinal).Count();
            var overlap = (double)intersection / phraseNgrams.Count;

            if (overlap > bestOverlap)
            {
                bestOverlap = overlap;
                bestStart = i;
            }
        }

        if (bestOverlap > MinNgramOverlap && bestStart >= 0)
        {
            return new InlineCitationMatch(
                bestStart,
                bestStart + Math.Min(windowSize, answer.Length - bestStart),
                snippetIndex, pageNumber, pdfDocumentId, NgramMatchConfidence);
        }

        return null;
    }

    internal static List<string> ExtractSignificantPhrases(string text)
    {
        var phrases = new List<string>();
        var sentences = text.Split(SentenceDelimiters, StringSplitOptions.RemoveEmptyEntries);

        foreach (var sentence in sentences)
        {
            var trimmed = sentence.Trim();
            var wordCount = trimmed.Split(WordDelimiters, StringSplitOptions.RemoveEmptyEntries).Length;
            if (wordCount > MinPhraseWords)
            {
                phrases.Add(trimmed);
            }
        }

        return phrases;
    }

    internal static string ExtractPdfDocumentId(string source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return string.Empty;

        // Expected format: "PDF:uuid"
        if (source.StartsWith("PDF:", StringComparison.OrdinalIgnoreCase) && source.Length > 4)
            return source.Substring(4);

        return source;
    }

    private static IReadOnlyList<InlineCitationMatch> ResolveOverlaps(List<InlineCitationMatch> matches)
    {
        if (matches.Count <= 1)
            return matches;

        // Sort by confidence descending, then by length descending
        var sorted = matches
            .OrderByDescending(m => m.Confidence)
            .ThenByDescending(m => m.EndOffset - m.StartOffset)
            .ToList();

        var resolved = new List<InlineCitationMatch>();
        foreach (var candidate in sorted)
        {
            var overlaps = resolved.Any(existing =>
                candidate.StartOffset < existing.EndOffset && candidate.EndOffset > existing.StartOffset);

            if (!overlaps)
                resolved.Add(candidate);
        }

        // Return sorted by position
        return resolved.OrderBy(m => m.StartOffset).ToList();
    }

    internal static int LevenshteinDistance(string source, string target)
    {
        if (string.IsNullOrEmpty(source)) return target?.Length ?? 0;
        if (string.IsNullOrEmpty(target)) return source.Length;

        var sourceLen = source.Length;
        var targetLen = target.Length;

        // Use single-row optimization
        var previousRow = new int[targetLen + 1];
        var currentRow = new int[targetLen + 1];

        for (int j = 0; j <= targetLen; j++)
            previousRow[j] = j;

        for (int i = 1; i <= sourceLen; i++)
        {
            currentRow[0] = i;
            for (int j = 1; j <= targetLen; j++)
            {
                var cost = source[i - 1] == target[j - 1] ? 0 : 1;
                currentRow[j] = Math.Min(
                    Math.Min(currentRow[j - 1] + 1, previousRow[j] + 1),
                    previousRow[j - 1] + cost);
            }

            (previousRow, currentRow) = (currentRow, previousRow);
        }

        return previousRow[targetLen];
    }

    /// <summary>
    /// #5398: for each position of <paramref name="text"/>, whether a substring of the text that ends there, whatever its
    /// start, is within <paramref name="maxEdits"/> of <paramref name="pattern"/>. One pass over the text (Sellers,
    /// 1980), and in each column only the rows that can still be within the bound (Ukkonen's cut-off, 1985): about
    /// O(text × maxEdits) instead of O(text × pattern).
    /// </summary>
    /// <remarks>
    /// A cell is exact when its distance is within the bound, and above the bound otherwise: the rows past the last one
    /// within it keep values of earlier columns, all of them above the bound, which can only make the cells they feed
    /// look farther than the bound, never within it.
    /// </remarks>
    private static bool[] CloseSubstringEndsAt(string text, string pattern, int maxEdits)
    {
        var within = new bool[text.Length];
        var column = new int[pattern.Length + 1];
        for (int row = 0; row <= pattern.Length; row++)
            column[row] = row;

        // The first row above the bound in column 0 is maxEdits + 1: it starts active, so that its cell is computed
        // from the first character on, and every cell within the bound is exact.
        var lastActive = Math.Min(maxEdits + 1, pattern.Length);
        for (int end = 0; end < text.Length; end++)
        {
            var c = text[end];
            var diagonal = 0; // Row 0 is always 0: a substring may start anywhere, the text before it is not paid for.
            for (int row = 1; row <= lastActive; row++)
            {
                var left = column[row];
                column[row] = pattern[row - 1] == c
                    ? diagonal
                    : 1 + Math.Min(Math.Min(diagonal, left), column[row - 1]);
                diagonal = left;
            }

            while (column[lastActive] > maxEdits)
                lastActive--;

            if (lastActive == pattern.Length)
                within[end] = true;
            else
                lastActive++;
        }

        return within;
    }

    private static HashSet<string> GetNgrams(string text, int n)
    {
        var ngrams = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i <= text.Length - n; i++)
        {
            ngrams.Add(text.Substring(i, n));
        }

        return ngrams;
    }

    /// <summary>
    /// #5398: how many trigrams a window of the answer shares with a phrase, counted as a multiset: a trigram the phrase
    /// has twice counts twice in the window at most. Only the phrase's trigrams are tracked, the others share nothing.
    /// </summary>
    private sealed class SharedTrigrams
    {
        private readonly Dictionary<long, int> _slotOf = new();
        private readonly int[] _inPhrase;
        private readonly int[] _inWindow;

        public SharedTrigrams(string phraseLower)
        {
            var inPhrase = new List<int>();
            for (int at = 0; at + TrigramLength <= phraseLower.Length; at++)
            {
                var key = KeyOf(phraseLower, at);
                if (!_slotOf.TryGetValue(key, out var slot))
                {
                    slot = inPhrase.Count;
                    _slotOf.Add(key, slot);
                    inPhrase.Add(0);
                }

                inPhrase[slot]++;
            }

            _inPhrase = inPhrase.ToArray();
            _inWindow = new int[_inPhrase.Length];
        }

        /// <summary>The trigrams of the window that match one of the phrase.</summary>
        public int Shared { get; private set; }

        /// <summary>The trigram at <paramref name="at"/> of <paramref name="text"/> enters the window.</summary>
        public void Enter(string text, int at)
        {
            if (!_slotOf.TryGetValue(KeyOf(text, at), out var slot))
                return;

            if (_inWindow[slot] < _inPhrase[slot])
                Shared++;
            _inWindow[slot]++;
        }

        /// <summary>The trigram at <paramref name="at"/> of <paramref name="text"/> leaves the window.</summary>
        public void Leave(string text, int at)
        {
            if (!_slotOf.TryGetValue(KeyOf(text, at), out var slot))
                return;

            _inWindow[slot]--;
            if (_inWindow[slot] < _inPhrase[slot])
                Shared--;
        }

        private static long KeyOf(string text, int at) =>
            ((long)text[at] << 32) | ((long)text[at + 1] << 16) | text[at + 2];
    }
}
