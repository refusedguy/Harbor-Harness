using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using Harbor.Application.Sessions;
using Harbor.TestKit;
using TUnit.Assertions;

namespace Harbor.Core.Tests;

/// <summary>
///     Focused coverage for <see cref="PrecomputedSummaryCache" /> ownership:
///     prefix matching, invalidation on changed prefix/tail/newer summary,
///     threshold fit validation, entry consumption and the per-session warm-up
///     guard.
/// </summary>
public class PrecomputedSummaryCacheTests : CompactionTestBase
{
    private static List<AgentMessage> History(int count) =>
        Enumerable.Range(0, count)
            .Select(i => (AgentMessage)MessageFixtures.User($"message-{i}"))
            .ToList();

    private static CompactionResult SummaryResult(int prunedMessageCount, string summary = "warmed summary") =>
        new(
            summary,
            prunedMessageCount,
            0,
            TimeSpan.Zero,
            MessageFixtures.Assistant(summary, isSummary: true));

    private static PrecomputedSummaryCache CreateCache(
        int threshold = 1_000,
        Func<AgentMessage, int>? estimate = null,
        Func<ModelInfo, int, int>? historyThreshold = null)
    {
        Func<AgentMessage, int> messageEstimate = estimate is null ? static _ => 10 : estimate;
        Func<ModelInfo, int, int> thresholdPolicy = historyThreshold is null ? (_, _) => threshold : historyThreshold;
        return new PrecomputedSummaryCache(messageEstimate, thresholdPolicy);
    }

    [Test]
    public async Task TakeReusableSummary_MatchingPrefix_ReturnsResultAndConsumesEntry()
    {
        var cache = CreateCache();
        var history = History(4);
        var result = SummaryResult(2);
        cache.Store("s1", history, result);

        await Assert.That(cache.HasReusableSummary("s1", history, TestModel(), 0)).IsTrue();
        CompactionResult? taken = cache.TakeReusableSummary("s1", history, TestModel(), 0);

        await Assert.That(ReferenceEquals(taken, result)).IsTrue();
        await Assert.That(cache.TakeReusableSummary("s1", history, TestModel(), 0)).IsNull();
    }

    [Test]
    public async Task HasReusableSummary_IsPeekOnly_AndAppendedTurnsStayReusable()
    {
        var cache = CreateCache();
        var history = History(4);
        var result = SummaryResult(2);
        cache.Store("s1", history, result);
        var appended = new List<AgentMessage>(history) { MessageFixtures.User("after warm-up") };

        await Assert.That(cache.HasReusableSummary("s1", appended, TestModel(), 0)).IsTrue();
        await Assert.That(cache.HasReusableSummary("s1", appended, TestModel(), 0)).IsTrue()
            .Because("peeking must not consume the warmed entry");
        await Assert.That(ReferenceEquals(
            cache.TakeReusableSummary("s1", appended, TestModel(), 0), result)).IsTrue();
    }

    [Test]
    public async Task HasReusableSummary_ChangedPrefixOrTail_Invalidates()
    {
        var cache = CreateCache();
        var history = History(4);
        var result = SummaryResult(2);
        cache.Store("s1", history, result);

        var changedHead = new List<AgentMessage>(history);
        changedHead[0] = MessageFixtures.User("replaced head");
        var changedTail = new List<AgentMessage>(history);
        changedTail[3] = MessageFixtures.User("replaced tail");

        await Assert.That(cache.HasReusableSummary("s1", changedHead, TestModel(), 0)).IsFalse();
        await Assert.That(cache.HasReusableSummary("s1", changedTail, TestModel(), 0)).IsFalse();
    }

    [Test]
    public async Task TakeReusableSummary_ChangedPrefix_DropsStaleEntry()
    {
        var cache = CreateCache();
        var history = History(4);
        cache.Store("s1", history, SummaryResult(2));
        var changedHead = new List<AgentMessage>(history);
        changedHead[0] = MessageFixtures.User("replaced head");

        await Assert.That(cache.TakeReusableSummary("s1", changedHead, TestModel(), 0)).IsNull();
        await Assert.That(cache.HasReusableSummary("s1", history, TestModel(), 0)).IsFalse()
            .Because("consuming a stale entry removes it");
    }

    [Test]
    public async Task HasReusableSummary_TruncatedHistoryOrNewerSummary_Invalidates()
    {
        var cache = CreateCache();
        var history = History(4);
        cache.Store("s1", history, SummaryResult(2));
        var shorter = history.GetRange(0, 3);
        var withNewerSummary = new List<AgentMessage>(history)
        {
            MessageFixtures.Assistant("newer summary", isSummary: true),
        };

        await Assert.That(cache.HasReusableSummary("s1", shorter, TestModel(), 0)).IsFalse();
        await Assert.That(cache.HasReusableSummary("s1", withNewerSummary, TestModel(), 0)).IsFalse();
    }

    [Test]
    public async Task TakeReusableSummary_PrunedCountOutOfRange_Invalidates()
    {
        var cache = CreateCache();
        var history = History(4);
        cache.Store("negative", history, SummaryResult(-1));
        cache.Store("tooLarge", history, SummaryResult(5));

        await Assert.That(cache.TakeReusableSummary("negative", history, TestModel(), 0)).IsNull();
        await Assert.That(cache.TakeReusableSummary("tooLarge", history, TestModel(), 0)).IsNull();
    }

    [Test]
    public async Task HasReusableSummary_FitUsesSummaryPlusTailAndThresholdBoundary()
    {
        var history = History(4);
        var result = SummaryResult(2);
        var cacheAtBoundary = CreateCache(threshold: 30);
        var cacheUnderBoundary = CreateCache(threshold: 29);
        cacheAtBoundary.Store("s1", history, result);
        cacheUnderBoundary.Store("s1", history, result);

        await Assert.That(cacheAtBoundary.HasReusableSummary("s1", history, TestModel(), 0)).IsTrue()
            .Because("summary (10) + two kept tail messages (20) equals the threshold");
        await Assert.That(cacheUnderBoundary.HasReusableSummary("s1", history, TestModel(), 0)).IsFalse();
    }

    [Test]
    public async Task HasReusableSummary_NonPositiveThreshold_Invalidates()
    {
        var cache = CreateCache(threshold: 0, estimate: static _ => 0);
        var history = History(4);
        cache.Store("s1", history, SummaryResult(0));

        await Assert.That(cache.HasReusableSummary("s1", history, TestModel(), 0)).IsFalse()
            .Because("zero estimated tokens still cannot fit a non-positive threshold");
    }

    [Test]
    public async Task HasReusableSummary_AsksThresholdPolicyWithModelAndOverhead()
    {
        ModelInfo? seenModel = null;
        int seenOverhead = -1;
        var cache = new PrecomputedSummaryCache(
            static _ => 10,
            (model, fixedOverheadTokens) =>
            {
                seenModel = model;
                seenOverhead = fixedOverheadTokens;
                return 1_000;
            });
        var history = History(4);
        var model = TestModel();
        cache.Store("s1", history, SummaryResult(2));

        await Assert.That(cache.HasReusableSummary("s1", history, model, 42)).IsTrue();
        await Assert.That(ReferenceEquals(seenModel, model)).IsTrue();
        await Assert.That(seenOverhead).IsEqualTo(42);
    }

    [Test]
    public async Task TryBeginPrecompute_GuardsOneWarmupPerSession_AndEndReleases()
    {
        var cache = CreateCache();

        await Assert.That(cache.TryBeginPrecompute("s1")).IsTrue();
        await Assert.That(cache.TryBeginPrecompute("s1")).IsFalse();
        await Assert.That(cache.TryBeginPrecompute("s2")).IsTrue();

        cache.EndPrecompute("s1");

        await Assert.That(cache.TryBeginPrecompute("s1")).IsTrue();
    }

    [Test]
    public async Task Discard_RemovesEntry_AndStoreReplaces()
    {
        var cache = CreateCache();
        var history = History(4);
        var first = SummaryResult(2, "first");
        var second = SummaryResult(3, "second");
        cache.Store("s1", history, first);
        cache.Discard("s1");

        await Assert.That(cache.HasReusableSummary("s1", history, TestModel(), 0)).IsFalse();

        cache.Store("s1", history, first);
        cache.Store("s1", history, second);
        CompactionResult? taken = cache.TakeReusableSummary("s1", history, TestModel(), 0);

        await Assert.That(ReferenceEquals(taken, second)).IsTrue();
    }
}
