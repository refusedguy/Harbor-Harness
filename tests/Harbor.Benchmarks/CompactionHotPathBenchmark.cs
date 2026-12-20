using BenchmarkDotNet.Attributes;
using Harbor.Abstractions.Models;
using Harbor.Application.Sessions;
using Harbor.TestKit;

namespace Harbor.Benchmarks;

/// <summary>
///     Benchmarks the summarized-history hot path: appending one turn and
///     materializing the compacted view.
/// </summary>
/// <para><b>Measurement contract (#408)</b> — what this number includes:</para>
/// <list type="bullet">
///          <item><c>Operation:</c> one append plus one
///          <c>CompactionPolicy.MaterializeCompactedView</c> call over a summarized history.</item>
///          <item><c>Payload:</c> a 2,000-message summarized history (seeds plus one
///          summary anchor).</item>
///          <item><c>StateReset:</c> per iteration — <c>IterationSetup</c> rebuilds the
///          history and its per-list anchor cache is fresh.</item>
///          <item><c>Drain:</c> none — synchronous in-memory work.</item>
///          <item><c>RetainedState:</c> the history list and its per-list anchor cache,
///          both per-iteration.</item>
///          <item><c>AwaitSemantics:</c> n/a — no async.</item>
///          <item><c>AllocAttribution:</c> one O(1) view wrapper plus one anchor-state
///          snapshot; the old BuildView copied the whole view.</item>
/// </list>
[MemoryDiagnoser]
[SimpleJob(warmupCount: 3, iterationCount: 5)]
public class CompactionHotPathBenchmark
{
    private List<AgentMessage> _history = null!;
    private AgentMessage _next = null!;

    [IterationSetup]
    public void Setup()
    {
        _history = BuildSummarizedHistory(2_000);
        _next = TestMessages.User("next turn");
        _ = CompactionPolicy.MaterializeCompactedView(_history);
    }

    [IterationCleanup]
    public void Cleanup()
    {
        _history.Clear();
    }

    [Benchmark(Description = "MaterializeCompactedView (append after summary)")]
    public IReadOnlyList<AgentMessage> MaterializeCompactedView_AppendAfterSummary()
    {
        _history.Add(_next);
        return CompactionPolicy.MaterializeCompactedView(_history);
    }

    private static List<AgentMessage> BuildSummarizedHistory(int count)
    {
        var history = new List<AgentMessage>(count + 2);
        string anchorId = string.Empty;
        for (int i = 0; i < count; i++)
        {
            var seed = TestMessages.User($"seed-{i}");
            anchorId = seed.Id;
            history.Add(seed);
        }

        history.Add(TestMessages.Assistant(
            "folded history",
            isSummary: true,
            summaryFirstKeptId: anchorId));
        return history;
    }
}
