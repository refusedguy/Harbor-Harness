using System.Runtime.CompilerServices;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Application.Sessions;
using Harbor.Storage.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Harbor.Registries.Providers;
using Harbor.TestKit;
using FakeLlmClientBase = Harbor.TestKit.Generated.FakeLlmClient; // #1769: generated double

namespace Harbor.Core.Tests;
/// <summary>
///     Tests for <see cref="CompactionService" />: the <see cref="CompactionService.ShouldCompact" />
///     threshold check and the cut-point selection logic exercised via
///     <see cref="CompactionService.CompactAsync" /> (FindCutPoint is private but its result
///     is observable as <see cref="CompactionResult.PrunedMessageCount" />).
/// </summary>
public class CompactionServiceTests
{
    private static readonly ModelInfo SmallModel = new(
        "test-model",
        "test",
        "Test Model",
        4_096,
        1_024,
        false,
        false,
        true,
        Pricing.Unknown,
        "openai");

    private static readonly ModelInfo HugeModel = new(
        "test-model",
        "test",
        "Test Model",
        1_000_000,
        1_024,
        false,
        false,
        true,
        Pricing.Unknown,
        "openai");

    private static CompactionService CreateService(
        ILlmClient? client = null,
        ITokenTracker? tracker = null,
        int keepRecentTokens = 20000,
        int tailTurns = 2)
    {
        var providers = new ProviderRegistry();
        providers.Register(ProviderId.Create("test"), () => client ?? new SummaryLlmClient("summary"));
        return new CompactionService(
            tracker ?? new TokenTracker(),
            providers,
            NullLogger<CompactionService>.Instance,
            keepRecentTokens: keepRecentTokens,
            tailTurns: tailTurns);
    }

    private static ToolResultMessage ToolResult(string toolName, string output) =>
        ToolResultFor("call-1", toolName, output);

    private static ToolResultMessage ToolResultFor(string callId, string toolName, string output) => new(
        Guid.NewGuid().ToString("N"),
        "session-1",
        DateTimeOffset.UtcNow,
        new[] { new ToolResultEntry(callId, toolName, output, false) });

    [Test]
    public async Task ShouldCompact_ReturnsFalse_WhenUnderReserve()
    {
        var svc = CreateService();
        var messages = new AgentMessage[] { MessageFixtures.User("hi") };

        bool result = svc.ShouldCompact(messages, HugeModel);

        await Assert.That(result).IsFalse();
    }

    [Test]
    public async Task ShouldCompact_DelegatesToTracker_DegenerateWindowRefuses()
    {
        // #1106 (double estimate): the verdict is the tracker's, so the #80
        // companion refusal applies here too — SmallModel.ContextWindow (4096)
        // does not exceed the reserve, and the service no longer trips on the
        // negative threshold its own scan used to produce.
        var svc = CreateService();
        var messages = new AgentMessage[] { MessageFixtures.User("anything at all") };

        bool result = svc.ShouldCompact(messages, SmallModel);

        await Assert.That(result).IsFalse();
        await Assert.That(result).IsEqualTo(new TokenTracker().ShouldCompact(messages, SmallModel));
    }

    [Test]
    public async Task ShouldCompact_EmptyMessages_ReturnsFalse()
    {
        var svc = CreateService();
        var messages = Array.Empty<AgentMessage>();

        // HugeModel: ContextWindow (1M) - ReserveTokens (16384) is still positive,
        // so 0 estimated tokens does not trip the compaction threshold.
        bool result = svc.ShouldCompact(messages, HugeModel);

        await Assert.That(result).IsFalse();
    }

    [Test]
    public async Task ShouldCompact_MatchesTrackerVerdict()
    {
        // #1106 (double estimate): single source of truth for the decision —
        // the service verdict equals a fresh tracker's on both sides of the
        // threshold, so a turn that already asked the tracker pays no second scan.
        var svc = CreateService();
        var big = new List<AgentMessage>();
        for (int i = 0; i < 20; i++)
            big.Add(MessageFixtures.User(new string('x', 4000)));
        var small = new AgentMessage[] { MessageFixtures.User("hi") };
        var tracker = new TokenTracker();

        int bigEstimate = tracker.EstimateTokens(big);
        var tight = new ModelInfo(
            "test-model",
            "test",
            "Test Model",
            bigEstimate + 16_383,
            1_024,
            false,
            false,
            true,
            Pricing.Unknown,
            "openai");

        await Assert.That(svc.ShouldCompact(big, tight)).IsTrue();
        await Assert.That(svc.ShouldCompact(big, tight)).IsEqualTo(tracker.ShouldCompact(big, tight));
        await Assert.That(svc.ShouldCompact(small, HugeModel)).IsFalse();
        await Assert.That(svc.ShouldCompact(small, HugeModel)).IsEqualTo(tracker.ShouldCompact(small, HugeModel));
    }

    [Test]
    public async Task ShouldCompact_FollowsTrackerReserve_SingleSource()
    {
        // #1106 (divergent reserves): the service keeps no second threshold —
        // the knob that moves the verdict is the tracker's reserve alone.
        // 20 × ~1100 tokens = ~22000: over 30000−16384, under 30000−100.
        var big = new List<AgentMessage>();
        for (int i = 0; i < 20; i++)
            big.Add(MessageFixtures.User(new string('x', 4000)));
        var window = new ModelInfo(
            "test-model",
            "test",
            "Test Model",
            30_000,
            1_024,
            false,
            false,
            true,
            Pricing.Unknown,
            "openai");

        var defaultSvc = CreateService();
        var tightTracker = new TokenTracker { ReserveTokens = 100 };
        var tightSvc = CreateService(tracker: tightTracker);

        await Assert.That(defaultSvc.ShouldCompact(big, window)).IsTrue();
        await Assert.That(tightSvc.ShouldCompact(big, window)).IsFalse();
        await Assert.That(tightSvc.ShouldCompact(big, window)).IsEqualTo(tightTracker.ShouldCompact(big, window));
    }

    [Test]
    public async Task CompactAsync_PrunesHead_KeepsTail()
    {
        // 6 messages, each ~110 tokens (40 chars / 4 + 100 overhead). With
        // KeepRecentTokens=500 we keep ~4 messages in the tail and prune the
        // first 2 into the summary. TailTurns=0 disables the floor for a
        // deterministic cut.
        var svc = CreateService(keepRecentTokens: 500, tailTurns: 0);

        var messages = new List<AgentMessage>
        {
            MessageFixtures.User("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"), // 0
            MessageFixtures.Assistant("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"), // 1
            MessageFixtures.User("cccccccccccccccccccccccccccccccccccccccc"), // 2
            MessageFixtures.Assistant("dddddddddddddddddddddddddddddddddddd"), // 3
            MessageFixtures.User("eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee"), // 4
            MessageFixtures.Assistant("ffffffffffffffffffffffffffffffffffff") // 5
        };

        var result = await svc.CompactAsync("session-1", messages, HugeModel);

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value.PrunedMessageCount).IsGreaterThan(0);
        await Assert.That(result.Value.PrunedMessageCount).IsLessThan(messages.Count);
        await Assert.That(string.IsNullOrEmpty(result.Value.Summary)).IsFalse();
        await Assert.That(result.Value.SummaryMessage).IsNotNull();
        var summaryAssistant = (AssistantMessage)result.Value.SummaryMessage;
        await Assert.That(summaryAssistant.IsSummary).IsTrue();
    }

    [Test]
    public async Task CompactAsync_EmptyMessages_ReturnsFailure()
    {
        var svc = CreateService();
        var result = await svc.CompactAsync("session-1", Array.Empty<AgentMessage>(), HugeModel);

        await Assert.That(result.IsFailure).IsTrue();
        await Assert.That(result.Error).Contains("No messages");
    }

    [Test]
    public async Task CompactAsync_DoesNotCutInsideToolCallResultPair()
    {
        // When the candidate cut lands on a ToolResultMessage, FindCutPoint must
        // skip past it (continue) so the head keeps the matching assistant tool call.
        var svc = CreateService(keepRecentTokens: 200, tailTurns: 0);

        var messages = new List<AgentMessage>
        {
            MessageFixtures.User("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"),
            MessageFixtures.Assistant("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"),
            // Tool call + result pair — must not be split.
            AssistantWithToolCall("call-1", "read"),
            ToolResult("read", "cccccccccccccccccccccccccccccccccccc"),
            MessageFixtures.User("dddddddddddddddddddddddddddddddddddd"),
            MessageFixtures.Assistant("eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee")
        };

        var result = await svc.CompactAsync("session-1", messages, HugeModel);

        await Assert.That(result.IsSuccess).IsTrue();
        // PrunedMessageCount == FindCutPoint(messages) — should not equal the index
        // of the ToolResultMessage (3).
        int pruned = result.Value.PrunedMessageCount;
        await Assert.That(pruned).IsGreaterThan(0);
        await Assert.That(pruned).IsNotEqualTo(3);
    }

    [Test]
    public async Task CompactAsync_TailTurnsFloor_Enforced()
    {
        // Keep almost nothing, but enforce at least 2*4 = 8 tail messages.
        var svc = CreateService(keepRecentTokens: 1, tailTurns: 2);

        var messages = new List<AgentMessage>();
        for (int i = 0; i < 12; i++)
            messages.Add(MessageFixtures.User($"msg-{i}-xxxxxxxxxxxxxxxx"));

        var result = await svc.CompactAsync("session-1", messages, HugeModel);

        await Assert.That(result.IsSuccess).IsTrue();
        // minTailStart = 12 - 2*4 = 4 → at most 4 messages pruned.
        await Assert.That(result.Value.PrunedMessageCount).IsLessThanOrEqualTo(4);
    }

    /// <summary>
    ///     #2225: an overfull history is freed by ONE compaction. The 15%
    ///     reserve plus the summary slice held back by the SHRINK_STEPS cut
    ///     leave the compacted view below the threshold, so the reactive
    ///     overflow path does not pay for a second summarization on the same
    ///     provider refusal.
    /// </summary>
    [Test]
    public async Task CompactAsync_Overflow_SummaryFreesWindowOnFirstAttempt()
    {
        const int window = 200_000;
        const int maxOutput = 1_024; // smaller than the summary slice → step-down must engage
        var tracker = new TokenTracker();
        var model = new ModelInfo(
            "test-model", "test", "Test Model", window, maxOutput,
            false, false, true, Pricing.Unknown, "openai");
        int reserve = tracker.EffectiveReserveTokens(model);
        await Assert.That(reserve).IsEqualTo(30_000);

        var svc = CreateService(
            new SummaryLlmClient("compact summary"), tracker,
            keepRecentTokens: 250_000, // deliberately larger than the history — clamping must decide the tail
            tailTurns: 0);

        var messages = new List<AgentMessage>();
        for (int i = 0; i < 180; i++)
        {
            messages.Add(MessageFixtures.User(new string('x', 4_000) + $"-{i}"));
        }

        // The history overflows the usable window, so this is the shape the
        // reactive recovery would compact after a refusal.
        await Assert.That(tracker.ShouldCompact(messages, model)).IsTrue();

        var result = await svc.CompactAsync("session-overflow", messages, model);

        await Assert.That(result.IsSuccess).IsTrue();

        // The kept tail itself must respect the safe budget (window − reserve
        // − summary slice). Without the step-down it would sit above it and the
        // compacted view would re-overfill the window.
        int kept = messages.Count - result.Value.PrunedMessageCount;
        int keptTokens = tracker.EstimateTokens(messages.GetRange(result.Value.PrunedMessageCount, kept));
        await Assert.That(keptTokens).IsLessThanOrEqualTo(window - reserve - 4_096)
            .Because("the tail alone must fit the safe budget, or one summary cannot free the window");

        // The materialized view the loop would send next fits below the
        // threshold — the retry succeeds on the first attempt.
        var raw = new List<AgentMessage>(messages) { result.Value.SummaryMessage };
        IReadOnlyList<AgentMessage> view = CompactionPolicy.MaterializeCompactedView(raw);
        await Assert.That(tracker.EstimateTokens(view)).IsLessThan(window - reserve)
            .Because("one compaction must leave headroom below the compaction threshold");
    }

    /// <summary>
    ///     #3418: the preserved tail is bounded by <see cref="TailTokenBudget" />,
    ///     not only by the configured keep-recent budget. With a configured
    ///     budget far above the policy share, only the product call to
    ///     <c>TailTokenBudget.FromUsableTokens</c> can keep the tail this small.
    /// </summary>
    [Test]
    public async Task CompactAsync_KeptTail_RespectsTailTokenBudget()
    {
        const int window = 200_000;
        var tracker = new TokenTracker();
        var model = new ModelInfo(
            "test-model",
            "test",
            "Test Model",
            window,
            1_024,
            false,
            false,
            true,
            Pricing.Unknown,
            "openai");

        int usableTokens = window - tracker.EffectiveReserveTokens(model);
        int policyBudget = TailTokenBudget.FromUsableTokens(usableTokens);
        await Assert.That(policyBudget).IsEqualTo(TailTokenBudget.MaxTokens);

        // 100_000 is deliberately larger than the policy share: without the
        // clamp the whole history (~120k tokens) would sit in the tail.
        var svc = CreateService(new SummaryLlmClient("summary"), tracker,
            keepRecentTokens: 100_000, tailTurns: 0);

        var messages = new List<AgentMessage>();
        for (int i = 0; i < 120; i++)
        {
            messages.Add(MessageFixtures.User(new string('x', 4_000) + $"-{i}"));
        }

        var result = await svc.CompactAsync("session-tail-budget", messages, model);

        await Assert.That(result.IsSuccess).IsTrue();

        int kept = messages.Count - result.Value.PrunedMessageCount;
        await Assert.That(kept).IsGreaterThan(0);
        await Assert.That(kept).IsLessThan(messages.Count);
        int keptTokens = tracker.EstimateTokens(messages.GetRange(result.Value.PrunedMessageCount, kept));
        await Assert.That(keptTokens).IsLessThanOrEqualTo(policyBudget)
            .Because("the preserved tail must stay within TailTokenBudget's usable-context share");
    }

    [Test]
    public async Task CompactAsync_SummaryMessage_ContainsSummaryText()
    {
        var svc = CreateService(new SummaryLlmClient("my custom summary"), keepRecentTokens: 60, tailTurns: 0);

        var messages = new List<AgentMessage>
        {
            MessageFixtures.User("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"),
            MessageFixtures.Assistant("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"),
            MessageFixtures.User("cccccccccccccccccccccccccccccccccccccccc"),
            MessageFixtures.Assistant("dddddddddddddddddddddddddddddddddddd")
        };

        var result = await svc.CompactAsync("session-1", messages, HugeModel);

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value.Summary).IsEqualTo("my custom summary");

        var summaryPart = ((AssistantMessage)result.Value.SummaryMessage).Parts.OfType<TextPart>().Single();
        await Assert.That(summaryPart.Text).IsEqualTo("my custom summary");
    }

    [Test]
    public async Task CompactAsync_CapsSummaryPromptToSummaryBudget()
    {
        // #1106 row 6: the summary prompt pasted the whole head uncapped, so a
        // head larger than the summary model's window re-overfilled the very
        // window compaction is freeing. The prompt now keeps the newest head
        // messages inside ContextWindow − output − reserve.
        var capturing = new CapturingSummaryClient("capped summary");
        var tracker = new TokenTracker { ReserveTokens = 2_000 };
        // The newest message is an assistant oversized for the tail budget, so
        // the whole history folds into the head while the newest user message
        // fits the budget and is not pinned out of it.
        var svc = CreateService(capturing, tracker, keepRecentTokens: 300, tailTurns: 0);

        var messages = new List<AgentMessage>();
        for (int i = 0; i < 10; i++)
            messages.Add(MessageFixtures.User($"captest-{i:D2}-" + new string('x', 400)));
        messages.Add(MessageFixtures.Assistant(new string('z', 2_000)));

        int headEstimate = new TokenTracker().EstimateTokens(messages);
        // Budget lands mid-head: the full head does not fit, one message does.
        // Mirror SummaryMaxOutputTokens so the test keeps testing a mid-head cut
        // when the summary output budget moves (8192 since #2231).
        const int summaryOutputTokens = 8192;
        var tight = new ModelInfo(
            "test-model",
            "test",
            "Test Model",
            summaryOutputTokens + tracker.ReserveTokens + headEstimate / 2,
            1_024,
            false,
            false,
            true,
            Pricing.Unknown,
            "openai");

        await Assert.That(headEstimate).IsGreaterThan(tight.ContextWindow - summaryOutputTokens - tracker.ReserveTokens);

        var result = await svc.CompactAsync("session-1", messages, tight);

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value.PrunedMessageCount).IsEqualTo(messages.Count);
        string prompt = PromptText(capturing);
        await Assert.That(prompt.Contains("captest-09-")).IsTrue();
        await Assert.That(prompt.Contains("captest-00-")).IsFalse();
        await Assert.That(prompt.Contains("omitted to fit context")).IsTrue();
    }

    [Test]
    public async Task CompactAsync_SummaryPromptKeepsWholeHeadWhenItFits()
    {
        // Companion: a head inside the budget is pasted whole, with no marker.
        var capturing = new CapturingSummaryClient("full summary");
        var svc = CreateService(capturing, keepRecentTokens: 300, tailTurns: 0);

        var messages = new List<AgentMessage>
        {
            MessageFixtures.User("fit-aa"),
            MessageFixtures.Assistant("fit-bb"),
            MessageFixtures.Assistant(new string('z', 2_000))
        };

        var result = await svc.CompactAsync("session-1", messages, HugeModel);

        await Assert.That(result.IsSuccess).IsTrue();
        string prompt = PromptText(capturing);
        await Assert.That(prompt.Contains("fit-aa")).IsTrue();
        await Assert.That(prompt.Contains("fit-bb")).IsTrue();
        await Assert.That(prompt.Contains("omitted to fit context")).IsFalse();
    }

    [Test]
    public async Task Materialize_NoSummary_ReturnsInputUnchanged()
    {
        var messages = new AgentMessage[] { MessageFixtures.User("hi"), MessageFixtures.Assistant("ho") };

        var view = CompactionPolicy.MaterializeCompactedView(messages);

        await Assert.That(ReferenceEquals(view, messages)).IsTrue();
    }

    [Test]
    public async Task Materialize_AnchorResolved_SummaryFirstThenTailFromAnchor()
    {
        // Mirrors the post-append layout: [head…, tail…, summary] — the tail
        // sits BEFORE the appended summary, and the view reorders it behind.
        var u0 = MessageFixtures.User("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        var u1 = MessageFixtures.User("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
        var u2 = MessageFixtures.Assistant("cccccccccccccccccccccccccccccccccccc");
        var summary = MessageFixtures.Summary("folded head", u1.Id);
        var raw = new AgentMessage[] { u0, u1, u2, summary };

        var view = CompactionPolicy.MaterializeCompactedView(raw);

        await Assert.That(view.Count).IsEqualTo(3);
        await Assert.That(view[0].Id).IsEqualTo(summary.Id);
        await Assert.That(view[1].Id).IsEqualTo(u1.Id);
        await Assert.That(view[2].Id).IsEqualTo(u2.Id);
    }

    [Test]
    public async Task Materialize_NullAnchor_KeepsOnlySummaryAndLaterMessages()
    {
        var u0 = MessageFixtures.User("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        var u1 = MessageFixtures.User("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
        var summary = MessageFixtures.Summary("folded everything", null);
        var after = MessageFixtures.Assistant("appended after compaction");
        var raw = new AgentMessage[] { u0, u1, summary, after };

        var view = CompactionPolicy.MaterializeCompactedView(raw);

        await Assert.That(view.Count).IsEqualTo(2);
        await Assert.That(view[0].Id).IsEqualTo(summary.Id);
        await Assert.That(view[1].Id).IsEqualTo(after.Id);
    }

    [Test]
    public async Task Materialize_UnresolvedAnchor_ReturnsFullHistory()
    {
        var u0 = MessageFixtures.User("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        var u1 = MessageFixtures.User("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
        var summary = MessageFixtures.Summary("dangling anchor", "does-not-exist");
        var raw = new AgentMessage[] { u0, u1, summary };

        var view = CompactionPolicy.MaterializeCompactedView(raw);

        await Assert.That(view.Count).IsEqualTo(raw.Length);
        await Assert.That(ReferenceEquals(view, raw)).IsTrue();
    }

    [Test]
    public async Task Materialize_MessagesAppendedAfterSummary_ArePreservedInOrder()
    {
        var u0 = MessageFixtures.User("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        var u1 = MessageFixtures.User("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
        var summary = MessageFixtures.Summary("folded", u1.Id);
        var a2 = MessageFixtures.Assistant("turn answer");
        var tr3 = ToolResult("read", "file contents here");
        var raw = new AgentMessage[] { u0, u1, summary, a2, tr3 };

        var view = CompactionPolicy.MaterializeCompactedView(raw);

        await Assert.That(view.Count).IsEqualTo(4);
        await Assert.That(view[0].Id).IsEqualTo(summary.Id);
        await Assert.That(view[1].Id).IsEqualTo(u1.Id);
        await Assert.That(view[2].Id).IsEqualTo(a2.Id);
        await Assert.That(view[3].Id).IsEqualTo(tr3.Id);
    }

    [Test]
    public async Task Materialize_TruncatedSummarizedHistory_SurvivesStoreSaveReload()
    {
        var store = new MemorySessionStore();
        var created = await store.CreateAsync(Harbor.TestKit.TestTempDirs.NewDirectory("harbor-compaction"), "code", "test", "test-model");
        await Assert.That(created.IsSuccess).IsTrue();
        string sessionId = created.Value.Id;

        var u0 = MessageFixtures.User("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        var u1 = MessageFixtures.User("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
        var u2 = MessageFixtures.Assistant("cccccccccccccccccccccccccccccccccccc");
        var summary = MessageFixtures.Summary("folded head", u1.Id);
        // Raw layout is append-only: pruned head first, then kept tail,
        // then the summary the loop appends on top.
        var raw = new List<AgentMessage> { u0, u1, u2, summary };
        var beforeView = CompactionPolicy.MaterializeCompactedView(raw);

        foreach (var message in raw)
        {
            var appended = await store.AppendMessageAsync(sessionId, message);
            await Assert.That(appended.IsSuccess).IsTrue();
        }

        var reloaded = await store.GetMessagesAsync(sessionId);
        await Assert.That(reloaded.IsSuccess).IsTrue();
        var afterView = CompactionPolicy.MaterializeCompactedView(reloaded.Value);

        await Assert.That(afterView.Count).IsEqualTo(beforeView.Count);
        await Assert.That(afterView.Count).IsEqualTo(3);
        for (int i = 0; i < beforeView.Count; i++)
        {
            await Assert.That(afterView[i].Id).IsEqualTo(beforeView[i].Id);
        }
    }

    [Test]
    public async Task CompactAsync_NewestUserMessage_IsPinnedWhenItAloneExceedsBudget()
    {
        var svc = CreateService(new SummaryLlmClient("summary"), keepRecentTokens: 100, tailTurns: 0);
        var newest = MessageFixtures.User(new string('u', 20_000));
        var messages = new List<AgentMessage>
        {
            MessageFixtures.User("old request"),
            MessageFixtures.Assistant("old answer"),
            newest
        };

        var result = await svc.CompactAsync("session-1", messages, HugeModel);

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value.PrunedMessageCount).IsEqualTo(2);
        var summary = (AssistantMessage)result.Value.SummaryMessage;
        await Assert.That(summary.SummaryFirstKeptId).IsEqualTo(newest.Id);
        var raw = new List<AgentMessage>(messages) { result.Value.SummaryMessage };
        var view = CompactionPolicy.MaterializeCompactedView(raw);
        await Assert.That(view.Any(m => ReferenceEquals(m, newest))).IsTrue()
            .Because("the newest user request must survive verbatim even when it alone exceeds the tail budget");
    }

    [Test]
    public async Task CompactAsync_RepeatedCompaction_KeepsPreviousSummaryInPrompt()
    {
        var capturing = new CapturingSummaryClient("second summary");
        var tracker = new TokenTracker { ReserveTokens = 2_000 };
        const int summaryOutputTokens = 8192;
        var tight = new ModelInfo(
            "test-model", "test", "Test Model", summaryOutputTokens + 2_000 + 500, 1_024,
            false, false, true, Pricing.Unknown, "openai");
        var svc = CreateService(capturing, tracker, keepRecentTokens: 1, tailTurns: 0);

        var previous = new AssistantMessage(
            Guid.NewGuid().ToString("N"),
            "session-1",
            DateTimeOffset.UtcNow,
            [new TextPart("PREVIOUS-SUMMARY-MARKER")],
            StopReason.Stop,
            new Usage(0, 10),
            "test-model",
            IsSummary: true,
            SummaryFirstKeptId: null);
        var messages = new List<AgentMessage> { previous };
        for (int i = 0; i < 10; i++)
            messages.Add(MessageFixtures.User($"follow-{i:D2}-" + new string('x', 400)));

        var result = await svc.CompactAsync("session-1", messages, tight);

        await Assert.That(result.IsSuccess).IsTrue();
        string prompt = PromptText(capturing);
        await Assert.That(prompt.Contains("<previous_summary>")).IsTrue();
        await Assert.That(prompt.Contains("PREVIOUS-SUMMARY-MARKER")).IsTrue()
            .Because("a prior summary dropped by the prompt cap must still reach the next summarization");
    }

    [Test]
    public async Task CompactAsync_HugeToolOutputInHead_IsTrimmedInSummaryPrompt()
    {
        var capturing = new CapturingSummaryClient("summary");
        var tracker = new TokenTracker { ReserveTokens = 2_000 };
        const int summaryOutputTokens = 8192;
        var tight = new ModelInfo(
            "test-model", "test", "Test Model", summaryOutputTokens + 2_000 + 1_500, 1_024,
            false, false, true, Pricing.Unknown, "openai");
        var svc = CreateService(capturing, tracker, keepRecentTokens: 1, tailTurns: 0);
        string huge = new string('q', 50_000);
        var messages = new List<AgentMessage>
        {
            MessageFixtures.User("start"),
            AssistantWithToolCall("call-1", "read"),
            ToolResult("read", huge),
            MessageFixtures.User("final request")
        };

        var result = await svc.CompactAsync("session-1", messages, tight);

        await Assert.That(result.IsSuccess).IsTrue();
        string prompt = PromptText(capturing);
        await Assert.That(prompt.Contains("[tool:read]")).IsTrue();
        await Assert.That(prompt.Contains("truncated")).IsTrue();
        await Assert.That(prompt.Contains(huge)).IsFalse();
        await Assert.That(prompt.Length).IsLessThan(10_000)
            .Because("the summary request must not overflow a small summary model with raw tool output");
    }

    [Test]
    public async Task CompactAsync_OversizedNewestHeadMessage_IsOmittedFromSummaryPrompt()
    {
        var capturing = new CapturingSummaryClient("summary");
        var tracker = new TokenTracker { ReserveTokens = 2_000 };
        const int summaryOutputTokens = 8192;
        var tight = new ModelInfo(
            "test-model", "test", "Test Model", summaryOutputTokens + 2_000 + 500, 1_024,
            false, false, true, Pricing.Unknown, "openai");
        var svc = CreateService(capturing, tracker, keepRecentTokens: 1, tailTurns: 0);
        string huge = new string('h', 50_000);
        var messages = new List<AgentMessage>
        {
            MessageFixtures.User("old request"),
            MessageFixtures.Assistant(huge),
            MessageFixtures.User("tail request")
        };

        var result = await svc.CompactAsync("session-1", messages, tight);

        await Assert.That(result.IsSuccess).IsTrue();
        string prompt = PromptText(capturing);
        await Assert.That(prompt.Contains("omitted to fit context")).IsTrue();
        await Assert.That(prompt.Contains(huge)).IsFalse();
        await Assert.That(prompt.Length).IsLessThan(10_000)
            .Because("a single oversized head message must not be forced into the summary request");
    }

    [Test]
    public async Task CompactAsync_HugeToolOutputsInTail_DoNotRetriggerCompaction()
    {
        const int window = 32_000;
        var tracker = new TokenTracker();
        var model = new ModelInfo(
            "test-model", "test", "Test Model", window, 1_024,
            false, false, true, Pricing.Unknown, "openai");
        var svc = CreateService(new SummaryLlmClient("summary"), tracker,
            keepRecentTokens: 20_000, tailTurns: 2);

        var messages = new List<AgentMessage>();
        for (int i = 0; i < 20; i++)
            messages.Add(MessageFixtures.User(new string('x', 3_000) + $"-{i}"));
        for (int i = 0; i < 4; i++)
        {
            messages.Add(AssistantWithToolCall($"call-{i}", "read"));
            messages.Add(ToolResultFor($"call-{i}", "read",
                i < 2 ? new string('q', 100_000) : "small output"));
        }

        await Assert.That(tracker.ShouldCompact(messages, model)).IsTrue();

        var result = await svc.CompactAsync("session-huge-tail", messages, model);

        await Assert.That(result.IsSuccess).IsTrue();
        var raw = new List<AgentMessage>(messages) { result.Value.SummaryMessage };
        var view = CompactionPolicy.MaterializeCompactedView(raw);
        await Assert.That(tracker.EstimateTokens(view))
            .IsLessThan(window - tracker.EffectiveReserveTokens(model));
        await Assert.That(tracker.ShouldCompact(view, model)).IsFalse()
            .Because("trimmed tool outputs in the kept tail must not keep the compacted view over threshold");
    }

    /// <summary>#1101: service thresholds refuse non-positive values; TailTurns=0 disables the floor.</summary>
    [Test]
    public async Task Thresholds_DefaultAndValidate()
    {
        var svc = CreateService();
        await Assert.That(svc.KeepRecentTokens).IsEqualTo(20000);
        await Assert.That(svc.TailTurns).IsEqualTo(2);

        var zeroTail = CreateService(tailTurns: 0);
        await Assert.That(zeroTail.TailTurns).IsEqualTo(0);

        Assert.Throws<ArgumentOutOfRangeException>(() => CreateService(keepRecentTokens: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => CreateService(keepRecentTokens: -5));
        Assert.Throws<ArgumentOutOfRangeException>(() => CreateService(tailTurns: -1));
    }

    private static AssistantMessage AssistantWithToolCall(string id, string toolName)
    {
        var args = JsonDocument.Parse("{}").RootElement.Clone();
        return TestMessages.AssistantParts(new[] { new ToolCallPart(id, toolName, args) }, stopReason: StopReason.ToolUse);
    }

    private static string PromptText(CapturingSummaryClient client)
    {
        var userMessage = (LlmUserMessage)client.LastRequest!.Messages[0];
        return userMessage.Content.OfType<LlmTextBlock>().Single().Text;
    }

    /// <summary>
    ///     Mock client that records the summarization request so prompt-cap
    ///     tests can assert on the pasted head slice.
    /// </summary>
    private sealed class CapturingSummaryClient : FakeLlmClientBase
    {
        private readonly string _summary;

        public CapturingSummaryClient(string summary)
        {
            _summary = summary;
            ProviderId = ProviderId.Create("test");
            GetModelsAsyncResult = Result.Success<IReadOnlyList<ModelInfo>>([SmallModel]);
        }

        public LlmRequest? LastRequest { get; private set; }

        public override async IAsyncEnumerable<LlmEvent> StreamAsync(
            LlmRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            yield return TestEvents.TextDelta("0", _summary);
            await Task.Delay(1, cancellationToken).ConfigureAwait(false);
            yield return TestEvents.StepFinish(usage: new Usage(0, _summary.Length / 4));
        }
    }

    /// <summary>
    ///     Mock client that returns the supplied summary text as a single
    ///     <see cref="TextDeltaEvent" /> followed by a <see cref="StepFinishEvent" />.
    /// </summary>
    private sealed class SummaryLlmClient : FakeLlmClientBase
    {
        private readonly string _summary;

        public SummaryLlmClient(string summary)
        {
            _summary = summary;
            ProviderId = ProviderId.Create("test");
            GetModelsAsyncResult = Result.Success<IReadOnlyList<ModelInfo>>([SmallModel]);
        }

        public override async IAsyncEnumerable<LlmEvent> StreamAsync(
            LlmRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return TestEvents.TextDelta("0", _summary);
            await Task.Delay(1, cancellationToken).ConfigureAwait(false);
            yield return TestEvents.StepFinish(usage: new Usage(0, _summary.Length / 4));
        }
    }
}
