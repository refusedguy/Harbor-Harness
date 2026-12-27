using System.Collections.Immutable;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Ui.App.Panels;
using Harbor.Abstractions.Models;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using Harbor.TestKit;

using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
using Harbor.Ui.Framework.Panels;
namespace Harbor.Ui.App.Tests;

/// <summary>
///     Tests for the composed entry point <see cref="HarborChatReducer.Update" />,
///     which delegates agent events to <see cref="HarborChatReducer.Reduce" /> and
///     hands every other message to <see cref="HarborAppReducer.Update" />.
/// </summary>
public class AppReducerTests
{
    [Test]
    public async Task AgentStartEvent_DelegatesToReduce_SetsRunningStatus()
    {
        var state = new HarborUiState();
        var result = HarborChatReducer.Update(state, new HarborAppMsg.Agent(TestEvents.AgentStart("s")));
        await Assert.That(result.State.Chat.Status).IsEqualTo("running");
        await Assert.That(result.State.Chat.IsAgentRunning).IsTrue();
        await Assert.That(result.State.Ui.ScrollOffset).IsEqualTo(0);
    }

    [Test]
    public async Task MessageStartEvent_DelegatesToReduce_SetsStreaming()
    {
        var state = new HarborUiState();
        var result = HarborChatReducer.Update(state, new HarborAppMsg.Agent(TestEvents.MessageStart(AssistantMessage.Empty("s", "m"))));
        await Assert.That(result.State.Chat.IsStreaming).IsTrue();
        await Assert.That(result.State.Chat.Status).IsEqualTo("running");
    }

    [Test]
    public async Task AgentEndEvent_DelegatesToReduce_SetsIdle()
    {
        var state = new HarborUiState { Chat = ChatDomainState.Empty with { IsAgentRunning = true } };
        var result = HarborChatReducer.Update(state, new HarborAppMsg.Agent(TestEvents.AgentEnd()));
        await Assert.That(result.State.Chat.Status).IsEqualTo("idle");
        await Assert.That(result.State.Chat.IsAgentRunning).IsFalse();
    }

    [Test]
    public async Task AgentErrorEvent_AddsErrorLineAndSetsStatus()
    {
        var state = new HarborUiState();
        var result = HarborChatReducer.Update(state, new HarborAppMsg.Agent(TestEvents.AgentError("oops")));
        await Assert.That(result.State.Chat.Lines.Length).IsEqualTo(1);
        await Assert.That(result.State.Chat.Lines[0].Role).IsEqualTo(ChatRole.Error);
        await Assert.That(result.State.Chat.Status).IsEqualTo("error");
    }

    [Test]
    public async Task KeyInput_Submit_AddsUserLineAndPromptsAgent()
    {
        var state = new HarborUiState { Ui = FrameworkUiState.Empty,
        Workspace = HarborWorkspaceState.Empty with { Input = new InputModel("hello", [], -1) } };
        var result = HarborChatReducer.Update(state, new HarborAppMsg.KeyInput(ChatAction.Submit, new UiKey(UiKeyCode.Enter)));
        await Assert.That(result.State.Chat.Lines.Length).IsEqualTo(1);
        await Assert.That(result.State.Chat.Lines[0].Role).IsEqualTo(ChatRole.User);
        await Assert.That(result.State.Chat.Lines[0].Text).IsEqualTo("hello");
        await Assert.That(result.Effect).IsNotEqualTo(new HarborEffect.None());
    }

    [Test]
    public async Task Viewport_UpdatesViewportLines()
    {
        var state = new HarborUiState();
        var result = HarborChatReducer.Update(state, new HarborAppMsg.Viewport(42));
        await Assert.That(result.State.Ui.ViewportLines).IsEqualTo(42);
    }

    [Test]
    public async Task TogglePanel_HidesVisiblePanel()
    {
        var state = new HarborUiState
        {
            Ui = FrameworkUiState.Empty with {
                PanelOrder = ["p1"]
            },
            Workspace = HarborWorkspaceState.Empty with {
                PanelStates = ImmutableDictionary<string, TuiPanelState>.Empty.SetItem("p1", TuiPanelState.Visible)
            }
        };
        var result = HarborChatReducer.Update(state, new HarborAppMsg.TogglePanel("p1"));
        await Assert.That(result.State.Workspace.PanelStates["p1"]).IsEqualTo(TuiPanelState.Hidden);
    }

    [Test]
    public async Task ScrollResetToTail_PinsScrollAndSnapshotsWasRunning()
    {
        var state = new HarborUiState { Ui = FrameworkUiState.Empty with { ScrollOffset = 10 } };
        var result = HarborChatReducer.Update(state, new HarborAppMsg.ScrollResetToTail());
        await Assert.That(result.State.Ui.ScrollOffset).IsEqualTo(0);
        // WasRunning mirrors IsAgentRunning (rising-edge invariant) instead
        // of being forced true — see UiReducerRegressionTests.
        await Assert.That(result.State.Chat.WasRunning).IsFalse();

        var running = HarborChatReducer.Update(
            new HarborUiState { Chat = ChatDomainState.Empty with { IsAgentRunning = true } },
            new HarborAppMsg.ScrollResetToTail());
        await Assert.That(running.State.Chat.WasRunning).IsTrue();
    }
}
