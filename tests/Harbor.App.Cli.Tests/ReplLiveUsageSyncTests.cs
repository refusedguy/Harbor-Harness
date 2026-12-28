using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Tui.CellForge.Host.Commands;
using Harbor.Storage.Memory;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Projection;
using Harbor.Ui.App.State;
using Harbor.Ui.App.Shell;
namespace Harbor.App.Cli.Tests;

/// <summary>
///     Live usage parity for the CellForge REPL: the TEA store's usage snapshot
///     is projected onto both the footer and the sidebar on local and reattached
///     sessions, including cache tokens and core-priced cost.
/// </summary>
public class ReplLiveUsageSyncTests
{
    private static readonly SessionMetadata PersistedUsage = new(
        0.0123m, 10_000, 500, 0, 5_000, 5_000, 2, null, IsCostKnown: true);

    [Test]
    public async Task LiveStatsAndStepFinish_UpdateFooterAndSidebar_WithCacheAndCost()
    {
        using var rig = ReplTestRig.Create();
        string sessionId = rig.SessionModel.Id;
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.Agent(new SessionStatsEvent(sessionId, PersistedUsage)));
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.Agent(TestEvents.StepFinishUpdate(
            usage: new Usage(4_000, 500, 0, 6_000, 0),
            partial: AssistantMessage.Empty(sessionId, rig.SessionModel.Model))));

        bool changed = rig.Runner.Pipeline.RefreshUsageIfDirty();
        await Assert.That(changed).IsTrue();

        SideBarState side = rig.Screen.Sidebar!.State with { ContextWindow = 100_000, SessionTitle = "Live" };
        rig.Screen.Sidebar.State = side;
        var snapshot = ReplFrameModel.BuildStatusSnapshot(null, rig.Runner._replStore.State, 20, 40);
        string footer = StatusProjector.ProjectFooter(snapshot);

        await Assert.That(footer).Contains("10.0K↑ 500↓");
        await Assert.That(footer).Contains("cache 25%");
        await Assert.That(footer).Contains("$0.0123");
        await Assert.That(side.TokensIn).IsEqualTo(10_000);
        await Assert.That(side.TokensOut).IsEqualTo(500);
        await Assert.That(Math.Abs(side.CostUsd - 0.0123)).IsLessThan(1e-9);
        await Assert.That(side.TokensCacheRead).IsEqualTo(5_000);
        await Assert.That(side.TokensCacheWrite).IsEqualTo(5_000);

        string art = PaintSidebar(side);
        await Assert.That(art).Contains("$0.0123");
        await Assert.That(art).Contains("cache 25%");
        await Assert.That(art).Contains("ctx 10%");

        bool second = rig.Runner.Pipeline.RefreshUsageIfDirty();
        await Assert.That(second).IsFalse();
    }

    [Test]
    public async Task StepFinish_ContextTokens_DoesNotOverrideCumulativeFooterInput()
    {
        using var rig = ReplTestRig.Create();
        string sessionId = rig.SessionModel.Id;
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.Agent(new SessionStatsEvent(sessionId, PersistedUsage)));
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.Agent(TestEvents.StepFinishUpdate(
            usage: new Usage(1_000, 500, 0, 0, 0),
            partial: AssistantMessage.Empty(sessionId, rig.SessionModel.Model))));
        _ = rig.Runner.Pipeline.RefreshUsageIfDirty();

        var snapshot = ReplFrameModel.BuildStatusSnapshot(null, rig.Runner._replStore.State, 20, 40);
        string footer = StatusProjector.ProjectFooter(snapshot);
        SideBarState side = rig.Screen.Sidebar!.State;

        await Assert.That(rig.Runner._replStore.State.Chat.Cost.ContextTokens).IsEqualTo(1_000);
        await Assert.That(footer).Contains("10.0K↑ 500↓");
        await Assert.That(side.TokensIn).IsEqualTo(10_000);
        await Assert.That(StatusBarText.TokensCell(side.TokensIn, side.TokensOut))
            .IsEqualTo("10.0K↑ 500↓");
    }

    [Test]
    public async Task Reattach_LoadsPersistedSessionMetadata_IntoFooterAndSidebar()
    {
        var store = new MemorySessionStore();
        Session created = (await store.CreateAsync("/tmp", "code", "test", "test-model")).Value;
        Session persisted = created with { Metadata = PersistedUsage };
        _ = await store.UpdateAsync(persisted);
        _ = await store.AppendMessageAsync(persisted.Id, TestMessages.User("Q", sessionId: persisted.Id));
        _ = await store.AppendMessageAsync(
            persisted.Id,
            TestMessages.Assistant(
                "A",
                sessionId: persisted.Id,
                usage: new Usage(10_000, 500, 0, 5_000, 5_000),
                model: "test-model"));

        using var rig = ReplTestRig.Create(sessionStore: store, session: persisted);
        await rig.Runner.LoadInitialHistoryAsync(CancellationToken.None);
        _ = rig.Runner.Pipeline.RefreshUsageIfDirty();

        var snapshot = ReplFrameModel.BuildStatusSnapshot(null, rig.Runner._replStore.State, 20, 40);
        string footer = StatusProjector.ProjectFooter(snapshot);
        SideBarState side = rig.Screen.Sidebar!.State;

        await Assert.That(footer).Contains("10.0K↑ 500↓");
        await Assert.That(footer).Contains("cache 25%");
        await Assert.That(footer).Contains("$0.0123");
        await Assert.That(side.TokensIn).IsEqualTo(10_000);
        await Assert.That(side.TokensOut).IsEqualTo(500);
        await Assert.That(Math.Abs(side.CostUsd - 0.0123)).IsLessThan(1e-9);
        await Assert.That(side.TokensCacheRead).IsEqualTo(5_000);
        await Assert.That(side.TokensCacheWrite).IsEqualTo(5_000);
    }

    [Test]
    public async Task Reattach_WithoutPersistedMetadata_SeedsUsageFromHistory()
    {
        var store = new MemorySessionStore();
        Session created = (await store.CreateAsync("/tmp", "code", "test", "test-model")).Value;
        _ = await store.AppendMessageAsync(
            created.Id,
            TestMessages.Assistant(
                "A",
                sessionId: created.Id,
                usage: new Usage(400, 50, 0, 600, 0),
                model: "test-model"));

        using var rig = ReplTestRig.Create(sessionStore: store, session: created);
        await rig.Runner.LoadInitialHistoryAsync(CancellationToken.None);
        _ = rig.Runner.Pipeline.RefreshUsageIfDirty();

        var snapshot = ReplFrameModel.BuildStatusSnapshot(null, rig.Runner._replStore.State, 20, 40);
        string footer = StatusProjector.ProjectFooter(snapshot);
        SideBarState side = rig.Screen.Sidebar!.State;

        await Assert.That(footer).Contains("400↑ 50↓");
        await Assert.That(footer).Contains("cache 60%");
        await Assert.That(side.TokensIn).IsEqualTo(400);
        await Assert.That(side.TokensOut).IsEqualTo(50);
        await Assert.That(side.TokensCacheRead).IsEqualTo(600);
        await Assert.That(side.TokensCacheWrite).IsEqualTo(0);
    }

    [Test]
    public async Task Undo_KeepsSessionUsageSnapshot_InsteadOfZeroingCacheAndCost()
    {
        var store = new MemorySessionStore();
        Session created = (await store.CreateAsync("/tmp", "code", "test", "test-model")).Value;
        _ = await store.AppendMessageAsync(created.Id, TestMessages.User("first", id: "m1", sessionId: created.Id));
        _ = await store.AppendMessageAsync(created.Id, TestMessages.Assistant("one", id: "m2", sessionId: created.Id));
        _ = await store.AppendMessageAsync(created.Id, TestMessages.User("second", id: "m3", sessionId: created.Id));
        _ = await store.AppendMessageAsync(created.Id, TestMessages.Assistant("two", id: "m4", sessionId: created.Id));
        using var rig = ReplTestRig.Create(sessionStore: store, session: created);
        await rig.Runner.LoadInitialHistoryAsync(CancellationToken.None);
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.Agent(new SessionStatsEvent(created.Id, PersistedUsage)));
        _ = rig.Runner.Pipeline.RefreshUsageIfDirty();

        await new UndoCommand().ExecuteAsync(
            new TuiCommandContext(rig.Runner, "undo"),
            CancellationToken.None);
        _ = rig.Runner.Pipeline.RefreshUsageIfDirty();

        var snapshot = ReplFrameModel.BuildStatusSnapshot(null, rig.Runner._replStore.State, 20, 40);
        string footer = StatusProjector.ProjectFooter(snapshot);
        SideBarState side = rig.Screen.Sidebar!.State;
        await Assert.That(footer).Contains("10.0K↑ 500↓");
        await Assert.That(footer).Contains("cache 25%");
        await Assert.That(footer).Contains("$0.0123");
        await Assert.That(side.TokensCacheRead).IsEqualTo(5_000);
        await Assert.That(side.TokensCacheWrite).IsEqualTo(5_000);
        await Assert.That(Math.Abs(side.CostUsd - 0.0123)).IsLessThan(1e-9);
    }

    private static string PaintSidebar(SideBarState state)
    {
        var buffer = TestRender.Buffer(80, 30);
        SideBarView.Paint(buffer, new Harbor.Ui.Framework.Rendering.Rect(0, 0, 42, 29), state);
        return TestRender.Art(buffer);
    }
}
