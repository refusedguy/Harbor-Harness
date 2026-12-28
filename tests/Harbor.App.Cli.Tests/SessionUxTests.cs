using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Tui.CellForge.Host.Commands;
using Harbor.Storage.Memory;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering.Input;
using Harbor.Ui.Framework.Rendering.Widgets;
using TUnit.Assertions;
using MouseButton = Harbor.Tui.CellForge.Input.MouseButton;

using Harbor.Ui.App.State;
namespace Harbor.App.Cli.Tests;

/// <summary>
///     Session switch/new/tab UX and abort/quit gesture UX of the CellForge REPL.
/// </summary>
public class SessionUxTests
{
    [Test]
    public async Task SessionSwitch_RestoresPerSessionScroll_ClearsSelectionUnreadAndQueue_AndUpdatesTitle()
    {
        var store = new MemorySessionStore();
        Session createdA = (await store.CreateAsync("/tmp", "code", "test", "test-model")).Value;
        Session a = createdA with { Title = "Alpha" };
        _ = await store.UpdateAsync(a);
        _ = await store.AppendMessageAsync(a.Id, TestMessages.User("ALPHA-HISTORY", sessionId: a.Id));

        Session createdB = (await store.CreateAsync("/tmp", "code", "test", "test-model")).Value;
        Session b = createdB with { Title = "Beta" };
        _ = await store.UpdateAsync(b);
        _ = await store.AppendMessageAsync(b.Id, TestMessages.User("BETA-HISTORY", sessionId: b.Id));

        using var rig = ReplTestRig.Create(sessionStore: store, session: a);
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.OpenTab(new SessionTab(SessionId.Create(a.Id), "Alpha")));
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.OpenTab(new SessionTab(SessionId.Create(b.Id), "Beta")));
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.MarkTabUnread(SessionId.Create(a.Id), IsError: true));
        await Assert.That(rig.Runner._replStore.State.Chat.TabStrip.Find(SessionId.Create(a.Id))!.HasUnread).IsTrue();

        await rig.Runner.Sessions.SwitchToSessionAsync(b.Id, CancellationToken.None);
        await Assert.That(rig.Runner.SessionModel.Id).IsEqualTo(b.Id);
        await Assert.That(rig.Runner._replStore.State.Chat.Lines.Any(l => l.Text.Contains("BETA-HISTORY", StringComparison.Ordinal))).IsTrue();
        await Assert.That(rig.Runner._replStore.State.Chat.TabStrip.Find(SessionId.Create(a.Id))!.HasUnread).IsFalse();
        await Assert.That(rig.Runner._replStore.State.Chat.TabStrip.Find(SessionId.Create(b.Id))!.HasUnread).IsFalse();

        rig.Backend.Reset();
        rig.ScreenSession.BeginFrame();
        await rig.ScreenSession.FlushFrameAsync();
        await Assert.That(rig.Backend.Text).Contains("Beta");
        await Assert.That(rig.Backend.Text).Contains("○ idle");

        Measure(rig, viewport: 5, total: 100);
        for (int i = 0; i < 6; i++)
        {
            _ = rig.Runner._replStore.Dispatch(VirtualizedChatTimeline.LineUpMsg());
        }

        await Assert.That(rig.Runner._replStore.State.Ui.ScrollOffset).IsEqualTo(6);
        rig.Runner._selection.OnPress(1, 1, MouseButton.Left);
        rig.Runner._selection.OnDrag(3, 1);
        await Assert.That(rig.Runner._selection.IsActive).IsTrue();
        rig.Composer.EnqueueQueued("queued-from-beta");

        await rig.Runner.Sessions.SwitchToSessionAsync(a.Id, CancellationToken.None);
        await Assert.That(rig.Runner.SessionModel.Id).IsEqualTo(a.Id);
        await Assert.That(rig.Runner._replStore.State.Chat.Lines.Any(l => l.Text.Contains("ALPHA-HISTORY", StringComparison.Ordinal))).IsTrue();
        await Assert.That(rig.Runner._replStore.State.Ui.ScrollOffset).IsEqualTo(0);
        await Assert.That(rig.Runner._selection.IsActive).IsFalse();
        await Assert.That(rig.Composer.QueuedCount).IsEqualTo(0);
        await Assert.That(rig.Runner.Sessions.RecallScroll(b.Id)).IsEqualTo(6);

        rig.Backend.Reset();
        rig.ScreenSession.BeginFrame();
        await rig.ScreenSession.FlushFrameAsync();
        await Assert.That(rig.Backend.Text).Contains("Alpha");

        Measure(rig, viewport: 5, total: 100);
        for (int i = 0; i < 4; i++)
        {
            _ = rig.Runner._replStore.Dispatch(VirtualizedChatTimeline.LineUpMsg());
        }

        rig.Runner._selection.OnPress(1, 1, MouseButton.Left);
        rig.Runner._selection.OnDrag(4, 1);
        await rig.Runner.Sessions.SwitchToSessionAsync(b.Id, CancellationToken.None);
        await Assert.That(rig.Runner._replStore.State.Ui.ScrollOffset).IsEqualTo(6);
        await Assert.That(rig.Runner._selection.IsActive).IsFalse();
        await Assert.That(rig.Runner.Sessions.RecallScroll(a.Id)).IsEqualTo(4);

        await rig.Runner.Sessions.SwitchToSessionAsync(a.Id, CancellationToken.None);
        await Assert.That(rig.Runner._replStore.State.Ui.ScrollOffset).IsEqualTo(4);
    }

    [Test]
    public async Task NewSession_ResetsScrollSelectionQueueMarkersTabsAndTitle()
    {
        var store = new MemorySessionStore();
        Session createdOld = (await store.CreateAsync("/tmp", "code", "test", "test-model")).Value;
        Session old = createdOld with { Title = "Old conversation" };
        _ = await store.UpdateAsync(old);
        _ = await store.AppendMessageAsync(old.Id, TestMessages.User("OLD-SESSION-MARKER", sessionId: old.Id));

        using var rig = ReplTestRig.Create(sessionStore: store, session: old);
        await rig.Runner.Sessions.SyncSessionsToStoreAsync(CancellationToken.None);
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.OpenTab(new SessionTab(SessionId.Create(old.Id), old.Title)));
        Measure(rig, viewport: 5, total: 100);
        for (int i = 0; i < 3; i++)
        {
            _ = rig.Runner._replStore.Dispatch(VirtualizedChatTimeline.LineUpMsg());
        }

        rig.Runner._selection.OnPress(1, 1, MouseButton.Left);
        rig.Runner._selection.OnDrag(5, 1);
        rig.Composer.EnqueueQueued("queued-before-new");

        await new NewSessionCommand().ExecuteAsync(new TuiCommandContext(rig.Runner, "new"), CancellationToken.None);
        string newId = rig.Runner.SessionModel.Id;
        await Assert.That(newId).IsNotEqualTo(old.Id);
        await Assert.That(rig.Runner._replStore.State.Ui.ScrollOffset).IsEqualTo(0);
        await Assert.That(rig.Runner.Sessions.RecallScroll(old.Id)).IsEqualTo(3);
        await Assert.That(rig.Runner._selection.IsActive).IsFalse();
        await Assert.That(rig.Composer.QueuedCount).IsEqualTo(0);
        await Assert.That(rig.Runner._replStore.State.Chat.Lines.Length).IsEqualTo(0);
        await Assert.That(rig.Runner._replStore.State.Chat.TabStrip.ActiveTabId!.Value).IsEqualTo(newId);
        await Assert.That(rig.Runner._replStore.State.Chat.TabStrip.Find(SessionId.Create(old.Id))!.HasUnread).IsFalse();
        for (int i = 0; i < rig.Runner._timeline.Count; i++)
        {
            await Assert.That(rig.Runner._timeline.BlockAt(i).RawText()).DoesNotContain("OLD-SESSION-MARKER");
        }

        string newTitle = rig.Runner.SessionModel.Title;
        rig.Backend.Reset();
        rig.ScreenSession.BeginFrame();
        await rig.ScreenSession.FlushFrameAsync();
        await Assert.That(rig.Backend.Text).Contains("○ idle");
        await Assert.That(rig.Backend.Text).Contains(newTitle);
    }

    [Test]
    public async Task ReplTabEffectRunner_ActivateSession_RoutesThroughCoordinator_AndOpenPalette()
    {
        string? activated = null;
        int paletteOpened = 0;
        var switched = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new ReplTabEffectRunner(
            id =>
            {
                activated = id;
                switched.TrySetResult(true);
                return Task.CompletedTask;
            },
            () => paletteOpened++);

        runner.Run(new HarborEffect.ActivateSession(SessionId.Create("tab-session")));
        await switched.Task.WaitAsync(TimeSpan.FromSeconds(2));
        runner.Run(new HarborEffect.RequestOpenSession());
        runner.Run(new HarborEffect.None());

        await Assert.That(activated).IsEqualTo("tab-session");
        await Assert.That(paletteOpened).IsEqualTo(1);
    }

    [Test]
    public async Task TerminalTitle_ForSession_UsesTitleAndAgentGlyph()
    {
        var backend = new AsyncOnlyBackend();
        var session = new ScreenSession(new AnsiWriter(backend, syncUpdates: true), 80, 24);
        Session model = ReplTestRig.MakeSession("title-session", "My chat", agent: "plan");

        ReplLifecycle.SetSessionTitle(session, model, TerminalActivityState.Idle);
        session.BeginFrame();
        await session.FlushFrameAsync();

        await Assert.That(backend.Text).Contains("○ idle");
        await Assert.That(backend.Text).Contains("📐");
        await Assert.That(backend.Text).Contains("My chat");
    }

    [Test]
    public async Task CtrlC_RepeatWhileBusy_EmitsSingleAbortFeedback()
    {
        using var rig = ReplTestRig.Create();
        rig.TestAgent!.SetRunning(true);
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.AgentStarted());

        await rig.Runner.Input.HandleKeyAsync(CtrlC(KeyEventType.Press), CancellationToken.None);
        await rig.Runner.Input.HandleKeyAsync(CtrlC(KeyEventType.Repeat), CancellationToken.None);
        await rig.Runner.Input.HandleKeyAsync(CtrlC(KeyEventType.Repeat), CancellationToken.None);

        await Assert.That(SystemLines(rig, "прерываю").Count).IsEqualTo(1);
        await Assert.That(rig.TestAgent.AbortRequests).IsEqualTo(1);
        await Assert.That(rig.Runner._quitRequested).IsFalse();
        await Assert.That(rig.Runner.AbortGesture.LastIdlePressMs).IsEqualTo(-1);
    }

    [Test]
    public async Task CtrlC_BusyAbort_DoesNotAccumulateIdleQuitChord()
    {
        using var rig = ReplTestRig.Create();
        rig.TestAgent!.SetRunning(true);
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.AgentStarted());
        await rig.Runner.Input.HandleKeyAsync(CtrlC(KeyEventType.Press), CancellationToken.None);

        rig.TestAgent.SetRunning(false);
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.Agent(new AgentEndEvent([], Cancelled: true)));
        await rig.Runner.Input.HandleKeyAsync(CtrlC(KeyEventType.Press), CancellationToken.None);

        await Assert.That(rig.Runner._quitRequested).IsFalse();
        await Assert.That(SystemLines(rig, "ещё раз для выхода").Count).IsEqualTo(1);

        await rig.Runner.Input.HandleKeyAsync(CtrlC(KeyEventType.Press), CancellationToken.None);
        await Assert.That(rig.Runner._quitRequested).IsTrue();
    }

    [Test]
    public async Task CtrlC_IdleRepeatDoesNotQuit_FirstHintsSecondPressQuits()
    {
        using var rig = ReplTestRig.Create();

        await rig.Runner.Input.HandleKeyAsync(CtrlC(KeyEventType.Press), CancellationToken.None);
        await rig.Runner.Input.HandleKeyAsync(CtrlC(KeyEventType.Repeat), CancellationToken.None);
        await Assert.That(rig.Runner._quitRequested).IsFalse();
        await Assert.That(SystemLines(rig, "ещё раз для выхода").Count).IsEqualTo(1);

        await rig.Runner.Input.HandleKeyAsync(CtrlC(KeyEventType.Press), CancellationToken.None);
        await Assert.That(rig.Runner._quitRequested).IsTrue();
    }

    private static KeyEvent CtrlC(KeyEventType eventType) =>
        new(KeyCode.Char, new Rune('c'), KeyModifiers.Ctrl, eventType, true);

    private static void Measure(ReplTestRig rig, int viewport, int total)
    {
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.Viewport(viewport));
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.HistoryMeasured(total));
    }

    private static List<string> SystemLines(ReplTestRig rig, string needle)
    {
        var lines = new List<string>();
        for (int i = 0; i < rig.Runner._timeline.Count; i++)
        {
            IChatBlock block = rig.Runner._timeline.BlockAt(i);
            if (block is SystemBlock system && system.RawText().Contains(needle, StringComparison.Ordinal))
            {
                lines.Add(system.RawText());
            }
        }

        return lines;
    }
}
