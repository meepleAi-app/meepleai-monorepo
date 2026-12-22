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
/// Issue #5510: Tests email, phone, fiscal code, and credit card detection
/// with Italian-specific test cases.
/// <para>
/// #5471: a card-shaped number counts only if it passes the Luhn check and starts with a digit card networks use
/// (2-6); IBANs (country, length and mod 97) and Italian VAT numbers (check digit) are recognised; Italian mobiles
/// need no prefix, a prefix may be 00, landlines may use dots; a number right after an ISBN label is not a phone; the
/// email pattern has bounded quantifiers, so a long run without spaces no longer hits the regex timeout. A candidate
/// that overlaps a match already taken does not stop the scan. The numbers below were recomputed, not copied.
/// </para>
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
public class PiiDetectorTests
{
    private readonly PiiDetector _detector;
    private readonly PiiDetectorOptions _options;

    public PiiDetectorTests()
    {
        _options = new PiiDetectorOptions();
        _detector = CreateDetector(_options);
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

    private double FastestScanMs(string text) =>
        BestDuration.Of(() => _detector.Scan(text).ScanDuration).TotalMilliseconds;

    [Fact]
    public void Scan_ATextWithManyMatches_CostsTimeLinearInTheirNumber()
    {
        // #5471: every candidate is checked against what the earlier scans took. Each of these 11-digit runs is a VAT
        // number and has the shape of a landline, so every phone candidate overlaps a VAT number. A check that passes
        // over all the matches costs time quadratic in their number: from 1.6 to 2.4 s here in Release, against about
        // 50 ms with a binary search, and the budget sits between the two.
        var text = string.Concat(Enumerable.Repeat("01234567897 ", 25_000));

        var fastest = BestDuration.Of(() => _detector.Scan(text).ScanDuration, samples: 3);

        fastest.TotalMilliseconds.Should().BeLessThan(500, ScanBudgetReason);
    }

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

    [Fact]
    public void ScanAndRedact_AfterARejectedCandidate_TheSearchStartsAgainRightAfterItsStart()
    {
        // "1234 4111 1111 1111" is the first candidate and fails (first digit 1); the card starts inside it.
        var redacted = _detector.ScanAndRedact("rif 1234 4111 1111 1111 1111");

        redacted.Should().Be("rif 1234 [REDACTED_CREDIT_CARD]");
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
    public void Scan_AnIsbn10_IsNotAPhone(string text)
    {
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
        // The third starts with 0, the shape of a landline too: the VAT number is scanned first.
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
    public void Scan_AnIbanShapeOfTheWrongCountryOrLength_IsNotRedacted(string candidate)
    {
        // The first two pass the mod 97 (recomputed): AC is no country of the registry, and an Italian IBAN has 27
        // characters, not 26. The third is a valid Italian IBAN with one more digit glued to it.
        var result = _detector.Scan($"Codice {candidate} fine");

        result.ContainsPii.Should().BeFalse();
    }

    [Theory]
    [InlineData("Make a AC15 saving throw against poison until the end of the round.")]
    [InlineData("Make a DC21 tournament rules apply here, then draw.")]
    [InlineData("Vedi IT43 REGOLAMENTO a pagina due")]
    public void Scan_TwoLettersAndTwoDigitsBeforeOrdinaryWords_AreNotAnIban(string text)
    {
        // AC and DC are no IBAN country; IT43 passes the mod 97 on its own (recomputed), but an Italian IBAN has 27
        // characters.
        var result = _detector.Scan(text);

        result.ContainsPii.Should().BeFalse();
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
