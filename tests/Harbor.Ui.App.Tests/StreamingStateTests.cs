using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Ui.App.State;
using Harbor.Ui.App.Streaming;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Ui.App.Tests;

/// <summary>
///     ADR-088 S14: renderer-neutral streaming state — tool-card lifecycle,
///     read-group coalescing, task child runs, sub-agent feed and the
///     store-backed StreamingUiState slice.
/// </summary>
public sealed class StreamingStateTests
{
    private static ToolCardEnsureResult Ensure(ToolCardStream stream, string id, string tool, string summary = "")
        => stream.EnsureCard(id, tool, summary, argsFull: null, restampStarted: false, neighbor: ReadGroupNeighbor.None);

    [Test]
    public async Task ToolCards_OwnLifecycleRestampErrorStopAndLateEnd()
    {
        var stream = new ToolCardStream();
        ToolCardEnsureResult created = Ensure(stream, "t1", "bash", "{\"cmd\":\"ls\"}");
        await Assert.That(created.Created).IsTrue();
        await Assert.That(created.Placement).IsEqualTo(ToolCardPlacement.AppendCard);
        await Assert.That(created.Card.Status).IsEqualTo(ToolCallState.Running);
        await Assert.That(stream.IsKnownCard("t1")).IsTrue();

        ToolCardEnsureResult existing = stream.EnsureCard("t1", "bash", "{\"cmd\":\"ls\"}", argsFull: null, restampStarted: true, neighbor: ReadGroupNeighbor.None);
        await Assert.That(existing.Created).IsFalse();
        await Assert.That(existing.Restamped).IsTrue();

        ToolCardCompletionResult done = stream.CompleteCard("t1", ToolResult.Success("file body"), TimeSpan.FromMilliseconds(120));
        await Assert.That(done.Handled).IsTrue();
        await Assert.That(done.TaskFinished).IsFalse();
        await Assert.That(done.Card!.Status).IsEqualTo(ToolCallState.Success);
        await Assert.That(done.Card.Body.Value.Output).IsEqualTo("file body");
        await Assert.That(done.Card.Body.Value.Duration).IsEqualTo(TimeSpan.FromMilliseconds(120));
        await Assert.That(stream.IsKnownCard("t1")).IsFalse();

        // First terminal wins: a late end/complete cannot resurrect a stopped card.
        _ = Ensure(stream, "t2", "read", "a.cs");
        IReadOnlyList<ToolCallCardState> stopped = stream.StopRunningCalls(ToolCallState.Cancelled, "cancelled by user");
        await Assert.That(stopped.Count).IsEqualTo(1);
        await Assert.That(stopped[0].Status).IsEqualTo(ToolCallState.Cancelled);
        await Assert.That(stopped[0].LiveSuffix).IsNull();
        _ = stream.StopRunningCalls(ToolCallState.TimedOut, "late");
        await Assert.That(stopped[0].Status).IsEqualTo(ToolCallState.Cancelled);
        ToolCardCompletionResult late = stream.CompleteCard("t2", ToolResult.Success("late"), TimeSpan.Zero);
        await Assert.That(late.Handled).IsTrue();
        await Assert.That(stopped[0].Status).IsEqualTo(ToolCallState.Cancelled);
        await Assert.That(stopped[0].Body.Value.Output).IsEqualTo("cancelled by user");

        // Agent-level error creates a collapsed error card.
        ToolCardErrorResult error = stream.CompleteError("err-0", "error", "boom", "boom full text");
        await Assert.That(error.Handled).IsTrue();
        await Assert.That(error.NewCard!.Value.Created).IsTrue();
        await Assert.That(error.Card!.Status).IsEqualTo(ToolCallState.Error);
        await Assert.That(error.Card.Body.Value.Output).IsEqualTo("boom full text");
        await Assert.That(error.Card.IsExpanded).IsFalse();
        await Assert.That(stream.IsKnownCard("err-0")).IsFalse();
    }

    [Test]
    public async Task ReadGroup_CoalescesConsecutiveReadOnlyCardsAndToggles()
    {
        var stream = new ToolCardStream();
        ToolCardEnsureResult first = Ensure(stream, "r1", "read", "a.cs");
        await Assert.That(first.Placement).IsEqualTo(ToolCardPlacement.AppendCard);

        ToolCardEnsureResult second = stream.EnsureCard(
            "r2",
            "grep",
            "x",
            argsFull: null,
            restampStarted: false,
            neighbor: ReadGroupNeighbor.OfReadOnlyCard("r1", "read"));
        await Assert.That(second.Placement).IsEqualTo(ToolCardPlacement.CreateReadGroup);
        await Assert.That(second.PreviousCardId).IsEqualTo("r1");
        await Assert.That(second.Group).IsNotNull();
        await Assert.That(second.Group!.Members.Count).IsEqualTo(2);
        await Assert.That(second.Group.HeaderText()).Contains("1 read");
        await Assert.That(second.Group.HeaderText()).Contains("1 search");

        ToolCardEnsureResult third = stream.EnsureCard(
            "r3",
            "ripgrep",
            "y",
            argsFull: null,
            restampStarted: false,
            neighbor: ReadGroupNeighbor.OfGroup(second.GroupId!));
        await Assert.That(third.Placement).IsEqualTo(ToolCardPlacement.JoinReadGroup);
        await Assert.That(third.Group!.Members.Count).IsEqualTo(3);
        await Assert.That(third.Group.HeaderText()).Contains("2 search");
        await Assert.That(third.Group.ContainsMember("r2")).IsTrue();

        third.Group.ToggleExpanded();
        await Assert.That(third.Group.IsExpanded).IsTrue();
        third.Group.SetExpanded(false);
        await Assert.That(third.Group.IsExpanded).IsFalse();
        await Assert.That(stream.Groups.Count()).IsEqualTo(1);
    }

    [Test]
    public async Task TaskCard_OwnsChildRunsRetryTextAndFinish()
    {
        var stream = new ToolCardStream();
        ToolCardEnsureResult task = Ensure(stream, "task1", "task", "{\"agent\":\"explore\"}");
        await Assert.That(task.Placement).IsEqualTo(ToolCardPlacement.AppendTaskCard);
        await Assert.That(stream.TryGetRunningTask(out string runningId)).IsTrue();
        await Assert.That(runningId).IsEqualTo("task1");

        await Assert.That(stream.NoteSubagentStart("task1", "abcdefghijkl")).IsTrue();
        await Assert.That(stream.NoteTaskChildStart("task1", "c1", "read", "path a.cs")).IsTrue();
        await Assert.That(task.Card.LiveSuffix).Contains("› read");
        await Assert.That(task.Card.LiveSuffixIsError).IsFalse();

        await Assert.That(stream.NoteTaskRetry("task1", 1, 3)).IsTrue();
        await Assert.That(task.Card.LiveSuffix).Contains("1/3");
        await Assert.That(task.Card.LiveSuffixIsError).IsTrue();

        await Assert.That(stream.NoteTaskChildEnd("task1", "c1", isError: false, elapsed: TimeSpan.FromMilliseconds(50))).IsTrue();
        await Assert.That(task.Card.LiveSuffix).IsEqualTo("· 1 toolcall");
        await Assert.That(task.Card.LiveSuffixIsError).IsFalse();

        stream.AppendTaskText("task1", "secret child text");
        await Assert.That(task.Card.LiveSuffix).IsEqualTo("· 1 toolcall");
        await Assert.That(stream.FlushTaskText("task1")).IsTrue();
        TaskCardState state = stream.TryGetTask("task1")!;
        await Assert.That(state.Transcript.ToString()).Contains("secret child text");
        await Assert.That(state.Transcript.ToString()).Contains("⚙ read path a.cs → ok");

        ToolCardCompletionResult finished = stream.CompleteCard("task1", ToolResult.Success("final answer"), TimeSpan.FromSeconds(2));
        await Assert.That(finished.Handled).IsTrue();
        await Assert.That(finished.TaskFinished).IsTrue();
        await Assert.That(finished.Card!.IsExpanded).IsFalse();
        await Assert.That(finished.Card.LiveSuffix).IsEqualTo("· 1 toolcall");
        await Assert.That(finished.Card.Body.Value.Output).Contains("secret child text");
        await Assert.That(finished.Card.Body.Value.Output).Contains("final answer");
        await Assert.That(stream.IsKnownCard("task1")).IsFalse();
        await Assert.That(stream.TryGetTask("task1")).IsNull();
    }

    [Test]
    public async Task StreamingController_PublishesSnapshotsToLocalAndSharedStore()
    {
        var store = HarborAppReducer.CreateStore();
        var controller = new StreamingController(store);
        _ = controller.Cards.EnsureCard("t1", "edit", "f.cs", argsFull: "full", restampStarted: false, neighbor: ReadGroupNeighbor.None);
        controller.Cards.CompleteCard("t1", ToolResult.Success("ok"), TimeSpan.FromMilliseconds(5));
        _ = controller.Cards.EnsureCard("r1", "read", "a.cs", argsFull: null, restampStarted: false, neighbor: ReadGroupNeighbor.None);
        _ = controller.Cards.EnsureCard("r2", "read", "b.cs", argsFull: null, restampStarted: false, neighbor: ReadGroupNeighbor.OfReadOnlyCard("r1", "read"));
        controller.Agent.OnAgentStart("parent");
        _ = controller.Publish();

        StreamingUiState slice = store.State.Streaming;
        await Assert.That(slice.ParentSessionId).IsEqualTo("parent");
        await Assert.That(slice.ToolCards.Length).IsEqualTo(2);
        await Assert.That(slice.ToolCards[0].ToolName).IsEqualTo("read");
        await Assert.That(slice.FindToolCard("r2")!.IsExpanded).IsFalse();
        await Assert.That(slice.FindReadGroup(slice.ReadGroups[0].Id)!.Members.Length).IsEqualTo(2);
        await Assert.That(slice.ReadGroups[0].HeaderText).Contains("2 read");

        // Reducer contract: Replace folds, Reset clears, unknown message is a no-op.
        var reduced = StreamingReducer.Reduce(StreamingUiState.Empty, new StreamingMsg.Replace(slice));
        await Assert.That(reduced.ToolCards.Length).IsEqualTo(2);
        await Assert.That(StreamingReducer.Reduce(reduced, new StreamingMsg.Reset()).ToolCards.IsEmpty).IsTrue();

        // Standalone controller keeps the same snapshot locally.
        var local = new StreamingController();
        local.Agent.OnSessionChanged("p2");
        StreamingUiState localSlice = local.Publish();
        await Assert.That(local.State.ParentSessionId).IsEqualTo("p2");
        await Assert.That(localSlice.ParentSessionId).IsEqualTo("p2");
        await Assert.That(local.State.FindSubAgent("missing")).IsNull();
    }

    [Test]
    public async Task AgentEventAdaptation_GatesChildTrafficAndSequencesErrorCards()
    {
        var stream = new ToolCardStream();
        var subAgents = new SubAgentCardTracker();
        var adaptation = new AgentEventAdaptationState();
        subAgents.StartSubAgent("child", "explore", "m", DateTimeOffset.UnixEpoch);
        adaptation.OnAgentStart("parent");

        await Assert.That(adaptation.ParentSessionId).IsEqualTo("parent");
        await Assert.That(adaptation.IsChildSession("parent", subAgents)).IsFalse();
        await Assert.That(adaptation.IsChildSession("child", subAgents)).IsTrue();
        await Assert.That(adaptation.IsForeignChild("child", subAgents, stream)).IsTrue();
        await Assert.That(adaptation.IsForeignChild("parent", subAgents, stream)).IsFalse();
        await Assert.That(adaptation.IsForeignTurn(new TurnEndEvent(AssistantMessage.Empty("child", "m"), [], "child"), subAgents, stream)).IsTrue();

        AgentEndEvent childEnd = new([AssistantMessage.Empty("child", "m")], Cancelled: false);
        await Assert.That(adaptation.IsForeignAgentEnd(childEnd, subAgents, stream)).IsTrue();
        AgentEndEvent parentEnd = new([AssistantMessage.Empty("parent", "m")], Cancelled: false);
        await Assert.That(adaptation.IsForeignAgentEnd(parentEnd, subAgents, stream)).IsFalse();

        await Assert.That(adaptation.NewErrorCardId()).IsEqualTo("err-0");
        await Assert.That(adaptation.NewErrorCardId()).IsEqualTo("err-1");
        await Assert.That(adaptation.ErrorCardSeq).IsEqualTo(2);
        await Assert.That(AgentEventAdaptationState.ErrorBlurb("first line\nsecond")).IsEqualTo("first line");
        await Assert.That(AgentEventAdaptationState.ErrorBlurb(new string('x', 250)).Length).IsEqualTo(201);

        adaptation.NoteToolRetryShown();
        await Assert.That(adaptation.ToolRetryShown).IsTrue();
        adaptation.ClearToolRetryShown();
        await Assert.That(adaptation.ToolRetryShown).IsFalse();
        adaptation.NoteAgentError();
        await Assert.That(adaptation.RunHadError).IsTrue();
        adaptation.OnAgentStart("next");
        await Assert.That(adaptation.RunHadError).IsFalse();
        adaptation.OnSessionChanged("switched");
        await Assert.That(adaptation.ParentSessionId).IsEqualTo("switched");
    }
}
