using Harbor.Abstractions.Models.Identifiers;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Panels;
using Harbor.Ui.Framework.Rendering;
using TUnit.Assertions;
using TUnit.Core;
using EngineInput = Harbor.Tui.CellForge.Input;

using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Shell;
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
        rig.Runner.Shell.Sync(cols, rows);
        rig.Runner.Panels.SyncPanelDock();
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
        _ = rig.Runner.SettingsFlow.Controller.Update(UiSettings.Default.WithShellPreset("top"));
        foreach (string id in ids)
        {
            _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.OpenTab(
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
        _ = rig.Runner.SettingsFlow.Controller.Update(UiSettings.Default.WithShellPreset("rail"));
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
        _ = rig.Runner.SettingsFlow.Controller.Update(UiSettings.Default.WithShellPreset("rail"));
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
        await Assert.That(rig.Runner.SettingsFlow.Window.Visible).IsTrue()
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
        await Assert.That(rig.Runner.Tabs.ContextMenu.Visible).IsTrue();
        await Assert.That(rig.Runner.Tabs.ContextMenu.TargetSessionId).IsEqualTo("tab-b");

        // The release half of the right click must not dismiss or re-trigger the menu.
        await MouseAsync(rig, EngineInput.MouseEventType.Click, EngineInput.MouseButton.Right, labelCol, seed.Rect.Y);
        await Assert.That(rig.Runner.Tabs.ContextMenu.Visible).IsTrue();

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
        await Assert.That(rig.Runner.Tabs.ContextMenu.Visible).IsFalse();
    }

    [Test]
    public async Task PanelDock_DragBorderResizesPersistsAndSideSwitchKeepsPanel()
    {
        const int cols = 140, rows = 40;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        Sync(rig, cols, rows);
        rig.Runner.Panels.OpenShellPanel("diagnostics", toggle: false);
        Sync(rig, cols, rows);

        CellForgeDockPanel dock = rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Single();
        await Assert.That(dock.Id).IsEqualTo(CellForgeDockPanel.RightId);
        await Assert.That(dock.Rect.Width).IsEqualTo(40);
        int border = dock.Rect.X;
        await MouseAsync(rig, EngineInput.MouseEventType.Press, EngineInput.MouseButton.Left, border, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Drag, EngineInput.MouseButton.Left, border - 8, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Release, EngineInput.MouseButton.Left, border - 8, 5);
        Sync(rig, cols, rows);

        dock = rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Single();
        await Assert.That(dock.Rect.Width).IsEqualTo(48);
        await Assert.That(rig.Runner.SettingsFlow.Controller.Current.PanelWidth).IsEqualTo(48);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"])
            .IsEqualTo(TuiPanelState.Focused);
        await Assert.That(rig.Screen.Shell.ChatRect.Width).IsEqualTo(cols - 28 - 48);

        // A live side change reattaches the same panel on the left edge.
        _ = rig.Runner.SettingsFlow.Controller.Update(
            rig.Runner.SettingsFlow.Controller.Current with { PanelSide = SidebarSide.Left });
        Sync(rig, cols, rows);
        dock = rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Single();
        await Assert.That(dock.Id).IsEqualTo(CellForgeDockPanel.LeftId);
        await Assert.That(dock.Placement).IsEqualTo(TuiPanelPlacement.Left);
        await Assert.That(dock.Rect.X).IsEqualTo(28);
        await Assert.That(dock.Rect.Width).IsEqualTo(48);
        await Assert.That(rig.Screen.Shell.ChatRect.X).IsEqualTo(28 + 48);
        await Assert.That(rig.Runner._replStore.State.Ui.FocusedPanelId).IsEqualTo("diagnostics");

        // The left dock drags from its chat-facing right border.
        int leftBorder = dock.Rect.Right - 1;
        await MouseAsync(rig, EngineInput.MouseEventType.Press, EngineInput.MouseButton.Left, leftBorder, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Drag, EngineInput.MouseButton.Left, leftBorder + 6, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Release, EngineInput.MouseButton.Left, leftBorder + 6, 5);
        Sync(rig, cols, rows);
        dock = rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Single();
        await Assert.That(dock.Rect.Width).IsEqualTo(54);
        await Assert.That(rig.Runner.SettingsFlow.Controller.Current.PanelWidth).IsEqualTo(54);
        await Assert.That(rig.Screen.Shell.ChatRect.Width).IsEqualTo(cols - 28 - 54);
    }

    [Test]
    public async Task WelcomeStage_StaysReadableBesideSidebarAndOpenPanel_AndRecoversOnClose()
    {
        const int cols = 108, rows = 34;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        rig.Runner.EnableWelcomeSplash("model: test/test-model");
        Sync(rig, cols, rows);
        var renderer = new ReplFrameRenderer(rig.Runner);
        await renderer.RenderFrameAsync(CancellationToken.None);
        var stage = rig.Screen.Timeline.Stage;
        await Assert.That(stage.LastLayout.IsValid).IsTrue();
        int unsqueezedCard = stage.LastLayout.Card.Width;

        rig.Runner.Panels.OpenShellPanel("help", toggle: false);
        Sync(rig, cols, rows);
        await renderer.RenderFrameAsync(CancellationToken.None);
        await Assert.That(stage.LastLayout.IsValid).IsTrue();
        await Assert.That(stage.LastLayout.Card.Width)
            .IsGreaterThanOrEqualTo(Harbor.Tui.CellForge.Welcome.WelcomeInputCard.MinimumCardWidth);
        await Assert.That(stage.InputCard.LastLogoPaint.Width).IsGreaterThanOrEqualTo(stage.LastLayout.Card.Width);
        string art = TestRender.Art(rig.ScreenSession.PaintBuffer);
        await Assert.That(art).Contains("Ask anything");
        await Assert.That(stage.LastLayout.Card.Right).IsLessThanOrEqualTo(rig.Screen.Shell.ChatRect.Right);

        // Dragging the dock border wider keeps the welcome stage inside chat.
        CellForgeDockPanel dock = rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Single();
        int border = dock.Rect.X;
        await MouseAsync(rig, EngineInput.MouseEventType.Press, EngineInput.MouseButton.Left, border, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Drag, EngineInput.MouseButton.Left, border - 8, 5);
        await MouseAsync(rig, EngineInput.MouseEventType.Release, EngineInput.MouseButton.Left, border - 8, 5);
        Sync(rig, cols, rows);
        await renderer.RenderFrameAsync(CancellationToken.None);
        await Assert.That(stage.LastLayout.IsValid).IsTrue();
        await Assert.That(stage.LastLayout.Card.Right).IsLessThanOrEqualTo(rig.Screen.Shell.ChatRect.Right);
        await Assert.That(rig.Screen.Shell.ChatRect.Width).IsGreaterThanOrEqualTo(ShellChromeConfig.MinChatColumns);

        _ = rig.Runner.Panels.TryCloseShellPanel();
        Sync(rig, cols, rows);
        await renderer.RenderFrameAsync(CancellationToken.None);
        await Assert.That(stage.LastLayout.IsValid).IsTrue();
        await Assert.That(stage.LastLayout.Card.Width).IsGreaterThanOrEqualTo(unsqueezedCard);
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

        rig.Runner.Tabs.ExecuteContextAction(TabContextAction.CloseAll);
        await Assert.That(rig.Runner._replStore.State.Chat.TabStrip.Tabs.Any(t => t.SessionId.Value is "tab-a" or "tab-b")).IsFalse();
    }

    [Test]
    public async Task BorderResize_PressOwnsGesture_PreviewOnDrag_PersistsOnRelease()
    {
        const int cols = 108, rows = 34;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        Sync(rig, cols, rows);

        await Assert.That(rig.Runner.Resize.IsResizing).IsFalse();
        Rect sidebar = rig.Screen.ShellSidebar!.Rect;
        int border = sidebar.Right - 1;

        await MouseAsync(rig, EngineInput.MouseEventType.Press, EngineInput.MouseButton.Left, border, 5);
        await Assert.That(rig.Runner.Resize.IsResizing).IsTrue();
        await Assert.That(rig.Runner.SettingsFlow.Controller.Current.SidebarWidth).IsEqualTo(ShellChromeConfig.DefaultWidth);

        await MouseAsync(rig, EngineInput.MouseEventType.Drag, EngineInput.MouseButton.Left, border + 8, 5);
        await Assert.That(rig.Runner.Resize.ShellWidthPreview).IsEqualTo(36);
        await Assert.That(rig.Runner.SettingsFlow.Controller.Current.SidebarWidth)
            .IsEqualTo(ShellChromeConfig.DefaultWidth)
            .Because("drag shows a preview; the width is persisted only on release");

        await MouseAsync(rig, EngineInput.MouseEventType.Release, EngineInput.MouseButton.Left, border + 8, 5);
        await Assert.That(rig.Runner.Resize.IsResizing).IsFalse();
        await Assert.That(rig.Runner.Resize.ShellWidthPreview).IsEqualTo(0);
        await Assert.That(rig.Runner.SettingsFlow.Controller.Current.SidebarWidth).IsEqualTo(36);
        Sync(rig, cols, rows);
        await Assert.That(rig.Screen.ShellSidebar.Rect.Width).IsEqualTo(36);
    }

    [Test]
    public async Task BorderResize_RightPressModalBarrierAndBareDrag_DoNotBeginGesture()
    {
        const int cols = 108, rows = 34;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        Sync(rig, cols, rows);
        Rect sidebar = rig.Screen.ShellSidebar!.Rect;
        int border = sidebar.Right - 1;

        await MouseAsync(rig, EngineInput.MouseEventType.Drag, EngineInput.MouseButton.Left, border + 8, 5);
        await Assert.That(rig.Runner.Resize.IsResizing).IsFalse()
            .Because("drag only updates an already-started press gesture");

        await MouseAsync(rig, EngineInput.MouseEventType.Press, EngineInput.MouseButton.Right, border, 5);
        await Assert.That(rig.Runner.Resize.IsResizing).IsFalse()
            .Because("border resize claims the left button only");

        await PhysicalClickAsync(rig, border, 5);
        await Assert.That(rig.Runner.Resize.IsResizing).IsFalse();
        await Assert.That(rig.Runner.SettingsFlow.Controller.Current.SidebarWidth)
            .IsEqualTo(ShellChromeConfig.DefaultWidth);

        rig.Runner.SettingsFlow.OpenSettings();
        Sync(rig, cols, rows);
        await MouseAsync(rig, EngineInput.MouseEventType.Press, EngineInput.MouseButton.Left, border, 5);
        await Assert.That(rig.Runner.Resize.IsResizing).IsFalse()
            .Because("a modal overlay is a mouse barrier above sidebar borders");
    }

    [Test]
    public async Task ClickRouter_OwnsTabHoverAndPressOnlyActivation()
    {
        using var rig = ReplTestRig.Create();
        rig.Runner.Tabs.WireScreenActions();
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.OpenTab(
            new SessionTab(SessionId.Create("tab-a"), "Alpha")));
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.OpenTab(
            new SessionTab(SessionId.Create("tab-b"), "Beta")));

        var tabs = rig.Screen.Tabs!;
        rig.Screen.SyncTabStrip(rig.Runner._replStore.State.Chat.TabStrip, ReplTestRig.Rows);
        rig.Screen.Tree.Solve(ReplTestRig.Cols, ReplTestRig.Rows);
        tabs.Paint(rig.ScreenSession.PaintBuffer);
        int firstX = tabs.Rect.X + tabs.LastPlan.Cells[0].X + 1;
        int secondX = tabs.Rect.X + tabs.LastPlan.Cells[1].X + 1;
        int row = tabs.Rect.Y;
        await Assert.That(rig.Runner._replStore.State.Chat.TabStrip.ActiveTabId!.Value).IsEqualTo("tab-b");

        await rig.Runner.ClickRouter.HandleMouseAsync(
            new EngineInput.MouseEvent(
                EngineInput.MouseEventType.Press,
                EngineInput.MouseButton.Left,
                firstX,
                row,
                EngineInput.KeyModifiers.None),
            CancellationToken.None);
        await Assert.That(tabs.HoveredTabIndex).IsEqualTo(0)
            .Because("ReplClickRouter owns tab hover updates on press");
        await Assert.That(rig.Runner._replStore.State.Chat.TabStrip.ActiveTabId!.Value).IsEqualTo("tab-a");

        await rig.Runner.ClickRouter.HandleMouseAsync(
            new EngineInput.MouseEvent(
                EngineInput.MouseEventType.Click,
                EngineInput.MouseButton.Left,
                secondX,
                row,
                EngineInput.KeyModifiers.None),
            CancellationToken.None);
        await Assert.That(tabs.HoveredTabIndex).IsEqualTo(-1)
            .Because("the click release half clears tab hover");
        await Assert.That(rig.Runner._replStore.State.Chat.TabStrip.ActiveTabId!.Value).IsEqualTo("tab-a")
            .Because("Click is the release half of Press and must not repeat tab activation");
    }

    [Test]
    public async Task ClickRouter_ModalBarrierBlocksTabContextMenu()
    {
        const int cols = 108, rows = 34;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        SeedTabs seed = SeedTopTabs(rig, cols, rows, "tab-a", "tab-b");
        int labelCol = FindHeaderColumn(seed.Rect, seed.State, ShellSidebarZone.Session, "tab-b");
        await Assert.That(labelCol).IsGreaterThanOrEqualTo(0);

        rig.Runner.SettingsFlow.OpenSettings();
        Sync(rig, cols, rows);
        await rig.Runner.ClickRouter.HandleMouseAsync(
            new EngineInput.MouseEvent(
                EngineInput.MouseEventType.Press,
                EngineInput.MouseButton.Right,
                labelCol,
                seed.Rect.Y,
                EngineInput.KeyModifiers.None),
            CancellationToken.None);
        await Assert.That(rig.Runner.Tabs.ContextMenu.Visible).IsFalse()
            .Because("an open modal blocks click routing before the tab context menu");
    }
}
