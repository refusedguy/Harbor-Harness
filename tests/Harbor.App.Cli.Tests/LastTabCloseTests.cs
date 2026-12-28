using System.Text;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Storage.Memory;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering.Input;
using TUnit.Assertions;

using Harbor.Ui.App.State;
namespace Harbor.App.Cli.Tests;

/// <summary>
///     Closing the active tab, including the last one, never strands the
///     workspace: it opens a fresh empty session on the Welcome stage while the
///     closed session stays persisted.
/// </summary>
public class LastTabCloseTests
{
    [Test]
    public async Task CloseLastTab_StartsFreshEmptySessionWithWelcome_AndKeepsOldHistory()
    {
        var store = new MemorySessionStore();
        Session createdOld = (await store.CreateAsync("/tmp", "code", "test", "test-model")).Value;
        Session old = createdOld with { Title = "Old tab" };
        _ = await store.UpdateAsync(old);
        _ = await store.AppendMessageAsync(
            old.Id, TestMessages.User("OLD-TAB-MARKER", sessionId: old.Id));

        using var rig = ReplTestRig.Create(sessionStore: store, session: old);
        rig.Bridge.AppendSystemLine("old tab transcript");
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.OpenTab(
            new SessionTab(SessionId.Create(old.Id), old.Title)));

        rig.Runner.Tabs.CloseFocusedTab();
        await WaitUntilAsync(
            () => rig.Runner.SessionModel.Id != old.Id,
            "closing the last tab should create a fresh session");

        string newId = rig.Runner.SessionModel.Id;
        await Assert.That(rig.Runner._replStore.State.Chat.TabStrip.Tabs.Length).IsEqualTo(1);
        await Assert.That(rig.Runner._replStore.State.Chat.TabStrip.ActiveTabId!.Value).IsEqualTo(newId);
        await Assert.That(rig.Runner._timeline.Count).IsEqualTo(0);
        await Assert.That(rig.Runner._replStore.State.Chat.Lines.Length).IsEqualTo(0);
        await Assert.That(rig.Screen.Timeline.Welcome.Enabled).IsTrue();

        await RenderAsync(rig);
        await Assert.That(rig.Screen.Shell.Mode).IsEqualTo(ChatScreenMode.Welcome);

        var oldMessages = await store.GetMessagesAsync(old.Id);
        await Assert.That(oldMessages.IsSuccess).IsTrue();
        await Assert.That(oldMessages.Value.Count).IsEqualTo(1);
    }

    [Test]
    public async Task CloseLastTab_WhileRunning_KeepsCurrentTabAndSession()
    {
        var store = new MemorySessionStore();
        Session old = (await store.CreateAsync("/tmp", "code", "test", "test-model")).Value;

        using var rig = ReplTestRig.Create(sessionStore: store, session: old);
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.OpenTab(
            new SessionTab(SessionId.Create(old.Id), old.Title)));
        rig.TestAgent!.SetRunning(true);

        rig.Runner.Tabs.CloseFocusedTab();

        await Assert.That(rig.Runner.SessionModel.Id).IsEqualTo(old.Id);
        await Assert.That(rig.Runner._replStore.State.Chat.TabStrip.Tabs.Length).IsEqualTo(1);
        await Assert.That(rig.Runner._replStore.State.Chat.TabStrip.ActiveTabId!.Value).IsEqualTo(old.Id);
    }

    [Test]
    public async Task CloseLastTab_ViaCtrlW_ReturnsToFreshEmptySessionWithWelcome()
    {
        var store = new MemorySessionStore();
        Session old = (await store.CreateAsync("/tmp", "code", "test", "test-model")).Value;

        using var rig = ReplTestRig.Create(sessionStore: store, session: old);
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.OpenTab(
            new SessionTab(SessionId.Create(old.Id), old.Title)));

        var ctrlW = new KeyEvent(
            KeyCode.Char, new Rune('w'), KeyModifiers.Ctrl, KeyEventType.Press, true);
        await rig.Runner.Input.HandleKeyAsync(ctrlW, CancellationToken.None);
        await WaitUntilAsync(
            () => rig.Runner.SessionModel.Id != old.Id,
            "Ctrl+W on the last tab should create a fresh session");

        string newId = rig.Runner.SessionModel.Id;
        await Assert.That(rig.Runner._replStore.State.Chat.TabStrip.Tabs.Length).IsEqualTo(1);
        await Assert.That(rig.Runner._replStore.State.Chat.TabStrip.ActiveTabId!.Value).IsEqualTo(newId);
        await Assert.That(rig.Runner._timeline.Count).IsEqualTo(0);
        await Assert.That(rig.Runner._replStore.State.Chat.Lines.Length).IsEqualTo(0);
    }

    private static async Task RenderAsync(ReplTestRig rig)
    {
        var renderer = new ReplFrameRenderer(rig.Runner);
        await renderer.RenderFrameAsync(CancellationToken.None);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string because)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(2);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        await Assert.That(condition()).IsTrue().Because(because);
    }
}
