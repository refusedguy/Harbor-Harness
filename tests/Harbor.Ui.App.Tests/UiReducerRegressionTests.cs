using System.Collections.Immutable;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Ui.App.Panels;
using TUnit.Assertions;
using Harbor.TestKit;

using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
using Harbor.Ui.Framework.Panels;
namespace Harbor.Ui.App.Tests;

/// <summary>
///     #92: reducer state regressions. Each test drives <see cref="HarborChatReducer.Update" />
///     through the honest path (no white-box calls) and pins the fixed behavior.
/// </summary>
public class UiReducerRegressionTests
{
    [Test]
    public async Task AgentEnd_AfterError_PreservesErrorStatus()
    {
        var state = new HarborUiState();
        var errored = HarborChatReducer.Update(state, new HarborAppMsg.Agent(TestEvents.AgentError("oops")));
        var ended = HarborChatReducer.Update(errored.State, new HarborAppMsg.Agent(TestEvents.AgentEnd()));

        await Assert.That(ended.State.Chat.Status).IsEqualTo("error");
        await Assert.That(ended.State.Chat.IsAgentRunning).IsFalse();
    }

    [Test]
    public async Task ScrollResetToTail_PreservesRisingEdge()
    {
        // Idle store must not fabricate WasRunning — otherwise the next run
        // start produces no rising edge and renderers never snap to tail.
        var idle = HarborChatReducer.Update(new HarborUiState(), new HarborAppMsg.ScrollResetToTail());
        await Assert.That(idle.State.Chat.WasRunning).IsFalse();

        var running = HarborChatReducer.Update(new HarborUiState { Chat = ChatDomainState.Empty with { IsAgentRunning = true } }, new HarborAppMsg.ScrollResetToTail());
        await Assert.That(running.State.Chat.WasRunning).IsTrue();
    }

    [Test]
    public async Task Abort_FoldsStreamedTextBeforeClearing()
    {
        var state = new HarborUiState();
        state = HarborChatReducer.Update(state, new HarborAppMsg.Agent(TestEvents.MessageStart(AssistantMessage.Empty("s", "m")))).State;
        state = HarborChatReducer.Update(state, new HarborAppMsg.Agent(
            TestEvents.TextDeltaUpdate("m", new string('x', 300), AssistantMessage.Empty("s", "m")))).State;

        var aborted = HarborChatReducer.Update(state, new HarborAppMsg.KeyInput(ChatAction.Abort, new UiKey(UiKeyCode.Enter)));

        var texts = aborted.State.Chat.Lines.Select(l => l.Text).ToList();
        await Assert.That(texts.Any(t => t.Contains(new string('x', 10)))).IsTrue();
        await Assert.That(texts.Any(t => t.Contains("Aborted."))).IsTrue();
        await Assert.That(aborted.State.Chat.Active.TextBuffer).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task AgentStart_ReplaysAllRoles_OnEmptyStore()
    {
        var assistant = AssistantMessage.Empty("s", "m") with
        {
            Parts = new ContentPart[] { new TextPart("hello there") }
        };
        var history = new AgentMessage[]
        {
            TestMessages.User("hi", id: "u1", sessionId: "s", model: "m"),
            assistant,
            TestMessages.ToolResult(new[] { new ToolResultEntry("tc1", "read", "file contents", false) }, id: "t1", sessionId: "s"),
        };
        var started = HarborChatReducer.Update(new HarborUiState(), new HarborAppMsg.Agent(TestEvents.AgentStart("s", history)));

        await Assert.That(started.State.Chat.Lines.Count(l => l.Role == ChatRole.User && l.Text == "hi")).IsEqualTo(1);
        await Assert.That(started.State.Chat.Lines.Any(l => l.Role == ChatRole.Assistant && l.Text.Contains("hello there"))).IsTrue();
        await Assert.That(started.State.Chat.Lines.Any(l => l.Role == ChatRole.ToolResult && l.Text.Contains("file contents"))).IsTrue();
    }

    [Test]
    public async Task PanelLifecycle_StaysInUiStateAndNeverAddsTranscriptLines()
    {
        var store = HarborAppReducer.CreateStore();
        _ = store.Dispatch(new HarborAppMsg.SeedPanels(
            ImmutableArray.Create("help"),
            ImmutableDictionary<string, TuiPanelState>.Empty.Add("help", TuiPanelState.Hidden),
            ImmutableDictionary<string, int>.Empty.Add("help", 48)));
        int linesBefore = store.State.Chat.Lines.Length;
        _ = store.Dispatch(new HarborAppMsg.TogglePanel("help"));
        await Assert.That(store.State.Workspace.PanelStates["help"]).IsEqualTo(TuiPanelState.Visible);
        _ = store.Dispatch(new HarborAppMsg.FocusPanel("help"));
        await Assert.That(store.State.Workspace.PanelStates["help"]).IsEqualTo(TuiPanelState.Focused);
        _ = store.Dispatch(new HarborAppMsg.FocusPanel(null));
        _ = store.Dispatch(new HarborAppMsg.TogglePanel("help"));

        await Assert.That(store.State.Chat.Lines.Length).IsEqualTo(linesBefore);
        await Assert.That(store.State.Workspace.PanelStates["help"]).IsEqualTo(TuiPanelState.Hidden);
        await Assert.That(store.State.Ui.FocusedPanelId).IsNull();
        await Assert.That(store.State.Chat.Lines.Any(line => line.Role == ChatRole.System)).IsFalse();
    }

    [Test]
    public async Task SubmitEcho_NormalPath_AddsLineOnce()
    {
        // Common order: local echo first, AgentStart replay skipped wholesale
        // on the non-empty store — still exactly one echo.
        var submitted = HarborChatReducer.Update(
            new HarborUiState { Ui = FrameworkUiState.Empty,
            Workspace = HarborWorkspaceState.Empty with { Input = new InputModel("hi", [], -1) } },
            new HarborAppMsg.KeyInput(ChatAction.Submit, new UiKey(UiKeyCode.Enter)));
        var history = new AgentMessage[]
        {
            TestMessages.User("hi", id: "u1", sessionId: "s", model: "m"),
        };
        var started = HarborChatReducer.Update(submitted.State, new HarborAppMsg.Agent(TestEvents.AgentStart("s", history)));

        await Assert.That(started.State.Chat.Lines.Count(l => l.Role == ChatRole.User && l.Text == "hi")).IsEqualTo(1);
    }
}
