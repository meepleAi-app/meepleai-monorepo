using Xunit;

namespace Api.Tests.TestHelpers;

/// <summary>
/// #5551 — runs alone the test classes that assert an absolute time budget, such as the time the user waits for the
/// matches of an answer (<c>InlineCitationMatcherCostTests</c>, 200 ms) or the timeout of a regex
/// (<c>PiiDetectorTimingTests</c>, 1,000 ms for each pattern).
/// </summary>
/// <remarks>
/// <para>
/// The fastest of a few samples (<see cref="BestDuration"/>) leaves out a stalled sample and the cold start, not a
/// slowdown that lasts the whole measurement. The full unit suite runs the other classes in the same process, and they
/// compete for the CPU and the GC for minutes: the fastest of three samples of the matcher took 202.7 ms there against
/// its 200, with the code unchanged, where other runs of the same suite measured 26 to 70 ms. With
/// <c>DisableParallelization</c> xUnit runs the classes of this collection after the parallel ones, one at a time, so no
/// other test of the process runs while they measure.
/// </para>
/// <para>
/// Only for a budget that is a duration. A test that guards how the time grows compares two sizes measured in turn
/// instead (<see cref="BestDuration.OfEachInTurn"/>), and a slowdown of the whole process cancels out in their ratio.
/// The one of <c>PiiDetectorTimingTests</c> is here all the same, for the other budget it meets: it scans 2.4 million
/// characters, and every pattern of the detector throws past 1,000 ms. In one run of the suite, with the rest of the
/// process, that scan threw.
/// </para>
/// </remarks>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TimingBudgetCollection
{
    public const string Name = "TimingBudget";
}
