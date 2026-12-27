using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Tui.CellForge.Widgets;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

public sealed class SubAgentCardTrackerTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;

    [Test]
    public async Task Tracker_OwnsEntriesStatusAndElapsedClock()
    {
        var tracker = new SubAgentCardTracker();
        await Assert.That(tracker.Count).IsEqualTo(0);
        await Assert.That(tracker.SingleRunningSessionId).IsNull();

        tracker.StartSubAgent("sub-a", "explore", "gpt-a", Start);
        await Assert.That(tracker.Count).IsEqualTo(1);
        await Assert.That(tracker.HasSubAgent("sub-a")).IsTrue();
        await Assert.That(tracker.RunningCount).IsEqualTo(1);
        await Assert.That(tracker.SingleRunningSessionId).IsEqualTo("sub-a");
        await Assert.That(tracker.FirstRunningSessionId).IsEqualTo("sub-a");

        tracker.StartSubAgent("sub-b", "plan", "gpt-b", Start.AddSeconds(1));
        await Assert.That(tracker.Count).IsEqualTo(2);
        await Assert.That(tracker.RunningCount).IsEqualTo(2);
        await Assert.That(tracker.SingleRunningSessionId).IsNull();
        await Assert.That(tracker.FirstRunningSessionId).IsEqualTo("sub-a");

        // Re-announcing an existing child updates identity and reactivates it.
        tracker.UpdateSubAgentStatus("sub-a", SessionStatus.Done, Start.AddSeconds(2));
        await Assert.That(tracker.RunningCount).IsEqualTo(1);
        await Assert.That(tracker.SingleRunningSessionId).IsEqualTo("sub-b");
        tracker.StartSubAgent("sub-a", "reviewer", "gpt-a2", Start.AddSeconds(3));
        lock (tracker.Gate)
        {
            SubAgentEntry entry = tracker.Entries[0];
            await Assert.That(entry.Role).IsEqualTo("reviewer");
            await Assert.That(entry.Model).IsEqualTo("gpt-a2");
            await Assert.That(entry.Status).IsEqualTo(SessionStatus.Working);
            await Assert.That(entry.EndedAt).IsNull();
        }

        // Terminal timestamp clamps to StartedAt when the clock goes backwards.
        tracker.UpdateSubAgentStatus("sub-b", SessionStatus.Done, Start);
        lock (tracker.Gate)
        {
            await Assert.That(tracker.Entries[1].EndedAt).IsEqualTo(Start.AddSeconds(1));
        }
    }

    [Test]
    public async Task Tracker_OwnsLastThreeToolsAndToolEndMatching()
    {
        var tracker = new SubAgentCardTracker();
        tracker.StartSubAgent("sub-a", "explore", "gpt-a", Start);
        string[] names = ["read", "grep", "glob", "list"];
        for (int i = 0; i < names.Length; i++)
            tracker.NoteToolStart("sub-a", names[i], "sum-" + i, "c" + i, Start.AddSeconds(i + 1));

        lock (tracker.Gate)
        {
            IReadOnlyList<SubAgentToolActivity> tools = tracker.Entries[0].Tools;
            await Assert.That(tools.Count).IsEqualTo(3);
            await Assert.That(tools[0].Name).IsEqualTo("grep");
            await Assert.That(tools[1].Name).IsEqualTo("glob");
            await Assert.That(tools[2].Name).IsEqualTo("list");
        }

        // A duplicate call id updates the existing row instead of appending one.
        tracker.NoteToolStart("sub-a", "list", "updated", "c3", Start.AddSeconds(5));
        lock (tracker.Gate)
            await Assert.That(tracker.Entries[0].Tools[tracker.Entries[0].Tools.Count - 1].Summary).IsEqualTo("updated");

        tracker.NoteToolEnd("sub-a", "c1", isError: true, TimeSpan.FromMilliseconds(45), Start.AddSeconds(6));
        lock (tracker.Gate)
        {
            SubAgentToolActivity grep = tracker.Entries[0].Tools[0];
            await Assert.That(grep.IsDone).IsTrue();
            await Assert.That(grep.IsError).IsTrue();
            await Assert.That(grep.Duration).IsEqualTo(TimeSpan.FromMilliseconds(45));
        }

        // Without a matching call id, the newest unfinished tool is ended.
        tracker.NoteToolEnd("sub-a", null, isError: false, duration: null, Start.AddSeconds(7));
        lock (tracker.Gate)
        {
            await Assert.That(tracker.Entries[0].Tools[1].IsDone).IsFalse();
            await Assert.That(tracker.Entries[0].Tools[2].IsDone).IsTrue();
        }
    }

    [Test]
    public async Task Tracker_OwnsUsageAccumulationAndCostKnown()
    {
        var tracker = new SubAgentCardTracker();
        tracker.StartSubAgent("sub-a", "explore", "gpt-a", Start);
        tracker.AddStepUsage("sub-a", 12000, 200);
        tracker.AddStepUsage("sub-a", 14900, 300);
        tracker.AddStepUsage("sub-a", int.MaxValue, int.MaxValue);
        tracker.AddStepUsage("sub-a", 10, 10);
        tracker.UpdateStats("sub-a", new SessionMetadata(0.001m, 2500, 100, 0, 0, 0, 1, null, true));
        tracker.UpdateStats("sub-a", new SessionMetadata(0.002m, 200, 50, 0, 0, 0, 1, null, false));
        tracker.UpdateUsage("sub-a", 50, 60, costUsd: 0.0005m, costKnown: false);

        lock (tracker.Gate)
        {
            SubAgentEntry entry = tracker.Entries[0];
            await Assert.That(entry.InputTokens).IsEqualTo(int.MaxValue);
            await Assert.That(entry.OutputTokens).IsEqualTo(int.MaxValue);
            await Assert.That(entry.Cost).IsEqualTo(0.001m);
            await Assert.That(entry.CostKnown).IsFalse();
        }
    }

    [Test]
    public async Task Tracker_OwnsTranscriptCapsAndSingleLineNormalization()
    {
        var tracker = new SubAgentCardTracker();
        tracker.StartSubAgent("sub-a", "explore", "gpt-a", Start);
        tracker.AppendTranscriptLine("sub-a", "first\nsecond");
        tracker.AppendTranscriptLine("sub-a", "   ");
        for (int i = 0; i < 205; i++)
            tracker.AppendTranscriptLine("sub-a", "line " + i);

        lock (tracker.Gate)
        {
            IReadOnlyList<string> transcript = tracker.Entries[0].Transcript;
            await Assert.That(transcript.Count).IsEqualTo(SubAgentCardTracker.MaxTranscriptLines);
            await Assert.That(transcript[transcript.Count - 1]).IsEqualTo("line 204");
            await Assert.That(transcript.Any(l => l.Contains("first"))).IsFalse();
        }

        tracker.SetTranscript("sub-a", [" a ", "", " b\nc "]);
        lock (tracker.Gate)
        {
            IReadOnlyList<string> transcript = tracker.Entries[0].Transcript;
            await Assert.That(transcript.Count).IsEqualTo(2);
            await Assert.That(transcript[0]).IsEqualTo("a");
            await Assert.That(transcript[1]).IsEqualTo("b c");
        }
    }

    [Test]
    public async Task Feed_OwnsChildTrackingMapsAndParentTrafficPassesThrough()
    {
        var bus = new FakeEventBus();
        var block = new SubAgentCardBlock();
        using var feed = new SubAgentCardFeed(block, bus);
        feed.Apply(new AgentStartEvent(
            "parent",
            [new UserMessage("u-parent", "parent", Start, "prompt", "code", "gpt-p")],
            Kind: SessionKind.User) { Timestamp = Start });
        await Assert.That(feed.LastEventWasChild).IsFalse();
        await Assert.That(block.Tracker.Count).IsEqualTo(0);

        feed.Apply(new AgentStartEvent(
            "sub-a",
            [new UserMessage("u-sub-a", "sub-a", Start, "prompt", "explore", "gpt-a")],
            Kind: SessionKind.Subagent) { Timestamp = Start.AddSeconds(1) });
        await Assert.That(feed.LastEventWasChild).IsTrue();
        await Assert.That(block.Tracker.Count).IsEqualTo(1);

        // Parent stream text and task tool calls are tracked as non-child.
        feed.Apply(new MessageUpdateEvent(
            new ToolCallStartEvent("task-1", "task"),
            AssistantMessage.Empty("parent", "gpt-p")) { Timestamp = Start.AddSeconds(2) });
        await Assert.That(feed.LastEventWasChild).IsFalse();
        feed.Apply(new MessageUpdateEvent(
            new TextDeltaEvent("p1", "parent text"),
            AssistantMessage.Empty("parent", "gpt-p")) { Timestamp = Start.AddSeconds(3) });
        await Assert.That(feed.LastEventWasChild).IsFalse();

        // Child streamed text buffers and flushes into the transcript.
        feed.Apply(new MessageStartEvent(AssistantMessage.Empty("sub-a", "gpt-a"))
        {
            Timestamp = Start.AddSeconds(4)
        });
        feed.Apply(new MessageUpdateEvent(
            new TextDeltaEvent("c1", "child note"),
            AssistantMessage.Empty("sub-a", "gpt-a")) { Timestamp = Start.AddSeconds(5) });
        feed.Apply(new MessageEndEvent(AssistantMessage.Empty("sub-a", "gpt-a"))
        {
            Timestamp = Start.AddSeconds(6)
        });
        await Assert.That(feed.LastEventWasChild).IsTrue();
        lock (block.Tracker.Gate)
        {
            await Assert.That(block.Tracker.Entries[0].Transcript.Any(l => l == "child note")).IsTrue();
            await Assert.That(block.Tracker.Entries[0].Transcript.Any(l => l.Contains("parent text"))).IsFalse();
        }

        // SessionStats for an unknown parent session is ignored.
        feed.Apply(new SessionStatsEvent(
            "parent",
            new SessionMetadata(0.005m, 1000, 500, 0, 0, 0, 1, null, true)) { Timestamp = Start.AddSeconds(7) });
        await Assert.That(feed.LastEventWasChild).IsFalse();
    }
}
