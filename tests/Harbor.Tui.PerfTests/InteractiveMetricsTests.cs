namespace Harbor.Tui.PerfTests;

using TUnit.Assertions;
using TUnit.Assertions.Extensions;

/// <summary>
///     Report-only interactive TUI metrics. Every test prints
///     <c>[interactive-perf]</c> lines and asserts only deterministic counts
///     and positive controls; wall-clock, allocation and GC values are recorded
///     for docs/BENCHMARKS.md and never enforced as merge ceilings.
/// </summary>
[NotInParallel]
public class InteractiveMetricsTests
{
    [Test]
    public async Task FrameBudget_Distribution_IsReported()
    {
        LatencySummary hinted = InteractiveMetricsSuite.RunFrameDistribution(
            hinted: true,
            glow: false,
            InteractiveMetricsSuite.FrameWarmup,
            InteractiveMetricsSuite.FrameSamples);
        LatencySummary full = InteractiveMetricsSuite.RunFrameDistribution(
            hinted: false,
            glow: false,
            InteractiveMetricsSuite.FrameWarmup,
            InteractiveMetricsSuite.FrameSamples);
        LatencySummary glow = InteractiveMetricsSuite.RunFrameDistribution(
            hinted: true,
            glow: true,
            InteractiveMetricsSuite.GlowWarmup,
            InteractiveMetricsSuite.GlowSamples);

        foreach (LatencySummary summary in new[] { hinted, full, glow })
        {
            await Assert.That(summary.Count).IsGreaterThan(0);
            await Assert.That(summary.MinMs).IsGreaterThanOrEqualTo(0.0);
            await Assert.That(summary.P50Ms).IsLessThanOrEqualTo(summary.P95Ms);
            await Assert.That(summary.P95Ms).IsLessThanOrEqualTo(summary.P99Ms);
            await Assert.That(summary.P99Ms).IsLessThanOrEqualTo(summary.MaxMs);
        }
    }

    [Test]
    public async Task InputLatency_And_Damage_AreReported()
    {
        LatencySummary latency = InteractiveMetricsSuite.RunInputLatency();
        DamageSummary damage = InteractiveMetricsSuite.RunDamageScenarios();

        await Assert.That(latency.Count).IsEqualTo(200);
        await Assert.That(latency.P50Ms).IsLessThanOrEqualTo(latency.P95Ms);
        await Assert.That(latency.P95Ms).IsLessThanOrEqualTo(latency.P99Ms);
        await Assert.That(damage.HintedChanged).IsGreaterThan(0);
        await Assert.That(damage.HintedChanged).IsLessThan(damage.HintedTotal);
        await Assert.That(damage.HintedHits).IsGreaterThan(0);
        await Assert.That(damage.HintedMisses).IsEqualTo(0);
        await Assert.That(damage.InputChanged).IsGreaterThan(0);
    }

    [Test]
    public async Task Allocation_And_GC_Observations_AreReported()
    {
        AllocationSummary allocations = InteractiveMetricsSuite.RunAllocationScenarios();
        GcSummary gc = InteractiveMetricsSuite.RunGcObservation();

        await Assert.That(allocations.Rows.Count).IsGreaterThanOrEqualTo(6);
        foreach (AllocationRow row in allocations.Rows)
        {
            await Assert.That(row.Ops).IsGreaterThan(0);
            await Assert.That(row.TotalBytes).IsGreaterThanOrEqualTo(0);
            await Assert.That(row.BytesPerOp).IsGreaterThanOrEqualTo(0.0);
        }

        await Assert.That(gc.Frames).IsEqualTo(500);
        await Assert.That(gc.Gen0).IsGreaterThanOrEqualTo(0);
        await Assert.That(gc.Gen1).IsGreaterThanOrEqualTo(0);
        await Assert.That(gc.Gen2).IsGreaterThanOrEqualTo(0);
        await Assert.That(gc.Pause).IsGreaterThanOrEqualTo(TimeSpan.Zero);
        await Assert.That(gc.AllocatedBytes).IsGreaterThanOrEqualTo(0);
    }

    [Test]
    public async Task ParserThroughput_IsReported()
    {
        ParserSummary parser = InteractiveMetricsSuite.RunParserThroughput();
        await Assert.That(parser.StreamBytes).IsGreaterThan(0);
        await Assert.That(parser.EventsPerRound).IsGreaterThan(0);
        await Assert.That(parser.MedianBytesPerSec).IsGreaterThan(0.0);
        await Assert.That(parser.Malformed).IsEqualTo(0);
    }
}
