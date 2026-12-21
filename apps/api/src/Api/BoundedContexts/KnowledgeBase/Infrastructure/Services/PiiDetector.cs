using System.Diagnostics;
using System.Text.RegularExpressions;
using Api.BoundedContexts.KnowledgeBase.Domain.Services;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Api.BoundedContexts.KnowledgeBase.Infrastructure.Services;

/// <summary>
/// Regex-based PII detector for GDPR compliance: what it matches is replaced with a placeholder before the text
/// leaves for an external model.
/// Issue #5510 (an earlier numbering of the issues): emails, phones, Italian fiscal codes and card numbers.
/// Performance target: &lt;5ms per scan.
/// <para>
/// #5471: what has a check digit is checked. A card number counts only if it passes the Luhn check and starts with a
/// digit card networks use (2-6); an IBAN needs its mod 97, an Italian VAT number (partita IVA) its check digit.
/// Phones: international with + or 00, Italian landlines starting with 0 (spaces, dashes or dots), Italian mobiles
/// starting with 3 with no prefix. A number labelled ISBN is not a phone.
/// </para>
/// <para>
/// What it does not recognise passes unchanged: names, addresses, dates, a number in a shape not listed above.
/// Redacted does not mean anonymous.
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

    // IBAN length bounds, country code and check digits included (ISO 13616).
    private const int MinIbanLength = 15;
    private const int MaxIbanLength = 34;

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

        // Remove overlapping matches (later matches that overlap with earlier higher-priority ones)
        RemoveOverlappingMatches(matches);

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
    /// Removes matches that overlap with earlier (higher-priority) matches.
    /// Priority order: Email > FiscalCode > Iban > CreditCard > VatNumber > Phone.
    /// </summary>
    private static void RemoveOverlappingMatches(List<PiiMatch> matches)
    {
        for (var i = matches.Count - 1; i >= 0; i--)
        {
            var current = matches[i];
            var currentEnd = current.StartIndex + current.Length;

            for (var j = 0; j < i; j++)
            {
                var earlier = matches[j];
                var earlierEnd = earlier.StartIndex + earlier.Length;

                // Check if current overlaps with an earlier (higher-priority) match
                if (current.StartIndex < earlierEnd && currentEnd > earlier.StartIndex)
                {
                    matches.RemoveAt(i);
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Adds the matches of <paramref name="pattern"/>. With <paramref name="accept"/>, a candidate counts for the
    /// length it returns, and 0 rejects it. After a rejected candidate the search starts again one character after
    /// its start, not after its end, because a valid value can begin inside it (#5471: in «1234 4111 1111 1111 1111»
    /// the first candidate fails and the card starts at its second group).
    /// </summary>
    private static void ScanWithRegex(
        string text, Regex pattern, PiiType type, List<PiiMatch> matches, Func<string, int>? accept = null)
    {
        var match = pattern.Match(text);
        while (match.Success)
        {
            var length = accept is null ? match.Length : accept(match.Value);
            if (length == 0)
            {
                match = pattern.Match(text, match.Index + 1);
                continue;
            }

            matches.Add(new PiiMatch(type, match.Index, length, match.Value[..length]));
            match = pattern.Match(text, match.Index + length);
        }
    }

    // #5471: card networks use first digits 2 to 6 (2 and 5 Mastercard, 3 Amex, Diners and JCB, 4 Visa, 6 Discover,
    // Maestro and UnionPay). A random number passes the Luhn check once in ten: together the two rule out most
    // timestamps, ids and ISBN-13s (which start with 9).
    private static int AcceptCardNumber(string candidate)
    {
        var digits = DigitsOf(candidate);
        return digits[0] is >= '2' and <= '6' && IsLuhnValid(digits) ? candidate.Length : 0;
    }

    // #5471: the check digit of an Italian VAT number is the Luhn rule over its 11 digits.
    private static int AcceptVatNumber(string candidate) =>
        IsLuhnValid(DigitsOf(candidate)) ? candidate.Length : 0;

    // #5471: the pattern takes the longest run that could be an IBAN, so it can take the words after it too
    // («IT60 X054 … 456 GRAZIE»). The candidate is tried from its whole length down to each space inside it, and
    // the first end whose characters pass the mod 97 is the IBAN.
    private static int AcceptIban(string candidate)
    {
        for (var end = candidate.Length; end > 0; end = candidate.LastIndexOf(' ', end - 1))
        {
            var compact = candidate[..end].Replace(" ", string.Empty, StringComparison.Ordinal);
            if (compact.Length is >= MinIbanLength and <= MaxIbanLength && IsIbanChecksumValid(compact))
                return end;
        }

        return 0;
    }

    private static string DigitsOf(string candidate) => string.Concat(candidate.Where(char.IsAsciiDigit));

    private static bool IsLuhnValid(string digits)
    {
        var sum = 0;
        var doubled = false;
        for (var i = digits.Length - 1; i >= 0; i--)
        {
            var digit = digits[i] - '0';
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
    // #5471: bounded quantifiers (the RFC 5321 limits: 64 for the local part, 255 for the domain, 63 for a label).
    // Unbounded, every start in a run like «a.a.a.…» scanned to its end: quadratic, and the timeout at 300k
    // characters (#5511, step 0).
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
    // The mod 97 is checked by AcceptIban.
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
    // A number labelled ISBN is not a phone (#5471: «ISBN 0306406152» has the shape of a Brescia landline).
    [GeneratedRegex(
        @"(?<!(?i:ISBN)(?:-?1[03])?:?[ ]{0,2})" +
        @"(?:(?:\+|\b00)\d{1,3}[\s\-]?\(?\d{2,4}\)?[\s\-]?\d{3,4}[\s\-]?\d{3,4}\b" +
        @"|\b0\d{1,3}[\s.\-]?\d{3,4}[\s.\-]?\d{3,4}\b" +
        @"|\b3\d{2}(?:[ .\-]?\d{7}|[ .\-]\d{3}[ .\-]\d{4}|[ .\-]\d{4}[ .\-]\d{3})\b)",
        RegexOptions.Compiled | RegexOptions.ExplicitCapture,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex PhonePattern();
}
