using Harbor.Tui.CellForge.Layout;

using Harbor.Ui.App.Shell;
namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Compact right rail for a collapsed context sidebar: a clear expand handle
/// plus a compact context summary so the collapsed state stays discoverable.
/// </summary>
public static class ContextSidebarRailView
{
    internal static ContextSidebarRailProps PropsOf(SideBarState state, int height) =>
        new(state.ContextWindow, state.ContextPercent, height);

    /// <summary>Paints the compact rail into <paramref name="rect"/>.</summary>
    public static void Paint(ScreenBuffer buffer, Rect rect, SideBarState state)
    {
        if (rect.Width <= 0 || rect.Height <= 0 || rect.X >= buffer.Cols || rect.Y >= buffer.Rows)
        {
            return;
        }

        var component = new ContextSidebarRailComponent();
        CellLayout<ContextSidebarRailAction> layout = component.Layout(PropsOf(state, rect.Height), rect.Width);
        layout.Paint(buffer, rect);
    }

    /// <summary>True when the click lands on the collapsed rail expand affordance.</summary>
    public static bool TryHitExpandHandle(Rect rect, int col, int row) =>
        rect.Width > 0 && rect.Height > 0 && rect.Contains(col, row);
}
