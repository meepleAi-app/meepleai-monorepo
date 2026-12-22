using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.TestHelpers;

/// <summary>
/// #4274 — the contract of <see cref="BestDuration"/>, on scripted durations: what one
/// sample measures besides the code (the cold start, a stalled runner) must not decide the
/// outcome, and code that is slow every time must still be reported.
/// </summary>
[Trait("Category", TestCategories.Unit)]
public sealed class BestDurationTests
{
    private static Func<TimeSpan> Scripted(params double[] milliseconds)
    {
        var calls = 0;
        return () => TimeSpan.FromMilliseconds(milliseconds[calls++]);
    }

    [Fact]
    public void Of_ColdFirstCall_IsNotMeasured()
    {
        var measure = Scripted(500, 3, 4, 3);

        BestDuration.Of(measure, samples: 3).Should().Be(TimeSpan.FromMilliseconds(3));
    }

    [Fact]
    public void Of_OneStalledSample_DoesNotDecide()
    {
        var measure = Scripted(20, 4, 90, 3, 250);

        BestDuration.Of(measure, samples: 4).Should().Be(TimeSpan.FromMilliseconds(3));
    }

    [Fact]
    public void Of_CodeThatIsSlowEveryTime_IsStillReported()
    {
        var measure = Scripted(60, 61, 60, 63);

        BestDuration.Of(measure, samples: 3).Should().Be(TimeSpan.FromMilliseconds(60));
    }

    [Fact]
    public void Of_RunsTheWarmUpAndThenExactlyTheSamplesAsked()
    {
        var calls = 0;

        BestDuration.Of(
            () =>
            {
                calls++;
                return TimeSpan.FromMilliseconds(1);
            },
            samples: 5);

        calls.Should().Be(6);
    }

    [Fact]
    public void Of_NoSamples_IsRefused()
    {
        var act = () => BestDuration.Of(() => TimeSpan.Zero, samples: 0);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    // #5551: the two measurements of a ratio.
    [Fact]
    public void OfEachInTurn_WarmsUpEachOnceAndThenAlternates()
    {
        var calls = new List<string>();

        BestDuration.OfEachInTurn(
            () =>
            {
                calls.Add("first");
                return TimeSpan.FromMilliseconds(1);
            },
            () =>
            {
                calls.Add("second");
                return TimeSpan.FromMilliseconds(4);
            },
            samples: 3);

        calls.Should().Equal("first", "second", "first", "second", "first", "second", "first", "second");
    }

    [Fact]
    public void OfEachInTurn_TheColdFirstCallsAreNotMeasured()
    {
        var first = Scripted(500, 3, 4, 3);
        var second = Scripted(900, 12, 13, 14);

        BestDuration.OfEachInTurn(first, second, samples: 3).Should().Be(
            (TimeSpan.FromMilliseconds(3), TimeSpan.FromMilliseconds(12)));
    }

    [Fact]
    public void OfEachInTurn_TakesTheFastestOfEachOnItsOwn()
    {
        // The fastest of the first and the fastest of the second come from different turns.
        var first = Scripted(20, 9, 4, 30);
        var second = Scripted(20, 15, 80, 16);

        BestDuration.OfEachInTurn(first, second, samples: 3).Should().Be(
            (TimeSpan.FromMilliseconds(4), TimeSpan.FromMilliseconds(15)));
    }

    [Fact]
    public void OfEachInTurn_NoSamples_IsRefused()
    {
        var act = () => BestDuration.OfEachInTurn(() => TimeSpan.Zero, () => TimeSpan.Zero, samples: 0);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }
}
