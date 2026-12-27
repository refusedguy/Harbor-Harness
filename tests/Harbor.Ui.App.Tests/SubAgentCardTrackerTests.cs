using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Ui.App.Streaming;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Ui.App.Tests;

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
        string role;
        string model;
        SessionStatus status;
        DateTimeOffset? endedAt;
        lock (tracker.Gate)
        {
            SubAgentEntry entry = tracker.Entries[0];
            role = entry.Role;
            model = entry.Model;
            status = entry.Status;
            endedAt = entry.EndedAt;
        }

        await Assert.That(role).IsEqualTo("reviewer");
        await Assert.That(model).IsEqualTo("gpt-a2");
        await Assert.That(status).IsEqualTo(SessionStatus.Working);
        await Assert.That(endedAt).IsNull();

        // Terminal timestamp clamps to StartedAt when the clock goes backwards.
        tracker.UpdateSubAgentStatus("sub-b", SessionStatus.Done, Start);
        DateTimeOffset? clamped;
        lock (tracker.Gate)
            clamped = tracker.Entries[1].EndedAt;
        await Assert.That(clamped).IsEqualTo(Start.AddSeconds(1));
    }

    [Test]
    public async Task Tracker_OwnsLastThreeToolsAndToolEndMatching()
    {
        var tracker = new SubAgentCardTracker();
        tracker.StartSubAgent("sub-a", "explore", "gpt-a", Start);
        string[] names = ["read", "grep", "glob", "list"];
        for (int i = 0; i < names.Length; i++)
            tracker.NoteToolStart("sub-a", names[i], "sum-" + i, "c" + i, Start.AddSeconds(i + 1));

        int toolCount;
        string firstName;
        string secondName;
        string thirdName;
        lock (tracker.Gate)
        {
            IReadOnlyList<SubAgentToolActivity> tools = tracker.Entries[0].Tools;
            toolCount = tools.Count;
            firstName = tools[0].Name;
            secondName = tools[1].Name;
            thirdName = tools[2].Name;
        }

        await Assert.That(toolCount).IsEqualTo(3);
        await Assert.That(firstName).IsEqualTo("grep");
        await Assert.That(secondName).IsEqualTo("glob");
        await Assert.That(thirdName).IsEqualTo("list");

        // A duplicate call id updates the existing row instead of appending one.
        tracker.NoteToolStart("sub-a", "list", "updated", "c3", Start.AddSeconds(5));
        string updatedSummary;
        lock (tracker.Gate)
            updatedSummary = tracker.Entries[0].Tools[tracker.Entries[0].Tools.Count - 1].Summary ?? string.Empty;
        await Assert.That(updatedSummary).IsEqualTo("updated");

        tracker.NoteToolEnd("sub-a", "c1", isError: true, TimeSpan.FromMilliseconds(45), Start.AddSeconds(6));
        bool grepDone;
        bool grepError;
        TimeSpan? grepDuration;
        lock (tracker.Gate)
        {
            SubAgentToolActivity grep = tracker.Entries[0].Tools[0];
            grepDone = grep.IsDone;
            grepError = grep.IsError;
            grepDuration = grep.Duration;
        }

        await Assert.That(grepDone).IsTrue();
        await Assert.That(grepError).IsTrue();
        await Assert.That(grepDuration).IsEqualTo(TimeSpan.FromMilliseconds(45));

        // Without a matching call id, the newest unfinished tool is ended.
        tracker.NoteToolEnd("sub-a", null, isError: false, duration: null, Start.AddSeconds(7));
        bool globDone;
        bool listDone;
        lock (tracker.Gate)
        {
            globDone = tracker.Entries[0].Tools[1].IsDone;
            listDone = tracker.Entries[0].Tools[2].IsDone;
        }

        await Assert.That(globDone).IsFalse();
        await Assert.That(listDone).IsTrue();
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

        int inputTokens;
        int outputTokens;
        decimal cost;
        bool costKnown;
        lock (tracker.Gate)
        {
            SubAgentEntry entry = tracker.Entries[0];
            inputTokens = entry.InputTokens;
            outputTokens = entry.OutputTokens;
            cost = entry.Cost;
            costKnown = entry.CostKnown;
        }

        await Assert.That(inputTokens).IsEqualTo(int.MaxValue);
        await Assert.That(outputTokens).IsEqualTo(int.MaxValue);
        await Assert.That(cost).IsEqualTo(0.001m);
        await Assert.That(costKnown).IsFalse();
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

        string[] transcript;
        lock (tracker.Gate)
            transcript = [.. tracker.Entries[0].Transcript];
        await Assert.That(transcript.Length).IsEqualTo(SubAgentCardTracker.MaxTranscriptLines);
        await Assert.That(transcript[transcript.Length - 1]).IsEqualTo("line 204");
        await Assert.That(transcript.Any(l => l.Contains("first"))).IsFalse();

        tracker.SetTranscript("sub-a", [" a ", "", " b\nc "]);
        string[] reset;
        lock (tracker.Gate)
            reset = [.. tracker.Entries[0].Transcript];
        await Assert.That(reset.Length).IsEqualTo(2);
        await Assert.That(reset[0]).IsEqualTo("a");
        await Assert.That(reset[1]).IsEqualTo("b c");
    }

    [Test]
    public async Task Feed_OwnsChildTrackingMapsAndParentTrafficPassesThrough()
    {
        var tracker = new SubAgentCardTracker();
        var feed = new SubAgentEventFeed(tracker);
        feed.Apply(new AgentStartEvent(
            "parent",
            [new UserMessage("u-parent", "parent", Start, "prompt", "code", "gpt-p")],
            Kind: SessionKind.User) { Timestamp = Start });
        await Assert.That(feed.LastEventWasChild).IsFalse();
        await Assert.That(tracker.Count).IsEqualTo(0);

        feed.Apply(new AgentStartEvent(
            "sub-a",
            [new UserMessage("u-sub-a", "sub-a", Start, "prompt", "explore", "gpt-a")],
            Kind: SessionKind.Subagent) { Timestamp = Start.AddSeconds(1) });
        await Assert.That(feed.LastEventWasChild).IsTrue();
        await Assert.That(tracker.Count).IsEqualTo(1);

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
        string[] transcript;
        lock (tracker.Gate)
            transcript = [.. tracker.Entries[0].Transcript];
        await Assert.That(transcript.Any(l => l == "child note")).IsTrue();
        await Assert.That(transcript.Any(l => l.Contains("parent text"))).IsFalse();

        // SessionStats for an unknown parent session is ignored.
        feed.Apply(new SessionStatsEvent(
            "parent",
            new SessionMetadata(0.005m, 1000, 500, 0, 0, 0, 1, null, true)) { Timestamp = Start.AddSeconds(7) });
        await Assert.That(feed.LastEventWasChild).IsFalse();
    }

    [Test]
    public async Task ViewState_OwnsCollapseSelectionAndTranscriptScroll()
    {
        var tracker = new SubAgentCardTracker();
        tracker.StartSubAgent("sub-a", "explore", "m", Start);
        tracker.StartSubAgent("sub-b", "plan", "m", Start);
        SubAgentCardViewState view = tracker.View;

        await Assert.That(view.IsExpanded).IsTrue();
        view.ToggleExpanded();
        await Assert.That(view.IsExpanded).IsFalse();
        view.SetExpanded(true);
        await Assert.That(view.IsExpanded).IsTrue();

        view.MoveSelection(1, 2);
        await Assert.That(view.SelectedIndex).IsEqualTo(1);
        view.MoveSelection(5, 2);
        await Assert.That(view.SelectedIndex).IsEqualTo(1);
        view.SelectIndex(9, 2);
        await Assert.That(view.SelectedIndex).IsEqualTo(1);
        view.SelectIndex(-4, 2);
        await Assert.That(view.SelectedIndex).IsEqualTo(0);

        view.OpenTranscript("sub-a");
        await Assert.That(view.IsTranscriptOpen).IsTrue();
        await Assert.That(view.TranscriptSessionId).IsEqualTo("sub-a");
        await Assert.That(view.TranscriptScroll).IsEqualTo(0);
        await Assert.That(view.IsExpanded).IsTrue();
        view.ScrollTranscript(-1, 3);
        await Assert.That(view.TranscriptScroll).IsEqualTo(0);
        view.ScrollTranscript(1, 3);
        await Assert.That(view.TranscriptScroll).IsEqualTo(1);
        view.SetTranscriptScroll(99, 3);
        await Assert.That(view.TranscriptScroll).IsEqualTo(3);
        view.ClampTranscriptScroll(1);
        await Assert.That(view.TranscriptScroll).IsEqualTo(1);
        view.CloseTranscript();
        await Assert.That(view.IsTranscriptOpen).IsFalse();
        await Assert.That(view.TranscriptSessionId).IsNull();
        await Assert.That(view.TranscriptScroll).IsEqualTo(0);
    }
}
