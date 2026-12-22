using Xunit;

namespace Api.Tests.TestHelpers;

/// <summary>
/// #5551 — runs alone the test classes that assert an absolute time budget, such as the time the user waits for the
/// matches of an answer (<c>InlineCitationMatcherCostTests</c>, 200 ms).
/// </summary>
/// <remarks>
/// <para>
/// The fastest of a few samples (<see cref="BestDuration"/>) leaves out a stalled sample and the cold start, not a
/// slowdown that lasts the whole measurement. The full unit suite runs the other classes in the same process, and they
/// compete for the CPU and the GC for minutes: the fastest of three samples of the matcher took 202.7 ms there against
/// its 200, with the code unchanged, where it takes about 30 ms in the same suite on a quieter machine. With
/// <c>DisableParallelization</c> xUnit runs the classes of this collection after the parallel ones, one at a time, so no
/// other test of the process runs while they measure.
/// </para>
/// <para>
/// Only for a budget that is a duration. A test that guards how the time grows (a binary search against a pass over
/// the matches, <c>PiiDetectorTests</c>) compares two sizes measured in turn instead, and a slowdown of the whole
/// process cancels out in their ratio: it does not need to wait for the rest of the suite.
/// </para>
/// </remarks>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TimingBudgetCollection
{
    public const string Name = "TimingBudget";
}
