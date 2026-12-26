using Harbor.Abstractions.Models.Identifiers;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.State;
using TUnit.Assertions;
using TUnit.Core;
using EngineInput = Harbor.Tui.CellForge.Input;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     A physical SGR click is delivered as a Press event followed by a clean
///     Click event on release. The press half owns the action; the release half
///     must not repeat it.
/// </summary>
public sealed class ShellMouseInteractionTests
{
    private static async Task PhysicalClickAsync(ReplTestRig rig, int col, int row)
    {
        await rig.Runner.Input.HandleInputAsync(
            EngineInput.InputEvent.FromMouse(new EngineInput.MouseEvent(
                EngineInput.MouseEventType.Press,
                EngineInput.MouseButton.Left,
                col,
                row,
                EngineInput.KeyModifiers.None)),
            CancellationToken.None);
        await rig.Runner.Input.HandleInputAsync(
            EngineInput.InputEvent.FromMouse(new EngineInput.MouseEvent(
                EngineInput.MouseEventType.Click,
                EngineInput.MouseButton.Left,
                col,
                row,
                EngineInput.KeyModifiers.None)),
            CancellationToken.None);
    }

    private static void Sync(ReplTestRig rig, int cols, int rows)
    {
        rig.Runner.SyncShellChrome(cols, rows);
        rig.Runner.SyncPanelDock();
        rig.Screen.Tree.Solve(cols, rows);
    }

    private static async Task MouseAsync(
        ReplTestRig rig,
        EngineInput.MouseEventType type,
        EngineInput.MouseButton button,
        int col,
        int row)
    {
        await rig.Runner.Input.HandleInputAsync(
            EngineInput.InputEvent.FromMouse(new EngineInput.MouseEvent(
                type, button, col, row, EngineInput.KeyModifiers.None)),
            CancellationToken.None);
    }

    private static SeedTabs SeedTopTabs(ReplTestRig rig, int cols, int rows, params string[] ids)
    {
        _ = rig.Runner.Settings.Controller.Update(UiSettings.Default.WithShellPreset("top"));
        foreach (string id in ids)
        {
            _ = rig.Runner._replStore.Dispatch(new ChatAppMsg.OpenTab(
                new SessionTab(SessionId.Create(id), "Tab " + id)));
        }

        Sync(rig, cols, rows);
        return new SeedTabs(rig.Screen.Header!.Rect, rig.Screen.Header.HeaderState);
    }

    private readonly record struct SeedTabs(Rect Rect, ShellHeaderState State);

    private static int FindHeaderColumn(Rect rect, ShellHeaderState state, ShellSidebarZone zone, string id)
    {
        for (int col = rect.X; col < rect.Right; col++)
        {
            ShellSidebarHit hit = ShellSidebarView.HitTestHeader(rect, state, col, rect.Y);
            if (hit.Zone == zone && hit.Id == id)
            {
                return col;
            }
        }

        return -1;
    }

    [Test]
    public async Task PhysicalClick_OnRailPanelsIcon_TogglesPanelOnce()
    {
        const int cols = 108, rows = 34;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        _ = rig.Runner.Settings.Controller.Update(UiSettings.Default.WithShellPreset("rail"));
        Sync(rig, cols, rows);

        var rail = rig.Screen.ShellSidebar!;
        int clickRow = -1;
        for (int row = rail.Rect.Y; row < rail.Rect.Bottom; row++)
        {
            ShellSidebarHit hit = ShellSidebarView.HitTest(
                rail.Rect, rail.DisplayMode, rail.ShellState, rail.Rect.X + 2, row);
            if (hit.Zone == ShellSidebarZone.Panels)
            {
                clickRow = row;
                break;
            }
        }

        await Assert.That(clickRow).IsGreaterThanOrEqualTo(0);
        await PhysicalClickAsync(rig, rail.Rect.X + 2, clickRow);
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"])
            .IsEqualTo(TuiPanelState.Focused)
            .Because("Press opens the panel; the following Click release must not toggle it back off");
        await Assert.That(rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Any()).IsTrue();

        await PhysicalClickAsync(rig, rail.Rect.X + 2, clickRow);
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"])
            .IsEqualTo(TuiPanelState.Hidden);
    }

    [Test]
    public async Task PhysicalClick_OnSettingsRailIcon_OpensSettingsOnce()
    {
        const int cols = 108, rows = 34;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        _ = rig.Runner.Settings.Controller.Update(UiSettings.Default.WithShellPreset("rail"));
        Sync(rig, cols, rows);

        var rail = rig.Screen.ShellSidebar!;
        int clickRow = -1;
        for (int row = rail.Rect.Y; row < rail.Rect.Bottom; row++)
        {
            ShellSidebarHit hit = ShellSidebarView.HitTest(
                rail.Rect, rail.DisplayMode, rail.ShellState, rail.Rect.X + 2, row);
            if (hit.Zone == ShellSidebarZone.Settings)
            {
                clickRow = row;
                break;
            }
        }

        await Assert.That(clickRow).IsGreaterThanOrEqualTo(0);
        await PhysicalClickAsync(rig, rail.Rect.X + 2, clickRow);
        await Assert.That(rig.Runner.Settings.Visible).IsTrue()
            .Because("the release Click must not land on the freshly opened Settings modal");
    }

    [Test]
    public async Task PhysicalClick_OnHeaderTabClose_ClosesOnlyThatTab()
    {
        const int cols = 108, rows = 34;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        SeedTabs seed = SeedTopTabs(rig, cols, rows, "tab-a", "tab-b", "tab-c");

        int closeCol = FindHeaderColumn(seed.Rect, seed.State, ShellSidebarZone.SessionClose, "tab-b");
        await Assert.That(closeCol).IsGreaterThanOrEqualTo(0);
        await PhysicalClickAsync(rig, closeCol, seed.Rect.Y);

        TabStripState strip = rig.Runner._replStore.State.Chat.TabStrip;
        await Assert.That(strip.Tabs.Select(t => t.SessionId.Value).ToArray()).IsEquivalentTo(new[] { "tab-a", "tab-c" });
    }

    [Test]
    public async Task RightClickHeaderTab_OpensMenu_AndCloseOthersKeepsTarget()
    {
        const int cols = 108, rows = 34;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        SeedTabs seed = SeedTopTabs(rig, cols, rows, "tab-a", "tab-b", "tab-c");

        int labelCol = FindHeaderColumn(seed.Rect, seed.State, ShellSidebarZone.Session, "tab-b");
        await Assert.That(labelCol).IsGreaterThanOrEqualTo(0);
        await MouseAsync(rig, EngineInput.MouseEventType.Press, EngineInput.MouseButton.Right, labelCol, seed.Rect.Y);
        await Assert.That(rig.Runner.TabContextMenu.Visible).IsTrue();
        await Assert.That(rig.Runner.TabContextMenu.TargetSessionId).IsEqualTo("tab-b");

        // The release half of the right click must not dismiss or re-trigger the menu.
        await MouseAsync(rig, EngineInput.MouseEventType.Click, EngineInput.MouseButton.Right, labelCol, seed.Rect.Y);
        await Assert.That(rig.Runner.TabContextMenu.Visible).IsTrue();

        await rig.Runner.Input.HandleKeyAsync(
            new Harbor.Ui.Framework.Rendering.Input.KeyEvent(
                Harbor.Ui.Framework.Rendering.Input.KeyCode.Down,
                default,
                Harbor.Ui.Framework.Rendering.Input.KeyModifiers.None,
                Harbor.Ui.Framework.Rendering.Input.KeyEventType.Press,
                false),
            CancellationToken.None);
        await rig.Runner.Input.HandleKeyAsync(
            new Harbor.Ui.Framework.Rendering.Input.KeyEvent(
                Harbor.Ui.Framework.Rendering.Input.KeyCode.Enter,
                default,
                Harbor.Ui.Framework.Rendering.Input.KeyModifiers.None,
                Harbor.Ui.Framework.Rendering.Input.KeyEventType.Press,
                false),
            CancellationToken.None);

        TabStripState strip = rig.Runner._replStore.State.Chat.TabStrip;
        await Assert.That(strip.Tabs.Select(t => t.SessionId.Value).ToArray()).IsEquivalentTo(new[] { "tab-b" });
        await Assert.That(strip.ActiveTabId!.Value).IsEqualTo("tab-b");
        await Assert.That(rig.Runner.TabContextMenu.Visible).IsFalse();
    }

    [Test]
    public async Task TabContextMenu_CloseAllClosesEveryTab_AndPaintShowsItems()
    {
        const int cols = 108, rows = 34;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        SeedTabs seed = SeedTopTabs(rig, cols, rows, "tab-a", "tab-b");

        int labelCol = FindHeaderColumn(seed.Rect, seed.State, ShellSidebarZone.Session, "tab-a");
        await MouseAsync(rig, EngineInput.MouseEventType.Press, EngineInput.MouseButton.Right, labelCol, seed.Rect.Y);
        var menu = new TabContextMenu();
        menu.Show("tab-a", 2, 2);
        var buffer = TestRender.Buffer(40, 12);
        menu.Paint(buffer, new Rect(0, 0, 40, 12));
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("Close");
        await Assert.That(art).Contains("Close others");
        await Assert.That(art).Contains("Close all");

        rig.Runner.ExecuteTabContextAction(TabContextAction.CloseAll);
        await Assert.That(rig.Runner._replStore.State.Chat.TabStrip.Tabs.Any(t => t.SessionId.Value is "tab-a" or "tab-b")).IsFalse();
    }
}
