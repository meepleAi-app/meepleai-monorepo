using System.Globalization;
using System.Text.RegularExpressions;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Services;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace Api.Tests.Unit.KnowledgeBase.Services;

/// <summary>
/// Unit tests for PiiDetector — GDPR PII detection and redaction.
/// Issue #5510 (an earlier numbering of the issues): Tests email, phone, fiscal code, and credit card detection
/// with Italian-specific test cases.
/// <para>
/// #5471: a card-shaped number counts only if it passes the Luhn check and starts with a digit card networks use
/// (2-6); IBANs (country, format of the account number and mod 97) and Italian VAT numbers (check digit) are
/// recognised; Italian mobiles need no prefix, a prefix may be 00, landlines may use dots; a number right after an
/// ISBN label is not a phone; the email pattern has bounded quantifiers, so a long run without spaces no longer hits
/// the regex timeout. A candidate that overlaps a match already taken does not stop the scan. The numbers below were
/// recomputed, not copied.
/// </para>
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
public class PiiDetectorTests
{
    private readonly PiiDetector _detector;
    private readonly PiiDetectorOptions _options;
    private readonly ITestOutputHelper _output;

    public PiiDetectorTests(ITestOutputHelper output)
    {
        _options = new PiiDetectorOptions();
        _detector = CreateDetector(_options);
        _output = output;
    }

    private static PiiDetector CreateDetector(PiiDetectorOptions options)
    {
        return new PiiDetector(
            Options.Create(options),
            Mock.Of<ILogger<PiiDetector>>());
    }

    #region Email Detection

    [Theory]
    [InlineData("Contact me at mario.rossi@gmail.com for info")]
    [InlineData("Email: giuseppe.verdi@pec.it")]
    [InlineData("Send to user+tag@example.co.uk")]
    public void Scan_DetectsEmailAddresses(string text)
    {
        var result = _detector.Scan(text);

        result.ContainsPii.Should().BeTrue();
        result.Matches.Should().ContainSingle(m => m.Type == PiiType.Email);
    }

    [Fact]
    public void Scan_DetectsMultipleEmails()
    {
        var text = "From mario@test.com to luigi@test.it about the game";

        var result = _detector.Scan(text);

        result.Matches.Where(m => m.Type == PiiType.Email).Should().HaveCount(2);
    }

    [Fact]
    public void Redact_ReplacesEmailWithPlaceholder()
    {
        var text = "Contact mario.rossi@gmail.com for rules";

        var redacted = _detector.ScanAndRedact(text);

        redacted.Should().Be("Contact [REDACTED_EMAIL] for rules");
        redacted.Should().NotContain("mario.rossi@gmail.com");
    }

    [Theory]
    [InlineData("Scrivi a mario.rossi.3471234567@gmail.com", "mario.rossi.3471234567@gmail.com")]
    [InlineData("PEC 12345678903@legalmail.it", "12345678903@legalmail.it")]
    public void Scan_AnEmailWhoseLocalPartIsANumber_IsOneEmail(string text, string email)
    {
        // The local part has the shape of a mobile or of a VAT number: the email is scanned first, so neither takes it.
        var result = _detector.Scan(text);

        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.Email && m.OriginalValue == email);
    }

    #endregion

    #region Phone Detection

    [Theory]
    [InlineData("Chiamami al +39 02 1234 5678", "+39 02 1234 5678")]
    [InlineData("Cell: +39 333 1234567", "+39 333 1234567")]
    [InlineData("Tel: 06 6789 1234", "06 6789 1234")]
    [InlineData("Call +1 (555) 123-4567", "+1 (555) 123-4567")]
    public void Scan_DetectsPhoneNumbers(string text, string expectedMatch)
    {
        var result = _detector.Scan(text);

        result.ContainsPii.Should().BeTrue();
        result.Matches.Should().Contain(m =>
            m.Type == PiiType.Phone &&
            m.OriginalValue == expectedMatch);
    }

    [Fact]
    public void Redact_ReplacesPhoneWithPlaceholder()
    {
        var text = "My number is +39 333 1234567";

        var redacted = _detector.ScanAndRedact(text);

        redacted.Should().Contain("[REDACTED_PHONE]");
        redacted.Should().NotContain("333 1234567");
    }

    #endregion

    #region Italian Fiscal Code Detection

    [Theory]
    [InlineData("Il mio codice fiscale è RSSMRA85T10H501Z", "RSSMRA85T10H501Z")]
    [InlineData("CF: VRDGPP90A01F205X", "VRDGPP90A01F205X")]
    [InlineData("codice fiscale rssmra85t10h501z (lowercase)", "rssmra85t10h501z")]
    public void Scan_DetectsItalianFiscalCode(string text, string expectedMatch)
    {
        var result = _detector.Scan(text);

        result.ContainsPii.Should().BeTrue();
        result.Matches.Should().Contain(m =>
            m.Type == PiiType.ItalianFiscalCode &&
            string.Equals(m.OriginalValue, expectedMatch, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Redact_ReplacesFiscalCodeWithPlaceholder()
    {
        var text = "My fiscal code is RSSMRA85T10H501Z and I need help";

        var redacted = _detector.ScanAndRedact(text);

        redacted.Should().Contain("[REDACTED_FISCAL_CODE]");
        redacted.Should().NotContain("RSSMRA85T10H501Z");
    }

    #endregion

    #region Credit Card Detection

    [Theory]
    [InlineData("Card: 4111 1111 1111 1111")]
    [InlineData("Pay with 5500-0000-0000-0004")]
    public void Scan_DetectsCreditCardNumbers(string text)
    {
        var result = _detector.Scan(text);

        result.ContainsPii.Should().BeTrue();
        result.Matches.Should().Contain(m => m.Type == PiiType.CreditCard);
    }

    [Fact]
    public void Redact_ReplacesCreditCardWithPlaceholder()
    {
        var text = "My card is 4111 1111 1111 1111";

        var redacted = _detector.ScanAndRedact(text);

        redacted.Should().Contain("[REDACTED_CREDIT_CARD]");
        redacted.Should().NotContain("4111");
    }

    #endregion

    #region Mixed PII

    [Fact]
    public void Scan_DetectsMultiplePiiTypes()
    {
        var text = "Sono Mario, email mario@test.com, CF RSSMRA85T10H501Z, tel +39 333 1234567";

        var result = _detector.Scan(text);

        result.ContainsPii.Should().BeTrue();
        result.Matches.Should().Contain(m => m.Type == PiiType.Email);
        result.Matches.Should().Contain(m => m.Type == PiiType.ItalianFiscalCode);
        result.Matches.Should().Contain(m => m.Type == PiiType.Phone);
    }

    [Fact]
    public void ScanAndRedact_RedactsAllPiiTypes()
    {
        var text = "Email: mario@test.com, CF: RSSMRA85T10H501Z";

        var redacted = _detector.ScanAndRedact(text);

        redacted.Should().Contain("[REDACTED_EMAIL]");
        redacted.Should().Contain("[REDACTED_FISCAL_CODE]");
        redacted.Should().NotContain("mario@test.com");
        redacted.Should().NotContain("RSSMRA85T10H501Z");
    }

    #endregion

    #region No PII

    [Theory]
    [InlineData("What are the rules of Catan?")]
    [InlineData("How many victory points do I need?")]
    [InlineData("The game has 4 players")]
    [InlineData("")]
    public void Scan_NoPiiInCleanText(string text)
    {
        var result = _detector.Scan(text);

        result.ContainsPii.Should().BeFalse();
        result.Matches.Should().BeEmpty();
    }

    [Fact]
    public void Scan_NullOrEmptyText_ReturnsEmpty()
    {
        _detector.Scan(null!).ContainsPii.Should().BeFalse();
        _detector.Scan("").ContainsPii.Should().BeFalse();
    }

    [Fact]
    public void Redact_NoPii_ReturnsOriginalText()
    {
        var text = "What are the rules of Catan?";

        var redacted = _detector.ScanAndRedact(text);

        redacted.Should().Be(text);
    }

    #endregion

    #region Configuration

    [Fact]
    public void Scan_DisabledGlobally_ReturnsEmpty()
    {
        var options = new PiiDetectorOptions { Enabled = false };
        var detector = CreateDetector(options);

        var result = detector.Scan("Contact mario@test.com");

        result.ContainsPii.Should().BeFalse();
    }

    [Fact]
    public void Scan_EmailDetectionDisabled_SkipsEmails()
    {
        var options = new PiiDetectorOptions { DetectEmails = false };
        var detector = CreateDetector(options);

        var result = detector.Scan("Contact mario@test.com");

        result.Matches.Should().NotContain(m => m.Type == PiiType.Email);
    }

    [Fact]
    public void Scan_PhoneDetectionDisabled_SkipsPhones()
    {
        var options = new PiiDetectorOptions { DetectPhones = false };
        var detector = CreateDetector(options);

        var result = detector.Scan("Call +39 333 1234567");

        result.Matches.Should().NotContain(m => m.Type == PiiType.Phone);
    }

    [Fact]
    public void Scan_FiscalCodeDetectionDisabled_SkipsFiscalCodes()
    {
        var options = new PiiDetectorOptions { DetectFiscalCodes = false };
        var detector = CreateDetector(options);

        var result = detector.Scan("CF: RSSMRA85T10H501Z");

        result.Matches.Should().NotContain(m => m.Type == PiiType.ItalianFiscalCode);
    }

    [Fact]
    public void Scan_CreditCardDetectionDisabled_SkipsCreditCards()
    {
        var options = new PiiDetectorOptions { DetectCreditCards = false };
        var detector = CreateDetector(options);

        var result = detector.Scan("Card: 4111 1111 1111 1111");

        result.Matches.Should().NotContain(m => m.Type == PiiType.CreditCard);
    }

    #endregion

    #region Performance

    // #4274: these two asserted on ONE scan, the first of the test. That sample also pays
    // the cold start of the regexes and competes with the rest of the suite for the
    // runner, so the threshold raced the suite: widened from 5 ms to 50 in cdb49d4f5, red
    // again on #4269. The fastest of several scans is a property of the code instead.
    private const double ScanBudgetMs = 50;

    private const string ScanBudgetReason =
        "the fastest of several PII scans should stay under the budget; if this fails the " +
        "scan itself became slow, because no single stalled sample can cause it (#4274)";

    // #5551: the value is written, so that a run shows how far from the budget it is. In the full unit suite these two
    // stay one or two orders of magnitude under it, and they run with the rest; the budgets close to what the code
    // takes run alone, in TimingBudgetCollection.
    private double FastestScanMs(string text)
    {
        var fastest = BestDuration.Of(() => _detector.Scan(text).ScanDuration).TotalMilliseconds;
        _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"#5551 fastest scan {fastest:F3} ms"));
        return fastest;
    }

    // #5551: how the time grows with the matches, not a duration. The budget this replaces, 1,500 ms on the fastest of
    // three scans of 200,000 matches, sat between the binary search (about 0.26 s in Release) and a scalar pass over
    // the matches (7.7 s). The full unit suite runs the other classes in the same process and slowed every sample five
    // to seven times: the fastest went over the budget, 1,563 and 1,872 ms, with the code unchanged. A slowdown that
    // lasts the whole measurement slows both sizes, and their ratio does not move.
    private const int FewerMatches = 50_000;

    // Measured in Release, alone (#5551), with four times the matches: 3.7 to 4.5 times as long for the binary search,
    // 12.4 to 13.2 for a vectorised pass (LastIndexOfAnyInRange) and 15 or more for a scalar one, which are quadratic.
    private const double MaxGrowthWithFourTimesTheMatches = 8;

    [Fact]
    public void Scan_FourTimesTheMatches_TakeAboutFourTimesAsLongNotSixteen()
    {
        // #5471: every candidate is checked against what the earlier scans took. Each of these 11-digit runs is a VAT
        // number and has the shape of a landline (the same run with a wrong check digit is a phone), so every phone
        // candidate overlaps a VAT number: one binary search per candidate grows like n log n, a pass over the matches
        // for each candidate, even backwards over two arrays of ints or vectorised, like n².
        _detector.Scan("Tel. 01234567898 ok").Matches.Should().ContainSingle(m => m.Type == PiiType.Phone);
        var fewer = VatNumbers(FewerMatches);
        var more = VatNumbers(4 * FewerMatches);
        PiiScanResult? last = null;

        // A sample of the shorter text is four scans of it, so the two samples last about as long. The fastest of short
        // samples finds quiet moments that a long one does not fit in: with one scan per sample the binary search gave
        // 5.0 to 6.1 in the same runs as the measures above.
        var (fourScansOfFewer, oneScanOfMore) = BestDuration.OfEachInTurn(
            () => Enumerable.Range(0, 4).Aggregate(TimeSpan.Zero, (sum, _) => sum + _detector.Scan(fewer).ScanDuration),
            () =>
            {
                last = _detector.Scan(more);
                return last.ScanDuration;
            },
            samples: 3);

        last!.Matches.Should().HaveCount(4 * FewerMatches).And.OnlyContain(m => m.Type == PiiType.VatNumber);
        var oneScanOfFewer = fourScansOfFewer / 4;
        var growth = oneScanOfMore / oneScanOfFewer;
        _output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"#5551 growth {growth:F2}: {4 * FewerMatches} matches {oneScanOfMore.TotalMilliseconds:F1} ms, " +
            $"{FewerMatches} matches {oneScanOfFewer.TotalMilliseconds:F1} ms"));
        growth.Should().BeLessThan(
            MaxGrowthWithFourTimesTheMatches,
            "four times the matches took {0:F1} times as long ({1:F0} ms against {2:F0}): the check of the candidates " +
            "against the taken matches grows like a pass over them, not like a binary search (#5471, #5551)",
            growth, oneScanOfMore.TotalMilliseconds, oneScanOfFewer.TotalMilliseconds);
    }

    private static string VatNumbers(int count) => string.Concat(Enumerable.Repeat("01234567897 ", count));

    [Fact]
    public void Scan_ShortPromptPerformance()
    {
        // Generate a realistic prompt with some PII
        var text = string.Concat(Enumerable.Repeat(
            "What are the rules for Catan? My email is mario@test.com. ", 20));

        FastestScanMs(text).Should().BeLessThan(ScanBudgetMs, ScanBudgetReason);
    }

    [Fact]
    public void Scan_LargeTextPerformance()
    {
        // ~8KB of text with scattered PII
        var text = string.Concat(Enumerable.Repeat(
            "The player rolls dice and moves. Contact support@game.com for help. " +
            "Italian players can use CF RSSMRA85T10H501Z for verification. " +
            "Call +39 06 1234 5678 for assistance. ", 50));

        _detector.Scan(text).ContainsPii.Should().BeTrue();
        FastestScanMs(text).Should().BeLessThan(ScanBudgetMs, ScanBudgetReason);
    }

    #endregion

    #region Edge Cases

    [Fact]
    public void Redact_PreservesNonPiiText()
    {
        var text = "Rules question: How many cards in Catan? Email: test@example.com";

        var redacted = _detector.ScanAndRedact(text);

        redacted.Should().StartWith("Rules question: How many cards in Catan? Email: ");
        redacted.Should().EndWith("[REDACTED_EMAIL]");
    }

    [Fact]
    public void Scan_DoesNotFalsePositiveOnGameTerms()
    {
        // Board game text should not trigger PII detection
        var text = "Player 1 has 10 victory points. The robber blocks hex A3. " +
                   "Draw 2 development cards. Resource: 3 wheat, 2 ore.";

        var result = _detector.Scan(text);

        result.ContainsPii.Should().BeFalse();
    }

    [Fact]
    public void ScanResult_ReportsCorrectPositions()
    {
        var text = "Email: mario@test.com here";

        var result = _detector.Scan(text);

        var match = result.Matches.Single(m => m.Type == PiiType.Email);
        match.StartIndex.Should().Be(7); // "Email: " is 7 chars
        match.OriginalValue.Should().Be("mario@test.com");
        match.Length.Should().Be("mario@test.com".Length);
    }

    #endregion

    #region #5471 — card numbers: Luhn and first digit

    [Theory]
    [InlineData("4111 1111 1111 1112")]
    [InlineData("4111-1111-1111-1112")]
    [InlineData("4111111111111112")]
    public void Scan_ACardShapedNumberFailingTheLuhnCheck_IsNotRedacted(string number)
    {
        // The valid 4111 1111 1111 1111 with its last digit changed: the shape of a card, not its check digit.
        var result = _detector.Scan($"Order number {number} shipped");

        result.ContainsPii.Should().BeFalse();
    }

    [Theory]
    [InlineData("４１１１ １１１１ １１１１ １１１１")]
    [InlineData("४१११ ११११ ११११ ११११")]
    [InlineData("4111 1111 1111 １１１１")]
    public void Scan_ACardInDigitsOfAnotherScript_IsCheckedAsACard(string number)
    {
        // .NET \d matches every Unicode decimal digit: fullwidth, Devanagari, and a mix with ASCII. Reading only the
        // ASCII ones left no digit at all and made Scan throw, or checked the wrong number.
        var result = _detector.Scan($"Carta {number} ok");

        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.CreditCard && m.OriginalValue == number);
    }

    [Theory]
    [InlineData("9000000000001")]
    [InlineData("8000000000000003")]
    [InlineData("1000000000000008")]
    [InlineData("7000000000000005")]
    public void Scan_ALuhnValidNumberStartingWithADigitNoCardUses_IsNotRedacted(string number)
    {
        // Each passes the Luhn check (recomputed): only the first digit, outside 2-6, rules it out.
        var result = _detector.Scan($"Timestamp {number} logged");

        result.ContainsPii.Should().BeFalse();
    }

    [Theory]
    [InlineData("378282246310005")]
    [InlineData("4222222222222")]
    [InlineData("2221000000000009")]
    [InlineData("6011111111111117")]
    [InlineData("4111 1111 1111 1111")]
    [InlineData("5500-0000-0000-0004")]
    public void Scan_AValidCardNumber_StaysRedacted(string number)
    {
        var result = _detector.Scan($"Card: {number} thanks");

        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.CreditCard && m.OriginalValue == number);
    }

    [Fact]
    public void Scan_AnAmexNumberInItsOwnGrouping_IsRedactedWhole()
    {
        var result = _detector.Scan("Amex 3782 822463 10005 please");

        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.CreditCard &&
                m.OriginalValue == "3782 822463 10005");
    }

    [Theory]
    [InlineData("4190 6212 9269 7563 457")]
    [InlineData("6214 8301 2345 6789 012")]
    [InlineData("6759-4123-4567-8901-238")]
    [InlineData("4000 0012 3456 7899 000")]
    [InlineData("4190 6212 9269 7563\u00A0457")]
    [InlineData("6214 8301 2345 6789\t012")]
    public void Scan_ANineteenDigitCardInGroupsOfFourThenThree_IsRedactedWhole(string number)
    {
        // Visa, UnionPay and Maestro issue cards of 19 digits. The pattern took only the first four groups, and with
        // the Luhn check over those 16 digits the first three rows were left whole in clear: on main-dev, which took
        // the groups without a check, only the last three digits were. In the last row the first 16 digits are a card
        // too (recomputed), and the 19 are still taken whole.
        var result = _detector.Scan($"Carta {number} grazie");

        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.CreditCard && m.OriginalValue == number);
    }

    [Theory]
    [InlineData("4111 1111 1111 1111 123", "4111 1111 1111 1111")]
    [InlineData("5500-0000-0000-0004-737", "5500-0000-0000-0004")]
    public void Scan_ACardOfSixteenDigitsFollowedByThreeMore_IsTakenForItsSixteen(string text, string card)
    {
        // The 19 digits fail the Luhn check and the first 16 pass it (recomputed): the card is the first four groups.
        var result = _detector.Scan($"Carta {text} grazie");

        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.CreditCard && m.OriginalValue == card);
    }

    [Theory]
    [InlineData("Dati: 5708 5066 8954 3403 341 8994607 fine", "5708 5066 8954 3403", "341 8994607")]
    [InlineData("Dati: 5708 5066 8954 3403 341.8994607 fine", "5708 5066 8954 3403", "341.8994607")]
    [InlineData("Dati: 5708 5066 8954 3403\n341 8994607 fine", "5708 5066 8954 3403", "341 8994607")]
    [InlineData("Carta 4325 8239 6545 8388\n051 5861772 grazie", "4325 8239 6545 8388", "051 5861772")]
    [InlineData("Carta 4325 8239 6545 8388 051\t5861772 grazie", "4325 8239 6545 8388", "051\t5861772")]
    [InlineData("Carta 4325 8239 6545 8388-051-5861772 grazie", "4325 8239 6545 8388", "051-5861772")]
    [InlineData("Carta 2049 7565 6355 3086\t305-131-0870 grazie", "2049 7565 6355 3086", "305-131-0870")]
    public void Scan_APhoneRightAfterACardOfSixteenDigits_KeepsItsFirstGroup(string text, string card, string phone)
    {
        // In each row the 16 digits pass the Luhn check, and so do the 19 with the first group of the phone
        // (recomputed). Taken as the fifth group of a card, that group left the rest of the phone in clear.
        var result = _detector.Scan(text);

        result.Matches.Should().HaveCount(2);
        result.Matches.Should().ContainSingle(m => m.Type == PiiType.CreditCard && m.OriginalValue == card);
        result.Matches.Should().ContainSingle(m => m.Type == PiiType.Phone && m.OriginalValue == phone);
    }

    [Fact]
    public void Scan_ThreeDigitsOnTheLineAfterSixteen_AreNotTheirFifthGroup()
    {
        // The 16 digits are no card, and the 19 with the first group of the next line pass the Luhn check
        // (recomputed): the five groups were taken as a card, and the rest of the phone was left in clear.
        var result = _detector.Scan("Ordine 4779 1210 8582 8178\n343 8647137");

        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.Phone && m.OriginalValue == "343 8647137");
    }

    [Fact]
    public void Scan_ANineteenDigitCardFollowedByMoreDigits_IsStillTakenWhole()
    {
        // The first 16 digits are no card (recomputed): with digits after the fifth group, the 19 are still the card.
        var result = _detector.Scan("Carta 4190 6212 9269 7563 457 12/27");

        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.CreditCard &&
                m.OriginalValue == "4190 6212 9269 7563 457");
    }

    [Fact]
    public void Scan_ANineteenDigitCardWithDigitsOnTheNextLine_IsTakenWhole()
    {
        // The 16 digits and the 19 both pass the Luhn check (recomputed). Only digits on the same line make the
        // fifth group the start of what follows: across a line break the 19 are the card.
        var result = _detector.Scan("Carta 4000 0012 3456 7899 000\n347 1234567");

        result.Matches.Should().HaveCount(2);
        result.Matches.Should().ContainSingle(m => m.Type == PiiType.CreditCard &&
            m.OriginalValue == "4000 0012 3456 7899 000");
        result.Matches.Should().ContainSingle(m => m.Type == PiiType.Phone && m.OriginalValue == "347 1234567");
    }

    [Fact]
    public void Scan_ANineteenDigitCardAtTheEndBeforeASeparator_IsTakenWhole()
    {
        // The 16 digits and the 19 both pass the Luhn check (recomputed); nothing follows the separator.
        var result = _detector.Scan("Carta 4000 0012 3456 7899 000 ");

        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.CreditCard &&
                m.OriginalValue == "4000 0012 3456 7899 000");
    }

    [Theory]
    [InlineData("Carta 4000 0012 3456 7899 000.rossi@gmail.com", "4000 0012 3456 7899", "000.rossi@gmail.com")]
    [InlineData("Carta 4190 6212 9269 7563 457.rossi@gmail.com", "4190 6212 9269 7563", "457.rossi@gmail.com")]
    public void Scan_ACardWhoseFifthGroupRunsIntoAnEmail_IsTakenForItsFourGroups(string text, string card, string email)
    {
        // The 19 digits pass the Luhn check, and the 16 pass it in the first row only (recomputed). The 19 overlap the
        // email, which is scanned first: the candidate was rejected whole, and the card left in clear.
        var result = _detector.Scan(text);

        result.Matches.Should().HaveCount(2);
        result.Matches.Should().ContainSingle(m => m.Type == PiiType.CreditCard && m.OriginalValue == card);
        result.Matches.Should().ContainSingle(m => m.Type == PiiType.Email && m.OriginalValue == email);
    }

    [Theory]
    [InlineData("4111111111111111123")]
    [InlineData("8000 0000 0000 0003 123")]
    public void Scan_NineteenDigitsThatFailTheCheck_AreNotACardUnlessTheirFourGroupsAre(string number)
    {
        // Both fail the Luhn check, and in both the first 16 digits pass it (recomputed). Only digits in groups are
        // checked again on their first four, and those must start like a card too: 8 is no network's.
        var result = _detector.Scan($"Ordine {number} spedito");

        result.Matches.Should().NotContain(m => m.Type == PiiType.CreditCard);
    }

    [Fact]
    public void ScanAndRedact_AfterARejectedCandidate_TheSearchStartsAgainRightAfterItsStart()
    {
        // "1234 4111 1111 1111" is the first candidate and fails (first digit 1); the card starts inside it.
        var redacted = _detector.ScanAndRedact("rif 1234 4111 1111 1111 1111");

        redacted.Should().Be("rif 1234 [REDACTED_CREDIT_CARD]");
    }

    [Theory]
    [InlineData("Tel 005 9102786 4111-1111-1111-1111 y", "005 9102786")]
    [InlineData("Tel 0039 0612345 4111-1111-1111-1111 y", "0039 0612345")]
    public void Scan_APhoneWhoseLongestReadingRunsIntoACard_IsTakenForAShorterOne(string text, string phone)
    {
        // Read as international, the phone takes the first group of the card, which is scanned first; read as a
        // landline, it ends before it. The longest reading was rejected, and the phone left in clear.
        var result = _detector.Scan(text);

        result.Matches.Should().HaveCount(2);
        result.Matches.Should().ContainSingle(m => m.Type == PiiType.Phone && m.OriginalValue == phone);
        result.Matches.Should().ContainSingle(m => m.Type == PiiType.CreditCard &&
            m.OriginalValue == "4111-1111-1111-1111");
    }

    [Fact]
    public void Scan_ACandidateWithNoShorterReadingBeforeATakenValue_IsStillRejected()
    {
        // Read as international, «+39 3472» takes the first two groups of the card, and no reading ends before it: the
        // candidate is still rejected, and nothing before the card is taken.
        var result = _detector.Scan("Tel +39 3472 4111-1111-1111-1111 y");

        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.CreditCard &&
                m.OriginalValue == "4111-1111-1111-1111");
    }

    [Fact]
    public void Scan_APhoneInsideAnEmailBeforeACard_IsNotTakenAgain()
    {
        // The mobile in the local part runs into nothing but the email: tried again up to the card, it is still inside
        // the email, and stays there.
        var result = _detector.Scan("Scrivi a rossi.3471234567@x.it o paga con 4111-1111-1111-1111");

        result.Matches.Should().HaveCount(2);
        result.Matches.Should().ContainSingle(m => m.Type == PiiType.Email &&
            m.OriginalValue == "rossi.3471234567@x.it");
        result.Matches.Should().ContainSingle(m => m.Type == PiiType.CreditCard &&
            m.OriginalValue == "4111-1111-1111-1111");
    }

    [Fact]
    public void Scan_AnIbanWhoseLastGroupIsTheStartOfAnEmail_IsTakenUpToTheEmail()
    {
        // The IBAN passes its check, and its last group is the local part of the email, which is scanned first. What
        // is left before the email is no IBAN of its own: checked again, it would be rejected and left in clear.
        var result = _detector.Scan("Conto IT60 X054 2811 1010 0000 0123 456@x.it ok");

        result.Matches.Should().HaveCount(2);
        result.Matches.Should().ContainSingle(m => m.Type == PiiType.Iban &&
            m.OriginalValue == "IT60 X054 2811 1010 0000 0123");
        result.Matches.Should().ContainSingle(m => m.Type == PiiType.Email && m.OriginalValue == "456@x.it");
    }

    [Theory]
    [InlineData("Nato il 03.04.1985\n0331 206631", "04.1985\n0331 206631")]
    [InlineData("Km 350 0721 859 397", "350 0721 859 397")]
    [InlineData("cap 00184\n0039 081 7633823", "00184\n0039 081 7633823")]
    public void Scan_APhoneReadingThatEndsInsideALongerOne_RunsToItsEnd(string text, string phone)
    {
        // A reading that starts before the phone takes its first groups («04.1985\n0331», «350 0721 859», «00184\n0039
        // 081»), and nothing reads the rest: the rest was left in clear, where main-dev redacted the phone whole. The
        // date, the distance and the postcode go into the placeholder with it.
        var result = _detector.Scan(text);

        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.Phone && m.OriginalValue == phone);
    }

    [Theory]
    [InlineData("Carta 4526 0181 5908 3012 363 0039 055 1234567", "4526 0181 5908 3012", "363 0039 055 1234567")]
    [InlineData("Carta 4000 0012 3456 7899 000 0039 347 1234567", "4000 0012 3456 7899", "000 0039 347 1234567")]
    public void Scan_TheThreeDigitsACardLeavesBeforeAPhone_AreTakenWithIt(string text, string card, string phone)
    {
        // The 19 digits and the first 16 pass the Luhn check (recomputed), and a digit follows the three after a
        // space: the card is the four groups. The three start a reading that takes the prefix of the phone and the
        // group after it, and the rest of the phone was left in clear.
        var result = _detector.Scan(text);

        result.Matches.Should().HaveCount(2);
        result.Matches.Should().ContainSingle(m => m.Type == PiiType.CreditCard && m.OriginalValue == card);
        result.Matches.Should().ContainSingle(m => m.Type == PiiType.Phone && m.OriginalValue == phone);
    }

    [Theory]
    [InlineData("Ordine 4779 1210 8582 8178 095 1234567", "4779 1210 8582 8178 095", "1234567")]
    [InlineData("Pratica 4205 5526 6786 9819\t051 5861772", "4205 5526 6786 9819\t051", "5861772")]
    [InlineData("Rif 6303 6426 2129 9722 081-7654321", "6303 6426 2129 9722 081", "7654321")]
    [InlineData("Cliente 8509 5127 3042 9931 06 87370272 ok", "5127 3042 9931 06", "87370272")]
    [InlineData("Cliente 7080 6929 5993 3262\n081 3328705 ok", "6929 5993 3262\n081", "3328705")]
    public void Scan_APhoneWhoseAreaCodeEndsACard_IsTakenForTheRest(string text, string card, string rest)
    {
        // The first 16 digits fail the Luhn check (recomputed). In the first three rows the 19 with the area code pass
        // it; in the last two the search starts again inside the 16, and the four groups from the second end with the
        // area code and pass it. The phone starts in the last group of the card and was rejected whole: the number
        // after the area code was left in clear, where main-dev redacted the phone.
        var result = _detector.Scan(text);

        result.Matches.Should().HaveCount(2);
        result.Matches.Should().ContainSingle(m => m.Type == PiiType.CreditCard && m.OriginalValue == card);
        result.Matches.Should().ContainSingle(m => m.Type == PiiType.Phone && m.OriginalValue == rest);
    }

    [Fact]
    public void Scan_APhoneWrittenRightAfterACard_IsTakenWholeWhenAReadingFromTheCardEndsInsideIt()
    {
        // «095 347 123» starts in the last group of the card and ends inside the mobile written after it: the mobile is
        // a reading of its own, and is taken whole, not from where that reading ends.
        var result = _detector.Scan("Ordine 4779 1210 8582 8178 095 347 123 4567");

        result.Matches.Should().HaveCount(2);
        result.Matches.Should().ContainSingle(m => m.Type == PiiType.CreditCard &&
            m.OriginalValue == "4779 1210 8582 8178 095");
        result.Matches.Should().ContainSingle(m => m.Type == PiiType.Phone && m.OriginalValue == "347 123 4567");
    }

    [Fact]
    public void Scan_TheRestOfAPhoneThatRunsIntoAnotherTakenValue_IsNotTaken()
    {
        // «095 1234 4111» starts in the last group of the first card and runs into the second: its rest, «1234 4111»,
        // overlaps the second card, and nothing is taken between the two.
        var result = _detector.Scan("Ordine 4779 1210 8582 8178 095 1234 4111-1111-1111-1111 y");

        result.Matches.Should().HaveCount(2);
        result.Matches.Should().ContainSingle(m => m.Type == PiiType.CreditCard &&
            m.OriginalValue == "4779 1210 8582 8178 095");
        result.Matches.Should().ContainSingle(m => m.Type == PiiType.CreditCard &&
            m.OriginalValue == "4111-1111-1111-1111");
    }

    [Fact]
    public void Scan_TheRestOfACardThatFailsItsCheckAfterAnIban_IsNotTaken()
    {
        // «3201 4000 1234 5678» starts in the last group of the IBAN and fails the Luhn check (recomputed): the twelve
        // digits after the IBAN are no card. Only a phone is taken for the rest of a candidate.
        var result = _detector.Scan("Bonifico AT61 1904 3002 3457 3201 4000 1234 5678");

        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.Iban &&
                m.OriginalValue == "AT61 1904 3002 3457 3201");
    }

    [Fact]
    public void Scan_AReadingThatStartsInsideAPhoneAndRunsIntoATakenValue_DoesNotGrowIt()
    {
        // «0721 859 4111» starts inside «350 0721 859» and runs into the card, and no reading of it ends before the
        // card: the phone keeps its end.
        var result = _detector.Scan("Km 350 0721 859 4111-1111-1111-1111 y");

        result.Matches.Should().HaveCount(2);
        result.Matches.Should().ContainSingle(m => m.Type == PiiType.Phone && m.OriginalValue == "350 0721 859");
        result.Matches.Should().ContainSingle(m => m.Type == PiiType.CreditCard &&
            m.OriginalValue == "4111-1111-1111-1111");
    }

    [Fact]
    public void Scan_AReadingThatStartsInsideAJoinedOne_IsJoinedToo()
    {
        // Two phones, one after the other: «077 0040 0978» starts in the last group of the first, and the second,
        // «0040 0978 9153», starts inside that reading. The match runs to the end of each reading that starts inside it
        // as it grows; stopping at the first one joined left «9153» in clear, where main-dev redacted both phones.
        var result = _detector.Scan("Fax 010 123 077 0040 0978 9153");

        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.Phone &&
                m.OriginalValue == "010 123 077 0040 0978 9153");
    }

    #endregion

    #region #5471 — phone numbers

    [Theory]
    [InlineData("347 1234567")]
    [InlineData("3471234567")]
    [InlineData("347.1234567")]
    [InlineData("347-1234567")]
    [InlineData("347 123 4567")]
    [InlineData("347 1234 567")]
    public void Scan_AnItalianMobileWithoutPrefix_IsRedacted(string number)
    {
        var result = _detector.Scan($"Chiamami al {number} stasera");

        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.Phone && m.OriginalValue == number);
    }

    [Theory]
    [InlineData("300 400 500")]
    [InlineData("300\n450\n1000")]
    [InlineData("350.000.000")]
    public void Scan_TheNumbersOfARulesTable_AreNotPhones(string row)
    {
        var result = _detector.Scan($"Punti: {row}");

        result.ContainsPii.Should().BeFalse();
    }

    [Theory]
    [InlineData("0039 347 1234567")]
    [InlineData("0039 06 1234 5678")]
    public void Scan_ANumberWithThe00Prefix_IsRedactedWhole(string number)
    {
        var result = _detector.Scan($"Tel {number} grazie");

        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.Phone && m.OriginalValue == number);
    }

    [Theory]
    [InlineData("06.6789.1234")]
    [InlineData("02.1234.5678")]
    public void Scan_ALandlineWithDots_IsRedacted(string number)
    {
        var result = _detector.Scan($"Ufficio {number} orari");

        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.Phone && m.OriginalValue == number);
    }

    [Theory]
    [InlineData("ISBN 0306406152")]
    [InlineData("ISBN-10: 0306406152")]
    [InlineData("ISBN 10: 0306406152")]
    [InlineData("ISBN\t0306406152")]
    [InlineData("isbn 0306406152")]
    [InlineData("ISBN:  0306406152")]
    public void Scan_AnIsbn10_IsNotAPhone(string text)
    {
        var result = _detector.Scan($"Regolamento, {text}, seconda edizione");

        result.ContainsPii.Should().BeFalse();
    }

    [Theory]
    [InlineData("ISBN-13: 978-0306406157")]
    [InlineData("ISBN 13: 978-0306406157")]
    [InlineData("ISBN-13: 978-3161484100")]
    [InlineData("ISBN 978 0306406157")]
    public void Scan_AnIsbn13AfterItsLabel_IsNotAPhone(string text)
    {
        // After 978- the ten digits can have the shape of a landline (group 0) or of a mobile (group 3), and the label
        // is not right before them, which a space can separate too. Both ISBN-13s are valid (recomputed).
        var result = _detector.Scan($"Regolamento, {text}, seconda edizione");

        result.ContainsPii.Should().BeFalse();
    }

    [Fact]
    public void Scan_TheSameDigitsWithoutAnIsbnLabel_AreAPhone()
    {
        // 030 is Brescia's area code: without the label, 0306406152 is a landline, and it stays redacted.
        var result = _detector.Scan("Tel. 0306406152 dopo le 18");

        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.Phone && m.OriginalValue == "0306406152");
    }

    [Theory]
    [InlineData("Ordine 34712345678 ok")]
    [InlineData("Codice 13471234567 ok")]
    [InlineData("Barcode 712345678903 ok")]
    public void Scan_DigitsGluedToAMobileOrAVatNumber_MakeNeither(string text)
    {
        // Each run fails the VAT check digit too: what keeps a mobile or a VAT number out of it is the word boundary.
        var result = _detector.Scan(text);

        result.ContainsPii.Should().BeFalse();
    }

    [Fact]
    public void Scan_ACandidateThatRunsIntoATakenMatch_IsNotTaken()
    {
        // «06 4000 0012» has the shape of a landline and starts before the card: it overlaps the card all the same.
        var result = _detector.Scan("Rif. 06 4000 0012 3456 7899 ok");

        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.CreditCard &&
                m.OriginalValue == "4000 0012 3456 7899");
    }

    [Fact]
    public void Scan_AValueRightAgainstTheEndOfAnother_IsFoundToo()
    {
        // Spans are half-open: a phone that starts where an email ends does not overlap it.
        var result = _detector.Scan("Scrivi a mario@test.com+39 347 1234567 grazie");

        result.Matches.Select(m => (m.Type, m.OriginalValue)).Should().Equal(
            (PiiType.Email, "mario@test.com"), (PiiType.Phone, "+39 347 1234567"));
    }

    [Theory]
    [InlineData("IBAN IT60 X054 2811 1010 0000 0123 456\n0612 345678", PiiType.Iban, "0612 345678")]
    [InlineData("IBAN IT60 X054 2811 1010 0000 0123 456 333 1234567", PiiType.Iban, "333 1234567")]
    [InlineData("carta 4000 0012 3456 7899\n0612 345678", PiiType.CreditCard, "0612 345678")]
    public void Scan_APhoneRightAfterAnIbanOrACard_IsFound(string text, PiiType first, string phone)
    {
        // A «00…» group inside the IBAN or the card starts a phone candidate that runs into the next number; it
        // overlaps the IBAN or the card, and the scan must go on to find the phone written after it.
        var result = _detector.Scan(text);

        result.Matches.Select(m => m.Type).Should().Equal(first, PiiType.Phone);
        result.Matches[1].OriginalValue.Should().Be(phone);
    }

    #endregion

    #region #5471 — Italian VAT numbers

    [Theory]
    [InlineData("P.IVA 12345678903 srl", "12345678903")]
    [InlineData("Fattura a IT12345678903 entro", "IT12345678903")]
    [InlineData("p.iva it12345678903 ok", "it12345678903")]
    [InlineData("partita iva 01234567897 ok", "01234567897")]
    public void Scan_AnItalianVatNumber_IsRedacted(string text, string vat)
    {
        // The fourth starts with 0, the shape of a landline too: the VAT number is scanned first.
        var result = _detector.Scan(text);

        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.VatNumber && m.OriginalValue == vat);
    }

    [Fact]
    public void Scan_AVatNumberWithTheWrongCheckDigit_IsNotRedacted()
    {
        // 12345678903 is valid; with 4 as the check digit it is not.
        var result = _detector.Scan("P.IVA 12345678904 srl");

        result.ContainsPii.Should().BeFalse();
    }

    [Theory]
    [InlineData("١٢٣٤٥٦٧٨٩٠٣", true)]
    [InlineData("١٢٣٤٥٦٧٨٩٠٤", false)]
    public void Scan_AVatNumberInArabicIndicDigits_IsCheckedLikeAnyOther(string vat, bool valid)
    {
        // 12345678903 is valid, 12345678904 is not, whatever the script of their digits.
        var result = _detector.Scan($"P.IVA {vat} srl");

        result.ContainsPii.Should().Be(valid);
    }

    #endregion

    #region #5471 — IBAN

    [Fact]
    public void Scan_ACompactIban_IsRedacted()
    {
        var result = _detector.Scan("IBAN IT60X0542811101000000123456 intestato");

        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.Iban &&
                m.OriginalValue == "IT60X0542811101000000123456");
    }

    [Fact]
    public void Scan_ASpacedIban_IsOneMatch_NotTheCardInsideIt()
    {
        // The middle of this IBAN, 4111 1111 1111 1111, is a valid card number: the IBAN must win.
        const string iban = "IT42 X054 4111 1111 1111 1111 456";

        var result = _detector.Scan($"Bonifico su {iban} entro venerdì");

        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.Iban && m.OriginalValue == iban);
    }

    [Theory]
    [InlineData("IT60X0542811101000000123456", " GRAZIE")]
    [InlineData("BE68 5390 0754 7034", " CIAO")]
    [InlineData("DE89 3704 0044 0532 0130 00", " DANKE SCHON")]
    public void ScanAndRedact_AnIbanFollowedByAnUppercaseWord_KeepsTheWord(string iban, string word)
    {
        var redacted = _detector.ScanAndRedact($"IBAN {iban}{word}");

        redacted.Should().Be($"IBAN [REDACTED_IBAN]{word}");
    }

    [Fact]
    public void ScanAndRedact_ALowercaseIban_IsRedacted_AndTheNextWordKept()
    {
        var redacted = _detector.ScanAndRedact("iban it60x0542811101000000123456 grazie mille");

        redacted.Should().Be("iban [REDACTED_IBAN] grazie mille");
    }

    [Theory]
    [InlineData("IBAN IT60 X054 2811 1010 0000 0123 456 4000 5678 9012 3458",
        PiiType.CreditCard, "4000 5678 9012 3458")]
    [InlineData("IBAN IT60 X054 2811 1010 0000 0123 456 giorgia@gmail.com", PiiType.Email, "giorgia@gmail.com")]
    public void Scan_TheValueAfterAnIban_IsNotSwallowedByIt(string text, PiiType next, string value)
    {
        // «IT60 … 456 4000» passes the mod 97 by chance (recomputed): only the length of an Italian IBAN, 27, tells
        // where it ends. Swallowing the next group would leave the rest of the card, or the whole IBAN, in clear.
        var result = _detector.Scan(text);

        result.Matches.Should().HaveCount(2);
        result.Matches.Should().ContainSingle(m => m.Type == PiiType.Iban)
            .Which.OriginalValue.Should().Be("IT60 X054 2811 1010 0000 0123 456");
        result.Matches.Should().ContainSingle(m => m.Type == next)
            .Which.OriginalValue.Should().Be(value);
    }

    [Fact]
    public void Scan_TwoIbansInARow_AreBothFound()
    {
        // The first candidate holds both; after the first IBAN the scan goes on from where it ends.
        var result = _detector.Scan("Conti BE68 5390 0754 7034 BE68 5390 0754 7034 fine");

        result.Matches.Should().HaveCount(2).And.OnlyContain(m =>
            m.Type == PiiType.Iban && m.OriginalValue == "BE68 5390 0754 7034");
    }

    [Theory]
    [InlineData("AC86X0542811101000000123456")]
    [InlineData("IT90X054281110100000012345")]
    [InlineData("IT60X05428111010000001234567")]
    [InlineData("GF0630006000011234567890189")]
    public void Scan_AnIbanShapeOfTheWrongCountryOrLength_IsNotRedacted(string candidate)
    {
        // The first two pass the mod 97 (recomputed): AC uses no IBAN, and an Italian IBAN has 27 characters, not 26.
        // The third is a valid Italian IBAN with one more digit glued to it. The fourth passes the mod 97, but French
        // Guiana uses the IBANs of France, which start with FR.
        var result = _detector.Scan($"Codice {candidate} fine");

        result.ContainsPii.Should().BeFalse();
    }

    [Theory]
    [InlineData("IT2910542811101000000123456")]
    [InlineData("DE81RECHNUNG2024010100")]
    public void Scan_AnIbanShapeWhoseAccountDoesNotFitTheFormatOfItsCountry_IsNotRedacted(string candidate)
    {
        // Both pass the mod 97 (recomputed) and have the length of their country, but the Italian account number
        // starts with a letter, the CIN, and the German one is all digits.
        var result = _detector.Scan($"Codice {candidate} fine");

        result.ContainsPii.Should().BeFalse();
    }

    [Theory]
    [InlineData("Make a AC15 saving throw against poison until the end of the round.")]
    [InlineData("Make a DC21 tournament rules apply here, then draw.")]
    [InlineData("Vedi IT38 REGOLAMENTO a pagina due")]
    public void Scan_TwoLettersAndTwoDigitsBeforeOrdinaryWords_AreNotAnIban(string text)
    {
        // AC and DC use no IBAN. «IT38REGOLAMENTO» passes the mod 97 (recomputed), but an Italian IBAN has 27
        // characters, and the words after it end at 25.
        var result = _detector.Scan(text);

        result.ContainsPii.Should().BeFalse();
    }

    [Fact]
    public void Scan_AnIbanAfterAVatNumberAndTwoWords_IsFound()
    {
        // Up to «IT50» the text has the 27 characters of an Italian IBAN and passes the mod 97 (recomputed). The format
        // of the account number rules it out: it starts with a letter, the CIN, and «CO» falls in the branch code
        // (CAB), which wants digits. Without the format the run would be taken with the IBAN, and the VAT number too.
        var result = _detector.Scan("P.IVA IT92178771983 codice IBAN IT50 X361 3749 2944 4681 6268 466");

        result.Matches.Select(m => (m.Type, m.OriginalValue)).Should().BeEquivalentTo(new[]
        {
            (PiiType.VatNumber, "IT92178771983"),
            (PiiType.Iban, "IT50 X361 3749 2944 4681 6268 466"),
        });
    }

    [Theory]
    [InlineData(
        "Pratica LU22 345 conto IBAN IT50 X361 3749 2944 4681 6268 466",
        "LU22", "IT50 X361 3749 2944 4681 6268 466")]
    [InlineData(
        "Pratica LU47 345 la sua IBAN IT50 X361 3749 2944 4681 6268 466",
        "LU47", "IT50 X361 3749 2944 4681 6268 466")]
    [InlineData(
        "Vedi RO95 SALA riunioni IT60 X054 2811 1010 0000 0123 456 grazie",
        "RO95", "IT60 X054 2811 1010 0000 0123 456")]
    [InlineData(
        "Vedi RO29 NOTA IBAN IT60 X054 2811 1010 0000 0123 456 grazie",
        "RO29", "IT60 X054 2811 1010 0000 0123 456")]
    [InlineData(
        "Pratica LU22 345 conto IBAN\u00A0IT50 X361 3749 2944 4681 6268 466",
        "LU22", "IT50 X361 3749 2944 4681 6268 466")]
    [InlineData(
        "Bonifico su BJ66 BJ06 1010 0100 1443 9000 0769 0046 euro",
        "BJ66", "BJ06 1010 0100 1443 9000 0769 0046")]
    [InlineData(
        "IBAN IT93 X054 2811 1010 GR71 1234 567 LU76 1234 ABCD EFGH 5678 fine",
        "IT93", "LU76 1234 ABCD EFGH 5678")]
    [InlineData(
        "Conto LU48 123 LC08 ABCD BE16 5 391 1754 7134 1234 5678 fine",
        "LU48", "LC08 ABCD BE16 5 391 1754 7134 1234 5678")]
    public void Scan_AnIbanThatStartsInsideARunAndEndsPastIt_IsTakenWithTheRun(string text, string code, string iban)
    {
        // Up to a word of the second IBAN, the code and the words before it have the length of an IBAN of their
        // country, fit its format and pass the mod 97 (recomputed). Which of the two is real cannot be told, and either
        // one alone leaves the other in clear: the run is taken from the code to the end of the IBAN. In the first five
        // rows the account of LU or RO takes letters, so the format cannot rule out the words (in the fourth they are
        // even in groups of four, in the fifth a no-break space comes before the IBAN). In the sixth the second group
        // of an IBAN of Benin is always BJ and two digits, and about once in 97 the four digits after the IBAN make it
        // start a second one, as «0046» does here. In the seventh an Italian IBAN ends with the start of a Greek one,
        // which ends with the start of one of LU. In the last an IBAN of LU ends with the start of one of St Lucia,
        // and a Belgian IBAN starts and ends inside that one: the run goes to the end of the longer.
        var result = _detector.Scan(text);

        var start = text.IndexOf(code, StringComparison.Ordinal);
        var run = text[start..(text.IndexOf(iban, StringComparison.Ordinal) + iban.Length)];
        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.Iban && m.OriginalValue == run);
    }

    [Theory]
    [InlineData(
        "Conto BF42 BF08 4010 1300 4635 7400 0390 0046@x.org", "BF42 BF08 4010 1300 4635 7400 0390",
        PiiType.Email, "0046@x.org")]
    [InlineData(
        "IBAN IT86 X054 2811 1010 GR65 1234 567 RSSMRA85T10A562S", "IT86 X054 2811 1010 GR65 1234 567",
        PiiType.ItalianFiscalCode, "RSSMRA85T10A562S")]
    [InlineData(
        "Rif LU83 123 GT35 NO28 12345 678901 ab12 34567@x.org", "LU83 123 GT35 NO28 12345 678901",
        PiiType.Email, "34567@x.org")]
    public void Scan_AnInnerIbanThatRunsIntoATakenValue_DoesNotGrowTheRun(
        string text, string iban, PiiType other, string value)
    {
        // An IBAN starts at a word of each (BF08 … 0046, GR65 … A562S, GT35 … 34567), and runs into an email or a
        // fiscal code, which are scanned first: the run would overlap them, so it does not grow to that IBAN, and both
        // are redacted. In the last row a Norwegian IBAN starts after it and ends before the email: the run still grows
        // to that one, so no digit of it is left in clear.
        var result = _detector.Scan(text);

        result.Matches.Select(m => (m.Type, m.OriginalValue)).Should().BeEquivalentTo(new[]
        {
            (PiiType.Iban, iban),
            (other, value),
        });
    }

    [Theory]
    [InlineData("Ordine MT34 ABCD 12345 ABC NO9386011117947 fine", "MT34 ABCD 12345 ABC NO9386011117947")]
    [InlineData("Ordine MT87 ABCD 12345 NO9386011117947 XYZ fine", "MT87 ABCD 12345 NO9386011117947 XYZ")]
    public void Scan_ARunWithAnIbanThatEndsWithinIt_IsTakenWhole(string text, string iban)
    {
        // Both are IBANs of Malta (recomputed) with a Norwegian one inside: in the first it ends where the Maltese one
        // ends, in the second before. Each may be the code and the words in front of the Norwegian IBAN, or an IBAN of
        // Malta: taking it whole leaves nothing in clear either way.
        var result = _detector.Scan(text);

        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.Iban && m.OriginalValue == iban);
    }

    [Theory]
    [InlineData("IT60 X 05428 11101 000000123456")]
    [InlineData("IT60 X0542811101000000123456")]
    [InlineData("FR76 30006 00001 12345678901 89")]
    [InlineData("GB29 NWBK 601613 31926819")]
    public void Scan_AnIbanWrittenByTheFieldsOfItsAccount_IsOneIban(string iban)
    {
        // Besides compact and in groups of four, an IBAN is written with the fields of its account apart: CIN, ABI, CAB
        // and account in Italy, bank, branch, account and key in France, bank, sort code and account in the UK.
        var result = _detector.Scan($"IBAN {iban} grazie");

        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.Iban && m.OriginalValue == iban);
    }

    [Theory]
    [InlineData("MA64011519000001205000534921")]
    [InlineData("SN08 SN01 0015 2000 0485 0000 3035")]
    [InlineData("CI93 CI00 8011 1301 1342 9120 0589")]
    [InlineData("DZ580002100001113000000570")]
    [InlineData("AO06004400006729503010102")]
    [InlineData("IR062960000000100324200001")]
    public void Scan_AnIbanOfACountryOutsideTheSwiftRegistry_IsRedacted(string iban)
    {
        // Morocco, Senegal, Côte d'Ivoire, Algeria, Angola and Iran use the IBAN without being in the registry.
        var result = _detector.Scan($"IBAN {iban} grazie");

        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.Iban && m.OriginalValue == iban);
    }

    [Fact]
    public void Scan_AnIbanOfEachCountry_IsRedactedCompactAndInGroupsOfFour()
    {
        // Two samples per country, built from a copy of the table, with a letter in one and a digit in the other where
        // either goes: they catch an entry of the detector's table that is missing, or that is shorter, longer or
        // narrower than this copy at any position. Both copies come from the same source, so neither catches an error
        // of the source.
        var failures = new List<string>();
        var samples = IbanFormats().SelectMany(format => new[] { (format, Phase: 0), (format, Phase: 1) });
        foreach (var ((country, kinds), phase) in samples)
        {
            var compact = WithCheckDigits(country, SampleOf(kinds, phase));
            var inGroups = string.Join(' ', compact.Chunk(4).Select(group => new string(group)));
            foreach (var iban in new[] { compact, inGroups })
            {
                var result = _detector.Scan($"IBAN {iban} grazie");
                if (result.Matches.Count != 1 || result.Matches[0].Type != PiiType.Iban
                    || result.Matches[0].OriginalValue != iban)
                {
                    failures.Add(iban);
                }
            }
        }

        failures.Should().BeEmpty();
    }

    [Fact]
    public void Scan_AnIbanWithACharacterOfTheWrongKind_IsNotAnIban()
    {
        // For each country and each position that must be a digit or a letter, the sample with the other kind there,
        // and the check digits recomputed so that it passes the mod 97: only the format rejects it. An entry of the
        // detector's table that allows more than this copy (a letter where only digits go) lets one through.
        var failures = new List<string>();
        foreach (var (country, kinds) in IbanFormats())
        {
            var sample = SampleOf(kinds, phase: 0);
            for (var i = 0; i < kinds.Length; i++)
            {
                if (kinds[i] == 'c')
                    continue;

                var wrong = string.Concat(sample[..i], kinds[i] == 'n' ? "X" : "7", sample[(i + 1)..]);
                var iban = WithCheckDigits(country, wrong);
                if (_detector.Scan($"Codice {iban} fine").Matches.Any(m => m.Type == PiiType.Iban))
                    failures.Add(iban);
            }
        }

        failures.Should().BeEmpty();
    }

    [Theory]
    [InlineData('\u00A0')]
    [InlineData('\u202F')]
    [InlineData('\u2009')]
    [InlineData('\u2007')]
    public void Scan_AnIbanGroupedWithOtherSpaces_IsOneIban(char separator)
    {
        // A web page or a typeset text groups an IBAN with other space characters (no-break, narrow no-break, thin,
        // figure space): the bank and branch codes must not be left out. The word after it is joined the same way, so
        // the IBAN must end at such a space too.
        var iban = string.Join(separator, "IT60", "X054", "2811", "1010", "0000", "0123", "456");

        var result = _detector.Scan($"IBAN {iban}{separator}grazie");

        result.Matches.Should().ContainSingle()
            .Which.Should().Match<PiiMatch>(m => m.Type == PiiType.Iban && m.OriginalValue == iban);
    }

    // The formats of the detector's table, copied: country and BBAN format, in the notation of the SWIFT registry.
    private static readonly string[] s_ibanFormatOfEachCountry =
    [
        "AD 4!n4!n12!c",
        "AE 3!n16!n",
        "AL 8!n16!c",
        "AO 21!n",
        "AT 5!n11!n",
        "AZ 4!a20!c",
        "BA 3!n3!n8!n2!n",
        "BE 3!n7!n2!n",
        "BF 2!c22!n",
        "BG 4!a4!n2!n8!c",
        "BH 4!a14!c",
        "BI 5!n5!n11!n2!n",
        "BJ 2!c22!n",
        "BR 8!c5!n10!n1!c1!c",
        "BY 4!c4!n16!c",
        "CF 23!n",
        "CG 23!n",
        "CH 5!n12!c",
        "CI 2!a22!n",
        "CM 23!n",
        "CR 4!n14!n",
        "CV 21!n",
        "CY 3!n5!n16!c",
        "CZ 4!n6!n10!n",
        "DE 8!n10!n",
        "DJ 23!n",
        "DK 4!n9!n1!n",
        "DO 4!c20!n",
        "DZ 22!n",
        "EE 2!n2!n11!n1!n",
        "EG 4!n4!n17!n",
        "ES 4!n4!n1!n1!n10!n",
        "FI 3!n11!n",
        "FK 2!a12!n",
        "FO 4!n9!n1!n",
        "FR 5!n5!n11!c2!n",
        "GA 23!n",
        "GB 4!a6!n8!n",
        "GE 2!a16!n",
        "GI 4!a15!c",
        "GL 4!n9!n1!n",
        "GQ 23!n",
        "GR 3!n4!n16!c",
        "GT 4!c20!c",
        "GW 2!c19!n",
        "HN 4!a20!n",
        "HR 7!n10!n",
        "HU 3!n4!n1!n15!n1!n",
        "IE 4!a6!n8!n",
        "IL 3!n3!n13!n",
        "IQ 4!a3!n12!n",
        "IR 22!n",
        "IS 4!n2!n6!n10!n",
        "IT 1!a5!n5!n12!c",
        "JO 4!a4!n18!c",
        "KM 23!n",
        "KW 4!a22!c",
        "KZ 3!n13!c",
        "LB 4!n20!c",
        "LC 4!a24!c",
        "LI 5!n12!c",
        "LT 5!n11!n",
        "LU 3!n13!c",
        "LV 4!a13!c",
        "LY 3!n3!n15!n",
        "MA 24!n",
        "MC 5!n5!n11!c2!n",
        "MD 2!c18!c",
        "ME 3!n13!n2!n",
        "MG 23!n",
        "MK 3!n10!c2!n",
        "ML 2!c22!n",
        "MN 4!n12!n",
        "MR 5!n5!n11!n2!n",
        "MT 4!a5!n18!c",
        "MU 4!a2!n2!n12!n3!n3!a",
        "MZ 21!n",
        "NE 2!a22!n",
        "NI 4!a20!n",
        "NL 4!a10!n",
        "NO 4!n6!n1!n",
        "OM 3!n16!c",
        "PK 4!a16!c",
        "PL 8!n16!n",
        "PS 4!a21!c",
        "PT 4!n4!n11!n2!n",
        "QA 4!a21!c",
        "RO 4!a16!c",
        "RS 3!n13!n2!n",
        "RU 9!n5!n15!c",
        "SA 2!n18!c",
        "SC 4!a2!n2!n16!n3!a",
        "SD 2!n12!n",
        "SE 3!n16!n1!n",
        "SI 5!n8!n2!n",
        "SK 4!n6!n10!n",
        "SM 1!a5!n5!n12!c",
        "SN 2!a22!n",
        "SO 4!n3!n12!n",
        "ST 4!n4!n11!n2!n",
        "SV 4!a20!n",
        "TD 23!n",
        "TG 2!a3!n5!n12!n2!n",
        "TL 3!n14!n2!n",
        "TN 2!n3!n13!n2!n",
        "TR 5!n1!n16!c",
        "UA 6!n19!c",
        "VA 3!n15!n",
        "VG 4!a16!n",
        "XK 4!n10!n2!n",
        "YE 4!a4!n18!c",
    ];

    // One field of a format: «12!c» is twelve letters or digits.
    private static readonly Regex s_bbanField =
        new(@"(?<count>\d+)!(?<kind>[nac])", RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(1));

    private static IEnumerable<(string Country, string Kinds)> IbanFormats() =>
        s_ibanFormatOfEachCountry.Select(line => (line[..2], string.Concat(
            s_bbanField.Matches(line[3..]).Select(m => new string(
                m.Groups["kind"].Value[0], int.Parse(m.Groups["count"].Value, CultureInfo.InvariantCulture))))));

    // A digit where the format wants a digit, a letter where it wants a letter, and both in turn where either goes:
    // with phase 0 a letter comes first, with phase 1 a digit.
    private static string SampleOf(string kinds, int phase) => string.Concat(kinds.Select((kind, i) => kind switch
    {
        'n' => (char)('0' + (i % 10)),
        'a' => (char)('A' + (i % 26)),
        _ => "A1B2C3D4E5F6G7H8J9K0"[(i + phase) % 20],
    }));

    // ISO 7064 mod 97-10, computed here on its own: the check digits that make country + BBAN an IBAN.
    private static string WithCheckDigits(string country, string bban)
    {
        var remainder = 0;
        foreach (var c in bban + country + "00")
        {
            remainder = char.IsAsciiDigit(c)
                ? ((remainder * 10) + (c - '0')) % 97
                : ((remainder * 100) + (c - 'A' + 10)) % 97;
        }

        return country + (98 - remainder).ToString("00", CultureInfo.InvariantCulture) + bban;
    }

    [Fact]
    public void Scan_AnIbanWithTheWrongCheckDigits_IsNotRedacted()
    {
        // IT60X0542811101000000123456 is valid; with 61 as check digits it is not.
        var result = _detector.Scan("IBAN IT61X0542811101000000123456 intestato");

        result.ContainsPii.Should().BeFalse();
    }

    #endregion

    #region #5471 — inventory and regex timeout

    // One input per PiiType, each matched as that type alone.
    private static readonly Dictionary<PiiType, string> s_oneSamplePerType = new()
    {
        [PiiType.Email] = "mario@test.com",
        [PiiType.Phone] = "+39 333 1234567",
        [PiiType.ItalianFiscalCode] = "RSSMRA85T10H501Z",
        [PiiType.CreditCard] = "4111 1111 1111 1111",
        [PiiType.Iban] = "IT60X0542811101000000123456",
        [PiiType.VatNumber] = "12345678903",
    };

    [Fact]
    public void EveryPiiType_HasAPlaceholderOfItsOwn()
    {
        s_oneSamplePerType.Keys.Should().BeEquivalentTo(Enum.GetValues<PiiType>(),
            "a new PiiType needs a sample here, and a placeholder in the detector");

        var placeholders = s_oneSamplePerType.ToDictionary(
            pair => pair.Key,
            pair =>
            {
                _detector.Scan($"<< {pair.Value} >>").Matches.Should().ContainSingle()
                    .Which.Type.Should().Be(pair.Key);
                var redacted = _detector.ScanAndRedact($"<< {pair.Value} >>");
                return redacted["<< ".Length..^" >>".Length];
            });

        placeholders.Values.Should().OnlyContain(p => p.Length > 0 && p.StartsWith('[') && p.EndsWith(']'));
        placeholders.Values.Should().OnlyHaveUniqueItems();
    }

    // #5471 R10: step 0 (#5511) measured the email pattern quadratic on runs without spaces. Before #5471 these
    // three inputs of 300k characters exceeded the 1000 ms regex timeout (measured in Release: each threw). With
    // bounded quantifiers the scan is linear: about 25 ms at that length, warm, in Release.
    [Theory]
    [InlineData("a.", "")]
    [InlineData("a-", "a@")]
    [InlineData("a.", "a@")]
    public void Scan_ALongRunWithoutSpaces_EndsWellWithinTheRegexTimeout(string unit, string prefix)
    {
        var text = prefix + string.Concat(Enumerable.Repeat(unit, 150_000));

        var scan = () => _detector.Scan(text);

        scan.Should().NotThrow().Which.ContainsPii.Should().BeFalse();
    }

    #endregion
}
