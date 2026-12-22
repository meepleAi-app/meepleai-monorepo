using System.Collections.Frozen;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Api.BoundedContexts.KnowledgeBase.Domain.Services;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Api.BoundedContexts.KnowledgeBase.Infrastructure.Services;

/// <summary>
/// Regex-based PII detector for GDPR compliance: what it matches is replaced with a placeholder. The gateway runs it
/// on the text bound for every client that is not local (<c>HybridLlmService.RedactsFor</c>): since #5466 that is
/// OpenRouter and DeepSeek, and only Ollama receives the text as written. The arguments of tool calls pass unchanged
/// to every client (ADR-097).
/// Issue #5510 (an earlier numbering of the issues): emails, phones, Italian fiscal codes and card numbers.
/// Performance target: &lt;5ms per scan.
/// <para>
/// #5471: card numbers, IBANs and Italian VAT numbers (partita IVA) are checked. A card number counts only if it
/// passes the Luhn check and starts with a digit card networks use (2-6). An IBAN needs a country that uses the IBAN,
/// the format of that country's account number (BBAN), and so its length, and the mod 97. A VAT number needs its
/// check digit. The fiscal code is matched by its shape only: its check letter is not verified.
/// Phones: international with + or 00, Italian landlines starting with 0 (spaces, dashes or dots), Italian mobiles
/// starting with 3 with no prefix. A number right after an ISBN label («ISBN», «ISBN-10», «ISBN 13», a colon, up to
/// two spaces or tabs, and for an ISBN-13 its 978) is not a phone; a bare 0306406152 is, because it is also a
/// landline.
/// </para>
/// <para>
/// What it does not recognise passes unchanged, or only in part when a piece of it has the shape of something else:
/// names, addresses, dates, a number in a shape not listed on its pattern (a phone written 347 123 45 67 or
/// 02/12345678; a card written with dots, of which a group starting with 0 is taken as a phone). Redacted does not
/// mean anonymous. The other way round, a date or a number written right before or after a phone, with one
/// separator, can go into its placeholder with it.
/// </para>
/// <para>
/// Each pattern is scanned in priority order. A candidate that overlaps a match already taken is taken up to the
/// next one, when the pattern still matches there, and is otherwise rejected like an invalid one, so the scan goes on
/// looking right after its start (#5471: a «0000…» group inside an IBAN must not start a phone that hides the real
/// phone on the next line). A phone runs to the end of the readings that start inside it, and one that starts in the
/// last group of a value already taken is taken for the rest (see <c>ScanWithRegex</c>).
/// </para>
/// <para>
/// Every pattern has a 1000 ms timeout and the <see cref="RegexMatchTimeoutException"/> is not caught, so no text
/// leaves (#5471, <c>HybridLlmServicePiiRedactionTests</c>). The quantifiers of the email pattern are bounded, so a
/// long run without spaces costs linear time instead of reaching the timeout.
/// </para>
/// </summary>
internal sealed partial class PiiDetector : IPiiDetector
{
    private readonly PiiDetectorOptions _options;
    private readonly ILogger<PiiDetector> _logger;

    // Redaction placeholders per PII type
    private static readonly Dictionary<PiiType, string> s_redactionPlaceholders = new()
    {
        [PiiType.Email] = "[REDACTED_EMAIL]",
        [PiiType.Phone] = "[REDACTED_PHONE]",
        [PiiType.ItalianFiscalCode] = "[REDACTED_FISCAL_CODE]",
        [PiiType.CreditCard] = "[REDACTED_CREDIT_CARD]",
        [PiiType.Iban] = "[REDACTED_IBAN]",
        [PiiType.VatNumber] = "[REDACTED_VAT_NUMBER]"
    };

    // #5471: the format of the account number (BBAN) of each country that uses the IBAN, in the notation of the SWIFT
    // IBAN registry: 4!n is four digits, 1!a an uppercase letter, 12!c twelve letters or digits. The IBAN is the
    // country, two check digits and the BBAN, so the format also fixes its length. Taken from schwifty 2026.11.4
    // (generated.json with its overwrite.json): the countries of the SWIFT registry, release 101, and the countries
    // that use the IBAN outside it (MA, SN, CI, DZ…). schwifty also lists territories, but their IBANs start with the
    // code of their country (FR for Réunion, GB for Jersey, FI for Åland), so they are no keys here. For every country
    // of the registry the length agrees with python-stdnum 2.2, which is generated from the registry on its own; where
    // the two give different formats of the same length (BR, CZ, DJ, EE), this is schwifty's, which for BR is the
    // looser. A candidate whose country is not here is not an IBAN.
    private static readonly FrozenDictionary<string, string> s_bbanKindsByCountry =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["AD"] = "4!n4!n12!c",
            ["AE"] = "3!n16!n",
            ["AL"] = "8!n16!c",
            ["AO"] = "21!n",
            ["AT"] = "5!n11!n",
            ["AZ"] = "4!a20!c",
            ["BA"] = "3!n3!n8!n2!n",
            ["BE"] = "3!n7!n2!n",
            ["BF"] = "2!c22!n",
            ["BG"] = "4!a4!n2!n8!c",
            ["BH"] = "4!a14!c",
            ["BI"] = "5!n5!n11!n2!n",
            ["BJ"] = "2!c22!n",
            ["BR"] = "8!c5!n10!n1!c1!c",
            ["BY"] = "4!c4!n16!c",
            ["CF"] = "23!n",
            ["CG"] = "23!n",
            ["CH"] = "5!n12!c",
            ["CI"] = "2!a22!n",
            ["CM"] = "23!n",
            ["CR"] = "4!n14!n",
            ["CV"] = "21!n",
            ["CY"] = "3!n5!n16!c",
            ["CZ"] = "4!n6!n10!n",
            ["DE"] = "8!n10!n",
            ["DJ"] = "23!n",
            ["DK"] = "4!n9!n1!n",
            ["DO"] = "4!c20!n",
            ["DZ"] = "22!n",
            ["EE"] = "2!n2!n11!n1!n",
            ["EG"] = "4!n4!n17!n",
            ["ES"] = "4!n4!n1!n1!n10!n",
            ["FI"] = "3!n11!n",
            ["FK"] = "2!a12!n",
            ["FO"] = "4!n9!n1!n",
            ["FR"] = "5!n5!n11!c2!n",
            ["GA"] = "23!n",
            ["GB"] = "4!a6!n8!n",
            ["GE"] = "2!a16!n",
            ["GI"] = "4!a15!c",
            ["GL"] = "4!n9!n1!n",
            ["GQ"] = "23!n",
            ["GR"] = "3!n4!n16!c",
            ["GT"] = "4!c20!c",
            ["GW"] = "2!c19!n",
            ["HN"] = "4!a20!n",
            ["HR"] = "7!n10!n",
            ["HU"] = "3!n4!n1!n15!n1!n",
            ["IE"] = "4!a6!n8!n",
            ["IL"] = "3!n3!n13!n",
            ["IQ"] = "4!a3!n12!n",
            ["IR"] = "22!n",
            ["IS"] = "4!n2!n6!n10!n",
            ["IT"] = "1!a5!n5!n12!c",
            ["JO"] = "4!a4!n18!c",
            ["KM"] = "23!n",
            ["KW"] = "4!a22!c",
            ["KZ"] = "3!n13!c",
            ["LB"] = "4!n20!c",
            ["LC"] = "4!a24!c",
            ["LI"] = "5!n12!c",
            ["LT"] = "5!n11!n",
            ["LU"] = "3!n13!c",
            ["LV"] = "4!a13!c",
            ["LY"] = "3!n3!n15!n",
            ["MA"] = "24!n",
            ["MC"] = "5!n5!n11!c2!n",
            ["MD"] = "2!c18!c",
            ["ME"] = "3!n13!n2!n",
            ["MG"] = "23!n",
            ["MK"] = "3!n10!c2!n",
            ["ML"] = "2!c22!n",
            ["MN"] = "4!n12!n",
            ["MR"] = "5!n5!n11!n2!n",
            ["MT"] = "4!a5!n18!c",
            ["MU"] = "4!a2!n2!n12!n3!n3!a",
            ["MZ"] = "21!n",
            ["NE"] = "2!a22!n",
            ["NI"] = "4!a20!n",
            ["NL"] = "4!a10!n",
            ["NO"] = "4!n6!n1!n",
            ["OM"] = "3!n16!c",
            ["PK"] = "4!a16!c",
            ["PL"] = "8!n16!n",
            ["PS"] = "4!a21!c",
            ["PT"] = "4!n4!n11!n2!n",
            ["QA"] = "4!a21!c",
            ["RO"] = "4!a16!c",
            ["RS"] = "3!n13!n2!n",
            ["RU"] = "9!n5!n15!c",
            ["SA"] = "2!n18!c",
            ["SC"] = "4!a2!n2!n16!n3!a",
            ["SD"] = "2!n12!n",
            ["SE"] = "3!n16!n1!n",
            ["SI"] = "5!n8!n2!n",
            ["SK"] = "4!n6!n10!n",
            ["SM"] = "1!a5!n5!n12!c",
            ["SN"] = "2!a22!n",
            ["SO"] = "4!n3!n12!n",
            ["ST"] = "4!n4!n11!n2!n",
            ["SV"] = "4!a20!n",
            ["TD"] = "23!n",
            ["TG"] = "2!a3!n5!n12!n2!n",
            ["TL"] = "3!n14!n2!n",
            ["TN"] = "2!n3!n13!n2!n",
            ["TR"] = "5!n1!n16!c",
            ["UA"] = "6!n19!c",
            ["VA"] = "3!n15!n",
            ["VG"] = "4!a16!n",
            ["XK"] = "4!n10!n2!n",
            ["YE"] = "4!a4!n18!c"
        }.ToFrozenDictionary(entry => entry.Key, entry => KindsOf(entry.Value), StringComparer.OrdinalIgnoreCase);

    public PiiDetector(IOptions<PiiDetectorOptions> options, ILogger<PiiDetector> logger)
    {
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc/>
    public PiiScanResult Scan(string text)
    {
        if (string.IsNullOrEmpty(text) || !_options.Enabled)
            return PiiScanResult.Empty(TimeSpan.Zero);

        var sw = Stopwatch.StartNew();
        var matches = new List<PiiMatch>();

        // #5471: first, because the local part of an email can have the shape of a mobile or of a VAT number (a PEC
        // address is often the VAT number itself).
        if (_options.DetectEmails)
            ScanWithRegex(text, EmailPattern(), PiiType.Email, matches);

        if (_options.DetectFiscalCodes)
            ScanWithRegex(text, ItalianFiscalCodePattern(), PiiType.ItalianFiscalCode, matches);

        // #5471: before the cards, because a spaced IBAN can hold a valid card number in its middle.
        ScanWithRegex(
            text, IbanPattern(), PiiType.Iban, matches, (candidate, taken) => AcceptIban(text, candidate, taken));

        if (_options.DetectCreditCards)
            ScanWithRegex(
                text, CreditCardPattern(), PiiType.CreditCard, matches,
                (candidate, _) => AcceptCardNumber(text, candidate));

        // #5471: before the phones, because a VAT number starting with 0 has the shape of a landline.
        ScanWithRegex(
            text, VatNumberPattern(), PiiType.VatNumber, matches, (candidate, _) => AcceptVatNumber(candidate.Value));

        if (_options.DetectPhones)
            ScanWithRegex(text, PhonePattern(), PiiType.Phone, matches, joinsReadings: true);

        sw.Stop();

        if (matches.Count > 0)
        {
            _logger.LogInformation(
                "PII scan found {Count} match(es) in {ElapsedMs:F2}ms: {Types}",
                matches.Count, sw.Elapsed.TotalMilliseconds,
                string.Join(", ", matches.Select(m => m.Type).Distinct()));
        }

        return new PiiScanResult(matches.AsReadOnly(), sw.Elapsed);
    }

    /// <inheritdoc/>
    public string Redact(string text, PiiScanResult result)
    {
        if (string.IsNullOrEmpty(text) || !result.ContainsPii)
            return text;

        // Process matches from end to start to preserve indices
        var sortedMatches = result.Matches
            .OrderByDescending(m => m.StartIndex)
            .ToList();

        var redacted = text;
        foreach (var match in sortedMatches)
        {
            var placeholder = s_redactionPlaceholders[match.Type];
            redacted = string.Concat(
                redacted.AsSpan(0, match.StartIndex),
                placeholder,
                redacted.AsSpan(match.StartIndex + match.Length));
        }

        return redacted;
    }

    /// <inheritdoc/>
    public string ScanAndRedact(string text)
    {
        var result = Scan(text);
        return Redact(text, result);
    }

    /// <summary>
    /// Adds the matches of <paramref name="pattern"/>. With <paramref name="accept"/>, a candidate counts for the
    /// length it returns from its start, which can be longer than the candidate (an IBAN is taken with the IBAN that
    /// starts inside it) or shorter (a card of 16 digits followed by three more), and 0 rejects it. A candidate that
    /// overlaps a match already in <paramref name="matches"/> does not take it: the scans run in priority order (Email,
    /// FiscalCode, Iban, CreditCard, VatNumber, Phone), and what an earlier one took wins. It is taken up to the first
    /// value taken after its start, if the pattern still matches there from that start without overlapping a taken
    /// value, and rejected otherwise (#5471: «Tel 005 9102786 4111-1111-1111-1111», where the phone read as
    /// international takes the first group of the card and read as a landline ends before it; a card of 19 digits
    /// whose last three start an email). What is left is not checked by <paramref name="accept"/> again: the
    /// candidate passed, and the rest of it is in the value taken. After a rejected candidate the search starts again
    /// one character after its start, not after its end, because a valid value can begin inside it (#5471: in «1234
    /// 4111 1111 1111 1111» the first candidate fails and the card starts at its second group; a phone candidate that
    /// starts inside an IBAN and runs into the next line must not hide the phone written there).
    /// <para>
    /// With <paramref name="joinsReadings"/> (the phones, #5471), a reading that starts before a phone can take its
    /// first groups and leave nothing that reads the rest: in «Nato il 03.04.1985», a line break and «0331 206631»,
    /// «04.1985» and the line break and «0331» are a landline. So a match runs to the end of each reading that starts
    /// inside it and ends past it, as far as that reading goes without overlapping a taken value. And a candidate that
    /// starts in the last group of a taken value, with no separator between them, and ends past it is taken for the
    /// rest, from its first digit, when no reading of the pattern starts in that rest: in «8582 8178 095 1234567» the
    /// card ends with the area code, and «1234567» is the rest of the phone. A reading of its own is left to the scan,
    /// which takes it whole.
    /// </para>
    /// </summary>
    private static void ScanWithRegex(
        string text, Regex pattern, PiiType type, List<PiiMatch> matches, Func<Match, TakenSpans, int>? accept = null,
        bool joinsReadings = false)
    {
        // The matches this scan adds never overlap the candidates after them, because the search goes on from where
        // each one ends: only what the earlier scans took has to be checked.
        var taken = new TakenSpans(matches);
        var match = pattern.Match(text);
        while (match.Success)
        {
            var start = match.Index;
            var length = accept is null ? match.Length : accept(match, taken);
            if (length > 0 && taken.Overlap(start, length))
                length = LengthBeforeTheNextTaken(text, pattern, match, taken);

            if (length == 0 && joinsReadings)
                (start, length) = RestAfterTheTaken(text, pattern, match, taken);

            if (length == 0)
            {
                match = pattern.Match(text, match.Index + 1);
                continue;
            }

            // Without joinsReadings the next search starts at the end. With it, it starts right after the start, and
            // the first reading it finds at or past the end is the one the search from the end would find.
            var end = start + length;
            var next = pattern.Match(text, joinsReadings ? start + 1 : end);
            while (joinsReadings && next.Success && next.Index < end)
            {
                var nextLength = taken.Overlap(next.Index, next.Length)
                    ? LengthBeforeTheNextTaken(text, pattern, next, taken)
                    : next.Length;
                end = Math.Max(end, next.Index + nextLength);
                next = pattern.Match(text, next.Index + 1);
            }

            matches.Add(new PiiMatch(type, start, end - start, text.Substring(start, end - start)));
            match = next;
        }
    }

    // The rest of candidate after the taken value it starts in, as (start, length), or (0, 0): see ScanWithRegex.
    private static (int Start, int Length) RestAfterTheTaken(
        string text, Regex pattern, Match candidate, TakenSpans taken)
    {
        var takenEnd = taken.EndOfTheOneHolding(candidate.Index);
        var candidateEnd = candidate.Index + candidate.Length;
        if (takenEnd < 0 || takenEnd >= candidateEnd)
            return (0, 0);

        for (var i = candidate.Index; i < takenEnd; i++)
        {
            if (!char.IsDigit(text[i]))
                return (0, 0);
        }

        var start = takenEnd;
        while (start < candidateEnd && !char.IsDigit(text[start]))
            start++;

        if (taken.Overlap(start, candidateEnd - start))
            return (0, 0);

        var own = pattern.Match(text, takenEnd);
        return own.Success && own.Index < candidateEnd ? (0, 0) : (start, candidateEnd - start);
    }

    // The length of the match of pattern at the start of candidate in the text up to the first value taken after
    // that start, or 0 when there is none or it overlaps a taken value too. Only that text is searched, so a
    // lookbehind sees nothing before the start: candidate passed it there.
    private static int LengthBeforeTheNextTaken(string text, Regex pattern, Match candidate, TakenSpans taken)
    {
        var end = taken.NextStart(candidate.Index);
        if (end < 0)
            return 0;

        var shorter = pattern.Match(text, candidate.Index, end - candidate.Index);
        var atTheStart = shorter.Success && shorter.Index == candidate.Index;
        return atTheStart && !taken.Overlap(shorter.Index, shorter.Length) ? shorter.Length : 0;
    }

    /// <summary>
    /// The spans the earlier scans took, sorted by start. They never overlap one another, so their ends are sorted
    /// too: a candidate that overlaps any of them overlaps the last one that starts before the candidate ends, and
    /// that is the only one to check. One binary search per candidate, instead of a pass over every match (#5471: a
    /// pass made a text with many matches cost time quadratic in their number).
    /// </summary>
    private sealed class TakenSpans
    {
        private readonly int[] _starts;
        private readonly int[] _ends;

        public TakenSpans(List<PiiMatch> matches)
        {
            var sorted = matches.OrderBy(m => m.StartIndex).ToArray();
            _starts = Array.ConvertAll(sorted, m => m.StartIndex);
            _ends = Array.ConvertAll(sorted, m => m.StartIndex + m.Length);
        }

        public bool Overlap(int start, int length)
        {
            var found = Array.BinarySearch(_starts, start + length);
            var last = (found >= 0 ? found : ~found) - 1;
            return last >= 0 && _ends[last] > start;
        }

        // The end of the span that holds index, or -1 when none does.
        public int EndOfTheOneHolding(int index)
        {
            var found = Array.BinarySearch(_starts, index);
            var last = found >= 0 ? found : ~found - 1;
            return last >= 0 && _ends[last] > index ? _ends[last] : -1;
        }

        // The start of the first span that starts after index, or -1 when none does.
        public int NextStart(int index)
        {
            var found = Array.BinarySearch(_starts, index + 1);
            var next = found >= 0 ? found : ~found;
            return next < _starts.Length ? _starts[next] : -1;
        }
    }

    // #5471: card networks use first digits 2 to 6 (2 and 5 Mastercard, 3 Amex, Diners and JCB, 4 Visa, 6 Discover,
    // Maestro and UnionPay). A random number passes the Luhn check once in ten: together the two rule out most
    // timestamps, ids and ISBN-13s (which start with 9). Nineteen digits in groups that fail are checked again on
    // their first four groups, without the separator and the three digits after them: a card of 16 digits can be
    // followed by three more (a CVV, say), and taking the five groups first must not leave it in clear. Nineteen that
    // pass are a card of 19, and its four groups are taken without the three when the four pass too and the three are
    // followed by one separator that does not end the line and a digit, because then the three are more likely the
    // start of what follows (a phone, say) than the end of the card. Anything else after the three (a word, a comma,
    // two spaces) leaves the card of 19. When the three are in a value an earlier scan took, ScanWithRegex takes the
    // four groups.
    private static int AcceptCardNumber(string text, Match candidate)
    {
        var digits = DigitsOf(candidate.Value);
        var inFiveGroups = digits.Length == 19 && candidate.Length > digits.Length;
        if (!inFiveGroups)
            return IsCardNumber(digits) ? candidate.Length : 0;

        var fourGroups = candidate.Length - 4;
        if (!IsCardNumber(digits))
            return IsCardNumber(digits[..16]) ? fourGroups : 0;

        var digitFollows = DigitFollowsOnTheLine(text, candidate.Index + candidate.Length);
        return digitFollows && IsCardNumber(digits[..16]) ? fourGroups : candidate.Length;
    }

    // Whether index holds a separator that does not end the line, with a digit right after it.
    private static bool DigitFollowsOnTheLine(string text, int index) =>
        index + 1 < text.Length
        && (text[index] is '\t' or '.' or '-'
            || char.GetUnicodeCategory(text[index]) == UnicodeCategory.SpaceSeparator)
        && char.IsDigit(text[index + 1]);

    private static bool IsCardNumber(int[] digits) => digits[0] is >= 2 and <= 6 && IsLuhnValid(digits);

    // #5471: the check digit of an Italian VAT number is the Luhn rule over its 11 digits.
    private static int AcceptVatNumber(string candidate) =>
        IsLuhnValid(DigitsOf(candidate)) ? candidate.Length : 0;

    // #5471: a candidate that passes for an IBAN is taken together with an IBAN that starts at one of its words and
    // ends past the run so far, and so on while one does. The format cannot rule out words where the account of the
    // country takes letters (LU, RO, MD…): there a code and the words after it pass for an IBAN about once in 97, and
    // took the start of the real one. In «Pratica LU22 345 conto IBAN IT50 X361 …» they end at «IT50», and bank,
    // branch and account were left in clear. Which of the two is real cannot be told, and taking one alone leaves the
    // other in clear: a candidate that yielded to the IBAN inside it was left whole in clear when that IBAN was refused
    // in turn, because it ran into an email or yielded itself. Taking the run leaves neither, at the cost of the words
    // between them; and when the IBAN inside is a fake one, the run can cover the start of a card or a phone written
    // right after the candidate, and the rest of that value stays in clear unless it is a value of its own (a phone,
    // or a card that passes its check). An IBAN inside that would make the run overlap a value an earlier scan took
    // is skipped, and the ones after it are still tried. An IBAN that ends within the run adds nothing: it is
    // redacted with it.
    private static int AcceptIban(string text, Match candidate, TakenSpans taken)
    {
        var length = IbanLengthOf(candidate.Value);
        if (length == 0)
            return 0;

        var start = candidate.Index;
        var end = start + length;
        for (var i = start; i < end; i++)
        {
            if (!IsIbanSeparator(text[i]))
                continue;

            var inner = IbanAtPattern().Match(text, i + 1);
            var innerEnd = inner.Success ? i + 1 + IbanLengthOf(inner.Value) : end;
            if (innerEnd > end && !taken.Overlap(start, innerEnd - start))
                end = innerEnd;
        }

        return end - start;
    }

    // #5471: the pattern takes the longest run that could be an IBAN, so it can take the words after it too
    // («IT60 X054 … 456 GRAZIE»). The country fixes the length: the IBAN ends at that many characters, separators not
    // counted, and only if a word ends there. Then each character must fit the BBAN format of the country, and the
    // whole the mod 97. The mod 97 alone passes by chance about once in 97: trying every end let an IBAN take the word
    // after it, and a fixed length alone let a run that is not an IBAN take the start of the IBAN after it («P.IVA
    // IT92178771983 codice IBAN IT50 …» is 27 characters up to «IT50», and passes). The format rules that one out,
    // since after IT comes a letter, never the third digit of a VAT number; what it cannot rule out is taken with the
    // IBAN in AcceptIban.
    private static int IbanLengthOf(string candidate)
    {
        if (!s_bbanKindsByCountry.TryGetValue(candidate[..2], out var bbanKinds))
            return 0;

        var ibanLength = 4 + bbanKinds.Length;
        var characters = 0;
        for (var i = 0; i < candidate.Length; i++)
        {
            if (IsIbanSeparator(candidate[i]) || ++characters < ibanLength)
                continue;

            var end = i + 1;
            if (end < candidate.Length && !IsIbanSeparator(candidate[end]))
                return 0;

            var compact = string.Concat(candidate[..end].Where(c => !IsIbanSeparator(c)));
            return HasTheBbanFormat(compact, bbanKinds) && IsIbanChecksumValid(compact) ? end : 0;
        }

        return 0;
    }

    // The groups of an IBAN are separated by a space, or by another space character when the IBAN comes from a web
    // page or a typeset text (no-break, narrow no-break, thin, figure space): the separators of the pattern, \p{Zs}.
    private static bool IsIbanSeparator(char c) => char.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator;

    // «4!n4!n12!c» becomes «nnnnnnnncccccccccccc»: the kind of each character of the BBAN.
    private static string KindsOf(string bbanFormat)
    {
        var kinds = new StringBuilder();
        var count = 0;
        foreach (var c in bbanFormat)
        {
            if (char.IsAsciiDigit(c))
            {
                count = (count * 10) + (c - '0');
            }
            else if (c != '!')
            {
                kinds.Append(c, count);
                count = 0;
            }
        }

        return kinds.ToString();
    }

    // n: a digit; a: an uppercase letter; c: a letter or a digit. The pattern ignores case, so the IBAN is compared in
    // uppercase.
    private static bool HasTheBbanFormat(string compact, string bbanKinds)
    {
        for (var i = 0; i < bbanKinds.Length; i++)
        {
            var c = char.ToUpperInvariant(compact[4 + i]);
            var fits = bbanKinds[i] switch
            {
                'n' => char.IsAsciiDigit(c),
                'a' => char.IsAsciiLetterUpper(c),
                _ => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c),
            };
            if (!fits)
                return false;
        }

        return true;
    }

    // `\d` in .NET matches every Unicode decimal digit (fullwidth, Devanagari, Arabic-Indic), so the checks read the
    // value of each of them, not only of the ASCII ones: a card in fullwidth digits is still checked as a card, and no
    // candidate is ever left with no digits (#5471: «４１１１ …» made Scan throw).
    private static int[] DigitsOf(string candidate) =>
        candidate.Where(char.IsDigit).Select(c => (int)char.GetNumericValue(c)).ToArray();

    private static bool IsLuhnValid(int[] digits)
    {
        var sum = 0;
        var doubled = false;
        for (var i = digits.Length - 1; i >= 0; i--)
        {
            var digit = digits[i];
            if (doubled)
            {
                digit *= 2;
                if (digit > 9)
                    digit -= 9;
            }

            sum += digit;
            doubled = !doubled;
        }

        return sum % 10 == 0;
    }

    // ISO 7064 mod 97-10: the first four characters move to the end, letters count 10 to 35, and the number is 1
    // modulo 97.
    private static bool IsIbanChecksumValid(string compact)
    {
        var remainder = 0;
        for (var k = 0; k < compact.Length; k++)
        {
            var c = compact[(k + 4) % compact.Length];
            if (char.IsAsciiDigit(c))
                remainder = (remainder * 10 + (c - '0')) % 97;
            else if (char.IsAsciiLetter(c))
                remainder = (remainder * 100 + (char.ToUpperInvariant(c) - 'A' + 10)) % 97;
            else
                return false;
        }

        return remainder == 1;
    }

    // Email: standard email pattern with timeout.
    // #5471: bounded quantifiers: 64 for the local part and 255 before the last dot of the domain (the limits of
    // RFC 5321), 63 for the last label (RFC 1035). Unbounded, every start in a run like «a.a.a.…» scanned to its end:
    // quadratic. #5511 (step 0) measured 574 ms at 200k characters and the timeout at 400k; for #5471 «a@a-a-…» timed
    // out at 200k too. The cost of the bound: a local part over 64 characters, which RFC 5321 does not allow, is
    // redacted only from a word boundary (a dot, a dash) inside its last 64 characters, or not at all when it is a
    // single word of letters and digits.
    [GeneratedRegex(
        @"\b[A-Za-z0-9._%+\-]{1,64}@[A-Za-z0-9.\-]{1,255}\.[A-Za-z]{2,63}\b",
        RegexOptions.Compiled | RegexOptions.ExplicitCapture,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex EmailPattern();

    // Italian fiscal code (codice fiscale): 16 chars, specific pattern
    // Format: LLLLLLDDLDDLDDDC (L=letter, D=digit, C=check letter)
    [GeneratedRegex(
        @"\b[A-Z]{6}\d{2}[A-EHLMPR-T]\d{2}[A-Z]\d{3}[A-Z]\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex ItalianFiscalCodePattern();

    // #5471 IBAN: country code, check digits, then 11 to 30 letters or digits, compact or with single spaces (any
    // Unicode space). The country, its format and the mod 97 are checked by AcceptIban.
    private const string IbanShape = @"[A-Z]{2}\d{2}(?:\p{Zs}?[A-Z0-9]){11,30}\b";

    [GeneratedRegex(
        @"\b" + IbanShape,
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex IbanPattern();

    // #5471: the same shape, only where the search starts (\G): the IBAN that starts at a word of a candidate.
    [GeneratedRegex(
        @"\G" + IbanShape,
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex IbanAtPattern();

    // Credit card: 4 groups of 4 digits separated by white space (line breaks included) or dashes, the last of 1 to
    // 4 or followed on the same line by one of 3 (a card of 19 digits: three digits at the start of the next line
    // start that line), the Amex grouping 4-6-5, or 13-19 continuous digits. The first digit and the Luhn check are
    // checked by AcceptCardNumber (#5471).
    [GeneratedRegex(
        @"\b\d{4}[\s\-]\d{4}[\s\-]\d{4}[\s\-](?:\d{4}[\t\p{Zs}\-]\d{3}|\d{1,4})\b"
        + @"|\b\d{4}[\s\-]\d{6}[\s\-]\d{5}\b|\b\d{13,19}\b",
        RegexOptions.Compiled | RegexOptions.ExplicitCapture,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex CreditCardPattern();

    // #5471 Italian VAT number (partita IVA): 11 digits, «IT» in front optional. The check digit is checked by
    // AcceptVatNumber.
    [GeneratedRegex(
        @"\b(?:(?i:IT)[ ]?)?\d{11}\b",
        RegexOptions.Compiled | RegexOptions.ExplicitCapture,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex VatNumberPattern();

    // Phone numbers, in three shapes:
    // - international: + or 00 (#5471), then country code and number;
    // - Italian landline: 0 and area code, spaces, dashes or dots (#5471) as separators;
    // - Italian mobile (#5471): 3 and two digits, then 7 digits, or 3-4 or 4-3 with a separator, no prefix needed.
    // A number right after an ISBN label is not a phone (#5471: «ISBN 0306406152» has the shape of a Brescia
    // landline). The label: ISBN, then optionally 10 or 13 after a dash or a space, a colon, up to two spaces or tabs,
    // and the 978 an ISBN-13 starts with («ISBN-13: 978-0306406157»). After 979 comes 0 for the ISMN of printed music,
    // and for an ISBN a group that, among those allocated so far, starts with 8 or 1, which no phone starts with.
    [GeneratedRegex(
        @"(?<!(?i:ISBN)(?:[ \-]?1[03])?:?[ \t]{0,2}(?:978[ \-]?)?)" +
        @"(?:(?:\+|\b00)\d{1,3}[\s\-]?\(?\d{2,4}\)?[\s\-]?\d{3,4}[\s\-]?\d{3,4}\b" +
        @"|\b0\d{1,3}[\s.\-]?\d{3,4}[\s.\-]?\d{3,4}\b" +
        @"|\b3\d{2}(?:[ .\-]?\d{7}|[ .\-]\d{3}[ .\-]\d{4}|[ .\-]\d{4}[ .\-]\d{3})\b)",
        RegexOptions.Compiled | RegexOptions.ExplicitCapture,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex PhonePattern();
}
