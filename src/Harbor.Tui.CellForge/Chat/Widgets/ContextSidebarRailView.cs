using Harbor.Tui.CellForge.Rendering;

using Harbor.Ui.App.Shell;
namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Compact right rail for a collapsed context sidebar: a clear expand handle
/// plus a compact context summary so the collapsed state stays discoverable.
/// </summary>
public static class ContextSidebarRailView
{
    private static readonly CellStyle HandleStyle = new(ChatPalette.Accent, ChatPalette.Panel, StyleAttr.Bold);
    private static readonly CellStyle LabelStyle = new(ChatPalette.Muted, ChatPalette.Panel, StyleAttr.Bold);
    private static readonly CellStyle ValueStyle = new(ChatPalette.Text, ChatPalette.Panel);
    private static readonly CellStyle WarnStyle = new(ChatPalette.Warning, ChatPalette.Panel);
    private static readonly CellStyle BorderStyle = new(ChatPalette.Border, ChatPalette.Panel);

    /// <summary>Paints the compact rail into <paramref name="rect"/>.</summary>
    public static void Paint(ScreenBuffer buffer, Rect rect, SideBarState state)
    {
        if (rect.Width <= 0 || rect.Height <= 0 || rect.X >= buffer.Cols || rect.Y >= buffer.Rows)
        {
            return;
        }

        buffer.Fill(rect, Cell.From(new System.Text.Rune(' '), new CellStyle(bg: ChatPalette.Panel)));
        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            buffer.SetRune(rect.X, y, new System.Text.Rune('│'), BorderStyle);
        }

        int innerX = rect.X + 1;
        int innerW = rect.Width - 1;
        if (innerW <= 0)
        {
            return;
        }

        int row = rect.Y;
        if (row < rect.Bottom)
        {
            buffer.SetRune(innerX + Math.Max(0, (innerW - 1) / 2), row, new System.Text.Rune('‹'), HandleStyle);
            row++;
        }

        if (row >= rect.Bottom)
        {
            return;
        }

        string label = PanelChrome.FitOverlayText("CTX", innerW);
        buffer.SetText(innerX + Math.Max(0, (innerW - UnicodeWidth.Width(label)) / 2), row, label, LabelStyle);
        row++;

        if (row >= rect.Bottom)
        {
            return;
        }

        int pct = state.ContextWindow > 0 ? state.ContextPercent : -1;
        string value = pct >= 0 ? pct.ToString(System.Globalization.CultureInfo.InvariantCulture) + "%" : "--";
        value = PanelChrome.FitOverlayText(value, innerW);
        CellStyle valueStyle = pct >= 80 ? WarnStyle : ValueStyle;
        buffer.SetText(innerX + Math.Max(0, (innerW - UnicodeWidth.Width(value)) / 2), row, value, valueStyle);

        // The whole rail is the expand affordance; no secondary hit target
        // competes with the handle glyph.
    }

    /// <summary>True when the click lands on the collapsed rail expand affordance.</summary>
    public static bool TryHitExpandHandle(Rect rect, int col, int row) =>
        rect.Width > 0 && rect.Height > 0 && rect.Contains(col, row);
}
