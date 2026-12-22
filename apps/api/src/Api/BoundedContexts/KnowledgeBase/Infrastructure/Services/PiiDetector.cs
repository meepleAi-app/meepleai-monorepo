using System.Collections.Frozen;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Api.BoundedContexts.KnowledgeBase.Domain.Services;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Api.BoundedContexts.KnowledgeBase.Infrastructure.Services;

/// <summary>
/// Regex-based PII detector for GDPR compliance: what it matches is replaced with a placeholder. The gateway runs it
/// only on the text bound for OpenRouter (<c>HybridLlmService.RedactsFor</c>); DeepSeek is decided in #5466.
/// Issue #5510 (an earlier numbering of the issues): emails, phones, Italian fiscal codes and card numbers.
/// Performance target: &lt;5ms per scan.
/// <para>
/// #5471: card numbers, IBANs and Italian VAT numbers (partita IVA) are checked. A card number counts only if it
/// passes the Luhn check and starts with a digit card networks use (2-6). An IBAN needs a country of the SWIFT
/// registry, that country's length and the mod 97. A VAT number needs its check digit. The fiscal code is matched by
/// its shape only: its check letter is not verified.
/// Phones: international with + or 00, Italian landlines starting with 0 (spaces, dashes or dots), Italian mobiles
/// starting with 3 with no prefix. A number right after «ISBN», «ISBN-10» or «ISBN 13» (a colon and up to two
/// spaces or tabs allowed) is not a phone; a bare 0306406152 is, because it is also a landline.
/// </para>
/// <para>
/// What it does not recognise passes unchanged: names, addresses, dates, a number in a shape not listed on its
/// pattern (a phone written 347 123 45 67 or 02/12345678, a card written with dots). Redacted does not mean anonymous.
/// </para>
/// <para>
/// Each pattern is scanned in priority order, and a candidate that overlaps a match already taken is rejected like
/// an invalid one, so the scan goes on looking right after its start (#5471: a «0000…» group inside an IBAN must not
/// start a phone that hides the real phone on the next line).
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

    // #5471: the length of an IBAN in each country of the SWIFT IBAN registry, release 101 (read from
    // python-stdnum 2.2, which generates it from the registry, and identical to the table of the Wikipedia page of
    // 2026-12-18), country code and check digits included. A candidate whose country is not here is not an IBAN.
    private static readonly FrozenDictionary<string, int> s_ibanLengthByCountry =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["AD"] = 24,
            ["AE"] = 23,
            ["AL"] = 28,
            ["AT"] = 20,
            ["AZ"] = 28,
            ["BA"] = 20,
            ["BE"] = 16,
            ["BG"] = 22,
            ["BH"] = 22,
            ["BI"] = 27,
            ["BR"] = 29,
            ["BY"] = 28,
            ["CH"] = 21,
            ["CR"] = 22,
            ["CY"] = 28,
            ["CZ"] = 24,
            ["DE"] = 22,
            ["DJ"] = 27,
            ["DK"] = 18,
            ["DO"] = 28,
            ["EE"] = 20,
            ["EG"] = 29,
            ["ES"] = 24,
            ["FI"] = 18,
            ["FK"] = 18,
            ["FO"] = 18,
            ["FR"] = 27,
            ["GB"] = 22,
            ["GE"] = 22,
            ["GI"] = 23,
            ["GL"] = 18,
            ["GR"] = 27,
            ["GT"] = 28,
            ["HN"] = 28,
            ["HR"] = 21,
            ["HU"] = 28,
            ["IE"] = 22,
            ["IL"] = 23,
            ["IQ"] = 23,
            ["IS"] = 26,
            ["IT"] = 27,
            ["JO"] = 30,
            ["KW"] = 30,
            ["KZ"] = 20,
            ["LB"] = 28,
            ["LC"] = 32,
            ["LI"] = 21,
            ["LT"] = 20,
            ["LU"] = 20,
            ["LV"] = 21,
            ["LY"] = 25,
            ["MC"] = 27,
            ["MD"] = 24,
            ["ME"] = 22,
            ["MK"] = 19,
            ["MN"] = 20,
            ["MR"] = 27,
            ["MT"] = 31,
            ["MU"] = 30,
            ["NI"] = 28,
            ["NL"] = 18,
            ["NO"] = 15,
            ["OM"] = 23,
            ["PK"] = 24,
            ["PL"] = 28,
            ["PS"] = 29,
            ["PT"] = 25,
            ["QA"] = 29,
            ["RO"] = 24,
            ["RS"] = 22,
            ["RU"] = 33,
            ["SA"] = 24,
            ["SC"] = 31,
            ["SD"] = 18,
            ["SE"] = 24,
            ["SI"] = 19,
            ["SK"] = 24,
            ["SM"] = 27,
            ["SO"] = 23,
            ["ST"] = 25,
            ["SV"] = 28,
            ["TL"] = 23,
            ["TN"] = 24,
            ["TR"] = 26,
            ["UA"] = 29,
            ["VA"] = 22,
            ["VG"] = 24,
            ["XK"] = 20,
            ["YE"] = 30
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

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

        if (_options.DetectEmails)
            ScanWithRegex(text, EmailPattern(), PiiType.Email, matches);

        if (_options.DetectFiscalCodes)
            ScanWithRegex(text, ItalianFiscalCodePattern(), PiiType.ItalianFiscalCode, matches);

        // #5471: before the cards, because a spaced IBAN can hold a valid card number in its middle.
        ScanWithRegex(text, IbanPattern(), PiiType.Iban, matches, AcceptIban);

        if (_options.DetectCreditCards)
            ScanWithRegex(text, CreditCardPattern(), PiiType.CreditCard, matches, AcceptCardNumber);

        // #5471: before the phones, because a VAT number starting with 0 has the shape of a landline.
        ScanWithRegex(text, VatNumberPattern(), PiiType.VatNumber, matches, AcceptVatNumber);

        if (_options.DetectPhones)
            ScanWithRegex(text, PhonePattern(), PiiType.Phone, matches);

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
    /// length it returns, and 0 rejects it. A candidate that overlaps a match already in <paramref name="matches"/>
    /// is rejected too: the scans run in priority order (Email, FiscalCode, Iban, CreditCard, VatNumber, Phone), and
    /// what an earlier one took wins. After a rejected candidate the search starts again one character after its
    /// start, not after its end, because a valid value can begin inside it (#5471: in «1234 4111 1111 1111 1111» the
    /// first candidate fails and the card starts at its second group; a phone candidate that starts inside an IBAN
    /// and runs into the next line must not hide the phone written there).
    /// </summary>
    private static void ScanWithRegex(
        string text, Regex pattern, PiiType type, List<PiiMatch> matches, Func<string, int>? accept = null)
    {
        // The matches this scan adds never overlap the candidates after them, because the search goes on from where
        // each one ends: only what the earlier scans took has to be checked.
        var taken = new TakenSpans(matches);
        var match = pattern.Match(text);
        while (match.Success)
        {
            var length = accept is null ? match.Length : accept(match.Value);
            if (length == 0 || taken.Overlap(match.Index, length))
            {
                match = pattern.Match(text, match.Index + 1);
                continue;
            }

            matches.Add(new PiiMatch(type, match.Index, length, match.Value[..length]));
            match = pattern.Match(text, match.Index + length);
        }
    }

    /// <summary>
    /// The spans the earlier scans took, sorted by start. They never overlap one another, so the span that starts last
    /// before a candidate ends is the only one the candidate can overlap: one binary search per candidate, instead of a
    /// pass over every match (#5471: a pass made a text with many matches cost time quadratic in their number).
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
    }

    // #5471: card networks use first digits 2 to 6 (2 and 5 Mastercard, 3 Amex, Diners and JCB, 4 Visa, 6 Discover,
    // Maestro and UnionPay). A random number passes the Luhn check once in ten: together the two rule out most
    // timestamps, ids and ISBN-13s (which start with 9).
    private static int AcceptCardNumber(string candidate)
    {
        var digits = DigitsOf(candidate);
        return digits[0] is >= 2 and <= 6 && IsLuhnValid(digits) ? candidate.Length : 0;
    }

    // #5471: the check digit of an Italian VAT number is the Luhn rule over its 11 digits.
    private static int AcceptVatNumber(string candidate) =>
        IsLuhnValid(DigitsOf(candidate)) ? candidate.Length : 0;

    // #5471: the pattern takes the longest run that could be an IBAN, so it can take the words after it too
    // («IT60 X054 … 456 GRAZIE»). The country fixes the length: the IBAN ends at that many characters, spaces not
    // counted, and only if a word ends there. Trying every end instead would let the mod 97 pass by chance, about
    // once in 97, on an IBAN plus the word after it, and on two letters and two digits followed by ordinary words
    // («AC15 saving throw against»).
    private static int AcceptIban(string candidate)
    {
        if (!s_ibanLengthByCountry.TryGetValue(candidate[..2], out var ibanLength))
            return 0;

        var characters = 0;
        for (var i = 0; i < candidate.Length; i++)
        {
            if (candidate[i] == ' ' || ++characters < ibanLength)
                continue;

            var end = i + 1;
            if (end < candidate.Length && candidate[end] != ' ')
                return 0;

            var compact = candidate[..end].Replace(" ", string.Empty, StringComparison.Ordinal);
            return IsIbanChecksumValid(compact) ? end : 0;
        }

        return 0;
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

    // #5471 IBAN: country code, check digits, then 11 to 30 letters or digits, compact or with single spaces.
    // The country, its length and the mod 97 are checked by AcceptIban.
    [GeneratedRegex(
        @"\b[A-Z]{2}\d{2}(?:[ ]?[A-Z0-9]){11,30}\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex IbanPattern();

    // Credit card: 4 groups of 4 digits separated by spaces or dashes, the Amex grouping 4-6-5, or 13-19 continuous
    // digits. The first digit and the Luhn check are checked by AcceptCardNumber (#5471).
    [GeneratedRegex(
        @"\b\d{4}[\s\-]\d{4}[\s\-]\d{4}[\s\-]\d{1,4}\b|\b\d{4}[\s\-]\d{6}[\s\-]\d{5}\b|\b\d{13,19}\b",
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
    // landline). The label: ISBN, then optionally 10 or 13 after a dash or a space, a colon, up to two spaces or tabs.
    [GeneratedRegex(
        @"(?<!(?i:ISBN)(?:[ \-]?1[03])?:?[ \t]{0,2})" +
        @"(?:(?:\+|\b00)\d{1,3}[\s\-]?\(?\d{2,4}\)?[\s\-]?\d{3,4}[\s\-]?\d{3,4}\b" +
        @"|\b0\d{1,3}[\s.\-]?\d{3,4}[\s.\-]?\d{3,4}\b" +
        @"|\b3\d{2}(?:[ .\-]?\d{7}|[ .\-]\d{3}[ .\-]\d{4}|[ .\-]\d{4}[ .\-]\d{3})\b)",
        RegexOptions.Compiled | RegexOptions.ExplicitCapture,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex PhonePattern();
}
