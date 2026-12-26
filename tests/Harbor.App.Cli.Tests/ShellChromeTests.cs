using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Application.Configuration;
using Harbor.App.Cli.Repl;
using Harbor.Storage.Memory;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.State;
using TUnit.Assertions;
using TUnit.Core;
using EngineInput = Harbor.Tui.CellForge.Input;
using RenderKeyEvent = Harbor.Ui.Framework.Rendering.Input.KeyEvent;
using RenderKeyEventType = Harbor.Ui.Framework.Rendering.Input.KeyEventType;
using RenderKeyCode = Harbor.Ui.Framework.Rendering.Input.KeyCode;
using RenderKeyModifiers = Harbor.Ui.Framework.Rendering.Input.KeyModifiers;

using Harbor.Ui.Framework.Panels;

namespace Harbor.App.Cli.Tests;

public class ShellChromeTests
{
    private static RenderKeyEvent Key(char c, RenderKeyModifiers mods = RenderKeyModifiers.None) =>
        new(RenderKeyCode.Char, new Rune(c), mods, RenderKeyEventType.Press, false);

    private static RenderKeyEvent KeyCode(RenderKeyCode code) =>
        new(code, default, RenderKeyModifiers.None, RenderKeyEventType.Press, false);

    private static async Task MouseAsync(ReplTestRig rig, EngineInput.MouseEventType type, int col, int row)
    {
        await rig.Runner.Input.HandleInputAsync(
            EngineInput.InputEvent.FromMouse(new EngineInput.MouseEvent(
                type, EngineInput.MouseButton.Left, col, row, EngineInput.KeyModifiers.None)),
            CancellationToken.None);
    }

    private static void Sync(ReplTestRig rig, int cols, int rows)
    {
        rig.Runner.SyncShellChrome(cols, rows);
        rig.Screen.Tree.Solve(cols, rows);
    }

    private static int FindPanelRow(ChatScreen screen, string panelId)
    {
        Rect rect = screen.Sidebar!.Rect;
        for (int row = rect.Y; row < rect.Bottom; row++)
        {
            ShellSidebarHit hit = ShellSidebarView.HitTest(
                rect, screen.Sidebar.DisplayMode, screen.Sidebar.ShellState, rect.X + 2, row);
            if (hit.Zone == ShellSidebarZone.Panel && hit.Id == panelId)
            {
                return row;
            }
        }

        return -1;
    }

    [Test]
    public async Task ConfigSettingsStore_DefaultsToL1_AndKeepsLegacyValuesReadable()
    {
        string dir = Path.Combine(Path.GetTempPath(), "harbor-shell-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "config.json");
        try
        {
            var store = new ConfigSettingsStore(new JsonConfigStore(path));
            Result<UiSettings> initial = store.Load();
            await Assert.That(initial.IsSuccess).IsTrue();
            await Assert.That(initial.Value).IsEqualTo(UiSettings.Default);
            await Assert.That(initial.Value.ShellPreset).IsEqualTo("left");
            await Assert.That(initial.Value.ToShellChrome().UsesShellChrome).IsTrue();
            await Assert.That(initial.Value.ToShellChrome().Width).IsEqualTo(28);
            await Assert.That(initial.Value.ToShellChrome().Side).IsEqualTo(SidebarSide.Left);

            // Old explicit values stay readable and keep the legacy layout reachable.
            await File.WriteAllTextAsync(path, """{"settings":{"sidebarMode":"auto","sidebarSide":"right","sidebarWidth":42}}""");
            UiSettings legacy = store.Load().Value;
            await Assert.That(legacy.Sidebar).IsEqualTo(SidebarMode.Auto);
            await Assert.That(legacy.SidebarSide).IsEqualTo(SidebarSide.Right);
            await Assert.That(legacy.SidebarWidth).IsEqualTo(42);
            await Assert.That(legacy.ToShellChrome().UsesShellChrome).IsFalse();

            // New preset fields round-trip.
            await File.WriteAllTextAsync(path, """{"settings":{"sidebarMode":"top","sessionsStyle":"strip","panelsPlacement":"dock"}}""");
            UiSettings top = store.Load().Value;
            await Assert.That(top.Sidebar).IsEqualTo(SidebarMode.Top);
            await Assert.That(top.Sessions).IsEqualTo(ShellSessionsStyle.Strip);
            await Assert.That(top.Panels).IsEqualTo(ShellPanelsPlacement.Dock);
            await Assert.That(top.ShellPreset).IsEqualTo("top");
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task UiSettings_Presets_MapToSingleConfigFields()
    {
        UiSettings left = UiSettings.Default.WithShellPreset("left");
        await Assert.That(left.Sidebar).IsEqualTo(SidebarMode.Always);
        await Assert.That(left.SidebarSide).IsEqualTo(SidebarSide.Left);
        await Assert.That(left.Sessions).IsEqualTo(ShellSessionsStyle.List);
        await Assert.That(left.Panels).IsEqualTo(ShellPanelsPlacement.Sidebar);
        await Assert.That(left.ShellPreset).IsEqualTo("left");

        UiSettings top = UiSettings.Default.WithShellPreset("top");
        await Assert.That(top.Sidebar).IsEqualTo(SidebarMode.Top);
        await Assert.That(top.Sessions).IsEqualTo(ShellSessionsStyle.Strip);
        await Assert.That(top.Panels).IsEqualTo(ShellPanelsPlacement.Dock);

        UiSettings rail = UiSettings.Default.WithShellPreset("rail");
        await Assert.That(rail.Sidebar).IsEqualTo(SidebarMode.Rail);
        await Assert.That(rail.ShellPreset).IsEqualTo("rail");

        UiSettings off = UiSettings.Default.WithShellPreset("off");
        await Assert.That(off.Sidebar).IsEqualTo(SidebarMode.Hidden);
        await Assert.That(off.Sessions).IsEqualTo(ShellSessionsStyle.Overlay);
        await Assert.That(off.ShellPreset).IsEqualTo("off");
    }

    [Test]
    public async Task CtrlB_TogglesRailCollapse_AndBackToExpandedSidebar()
    {
        const int cols = 108, rows = 34;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        Sync(rig, cols, rows);
        await Assert.That(rig.Screen.Sidebar!.Rect.Width).IsEqualTo(28);

        await rig.Runner.Input.HandleKeyAsync(Key('b', RenderKeyModifiers.Ctrl), CancellationToken.None);
        Sync(rig, cols, rows);
        await Assert.That(rig.Screen.Sidebar.Rect.Width).IsEqualTo(5);
        await Assert.That(rig.Screen.Sidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.Rail);
        await Assert.That(rig.Screen.Status.ShellHint).Contains("rail");

        await rig.Runner.Input.HandleKeyAsync(Key('b', RenderKeyModifiers.Ctrl), CancellationToken.None);
        Sync(rig, cols, rows);
        await Assert.That(rig.Screen.Sidebar.Rect.Width).IsEqualTo(28);
        await Assert.That(rig.Screen.Sidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.Expanded);
    }

    [Test]
    public async Task DragBorder_ResizesWithin22To40_AndBelowThresholdCollapsesToRail()
    {
        const int cols = 108, rows = 34;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        Sync(rig, cols, rows);
        Rect sidebar = rig.Screen.Sidebar!.Rect;
        int border = sidebar.Right - 1;

        // Drag right: 28 -> 36 (clamped to 22..40 on release/persist).
        await MouseAsync(rig, EngineInput.MouseEventType.Press, border, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Drag, border + 8, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Release, border + 8, 5);
        Sync(rig, cols, rows);
        await Assert.That(rig.Screen.Sidebar.Rect.Width).IsEqualTo(36);
        await Assert.That(rig.Runner.Settings.Controller.Current.SidebarWidth).IsEqualTo(36);

        // Drag far left: width < 22 collapses to the 5-col icon rail.
        int border2 = rig.Screen.Sidebar.Rect.Right - 1;
        await MouseAsync(rig, EngineInput.MouseEventType.Press, border2, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Drag, 3, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Release, 3, 5);
        Sync(rig, cols, rows);
        await Assert.That(rig.Screen.Sidebar.Rect.Width).IsEqualTo(5);
        await Assert.That(rig.Screen.ShellCollapsed).IsTrue();

        // Double-click the rail border expands it back to the persisted width.
        int railBorder = rig.Screen.Sidebar.Rect.Right - 1;
        await MouseAsync(rig, EngineInput.MouseEventType.Press, railBorder, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Release, railBorder, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Press, railBorder, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Release, railBorder, 5);
        Sync(rig, cols, rows);
        await Assert.That(rig.Screen.ShellCollapsed).IsFalse();
        await Assert.That(rig.Screen.Sidebar.Rect.Width).IsEqualTo(36);
    }

    [Test]
    public async Task IconRail_ClickPanels_TogglesDock_AndClickPanelRowOpensIt_WithSpaceToggle()
    {
        const int cols = 108, rows = 34;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        _ = rig.Runner.Settings.Controller.Update(UiSettings.Default.WithShellPreset("rail"));
        Sync(rig, cols, rows);
        Rect sidebar = rig.Screen.Sidebar!.Rect;
        await Assert.That(sidebar.Width).IsEqualTo(5);
        await Assert.That(rig.Screen.Sidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.Rail);

        // ▣ Panels (row 4) opens Diagnostics in the right dock at 108 (L3).
        await MouseAsync(rig, EngineInput.MouseEventType.Press, sidebar.X + 2, sidebar.Y + 4);
        rig.Runner.SyncPanelDock();
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"]).IsEqualTo(TuiPanelState.Focused);
        await Assert.That(rig.Screen.ShellPageActive).IsFalse();
        await Assert.That(rig.Screen.Sidebar.Rect.Width).IsEqualTo(5);
        Rect railDock = rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Single().Rect;
        await Assert.That(railDock.Width).IsEqualTo(36);
        await Assert.That(railDock.X).IsEqualTo(cols - 36);

        // ▣ again toggles the panel closed.
        await MouseAsync(rig, EngineInput.MouseEventType.Press, sidebar.X + 2, sidebar.Y + 4);
        rig.Runner.SyncPanelDock();
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"]).IsEqualTo(TuiPanelState.Hidden);
        await Assert.That(rig.Screen.ShellPageActive).IsFalse();
        await Assert.That(rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Any()).IsFalse();

        // Expand to L1 and click the Diagnostics row directly from the sidebar.
        _ = rig.Runner.Settings.Controller.Update(UiSettings.Default.WithShellPreset("left"));
        Sync(rig, cols, rows);
        int panelRow = FindPanelRow(rig.Screen, "diagnostics");
        await Assert.That(panelRow).IsGreaterThan(0);
        await MouseAsync(rig, EngineInput.MouseEventType.Press, rig.Screen.Sidebar.Rect.X + 4, panelRow);
        rig.Runner.SyncPanelDock();
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"]).IsEqualTo(TuiPanelState.Focused);

        // Clicking an open row toggles it closed and returns focus to the composer.
        int reopenRow = FindPanelRow(rig.Screen, "diagnostics");
        await MouseAsync(rig, EngineInput.MouseEventType.Press, rig.Screen.Sidebar.Rect.X + 4, reopenRow);
        rig.Runner.SyncPanelDock();
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"]).IsEqualTo(TuiPanelState.Hidden);

        // Tab into the sidebar, move to the Diagnostics row, and Space toggles it.
        await rig.Runner.Input.HandleKeyAsync(KeyCode(RenderKeyCode.Tab), CancellationToken.None);
        ShellSidebarState sidebarState = rig.Runner.BuildShellSidebarState();
        int panelIndex = 0;
        for (int i = 0; i < sidebarState.PanelRows.Count; i++)
        {
            if (sidebarState.PanelRows[i].Id == "diagnostics")
            {
                panelIndex = i;
                break;
            }
        }

        int navIndex = 2 + sidebarState.SessionRows.Count + panelIndex;
        for (int i = 0; i <= navIndex; i++)
        {
            await rig.Runner.Input.HandleKeyAsync(KeyCode(RenderKeyCode.Down), CancellationToken.None);
        }

        await rig.Runner.Input.HandleKeyAsync(Key(' '), CancellationToken.None);
        rig.Runner.SyncPanelDock();
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"]).IsNotEqualTo(TuiPanelState.Hidden);
    }

    [Test]
    public async Task OwnerRepro_Welcome_CtrlP_Panels_Diagnostics_Enter_CtrlP_ReturnsComposerFocus()
    {
        foreach ((int cols, int rows) in new[] { (80, 24), (108, 34), (140, 40) })
        {
            using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
            rig.Runner.EnableWelcomeSplash("model: test-model");
            var renderer = new ReplFrameRenderer(rig.Runner);
            await renderer.RenderFrameAsync(CancellationToken.None);
            await Assert.That(rig.Screen.Mode).IsEqualTo(ChatScreenMode.Welcome);

            await rig.Runner.Input.HandleKeyAsync(Key('p', RenderKeyModifiers.Ctrl), CancellationToken.None);
            await Assert.That(rig.Runner._palette.Visible).IsTrue();
            PaletteKeys.Type(rig.Runner._palette, "panels");
            _ = rig.Runner._palette.HandleKey(RenderKeyEvent.Simple(RenderKeyCode.Enter));
            var commit = rig.Runner._palette.TakePendingCommit();
            await Assert.That(commit).IsNotNull();
            await commit!.Value.Handler(commit.Value.Item, CancellationToken.None);
            await Assert.That(rig.Runner._palette.Visible).IsTrue();

            PaletteKeys.Type(rig.Runner._palette, "diagnostics");
            _ = rig.Runner._palette.HandleKey(RenderKeyEvent.Simple(RenderKeyCode.Enter));
            commit = rig.Runner._palette.TakePendingCommit();
            await Assert.That(commit).IsNotNull();
            await commit!.Value.Handler(commit.Value.Item, CancellationToken.None);
            await Assert.That(rig.Runner._palette.Visible).IsFalse();
            await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"])
                .IsEqualTo(TuiPanelState.Focused);

            await renderer.RenderFrameAsync(CancellationToken.None);
            await Assert.That(TestRender.Art(rig.ScreenSession.PaintBuffer))
                .Contains("No diagnostics reported.");

            Rect sidebar = rig.Screen.Sidebar!.Rect;
            Rect header = rig.Screen.Header!.Rect;
            Rect mascot = rig.Screen.ShellWelcomeMascotRect;
            Rect dock = rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Single().Rect;
            AssertDisjoint(mascot, sidebar);
            AssertDisjoint(mascot, header);
            AssertDisjoint(mascot, dock);
            AssertDisjoint(sidebar, dock);
            if (cols < 140)
            {
                await Assert.That(rig.Screen.ShellPageActive).IsTrue();
                await Assert.That(mascot.Width).IsEqualTo(0);
            }
            else
            {
                await Assert.That(rig.Screen.ShellPageActive).IsFalse();
                await Assert.That(dock.Width).IsEqualTo(40);
                await Assert.That(mascot.Width).IsGreaterThan(0);
            }

            await rig.Runner.Input.HandleKeyAsync(Key('p', RenderKeyModifiers.Ctrl), CancellationToken.None);
            await Assert.That(rig.Runner._palette.Visible).IsTrue();
            await rig.Runner.Input.HandleKeyAsync(KeyCode(RenderKeyCode.Escape), CancellationToken.None);
            await Assert.That(rig.Runner._palette.Visible).IsFalse();
            await rig.Runner.Input.HandleKeyAsync(Key('x'), CancellationToken.None);
            await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEqualTo("x");
        }
    }

    private static void AssertDisjoint(Rect a, Rect b)
    {
        bool overlaps = a.Width > 0 && a.Height > 0 && b.Width > 0 && b.Height > 0
            && a.X < b.Right && a.Right > b.X && a.Y < b.Bottom && a.Bottom > b.Y;
        if (overlaps)
        {
            throw new InvalidOperationException($"rectangles overlap: {a} and {b}");
        }
    }

    [Test]
    public async Task SidebarSearch_FiltersSessions_AndSettingsIconOpensSettings()
    {
        const int cols = 108, rows = 34;
        var store = new MemorySessionStore();
        Session first = (await store.CreateAsync(Directory.GetCurrentDirectory(), "code", "test", "test-model")).Value with { Title = "Fix widget test" };
        Session second = (await store.CreateAsync(Directory.GetCurrentDirectory(), "code", "test", "test-model")).Value with { Title = "Panel layout" };
        await store.UpdateAsync(first);
        await store.UpdateAsync(second);
        using var rig = ReplTestRig.Create(sessionStore: store, session: first, cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        await rig.Runner.Sessions.SyncSessionsToStoreAsync(CancellationToken.None);
        Sync(rig, cols, rows);
        Rect sidebar = rig.Screen.Sidebar!.Rect;

        // Search row (row 1) opens the live filter; typing narrows the list.
        await MouseAsync(rig, EngineInput.MouseEventType.Press, sidebar.X + 4, sidebar.Y + 1);
        await rig.Runner.Input.HandleKeyAsync(Key('p'), CancellationToken.None);
        await rig.Runner.Input.HandleKeyAsync(Key('a'), CancellationToken.None);
        Sync(rig, cols, rows);
        ShellSidebarState state = rig.Screen.Sidebar.ShellState;
        await Assert.That(state.Query).IsEqualTo("pa");
        await Assert.That(state.SessionRows.Count).IsEqualTo(1);
        await Assert.That(state.SessionRows[0].Title).IsEqualTo("Panel layout");

        // Esc exits focus; the gear icon lives in the collapsed rail, so
        // collapse with Ctrl+B and click row 5 (⚙).
        await rig.Runner.Input.HandleKeyAsync(KeyCode(RenderKeyCode.Escape), CancellationToken.None);
        await rig.Runner.Input.HandleKeyAsync(Key('b', RenderKeyModifiers.Ctrl), CancellationToken.None);
        Sync(rig, cols, rows);
        sidebar = rig.Screen.Sidebar.Rect;
        await MouseAsync(rig, EngineInput.MouseEventType.Press, sidebar.X + 2, sidebar.Y + 5);
        await Assert.That(rig.Runner.Settings.Visible).IsTrue();
    }
}
