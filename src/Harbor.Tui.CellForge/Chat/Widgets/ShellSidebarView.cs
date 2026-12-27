using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Shell;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Pure static entry points for the W16 shell chrome painter and hit-tester.
/// Production panels keep a <see cref="ShellSidebarLayout" /> instance so the
/// paint plan and strings are cached across frames; these one-shot helpers
/// build a fresh layout for tests and standalone paints.
/// </summary>
public static class ShellSidebarView
{
    /// <summary>Paints the expanded sidebar, activity rail, header or context sidebar.</summary>
    public static void Paint(
        ScreenBuffer buffer,
        Rect rect,
        ShellSidebarDisplayMode mode,
        ShellSidebarState state,
        ShellHeaderState header,
        ShellChromeConfig config) =>
        new ShellSidebarLayout().Paint(buffer, rect, mode, state, header, config);

    /// <summary>Hit-tests a cell in the expanded sidebar or rail.</summary>
    public static ShellSidebarHit HitTest(
        Rect rect,
        ShellSidebarDisplayMode mode,
        ShellSidebarState state,
        int col,
        int row,
        bool showHints = true,
        SidebarSide side = SidebarSide.Left) =>
        new ShellSidebarLayout().HitTest(rect, mode, state, col, row, showHints, side);

    /// <summary>Hit-tests the top strip/header; returns the action under the cell.</summary>
    public static ShellSidebarHit HitTestHeader(Rect rect, ShellHeaderState state, int col, int row) =>
        new ShellSidebarLayout().HitTestHeader(rect, state, col, row);
}
