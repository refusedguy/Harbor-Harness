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
}
