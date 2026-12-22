namespace Api.Tests.TestHelpers;

/// <summary>
/// The duration to assert on when a test guards how fast a piece of code is (#4274).
/// <para>
/// One sample does not measure the code alone: the first call of the process also pays the
/// cold start (JIT, static initialisation), and any call can be stretched by whatever else
/// the runner is doing — on the fast gate, the rest of the suite. A threshold on a single
/// sample therefore races the suite, and a wider margin only postpones the next red.
/// </para>
/// <para>
/// The fastest of several samples, after a call that is not measured, is a property of the
/// code: no scheduling stall can make it smaller, and code that became slow is slow on
/// every sample, so a real regression still fails.
/// </para>
/// </summary>
internal static class BestDuration
{
    /// <param name="measure">Runs the code once and returns how long it took.</param>
    /// <param name="samples">How many measured runs follow the warm-up.</param>
    public static TimeSpan Of(Func<TimeSpan> measure, int samples = 10)
    {
        ArgumentNullException.ThrowIfNull(measure);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(samples);

        measure();

        var best = TimeSpan.MaxValue;
        for (var i = 0; i < samples; i++)
        {
            var duration = measure();
            if (duration < best)
            {
                best = duration;
            }
        }

        return best;
    }

    /// <summary>
    /// The fastest of several samples of each of two measurements, taken in turn (#5551): one call of each that is not
    /// measured, then the first, the second, the first again, and so on.
    /// <para>
    /// For a ratio of the two. Taken one after the other, all the samples of one could fall in a burst of load and
    /// none of the other, and the ratio would measure the burst. In turn, a burst longer than a sample slows both.
    /// </para>
    /// </summary>
    /// <param name="first">Runs the first piece of code once and returns how long it took.</param>
    /// <param name="second">Runs the second piece of code once and returns how long it took.</param>
    /// <param name="samples">How many measured runs of each follow the warm-up.</param>
    public static (TimeSpan First, TimeSpan Second) OfEachInTurn(
        Func<TimeSpan> first, Func<TimeSpan> second, int samples = 10)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(samples);

        first();
        second();

        var bestFirst = TimeSpan.MaxValue;
        var bestSecond = TimeSpan.MaxValue;
        for (var i = 0; i < samples; i++)
        {
            var durationFirst = first();
            if (durationFirst < bestFirst)
            {
                bestFirst = durationFirst;
            }

            var durationSecond = second();
            if (durationSecond < bestSecond)
            {
                bestSecond = durationSecond;
            }
        }

        return (bestFirst, bestSecond);
    }
}
