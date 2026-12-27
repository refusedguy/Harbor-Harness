using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.UiDebug;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework;
using TUnit.Assertions;
using TUnit.Core;

using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
namespace Harbor.Tui.CellForge.Tests;

/// <summary>
///     Live sub-agent card: parallel status rows, last three tool calls,
///     collapse, Enter/click transcript and Esc back, plus the ui-debug
///     scenario that drives the same flow through the headless screen.
/// </summary>
// Rendering reads process-wide theme/motion state; stay alone like the other UI debug tests.
[NotInParallel]
public sealed class SubAgentCardBlockTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;

    private static UserMessage Prompt(string sessionId, string agent, string model) => new(
        "u-" + sessionId,
        sessionId,
        Start,
        "prompt",
        agent,
        model);

    private static ToolExecutionStartEvent ToolStart(string callId, string toolName, string args) =>
        ToolExecutionStartEvent.Create(callId, toolName, TestArgs.FromJson(args));

    [Test]
    public async Task Card_RendersParallelSubAgents_StatusTokensCostAndLastThreeTools()
    {
        var bus = new FakeEventBus();
        var block = new SubAgentCardBlock();
        using var feed = new SubAgentCardFeed(block, bus);

        await bus.PublishAsync(new AgentStartEvent(
            "sub-a",
            [Prompt("sub-a", "explore", "gpt-a")],
            Kind: SessionKind.Subagent) { Timestamp = Start });
        await bus.PublishAsync(new AgentStartEvent(
            "sub-b",
            [Prompt("sub-b", "plan", "gpt-b")],
            Kind: SessionKind.Subagent) { Timestamp = Start });

        string[] aTools = ["read", "grep", "glob", "list"];
        for (int i = 0; i < aTools.Length; i++)
        {
            string id = "a-call-" + i;
            await bus.PublishAsync(new MessageUpdateEvent(
                new ToolCallStartEvent(id, aTools[i]),
                AssistantMessage.Empty("sub-a", "gpt-a")) { Timestamp = Start.AddSeconds(1) });
            ToolExecutionStartEvent start = ToolStart(id, aTools[i], "{\"path\":\"src/a.cs\"}");
            start = start with { Timestamp = Start.AddSeconds(1) };
            await bus.PublishAsync(start);
            await bus.PublishAsync(new ToolExecutionEndEvent(id, ToolResult.Success("ok"), false)
            {
                Timestamp = Start.AddSeconds(1)
            });
        }

        await bus.PublishAsync(new SessionStatsEvent(
            "sub-a",
            new SessionMetadata(0.0012m, 120, 45, 0, 0, 0, 2, null, true)) { Timestamp = Start.AddSeconds(2) });
        await bus.PublishAsync(new MessageUpdateEvent(
            new ToolCallStartEvent("b-call-1", "bash"),
            AssistantMessage.Empty("sub-b", "gpt-b")) { Timestamp = Start.AddSeconds(1) });
        await bus.PublishAsync(new ToolExecutionStartEvent(
            "b-call-1",
            "bash",
            TestArgs.FromJson("{\"command\":\"ls\"}")) { Timestamp = Start.AddSeconds(1) });
        await bus.PublishAsync(new ToolExecutionEndEvent("b-call-1", ToolResult.Success("ok"), false)
        {
            Timestamp = Start.AddSeconds(1)
        });
        await bus.PublishAsync(new SessionStatsEvent(
            "sub-b",
            new SessionMetadata(0.0004m, 40, 10, 0, 0, 0, 2, null, true)) { Timestamp = Start.AddSeconds(2) });
        await bus.PublishAsync(new MessageStartEvent(AssistantMessage.Empty("sub-a", "gpt-a"))
        {
            Timestamp = Start.AddSeconds(2)
        });
        await bus.PublishAsync(new MessageUpdateEvent(
            new TextDeltaEvent("t1", "streamed note"),
            AssistantMessage.Empty("sub-a", "gpt-a")) { Timestamp = Start.AddSeconds(2) });
        await bus.PublishAsync(new MessageEndEvent(AssistantMessage.Empty("sub-a", "gpt-a"))
        {
            Timestamp = Start.AddSeconds(2)
        });
        await bus.PublishAsync(new AgentEndEvent([AssistantMessage.Empty("sub-b", "gpt-b")])
        {
            Timestamp = Start.AddSeconds(2)
        });

        string art = TestRender.Art(block, 120, 12);
        await Assert.That(art).Contains("explore");
        await Assert.That(art).Contains("gpt-a");
        await Assert.That(art).Contains("plan");
        await Assert.That(art).Contains("gpt-b");
        await Assert.That(art).Contains("120↑ 45↓");
        await Assert.That(art).Contains("$0.0012");
        await Assert.That(art).Contains("2.0s");
        // Only the last three tool calls survive per child.
        await Assert.That(art).Contains("grep");
        await Assert.That(art).Contains("glob");
        await Assert.That(art).Contains("list");
        await Assert.That(art.Contains("read")).IsFalse();
        await Assert.That(art).Contains("bash");
        await Assert.That(art).Contains("1 done");
        await Assert.That(block.Tracker.Count).IsEqualTo(2);
        await Assert.That(block.HandleKey(new UiKey(UiKeyCode.Enter))).IsTrue();
        string transcript = TestRender.Art(block, 120, 12);
        await Assert.That(transcript).Contains("streamed note");
    }

    [Test]
    public async Task Card_IsCollapsible_AndSpaceToggles()
    {
        var block = new SubAgentCardBlock();
        block.Tracker.StartSubAgent("sub-a", "explore", "gpt-a", Start);
        block.Tracker.NoteToolStart("sub-a", "read", "src/a.cs", "c1", Start);
        string expanded = TestRender.Art(block, 80, 6);
        await Assert.That(expanded).Contains("explore");
        await Assert.That(block.IsExpanded).IsTrue();
        await Assert.That(block.HasCollapsibleContent(80)).IsTrue();

        await Assert.That(block.HandleKey(new UiKey(UiKeyCode.Char, Character: ' '))).IsTrue();
        string collapsed = TestRender.Art(block, 80, 6);
        await Assert.That(block.IsExpanded).IsFalse();
        await Assert.That(collapsed).Contains("subagents (1)");
        await Assert.That(collapsed.Contains("explore")).IsFalse();
        await Assert.That(block.Measure(80).MinLines).IsEqualTo(1);
    }

    [Test]
    public async Task Card_EnterOpensTranscript_EscReturns_AndClickOpensRow()
    {
        var block = new SubAgentCardBlock();
        block.Tracker.StartSubAgent("sub-a", "explore", "gpt-a", Start);
        block.Tracker.StartSubAgent("sub-b", "plan", "gpt-b", Start);
        block.Tracker.AppendTranscriptLine("sub-a", "found parsers");
        block.Tracker.AppendTranscriptLine("sub-b", "plan ready");
        _ = TestRender.Art(block, 100, 8);

        await Assert.That(block.HandleKey(new UiKey(UiKeyCode.Enter))).IsTrue();
        await Assert.That(block.IsTranscriptOpen).IsTrue();
        await Assert.That(block.OpenTranscriptSessionId).IsEqualTo("sub-a");
        string transcript = TestRender.Art(block, 100, 8);
        await Assert.That(transcript).Contains("found parsers");
        await Assert.That(transcript).Contains("Esc back");

        await Assert.That(block.HandleKey(new UiKey(UiKeyCode.Escape))).IsTrue();
        await Assert.That(block.IsTranscriptOpen).IsFalse();
        string back = TestRender.Art(block, 100, 8);
        await Assert.That(back).Contains("explore");
        await Assert.That(back).Contains("plan");

        await Assert.That(block.TryGetRowRect("sub-b", out Rect row)).IsTrue();
        await Assert.That(block.HandleClick(row.X + 2, row.Y)).IsTrue();
        await Assert.That(block.OpenTranscriptSessionId).IsEqualTo("sub-b");
        string planTranscript = TestRender.Art(block, 100, 8);
        await Assert.That(planTranscript).Contains("plan ready");
        await Assert.That(planTranscript.Contains("found parsers")).IsFalse();
    }

    [Test]
    public async Task Bridge_AttachesSubAgentCard_AndFiltersParallelChildTraffic()
    {
        var bus = new FakeEventBus();
        var panel = new ChatTimelinePanel("chat", 20, 4);
        using var bridge = new ChatScreenBridge(bus, panel, new StatusViewModel(), autoSubscribe: false);

        await bridge.AcceptAsync(new AgentStartEvent(
            "parent",
            [],
            Kind: SessionKind.User) { Timestamp = Start });
        await bridge.AcceptAsync(new AgentStartEvent(
            "sub-a",
            [Prompt("sub-a", "explore", "gpt-a")],
            Kind: SessionKind.Subagent) { Timestamp = Start });
        await bridge.AcceptAsync(new AgentStartEvent(
            "sub-b",
            [Prompt("sub-b", "plan", "gpt-b")],
            Kind: SessionKind.Subagent) { Timestamp = Start });

        await Assert.That(panel.Timeline.Count).IsEqualTo(1);
        var card = (SubAgentCardBlock)panel.Timeline.BlockAt(0);
        string art = TestRender.Art(card, 100, 8);
        await Assert.That(art).Contains("explore");
        await Assert.That(art).Contains("plan");

        await bridge.AcceptAsync(new MessageStartEvent(
            AssistantMessage.Empty("sub-a", "gpt-a")) { Timestamp = Start.AddSeconds(1) });
        await Assert.That(panel.Timeline.Count).IsEqualTo(1);

        await Assert.That(bridge.TryRouteSubAgentCardKey(KeyEvent.Simple(KeyCode.Enter))).IsTrue();
        await Assert.That(card.IsTranscriptOpen).IsTrue();
        await Assert.That(bridge.TryRouteSubAgentCardKey(KeyEvent.Simple(KeyCode.Escape))).IsTrue();
        await Assert.That(card.IsTranscriptOpen).IsFalse();
    }

    [Test]
    public async Task Header_TokenAggregate_CountsAllChildSteps_AndNeverShrinksOnLateStats()
    {
        var block = new SubAgentCardBlock();
        using var feed = new SubAgentCardFeed(block, new FakeEventBus(), autoSubscribe: false);
        feed.Apply(new AgentStartEvent(
            "sub-a",
            [Prompt("sub-a", "explore", "gpt-a")],
            Kind: SessionKind.Subagent) { Timestamp = Start });
        feed.Apply(new MessageUpdateEvent(
            new StepFinishEvent(0, "stop", new Usage(12000, 200)),
            AssistantMessage.Empty("sub-a", "gpt-a")) { Timestamp = Start.AddSeconds(1) });
        feed.Apply(new MessageUpdateEvent(
            new StepFinishEvent(0, "stop", new Usage(14900, 300)),
            AssistantMessage.Empty("sub-a", "gpt-a")) { Timestamp = Start.AddSeconds(2) });

        string running = TestRender.Art(block, 120, 8);
        await Assert.That(running).Contains("26.9K↑ 500↓");

        // A late cumulative snapshot smaller than the step total must not shrink
        // the aggregate once the child finishes.
        feed.Apply(new SessionStatsEvent(
            "sub-a",
            new SessionMetadata(0.001m, 2500, 100, 0, 0, 0, 1, null, true)) { Timestamp = Start.AddSeconds(3) });
        feed.Apply(new AgentEndEvent([AssistantMessage.Empty("sub-a", "gpt-a")])
        {
            Timestamp = Start.AddSeconds(4)
        });
        string done = TestRender.Art(block, 120, 8);
        await Assert.That(done).Contains("26.9K↑ 500↓");
        await Assert.That(done).Contains("1 done");

        feed.Apply(new SessionStatsEvent(
            "sub-a",
            new SessionMetadata(0.002m, 30000, 600, 0, 0, 0, 2, null, true)) { Timestamp = Start.AddSeconds(5) });
        string grown = TestRender.Art(block, 120, 8);
        await Assert.That(grown).Contains("30.0K↑ 600↓");
    }

    [Test]
    public async Task Bridge_ChildEvents_NeverOverwriteParentFooterOrOpenParentCards()
    {
        var bus = new FakeEventBus();
        var panel = new ChatTimelinePanel("chat", 20, 4);
        var status = new StatusViewModel { Model = "m" };
        using var bridge = new ChatScreenBridge(bus, panel, status, autoSubscribe: false);

        await bridge.AcceptAsync(new AgentStartEvent("parent", [], Kind: SessionKind.User) { Timestamp = Start });
        await bridge.AcceptAsync(new SessionStatsEvent(
            "parent",
            new SessionMetadata(0.0021m, 12400, 5200, 0, 9300, 1200, 3, null, true)) { Timestamp = Start.AddSeconds(1) });
        string? tokensBefore = status.Tokens;
        string? cacheBefore = status.Cache;
        string? costBefore = status.Cost;
        await Assert.That(cacheBefore).Contains("cache 41%");
        await Assert.That(costBefore).IsEqualTo("$0.0021");

        await bridge.AcceptAsync(new AgentStartEvent(
            "sub-a",
            [Prompt("sub-a", "explore", "gpt-a")],
            Kind: SessionKind.Subagent) { Timestamp = Start.AddSeconds(2) });
        await bridge.AcceptAsync(new MessageUpdateEvent(
            new StepFinishEvent(0, "stop", new Usage(200, 50)),
            AssistantMessage.Empty("sub-a", "gpt-a")) { Timestamp = Start.AddSeconds(3) });
        await bridge.AcceptAsync(new SessionStatsEvent(
            "sub-a",
            new SessionMetadata(0.0001m, 2500, 90, 0, 0, 0, 1, null, true)) { Timestamp = Start.AddSeconds(4) });
        await bridge.AcceptAsync(new MessageUpdateEvent(
            new ToolCallStartEvent("child-read", "read"),
            AssistantMessage.Empty("sub-a", "gpt-a")) { Timestamp = Start.AddSeconds(5) });
        await bridge.AcceptAsync(new ToolExecutionStartEvent(
            "child-read", "read", TestArgs.FromJson("{\"path\":\"a.cs\"}")) { Timestamp = Start.AddSeconds(5) });
        await bridge.AcceptAsync(new ToolExecutionEndEvent(
            "child-read", ToolResult.Success("body"), false) { Timestamp = Start.AddSeconds(6) });
        await bridge.AcceptAsync(new AgentEndEvent([AssistantMessage.Empty("sub-a", "gpt-a")])
        {
            Timestamp = Start.AddSeconds(7)
        });

        await Assert.That(status.Tokens).IsEqualTo(tokensBefore);
        await Assert.That(status.Cache).IsEqualTo(cacheBefore);
        await Assert.That(status.Cost).IsEqualTo(costBefore);
        await Assert.That(status.Mode).IsEqualTo(StatusBarMode.Running);
        for (int i = 0; i < panel.Timeline.Count; i++)
        {
            await Assert.That(panel.Timeline.BlockAt(i) is ToolCallBlock).IsFalse();
        }
    }

    [Test]
    public async Task Bridge_CollapsesSeparateTaskCards_ForForegroundAndBackgroundTasks()
    {
        var bus = new FakeEventBus();
        var panel = new ChatTimelinePanel("chat", 20, 4);
        using var bridge = new ChatScreenBridge(bus, panel, new StatusViewModel(), autoSubscribe: false);

        await bridge.AcceptAsync(new AgentStartEvent("parent", [], Kind: SessionKind.User) { Timestamp = Start });
        // Foreground: task tool card opens, then its child starts.
        await bridge.AcceptAsync(new ToolExecutionStartEvent(
            "task-fg", "task", TestArgs.FromJson("{\"agent\":\"explore\",\"prompt\":\"x\"}")) { Timestamp = Start.AddSeconds(1) });
        await bridge.AcceptAsync(new AgentStartEvent(
            "sub-fg",
            [Prompt("sub-fg", "explore", "gpt-a")],
            Kind: SessionKind.Subagent) { Timestamp = Start.AddSeconds(2) });
        await bridge.AcceptAsync(new ToolExecutionEndEvent(
            "task-fg", ToolResult.Success("done"), false) { Timestamp = Start.AddSeconds(3) });

        await Assert.That(panel.Timeline.Count).IsEqualTo(1);
        await Assert.That(panel.Timeline.BlockAt(0)).IsTypeOf<SubAgentCardBlock>();

        // Background: task tool card finishes before its child announces.
        await bridge.AcceptAsync(new ToolExecutionStartEvent(
            "task-bg", "task", TestArgs.FromJson("{\"agent\":\"plan\",\"prompt\":\"y\",\"background\":true}")) { Timestamp = Start.AddSeconds(4) });
        await bridge.AcceptAsync(new ToolExecutionEndEvent(
            "task-bg", ToolResult.Success("[started in background]"), false) { Timestamp = Start.AddSeconds(5) });
        await bridge.AcceptAsync(new AgentStartEvent(
            "sub-bg",
            [Prompt("sub-bg", "plan", "gpt-b")],
            Kind: SessionKind.Subagent) { Timestamp = Start.AddSeconds(6) });

        await Assert.That(panel.Timeline.Count).IsEqualTo(1);
        await Assert.That(panel.Timeline.BlockAt(0)).IsTypeOf<SubAgentCardBlock>();
        var card = (SubAgentCardBlock)panel.Timeline.BlockAt(0);
        string art = TestRender.Art(card, 120, 12);
        await Assert.That(art).Contains("subagents (2)");
        await Assert.That(art).DoesNotContain("task [ok]");
        await Assert.That(art).DoesNotContain("✔ task");
    }

    [Test]
    public async Task Bridge_LiveSecondSubAgent_AfterFirstFrame_GrowsCardAndShowsBothRows()
    {
        var bus = new FakeEventBus();
        var panel = new ChatTimelinePanel("chat", 20, 4);
        using var bridge = new ChatScreenBridge(bus, panel, new StatusViewModel(), autoSubscribe: false);

        await bridge.AcceptAsync(new AgentStartEvent("parent", [], Kind: SessionKind.User) { Timestamp = Start });
        await bridge.AcceptAsync(new AgentStartEvent(
            "sub-a",
            [Prompt("sub-a", "explore", "gpt-a")],
            Kind: SessionKind.Subagent) { Timestamp = Start });

        VirtualizedChatTimeline timeline = panel.Timeline;
        _ = timeline.PrepareFrame(80, 12);
        var first = TestRender.Buffer(80, 12);
        timeline.Paint(first, new Rect(0, 0, 80, 12));
        string firstArt = TestRender.Art(first);
        await Assert.That(firstArt).Contains("explore");
        await Assert.That(firstArt).Contains("gpt-a");
        await Assert.That(firstArt).DoesNotContain("gpt-b");
        await Assert.That(timeline.BlockAt(0).Measure(80).MinLines).IsEqualTo(2);

        // A live second child starts after the first frame was laid out and
        // painted. The stale layout height used to clip its row off-screen.
        await bridge.AcceptAsync(new AgentStartEvent(
            "sub-b",
            [Prompt("sub-b", "plan", "gpt-b")],
            Kind: SessionKind.Subagent) { Timestamp = Start.AddSeconds(1) });

        _ = timeline.PrepareFrame(80, 12);
        var second = TestRender.Buffer(80, 12);
        timeline.Paint(second, new Rect(0, 0, 80, 12));
        string secondArt = TestRender.Art(second);

        await Assert.That(secondArt).Contains("subagents (2)");
        await Assert.That(secondArt).Contains("explore");
        await Assert.That(secondArt).Contains("gpt-a");
        await Assert.That(secondArt).Contains("plan");
        await Assert.That(secondArt).Contains("gpt-b");
        await Assert.That(timeline.BlockAt(0).Measure(80).MinLines).IsEqualTo(3);
    }

    [Test]
    public async Task UiDebugScenario_SecondSubAgentStartedAfterFirstFrame_ShowsBothRows()
    {
        const string json = """
            {
              "name": "parallel-subagents-live",
              "cols": 120,
              "rows": 30,
              "sidebar": false,
              "grid": true,
              "model": "gpt-x",
              "steps": [
                { "op": "subagentstart", "id": "sub-a", "name": "explore", "title": "gpt-a" },
                { "op": "frame" },
                { "op": "subagentstart", "id": "sub-b", "name": "plan", "title": "gpt-b" },
                { "op": "subagentend", "id": "sub-a" },
                { "op": "frame" }
              ]
            }
            """;
        var parsed = UiDebugScenarioParser.Parse(json);
        await Assert.That(parsed.IsSuccess).IsTrue();
        using var session = new UiDebugSession(parsed.Value);
        var run = session.Run();
        await Assert.That(run.IsSuccess).IsTrue();
        IReadOnlyList<UiDebugSnapshot> frames = run.Value;

        await Assert.That(frames.Count).IsEqualTo(2);
        string first = string.Join("\n", frames[0].Grid!);
        await Assert.That(first).Contains("explore");
        await Assert.That(first).DoesNotContain("plan");

        string second = string.Join("\n", frames[1].Grid!);
        await Assert.That(second).Contains("subagents (2)");
        await Assert.That(second).Contains("explore");
        await Assert.That(second).Contains("gpt-a");
        await Assert.That(second).Contains("plan");
        await Assert.That(second).Contains("gpt-b");
    }

    [Test]
    public async Task UiDebugScenario_ParallelSubAgents_CardAndTranscriptEnterBack()
    {
        const string json = """
            {
              "name": "parallel-subagents",
              "cols": 120,
              "rows": 30,
              "sidebar": false,
              "grid": true,
              "model": "gpt-x",
              "steps": [
                { "op": "subagentstart", "id": "sub-a", "name": "explore", "title": "gpt-a" },
                { "op": "subagentstart", "id": "sub-b", "name": "plan", "title": "gpt-b" },
                { "op": "subagenttool", "id": "sub-a", "tool": "read", "detail": "src/a.cs", "ms": 120 },
                { "op": "subagenttool", "id": "sub-b", "tool": "grep", "detail": "TODO", "ms": 45 },
                { "op": "subagentstats", "id": "sub-a", "inputTokens": 120, "outputTokens": 45, "costUsd": 0.0012 },
                { "op": "subagentstats", "id": "sub-b", "inputTokens": 40, "outputTokens": 10, "costUsd": 0.0004 },
                { "op": "subagenttranscript", "id": "sub-a", "text": "found parsers" },
                { "op": "tick", "ms": 2000 },
                { "op": "frame" },
                { "op": "key", "key": "enter" },
                { "op": "frame" },
                { "op": "key", "key": "escape" },
                { "op": "frame" }
              ]
            }
            """;
        var parsed = UiDebugScenarioParser.Parse(json);
        await Assert.That(parsed.IsSuccess).IsTrue();
        using var session = new UiDebugSession(parsed.Value);
        var run = session.Run();
        await Assert.That(run.IsSuccess).IsTrue();
        IReadOnlyList<UiDebugSnapshot> frames = run.Value;

        await Assert.That(frames.Count).IsEqualTo(3);
        await Assert.That(frames[0].Timeline.Blocks.Any(b => b.Kind == "sub-agent")).IsTrue();
        string card = string.Join("\n", frames[0].Grid!);
        await Assert.That(card).Contains("explore");
        await Assert.That(card).Contains("gpt-a");
        await Assert.That(card).Contains("plan");
        await Assert.That(card).Contains("gpt-b");
        await Assert.That(card).Contains("120↑ 45↓");
        await Assert.That(card).Contains("$0.0012");

        string transcript = string.Join("\n", frames[1].Grid!);
        await Assert.That(transcript).Contains("found parsers");
        await Assert.That(transcript).Contains("Esc back");

        string returned = string.Join("\n", frames[2].Grid!);
        await Assert.That(returned).Contains("explore");
        await Assert.That(returned.Contains("found parsers")).IsFalse();
    }
}
