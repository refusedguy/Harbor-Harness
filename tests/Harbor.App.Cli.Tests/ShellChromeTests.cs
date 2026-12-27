using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Application.Configuration;
using Harbor.App.Cli.Repl;
using Harbor.Storage.Memory;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;
using TUnit.Assertions;
using TUnit.Core;
using EngineInput = Harbor.Tui.CellForge.Input;
using RenderKeyEvent = Harbor.Ui.Framework.Rendering.Input.KeyEvent;
using RenderKeyEventType = Harbor.Ui.Framework.Rendering.Input.KeyEventType;
using RenderKeyCode = Harbor.Ui.Framework.Rendering.Input.KeyCode;
using RenderKeyModifiers = Harbor.Ui.Framework.Rendering.Input.KeyModifiers;

using Harbor.Ui.App.Panels;

using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.App.Settings;
using Harbor.App.Cli.Configuration;
using Harbor.Ui.App.Shell;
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
        rig.Runner.Shell.Sync(cols, rows);
        rig.Screen.Tree.Solve(cols, rows);
    }

    private static int FindPanelRow(ChatScreen screen, string panelId)
    {
        Rect rect = screen.ShellSidebar!.Rect;
        for (int row = rect.Y; row < rect.Bottom; row++)
        {
            ShellSidebarHit hit = ShellSidebarView.HitTest(
                rect, screen.ShellSidebar.DisplayMode, screen.ShellSidebar.ShellState, rect.X + 2, row);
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

            // Legacy "sidebar" placement maps to Auto.
            await File.WriteAllTextAsync(path, """{"settings":{"panelsPlacement":"sidebar"}}""");
            await Assert.That(store.Load().Value.Panels).IsEqualTo(ShellPanelsPlacement.Dock);

            // New preset fields round-trip.
            await File.WriteAllTextAsync(path, """{"settings":{"sidebarMode":"top","sessionsStyle":"strip","panelsPlacement":"dock"}}""");
            UiSettings top = store.Load().Value;
            await Assert.That(top.Sidebar).IsEqualTo(SidebarMode.Top);
            await Assert.That(top.Sessions).IsEqualTo(ShellSessionsStyle.Strip);
            await Assert.That(top.Panels).IsEqualTo(ShellPanelsPlacement.Dock);
            await Assert.That(top.ShellPreset).IsEqualTo("top");

            // Right sidebar is a live shell preset and stays readable.
            await File.WriteAllTextAsync(path, """{"settings":{"sidebarMode":"always","sidebarSide":"right","sidebarWidth":32}}""");
            UiSettings right = store.Load().Value;
            await Assert.That(right.ShellPreset).IsEqualTo("right");
            await Assert.That(right.ToShellChrome().Side).IsEqualTo(SidebarSide.Right);
            await Assert.That(right.ToShellChrome().UsesShellChrome).IsTrue();

            // Panel dock side and width round-trip through config.
            await Assert.That(store.Save(UiSettings.Default with
            {
                PanelSide = SidebarSide.Left,
                PanelWidth = 44,
            }).IsSuccess).IsTrue();
            UiSettings panels = store.Load().Value;
            await Assert.That(panels.PanelSide).IsEqualTo(SidebarSide.Left);
            await Assert.That(panels.PanelWidth).IsEqualTo(44);
            await Assert.That(panels.ToShellChrome().PanelsSide).IsEqualTo(SidebarSide.Left);
            await Assert.That(panels.ToShellChrome().PanelWidth).IsEqualTo(44);
            await Assert.That(store.Save(UiSettings.Default).IsSuccess).IsTrue();
            await Assert.That(store.Load().Value.PanelSide).IsEqualTo(SidebarSide.Right);
            await Assert.That(store.Load().Value.PanelWidth).IsEqualTo(0);

            // Mismatched legacy-style combinations cannot silently land in a
            // hidden/legacy layout: Hidden/Off clears as the Off preset, and a
            // stale sessionsStyle cannot override the chosen sidebar mode.
            await File.WriteAllTextAsync(path, """{"settings":{"sidebarMode":"always","sessionsStyle":"overlay"}}""");
            UiSettings staleOverlay = store.Load().Value;
            await Assert.That(staleOverlay.Sidebar).IsEqualTo(SidebarMode.Always);
            await Assert.That(staleOverlay.Sessions).IsEqualTo(ShellSessionsStyle.List);
            await Assert.That(staleOverlay.ShellPreset).IsEqualTo("left");

            await File.WriteAllTextAsync(path, """{"settings":{"sidebarMode":"always","showSidebar":false,"sessionsStyle":"list"}}""");
            UiSettings hidden = store.Load().Value;
            await Assert.That(hidden.Sidebar).IsEqualTo(SidebarMode.Hidden);
            await Assert.That(hidden.Sessions).IsEqualTo(ShellSessionsStyle.Overlay);
            await Assert.That(hidden.ShellPreset).IsEqualTo("off");
            await Assert.That(hidden.ToShellChrome().UsesShellChrome).IsTrue();
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task UiSettings_Presets_MapToSingleConfigFields_AndKeepGlobalPanelPlacement()
    {
        UiSettings left = UiSettings.Default.WithShellPreset("left");
        await Assert.That(left.Sidebar).IsEqualTo(SidebarMode.Always);
        await Assert.That(left.SidebarSide).IsEqualTo(SidebarSide.Left);
        await Assert.That(left.Sessions).IsEqualTo(ShellSessionsStyle.List);
        await Assert.That(left.Panels).IsEqualTo(ShellPanelsPlacement.Dock);
        await Assert.That(left.ShellPreset).IsEqualTo("left");

        UiSettings right = UiSettings.Default.WithShellPreset("right");
        await Assert.That(right.Sidebar).IsEqualTo(SidebarMode.Always);
        await Assert.That(right.SidebarSide).IsEqualTo(SidebarSide.Right);
        await Assert.That(right.Sessions).IsEqualTo(ShellSessionsStyle.List);
        await Assert.That(right.Panels).IsEqualTo(ShellPanelsPlacement.Dock);
        await Assert.That(right.ShellPreset).IsEqualTo("right");
        await Assert.That(right.ToShellChrome().Side).IsEqualTo(SidebarSide.Right);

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

        // Switching presets keeps an explicit global panel placement.
        UiSettings paged = (UiSettings.Default with { Panels = ShellPanelsPlacement.Page }).WithShellPreset("rail");
        await Assert.That(paged.Panels).IsEqualTo(ShellPanelsPlacement.Page);
    }

    [Test]
    public async Task ConfigSettingsStore_RoundTripsDisabledPanelsAndShortcutOverrides()
    {
        string dir = Path.Combine(Path.GetTempPath(), "harbor-panel-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "config.json");
        try
        {
            var store = new ConfigSettingsStore(new JsonConfigStore(path));
            UiSettings modified = UiSettings.Default
                .WithPanelEnabled("logs", false)
                .WithPanelEnabled("tools", false)
                .WithPanelShortcut("diff-preview", "ctrl+shift+p");
            await Assert.That(store.Save(modified).IsSuccess).IsTrue();

            UiSettings reloaded = store.Load().Value;
            await Assert.That(reloaded.IsPanelEnabled("logs")).IsFalse();
            await Assert.That(reloaded.IsPanelEnabled("tools")).IsFalse();
            await Assert.That(reloaded.IsPanelEnabled("help")).IsTrue();
            await Assert.That(reloaded.ShortcutForPanel("diff-preview")).IsEqualTo("Ctrl+Shift+P");
            await Assert.That(reloaded.ShortcutForPanel("help")).IsEqualTo("Alt+1");
            await Assert.That(reloaded.Panels).IsEqualTo(ShellPanelsPlacement.Dock);

            // Resetting to default removes the persisted overrides.
            await Assert.That(store.Save(reloaded
                .WithPanelEnabled("logs", true)
                .WithPanelEnabled("tools", true)
                .WithPanelShortcut("diff-preview", null)).IsSuccess).IsTrue();
            UiSettings defaults = store.Load().Value;
            await Assert.That(defaults.DisabledPanels).IsNull();
            await Assert.That(defaults.PanelShortcuts).IsNull();
            await Assert.That(defaults.IsPanelEnabled("logs")).IsTrue();
            await Assert.That(defaults.ShortcutForPanel("diff-preview")).IsEqualTo("Alt+3");
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task CtrlB_TogglesRailCollapse_AndBackToExpandedSidebar()
    {
        const int cols = 108, rows = 34;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        Sync(rig, cols, rows);
        await Assert.That(rig.Screen.ShellSidebar!.Rect.Width).IsEqualTo(28);

        await rig.Runner.Input.HandleKeyAsync(Key('b', RenderKeyModifiers.Ctrl), CancellationToken.None);
        Sync(rig, cols, rows);
        await Assert.That(rig.Screen.ShellSidebar.Rect.Width).IsEqualTo(5);
        await Assert.That(rig.Screen.ShellSidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.Rail);
        await Assert.That(rig.Screen.Status.ShellHint).Contains("rail");

        await rig.Runner.Input.HandleKeyAsync(Key('b', RenderKeyModifiers.Ctrl), CancellationToken.None);
        Sync(rig, cols, rows);
        await Assert.That(rig.Screen.ShellSidebar.Rect.Width).IsEqualTo(28);
        await Assert.That(rig.Screen.ShellSidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.Expanded);
    }

    [Test]
    public async Task ExpandedSidebar_HasNoPermanentFooterHint_AndFocusHintHonorsHintsSetting()
    {
        const int cols = 108, rows = 34;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        Sync(rig, cols, rows);
        var renderer = new ReplFrameRenderer(rig.Runner);
        await renderer.RenderFrameAsync(CancellationToken.None);
        string art = TestRender.Art(rig.ScreenSession.PaintBuffer);
        await Assert.That(art).DoesNotContain("Drag border");
        await Assert.That(art).DoesNotContain("Ctrl+B");

        // Tab focuses the sidebar, which shows its contextual hint only while focused.
        await rig.Runner.Input.HandleKeyAsync(KeyCode(RenderKeyCode.Tab), CancellationToken.None);
        Sync(rig, cols, rows);
        await renderer.RenderFrameAsync(CancellationToken.None);
        art = TestRender.Art(rig.ScreenSession.PaintBuffer);
        await Assert.That(art).Contains("↑↓ move");

        _ = rig.Runner.SettingsFlow.Controller.Update(UiSettings.Default with { Hints = false });
        Sync(rig, cols, rows);
        await renderer.RenderFrameAsync(CancellationToken.None);
        art = TestRender.Art(rig.ScreenSession.PaintBuffer);
        await Assert.That(art).DoesNotContain("↑↓ move");
        await Assert.That(art).DoesNotContain("Ctrl+N");
        await Assert.That(art).DoesNotContain("Drag border");
    }

    [Test]
    public async Task DragBorder_ResizesWithin22To40_AndBelowThresholdCollapsesToRail()
    {
        const int cols = 108, rows = 34;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        Sync(rig, cols, rows);
        Rect sidebar = rig.Screen.ShellSidebar!.Rect;
        int border = sidebar.Right - 1;

        // Drag right: 28 -> 36 (clamped to 22..40 on release/persist).
        await MouseAsync(rig, EngineInput.MouseEventType.Press, border, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Drag, border + 8, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Release, border + 8, 5);
        Sync(rig, cols, rows);
        await Assert.That(rig.Screen.ShellSidebar.Rect.Width).IsEqualTo(36);
        await Assert.That(rig.Runner.SettingsFlow.Controller.Current.SidebarWidth).IsEqualTo(36);

        // Drag far left: width < 22 collapses to the 5-col icon rail.
        int border2 = rig.Screen.ShellSidebar.Rect.Right - 1;
        await MouseAsync(rig, EngineInput.MouseEventType.Press, border2, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Drag, 3, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Release, 3, 5);
        Sync(rig, cols, rows);
        await Assert.That(rig.Screen.ShellSidebar.Rect.Width).IsEqualTo(5);
        await Assert.That(rig.Screen.Shell.Collapsed).IsTrue();

        // Double-click the rail border expands it back to the persisted width.
        int railBorder = rig.Screen.ShellSidebar.Rect.Right - 1;
        await MouseAsync(rig, EngineInput.MouseEventType.Press, railBorder, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Release, railBorder, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Press, railBorder, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Release, railBorder, 5);
        Sync(rig, cols, rows);
        await Assert.That(rig.Screen.Shell.Collapsed).IsFalse();
        await Assert.That(rig.Screen.ShellSidebar.Rect.Width).IsEqualTo(36);
    }

    [Test]
    public async Task RightPreset_AppliesLive_DragsBorderAndSurvivesCtrlB()
    {
        const int cols = 108, rows = 34;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        _ = rig.Runner.SettingsFlow.Controller.Update(UiSettings.Default.WithShellPreset("right"));
        Sync(rig, cols, rows);
        Rect sidebar = rig.Screen.ShellSidebar!.Rect;
        await Assert.That(rig.Screen.Shell.SidebarSide).IsEqualTo(SidebarSide.Right);
        await Assert.That(rig.Screen.Shell.Config.Side).IsEqualTo(SidebarSide.Right);
        await Assert.That(sidebar.X).IsEqualTo(cols - ShellChromeConfig.DefaultWidth);
        await Assert.That(sidebar.Width).IsEqualTo(ShellChromeConfig.DefaultWidth);

        // Drag the chat-facing (left) border left: 28 -> 36.
        int border = sidebar.X;
        await MouseAsync(rig, EngineInput.MouseEventType.Press, border, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Drag, border - 8, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Release, border - 8, 5);
        Sync(rig, cols, rows);
        await Assert.That(rig.Screen.ShellSidebar.Rect.Width).IsEqualTo(36);
        await Assert.That(rig.Runner.SettingsFlow.Controller.Current.SidebarWidth).IsEqualTo(36);

        // Ctrl+B folds it to the right rail and back.
        await rig.Runner.Input.HandleKeyAsync(Key('b', RenderKeyModifiers.Ctrl), CancellationToken.None);
        Sync(rig, cols, rows);
        Rect rail = rig.Screen.ShellSidebar.Rect;
        await Assert.That(rail.Width).IsEqualTo(ShellChromeConfig.RailWidth);
        await Assert.That(rail.X).IsEqualTo(cols - ShellChromeConfig.RailWidth);
        await Assert.That(rig.Screen.ShellSidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.Rail);
        await Assert.That(rig.Screen.Shell.SidebarSide).IsEqualTo(SidebarSide.Right);

        await rig.Runner.Input.HandleKeyAsync(Key('b', RenderKeyModifiers.Ctrl), CancellationToken.None);
        Sync(rig, cols, rows);
        await Assert.That(rig.Screen.ShellSidebar.Rect.Width).IsEqualTo(36);
        await Assert.That(rig.Screen.ShellSidebar.Rect.X).IsEqualTo(cols - 36);
    }

    [Test]
    public async Task IconRail_ClickPanels_TogglesDock_AndPaletteOpensPanelRows()
    {
        const int cols = 108, rows = 34;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        _ = rig.Runner.SettingsFlow.Controller.Update(UiSettings.Default.WithShellPreset("rail"));
        Sync(rig, cols, rows);
        Rect sidebar = rig.Screen.ShellSidebar!.Rect;
        await Assert.That(sidebar.Width).IsEqualTo(5);
        await Assert.That(rig.Screen.ShellSidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.Rail);

        // Panels icon (item 4 band) opens Diagnostics in the right dock at 108 (L3).
        await MouseAsync(rig, EngineInput.MouseEventType.Press, sidebar.X + 2, sidebar.Y + 12);
        rig.Runner.Panels.SyncPanelDock();
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"]).IsEqualTo(TuiPanelState.Focused);
        await Assert.That(rig.Screen.Shell.PageActive).IsFalse();
        await Assert.That(rig.Screen.ShellSidebar.Rect.Width).IsEqualTo(5);
        Rect railDock = rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Single().Rect;
        await Assert.That(railDock.Width).IsEqualTo(36);
        await Assert.That(railDock.X).IsEqualTo(cols - 36);

        // The same icon toggles the panel closed.
        await MouseAsync(rig, EngineInput.MouseEventType.Press, sidebar.X + 2, sidebar.Y + 12);
        rig.Runner.Panels.SyncPanelDock();
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"]).IsEqualTo(TuiPanelState.Hidden);
        await Assert.That(rig.Screen.Shell.PageActive).IsFalse();
        await Assert.That(rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Any()).IsFalse();

        // Expand to L1: the sidebar holds sessions only, and Ctrl+P panel rows
        // are the workspace entry point for opening a panel.
        _ = rig.Runner.SettingsFlow.Controller.Update(UiSettings.Default.WithShellPreset("left"));
        Sync(rig, cols, rows);
        await Assert.That(FindPanelRow(rig.Screen, "diagnostics")).IsEqualTo(-1);
        ShellSidebarState sidebarState = rig.Runner.Shell.BuildSidebarState();
        await Assert.That(sidebarState.PanelRows.Count).IsEqualTo(0);

        await rig.Runner.Input.HandleKeyAsync(Key('p', RenderKeyModifiers.Ctrl), CancellationToken.None);
        await Assert.That(rig.Runner._palette.Model.Visible).IsTrue();
        PaletteKeys.Type(rig.Runner._palette, "diagnostics");
        _ = rig.Runner._palette.HandleKey(RenderKeyEvent.Simple(RenderKeyCode.Enter));
        var commit = rig.Runner._palette.Model.TakePendingCommit();
        await Assert.That(commit).IsNotNull();
        await commit!.Value.Handler(commit.Value.Item, CancellationToken.None);
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"]).IsEqualTo(TuiPanelState.Focused);

        // Ctrl+Shift+D closes the active panel and returns focus to composer.
        await rig.Runner.Input.HandleKeyAsync(Key('D', RenderKeyModifiers.Ctrl | RenderKeyModifiers.Shift), CancellationToken.None);
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"]).IsEqualTo(TuiPanelState.Hidden);

        // Opening a panel focuses it; leaving focus returns to the composer,
        // then Tab walks composer -> sidebar -> active panel -> composer.
        rig.Runner.Panels.OpenShellPanel("diagnostics", toggle: false);
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner.Panels.ShellPanelFocused).IsTrue();
        rig.Runner.Panels.ExitShellPanelFocus();
        Sync(rig, cols, rows);
        await rig.Runner.Input.HandleKeyAsync(KeyCode(RenderKeyCode.Tab), CancellationToken.None);
        await Assert.That(rig.Runner.Shell.SidebarFocused).IsTrue();
        await rig.Runner.Input.HandleKeyAsync(KeyCode(RenderKeyCode.Tab), CancellationToken.None);
        await Assert.That(rig.Runner.Panels.ShellPanelFocused).IsTrue();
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
            await Assert.That(rig.Screen.Shell.Mode).IsEqualTo(ChatScreenMode.Welcome);

            await rig.Runner.Input.HandleKeyAsync(Key('p', RenderKeyModifiers.Ctrl), CancellationToken.None);
            await Assert.That(rig.Runner._palette.Model.Visible).IsTrue();
            PaletteKeys.Type(rig.Runner._palette, "panels");
            _ = rig.Runner._palette.HandleKey(RenderKeyEvent.Simple(RenderKeyCode.Enter));
            var commit = rig.Runner._palette.Model.TakePendingCommit();
            await Assert.That(commit).IsNotNull();
            await commit!.Value.Handler(commit.Value.Item, CancellationToken.None);
            await Assert.That(rig.Runner._palette.Model.Visible).IsTrue();

            PaletteKeys.Type(rig.Runner._palette, "diagnostics");
            _ = rig.Runner._palette.HandleKey(RenderKeyEvent.Simple(RenderKeyCode.Enter));
            commit = rig.Runner._palette.Model.TakePendingCommit();
            await Assert.That(commit).IsNotNull();
            await commit!.Value.Handler(commit.Value.Item, CancellationToken.None);
            await Assert.That(rig.Runner._palette.Model.Visible).IsFalse();
            await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"])
                .IsEqualTo(TuiPanelState.Focused);

            await renderer.RenderFrameAsync(CancellationToken.None);
            await Assert.That(TestRender.Art(rig.ScreenSession.PaintBuffer))
                .Contains("No diagnostics reported.");

            Rect sidebar = rig.Screen.ShellSidebar!.Rect;
            Rect header = rig.Screen.Header!.Rect;
            Rect mascot = rig.Screen.Shell.WelcomeMascotRect;
            Rect dock = rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Single().Rect;
            AssertDisjoint(mascot, sidebar);
            AssertDisjoint(mascot, header);
            AssertDisjoint(mascot, dock);
            AssertDisjoint(sidebar, dock);
            await Assert.That(rig.Screen.Shell.PageActive).IsFalse();
            await Assert.That(dock.Width).IsEqualTo(ShellChromeLayout.ResolveDockWidth(cols));

            await rig.Runner.Input.HandleKeyAsync(Key('p', RenderKeyModifiers.Ctrl), CancellationToken.None);
            await Assert.That(rig.Runner._palette.Model.Visible).IsTrue();
            await rig.Runner.Input.HandleKeyAsync(KeyCode(RenderKeyCode.Escape), CancellationToken.None);
            await Assert.That(rig.Runner._palette.Model.Visible).IsFalse();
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
        Rect sidebar = rig.Screen.ShellSidebar!.Rect;

        // Search row (row 2, below the title and New session rows) opens the
        // live filter; typing narrows the list.
        await MouseAsync(rig, EngineInput.MouseEventType.Press, sidebar.X + 4, sidebar.Y + 2);
        await rig.Runner.Input.HandleKeyAsync(Key('p'), CancellationToken.None);
        await rig.Runner.Input.HandleKeyAsync(Key('a'), CancellationToken.None);
        Sync(rig, cols, rows);
        ShellSidebarState state = rig.Screen.ShellSidebar.ShellState;
        await Assert.That(state.Query).IsEqualTo("pa");
        await Assert.That(state.SessionRows.Count).IsEqualTo(1);
        await Assert.That(state.SessionRows[0].Title).IsEqualTo("Panel layout");

        // Esc exits focus; the settings icon lives in the collapsed rail, so
        // collapse with Ctrl+B and click its band (item 5).
        await rig.Runner.Input.HandleKeyAsync(KeyCode(RenderKeyCode.Escape), CancellationToken.None);
        await rig.Runner.Input.HandleKeyAsync(Key('b', RenderKeyModifiers.Ctrl), CancellationToken.None);
        Sync(rig, cols, rows);
        sidebar = rig.Screen.ShellSidebar.Rect;
        await MouseAsync(rig, EngineInput.MouseEventType.Press, sidebar.X + 2, sidebar.Y + 15);
        await Assert.That(rig.Runner.SettingsFlow.Window.Visible).IsTrue();
    }

    [Test]
    public async Task SidebarSessionActions_PinRenameDeleteWithConfirmAndActiveGuard()
    {
        const int cols = 108, rows = 34;
        var store = new MemorySessionStore();
        Session first = (await store.CreateAsync(Directory.GetCurrentDirectory(), "code", "test", "test-model")).Value with { Title = "Fix widget test" };
        Session second = (await store.CreateAsync(Directory.GetCurrentDirectory(), "code", "test", "test-model")).Value with { Title = "Panel layout" };
        await store.UpdateAsync(first);
        await store.UpdateAsync(second);
        using var rig = ReplTestRig.Create(
            sessionStore: store, session: first, cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        await rig.Runner.Sessions.SyncSessionsToStoreAsync(CancellationToken.None);
        Sync(rig, cols, rows);
        rig.Runner.Shell.FocusSidebar();

        ShellSidebarState initial = rig.Runner.Shell.BuildSidebarState();
        int targetIndex = -1;
        for (int i = 0; i < initial.SessionRows.Count; i++)
        {
            if (initial.SessionRows[i].Id == second.Id)
            {
                targetIndex = i;
            }
        }

        await Assert.That(targetIndex).IsGreaterThanOrEqualTo(0);
        rig.Runner.Shell.SetSelection(2 + targetIndex);

        // p pins the selected row and floats it to the top of the session list.
        await rig.Runner.Input.HandleKeyAsync(Key('p'), CancellationToken.None);
        Sync(rig, cols, rows);
        ShellSidebarState pinned = rig.Runner.Shell.BuildSidebarState();
        await Assert.That(pinned.SessionRows[0].Id).IsEqualTo(second.Id);
        await Assert.That(pinned.SessionRows[0].IsPinned).IsTrue();

        await rig.Runner.Input.HandleKeyAsync(Key('p'), CancellationToken.None);
        await Assert.That(rig.Runner.Shell.BuildSidebarState().SessionRows.Any(r => r.Id == second.Id && r.IsPinned)).IsFalse();

        // r opens an inline rename seeded with the current title; typing edits it
        // and Enter persists through the session store.
        await rig.Runner.Input.HandleKeyAsync(Key('r'), CancellationToken.None);
        await Assert.That(rig.Runner.Shell.IsSessionRenaming).IsTrue();
        for (int i = 0; i < "Panel layout".Length; i++)
        {
            await rig.Runner.Input.HandleKeyAsync(KeyCode(RenderKeyCode.Backspace), CancellationToken.None);
        }

        foreach (char c in "Renamed")
        {
            await rig.Runner.Input.HandleKeyAsync(Key(c), CancellationToken.None);
        }

        await Assert.That(rig.Runner.Shell.BuildSidebarState().RenameDraft).IsEqualTo("Renamed");
        await rig.Runner.Input.HandleKeyAsync(KeyCode(RenderKeyCode.Enter), CancellationToken.None);
        await Assert.That(rig.Runner.Shell.IsSessionRenaming).IsFalse();
        await Assert.That((await store.GetAsync(second.Id)).Value.Title).IsEqualTo("Renamed");

        // d arms and a second d deletes the non-active session.
        await rig.Runner.Input.HandleKeyAsync(Key('d'), CancellationToken.None);
        await Assert.That(rig.Runner.Shell.HasArmedSessionDelete).IsTrue();
        await Assert.That(rig.Runner.Shell.BuildSidebarState().DeleteArmedSessionId).IsEqualTo(second.Id);
        await rig.Runner.Input.HandleKeyAsync(Key('d'), CancellationToken.None);
        await Assert.That(rig.Runner.Sessions.LastListedSessions.Any(s => s.Id == second.Id)).IsFalse();
        await Assert.That(rig.Runner.Shell.HasArmedSessionDelete).IsFalse();

        // The active session stays guarded even after the delete confirm is armed.
        rig.Runner.Shell.SetSelection(2);
        await Assert.That(rig.Runner.Shell.BuildSidebarState().SessionRows[0].Id).IsEqualTo(first.Id);
        await rig.Runner.Input.HandleKeyAsync(Key('d'), CancellationToken.None);
        await rig.Runner.Input.HandleKeyAsync(Key('d'), CancellationToken.None);
        await Assert.That(rig.Runner.Sessions.LastListedSessions.Any(s => s.Id == first.Id)).IsTrue();
        await Assert.That(rig.Runner.Shell.BuildSidebarState().Hint).Contains("Cannot delete the current session");
    }

    [Test]
    public async Task CtrlShiftB_TogglesContextSidebarRail_AndPersistsCollapsedState()
    {
        const int cols = 140, rows = 40;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        Sync(rig, cols, rows);
        await Assert.That(rig.Screen.Sidebar!.IsVisible).IsTrue();
        await Assert.That(rig.Screen.Sidebar.Rect.Width).IsEqualTo(ShellChromeConfig.ContextSidebarWidth);
        await Assert.That(rig.Screen.Sidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.Context);

        await rig.Runner.Input.HandleKeyAsync(
            Key('B', RenderKeyModifiers.Ctrl | RenderKeyModifiers.Shift), CancellationToken.None);
        Sync(rig, cols, rows);
        await Assert.That(rig.Screen.Shell.Config.ContextCollapsed).IsTrue();
        await Assert.That(rig.Screen.Sidebar.IsVisible).IsTrue();
        await Assert.That(rig.Screen.Sidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.ContextRail);
        await Assert.That(rig.Screen.Sidebar.Rect.Width).IsEqualTo(ShellChromeConfig.ContextRailWidth);
        await Assert.That(rig.Runner.SettingsFlow.Controller.Current.ContextSidebarCollapsed).IsTrue();
        await Assert.That(rig.Screen.Status.ShellHint).Contains("rail");

        await rig.Runner.Input.HandleKeyAsync(
            Key('B', RenderKeyModifiers.Ctrl | RenderKeyModifiers.Shift), CancellationToken.None);
        Sync(rig, cols, rows);
        await Assert.That(rig.Screen.Shell.Config.ContextCollapsed).IsFalse();
        await Assert.That(rig.Screen.Sidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.Context);
        await Assert.That(rig.Screen.Sidebar.Rect.Width).IsEqualTo(ShellChromeConfig.ContextSidebarWidth);
        await Assert.That(rig.Runner.SettingsFlow.Controller.Current.ContextSidebarCollapsed).IsFalse();
        await Assert.That(rig.Screen.Status.ShellHint).Contains("expanded");
    }

    [Test]
    public async Task ContextSidebar_MouseDoubleClick_HandleClick_AndDragResizePersist()
    {
        const int cols = 140, rows = 40;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        Sync(rig, cols, rows);

        // Double-click the context sidebar's left border to collapse it.
        Rect context = rig.Screen.Sidebar!.Rect;
        for (int i = 0; i < 2; i++)
        {
            await MouseAsync(rig, EngineInput.MouseEventType.Press, context.X, 5);
            await MouseAsync(rig, EngineInput.MouseEventType.Release, context.X, 5);
        }

        Sync(rig, cols, rows);
        await Assert.That(rig.Screen.Sidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.ContextRail);
        await Assert.That(rig.Screen.Sidebar.Rect.Width).IsEqualTo(ShellChromeConfig.ContextRailWidth);
        await Assert.That(rig.Runner.SettingsFlow.Controller.Current.ContextSidebarCollapsed).IsTrue();

        // Double-click the rail's border to expand it back.
        Rect rail = rig.Screen.Sidebar.Rect;
        for (int i = 0; i < 2; i++)
        {
            await MouseAsync(rig, EngineInput.MouseEventType.Press, rail.X, 5);
            await MouseAsync(rig, EngineInput.MouseEventType.Release, rail.X, 5);
        }

        Sync(rig, cols, rows);
        await Assert.That(rig.Screen.Sidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.Context);
        await Assert.That(rig.Screen.Sidebar.Rect.Width).IsEqualTo(ShellChromeConfig.ContextSidebarWidth);
        await Assert.That(rig.Runner.SettingsFlow.Controller.Current.ContextSidebarCollapsed).IsFalse();

        // Click the title-row collapse handle, then click the rail to expand.
        context = rig.Screen.Sidebar.Rect;
        await MouseAsync(rig, EngineInput.MouseEventType.Press, context.Right - 1, context.Y);
        await MouseAsync(rig, EngineInput.MouseEventType.Release, context.Right - 1, context.Y);
        Sync(rig, cols, rows);
        await Assert.That(rig.Screen.Sidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.ContextRail);
        rail = rig.Screen.Sidebar.Rect;
        await MouseAsync(rig, EngineInput.MouseEventType.Press, rail.X + 2, rail.Y + 2);
        await MouseAsync(rig, EngineInput.MouseEventType.Release, rail.X + 2, rail.Y + 2);
        Sync(rig, cols, rows);
        await Assert.That(rig.Screen.Sidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.Context);

        // Drag the left border left: 36 -> 40 (clamped to the 22..40 range).
        context = rig.Screen.Sidebar.Rect;
        await MouseAsync(rig, EngineInput.MouseEventType.Press, context.X, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Drag, context.X - 4, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Release, context.X - 4, 5);
        Sync(rig, cols, rows);
        await Assert.That(rig.Screen.Sidebar.Rect.Width).IsEqualTo(ShellChromeConfig.MaxWidth);
        await Assert.That(rig.Runner.SettingsFlow.Controller.Current.ContextSidebarWidth)
            .IsEqualTo(ShellChromeConfig.MaxWidth);

        // Drag the border right far enough to drop below 22 -> collapsed rail,
        // keeping the persisted expanded width for the next expansion.
        context = rig.Screen.Sidebar.Rect;
        await MouseAsync(rig, EngineInput.MouseEventType.Press, context.X, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Drag, context.X + 30, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Release, context.X + 30, 5);
        Sync(rig, cols, rows);
        await Assert.That(rig.Screen.Sidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.ContextRail);
        await Assert.That(rig.Screen.Sidebar.Rect.Width).IsEqualTo(ShellChromeConfig.ContextRailWidth);
        await Assert.That(rig.Runner.SettingsFlow.Controller.Current.ContextSidebarCollapsed).IsTrue();
        await Assert.That(rig.Runner.SettingsFlow.Controller.Current.ContextSidebarWidth)
            .IsEqualTo(ShellChromeConfig.MaxWidth);
    }

    [Test]
    public async Task ConfigSettingsStore_PersistsContextSidebarWidthAndCollapsed_LegacyReadsDefaults()
    {
        string dir = Path.Combine(Path.GetTempPath(), "harbor-context-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "config.json");
        try
        {
            var store = new ConfigSettingsStore(new JsonConfigStore(path));
            await Assert.That(store.Load().Value.ContextSidebarWidth)
                .IsEqualTo(ShellChromeConfig.ContextSidebarWidth);
            await Assert.That(store.Load().Value.ContextSidebarCollapsed).IsFalse();

            await File.WriteAllTextAsync(
                path,
                """{"settings":{"sidebarMode":"always","sidebarSide":"left","contextSidebarWidth":30,"contextSidebarCollapsed":true}}""");
            UiSettings loaded = store.Load().Value;
            await Assert.That(loaded.ContextSidebarWidth).IsEqualTo(30);
            await Assert.That(loaded.ContextSidebarCollapsed).IsTrue();
            await Assert.That(loaded.ToShellChrome().ContextWidth).IsEqualTo(30);
            await Assert.That(loaded.ToShellChrome().ContextCollapsed).IsTrue();

            await Assert.That(store.Save(loaded with { ContextSidebarWidth = 26, ContextSidebarCollapsed = false }).IsSuccess).IsTrue();
            UiSettings reloaded = store.Load().Value;
            await Assert.That(reloaded.ContextSidebarWidth).IsEqualTo(26);
            await Assert.That(reloaded.ContextSidebarCollapsed).IsFalse();
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task ShellMode_ContextSidebar_ReceivesSessionChromeState()
    {
        const int cols = 140, rows = 40;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        Sync(rig, cols, rows);
        await rig.Runner.Sessions.SeedWelcomeChromeAsync("test/test-model");
        SideBarState state = rig.Screen.Sidebar!.State;
        await Assert.That(state.Model).IsEqualTo("test/test-model");
        await Assert.That(state.SessionId).IsEqualTo(rig.SessionModel.Id);
        await Assert.That(state.Directory).IsEqualTo(rig.SessionModel.Directory);
        await Assert.That(state.ContextWindow).IsGreaterThan(0);

        rig.Screen.Sidebar.State = state with
        {
            SessionTitle = "Context test",
            Model = "test/test-model",
            ContextTokens = 25_000,
            ContextWindow = 100_000,
        };
        Sync(rig, cols, rows);
        var renderer = new ReplFrameRenderer(rig.Runner);
        await renderer.RenderFrameAsync(CancellationToken.None);
        string art = TestRender.Art(rig.ScreenSession.PaintBuffer);
        await Assert.That(art).Contains("CONTEXT");
        await Assert.That(art).Contains("Context test");
        await Assert.That(art).Contains("TOKENS & CACHE");
        await Assert.That(art).Contains("ctx 25%");
    }
}
