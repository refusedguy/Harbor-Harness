using System.Globalization;
using System.Text;
using Harbor.Tui.CellForge.Layout;

namespace Harbor.Tui.CellForge.Widgets;

internal enum ContextSidebarRailAction : byte
{
    None = 0,
    Expand = 1,
}

internal readonly record struct ContextSidebarRailProps(
    int ContextWindow,
    int ContextPercent,
    int Height);

/// <summary>Pure layout for the collapsed context-sidebar rail.</summary>
internal sealed class ContextSidebarRailComponent
    : CellComponent<ContextSidebarRailProps, ContextSidebarRailAction>
{
    private static CellStyle HandleStyle => new(ChatPalette.Accent, ChatPalette.Panel, StyleAttr.Bold);
    private static CellStyle LabelStyle => new(ChatPalette.Muted, ChatPalette.Panel, StyleAttr.Bold);
    private static CellStyle ValueStyle => new(ChatPalette.Text, ChatPalette.Panel);
    private static CellStyle WarnStyle => new(ChatPalette.Warning, ChatPalette.Panel);
    private static CellStyle BorderStyle => new(ChatPalette.Border, ChatPalette.Panel);

    public override CellLayout<ContextSidebarRailAction> Build(in ContextSidebarRailProps props, int width)
    {
        int w = Math.Max(1, width);
        int height = Math.Max(0, props.Height);
        var card = new CellCard<ContextSidebarRailAction>(w);

        card.Fill(0, 0, w, height, new Rune(' '), new CellStyle(bg: ChatPalette.Panel));
        card.Rail(new Rune('│'), BorderStyle, height, 0);
        card.Hit(0, 0, w, height, ContextSidebarRailAction.Expand);

        int innerW = w - 1;
        if (innerW <= 0)
        {
            return card.Build(height: height);
        }

        int row = 0;
        if (row < height)
        {
            card.TextAt(
                "‹",
                HandleStyle,
                1 + Math.Max(0, (innerW - 1) / 2),
                row,
                truncate: false);
            row++;
        }

        if (row >= height)
        {
            return card.Build(height: height);
        }

        string label = PanelChrome.FitOverlayText("CTX", innerW);
        card.TextAt(
            label,
            LabelStyle,
            1 + Math.Max(0, (innerW - UnicodeWidth.Width(label)) / 2),
            row,
            truncate: false);
        row++;

        if (row >= height)
        {
            return card.Build(height: height);
        }

        int pct = props.ContextWindow > 0 ? props.ContextPercent : -1;
        string value = pct >= 0
            ? pct.ToString(CultureInfo.InvariantCulture) + "%"
            : "--";
        value = PanelChrome.FitOverlayText(value, innerW);
        CellStyle valueStyle = pct >= 80 ? WarnStyle : ValueStyle;
        card.TextAt(
            value,
            valueStyle,
            1 + Math.Max(0, (innerW - UnicodeWidth.Width(value)) / 2),
            row,
            truncate: false);

        return card.Build(height: height);
    }
}
