using System.Globalization;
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
/// The tests of <see cref="PiiDetector"/> whose outcome depends on the wall clock: every pattern has a timeout of
/// 1,000 ms, and these scan texts long enough to be measured against it (#5471, #5551).
/// </summary>
/// <remarks>
/// They run in <see cref="TimingBudgetCollection"/>, alone (#5551). In one run of the full unit suite, with the other
/// classes in the same process, all of them threw <see cref="System.Text.RegularExpressions.RegexMatchTimeoutException"/>
/// within half a minute: the three runs without spaces, about 25 ms each when warm, and a scan of the 2.4 million
/// characters of the growth test, whose ratio had stayed under 4 in the run before, on the same build.
/// </remarks>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Collection(TimingBudgetCollection.Name)]
public sealed class PiiDetectorTimingTests
{
    private readonly PiiDetector _detector =
        new(Options.Create(new PiiDetectorOptions()), Mock.Of<ILogger<PiiDetector>>());

    private readonly ITestOutputHelper _output;

    public PiiDetectorTimingTests(ITestOutputHelper output) => _output = output;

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
}
