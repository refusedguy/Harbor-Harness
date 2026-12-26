using System.Collections.Immutable;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.App.Cli.Repl;
using Harbor.Storage.Memory;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.State;
using TUnit.Assertions;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     WP3a: <see cref="ReplTabCoordinator" /> owns the host-side tab lifecycle
///     moved out of <see cref="CellForgeReplRunner" />: dispatch with
///     session-switch effect application, close/close-others/close-all with
///     last-tab recovery, pin/activate, owned-panel release, and the context
///     menu actions.
/// </summary>
public class ReplTabCoordinatorTests
{
    [Test]
    public async Task CloseFocusedTab_FocusesNeighbour_AndSwitchesSessionForBothArms()
    {
        var store = new MemorySessionStore();
        Session a = (await store.CreateAsync("/tmp", "code", "test", "test-model")).Value;
        Session b = (await store.CreateAsync("/tmp", "code", "test", "test-model")).Value;
        Session c = (await store.CreateAsync("/tmp", "code", "test", "test-model")).Value;
        using var rig = ReplTestRig.Create(sessionStore: store, session: a);
        Open(rig, new SessionTab(SessionId.Create(a.Id), "Alpha"));
        Open(rig, new SessionTab(SessionId.Create(b.Id), "Beta"));
        Open(rig, new SessionTab(SessionId.Create(c.Id), "Gamma"));
        Activate(rig, b.Id);

        rig.Runner.Tabs.CloseFocusedTab();

        TabStripState strip = rig.Runner._replStore.State.Chat.TabStrip;
        await Assert.That(strip.Tabs.Select(t => t.SessionId.Value).ToArray()).IsEquivalentTo(new[] { a.Id, c.Id });
        await Assert.That(strip.ActiveTabId!.Value).IsEqualTo(c.Id);
        await WaitUntilAsync(
            () => rig.Runner.SessionModel.Id == c.Id,
            "closing the active middle tab should switch to the next neighbour");

        rig.Runner.Tabs.CloseFocusedTab();

        strip = rig.Runner._replStore.State.Chat.TabStrip;
        await Assert.That(strip.Tabs.Select(t => t.SessionId.Value).ToArray()).IsEquivalentTo(new[] { a.Id });
        await Assert.That(strip.ActiveTabId!.Value).IsEqualTo(a.Id);
        await WaitUntilAsync(
            () => rig.Runner.SessionModel.Id == a.Id,
            "closing the active last tab should switch back to the previous neighbour");
    }

    [Test]
    public async Task CloseOtherTabs_KeepsPinnedTabs_AndClosesUnpinnedOnes()
    {
        using var rig = ReplTestRig.Create();
        Open(rig, new SessionTab(SessionId.Create("tab-a"), "Alpha"));
        Open(rig, new SessionTab(SessionId.Create("tab-b"), "Beta") { IsPinned = true });
        Open(rig, new SessionTab(SessionId.Create("tab-c"), "Gamma"));
        Activate(rig, "tab-a");

        rig.Runner.Tabs.CloseOtherTabs();

        TabStripState strip = rig.Runner._replStore.State.Chat.TabStrip;
        await Assert.That(strip.Tabs.Select(t => t.SessionId.Value).ToArray()).IsEquivalentTo(new[] { "tab-a", "tab-b" });
        await Assert.That(strip.ActiveTabId!.Value).IsEqualTo("tab-a");
        await Assert.That(strip.Tabs[1].IsPinned).IsTrue();
    }

    [Test]
    public async Task ExecuteContextAction_CloseAll_RecoversFreshSession_AndKeepsOldHistory()
    {
        var store = new MemorySessionStore();
        Session createdOld = (await store.CreateAsync("/tmp", "code", "test", "test-model")).Value;
        Session old = createdOld with { Title = "Old tab" };
        _ = await store.UpdateAsync(old);
        _ = await store.AppendMessageAsync(
            old.Id, TestMessages.User("OLD-CLOSE-ALL-MARKER", sessionId: old.Id));

        using var rig = ReplTestRig.Create(sessionStore: store, session: old);
        Open(rig, new SessionTab(SessionId.Create(old.Id), old.Title));
        rig.Runner.Tabs.ContextMenu.Show(old.Id, 2, 2);

        rig.Runner.Tabs.ExecuteContextAction(TabContextAction.CloseAll);

        await WaitUntilAsync(
            () => rig.Runner.SessionModel.Id != old.Id,
            "Close all on the last tab should create a fresh session");
        string newId = rig.Runner.SessionModel.Id;
        TabStripState strip = rig.Runner._replStore.State.Chat.TabStrip;
        await Assert.That(rig.Runner.Tabs.ContextMenu.Visible).IsFalse();
        await Assert.That(strip.Tabs.Length).IsEqualTo(1);
        await Assert.That(strip.ActiveTabId!.Value).IsEqualTo(newId);
        await Assert.That(rig.Runner._timeline.Count).IsEqualTo(0);
        await Assert.That(rig.Runner._replStore.State.Chat.Lines.Length).IsEqualTo(0);

        var oldMessages = await store.GetMessagesAsync(old.Id);
        await Assert.That(oldMessages.IsSuccess).IsTrue();
        await Assert.That(oldMessages.Value.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Dispatch_PinAndActivate_UpdatesStrip_AndRoutesSwitchEffect()
    {
        var store = new MemorySessionStore();
        Session a = (await store.CreateAsync("/tmp", "code", "test", "test-model")).Value;
        Session b = (await store.CreateAsync("/tmp", "code", "test", "test-model")).Value;
        using var rig = ReplTestRig.Create(sessionStore: store, session: a);
        Open(rig, new SessionTab(SessionId.Create(a.Id), "Alpha"));
        Open(rig, new SessionTab(SessionId.Create(b.Id), "Beta"));
        Activate(rig, a.Id);

        rig.Runner.Tabs.Dispatch(new ChatAppMsg.PinTab(SessionId.Create(b.Id), true));

        TabStripState strip = rig.Runner._replStore.State.Chat.TabStrip;
        await Assert.That(strip.Tabs.Select(t => t.SessionId.Value).ToArray()).IsEquivalentTo(new[] { a.Id, b.Id });
        await Assert.That(strip.Tabs[1].IsPinned).IsTrue();
        await Assert.That(strip.ActiveTabId!.Value).IsEqualTo(a.Id);

        rig.Runner.Tabs.Dispatch(new ChatAppMsg.ActivateTab(SessionId.Create(b.Id)));

        strip = rig.Runner._replStore.State.Chat.TabStrip;
        await Assert.That(strip.ActiveTabId!.Value).IsEqualTo(b.Id);
        await WaitUntilAsync(
            () => rig.Runner.SessionModel.Id == b.Id,
            "activating a tab should route its ActivateSession effect through the session coordinator");
    }

    [Test]
    public async Task Dispatch_CloseTab_ReleasesSoleOwnedPanels_AndKeepsSharedOwnedPanels()
    {
        using var rig = ReplTestRig.Create();
        var panelIds = ImmutableArray.Create("tree", "log", "shared");
        var panels = ImmutableDictionary<string, TuiPanelState>.Empty
            .Add("tree", TuiPanelState.Focused)
            .Add("log", TuiPanelState.Visible)
            .Add("shared", TuiPanelState.Visible);
        var sizes = ImmutableDictionary<string, int>.Empty;
        _ = rig.Runner._replStore.Dispatch(new AppMsg.SeedPanels(panelIds, panels, sizes));
        _ = rig.Runner._replStore.Dispatch(new AppMsg.FocusPanel("tree"));
        _ = rig.Runner._replStore.Dispatch(new AppMsg.SeedPanels(panelIds, panels, sizes));
        await Assert.That(rig.Runner._replStore.State.Ui.FocusedPanelId).IsEqualTo("tree");
        Open(rig, new SessionTab(SessionId.Create("tab-a"), "Alpha")
        {
            PanelIds = ImmutableArray.Create("tree", "shared"),
        });
        Open(rig, new SessionTab(SessionId.Create("tab-b"), "Beta")
        {
            PanelIds = ImmutableArray.Create("log", "shared"),
        });
        Activate(rig, "tab-a");

        rig.Runner.Tabs.Dispatch(new ChatAppMsg.CloseTab(SessionId.Create("tab-a")));

        UiState state = rig.Runner._replStore.State;
        await Assert.That(state.Chat.TabStrip.Tabs.Select(t => t.SessionId.Value).ToArray()).IsEquivalentTo(new[] { "tab-b" });
        await Assert.That(state.Chat.TabStrip.ActiveTabId!.Value).IsEqualTo("tab-b");
        await Assert.That(state.Ui.PanelStates["tree"]).IsEqualTo(TuiPanelState.Hidden);
        await Assert.That(state.Ui.PanelStates["shared"]).IsEqualTo(TuiPanelState.Visible);
        await Assert.That(state.Ui.PanelStates["log"]).IsEqualTo(TuiPanelState.Visible);
        await Assert.That(state.Ui.FocusedPanelId).IsNull();
        await Assert.That(rig.Runner.Tabs.IsOpenTab("tab-a")).IsFalse();
        await Assert.That(rig.Runner.Tabs.IsOpenTab("tab-b")).IsTrue();
    }

    private static void Open(ReplTestRig rig, SessionTab tab) =>
        _ = rig.Runner._replStore.Dispatch(new ChatAppMsg.OpenTab(tab));

    private static void Activate(ReplTestRig rig, string sessionId) =>
        _ = rig.Runner._replStore.Dispatch(new ChatAppMsg.ActivateTab(SessionId.Create(sessionId)));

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
