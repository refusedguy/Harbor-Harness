using System.Text;
using Harbor.Tui.CellForge.Layout;

namespace Harbor.Tui.CellForge.Widgets;

internal enum TabStripActionKind : byte
{
    None = 0,
    Tab = 1,
    NewSession = 2,
}

internal readonly record struct TabStripAction(TabStripActionKind Kind, int Index = 0);

internal readonly record struct SessionTabStripProps(
    TabStripPlan Plan,
    int LayoutSerial,
    int Height,
    int HoverTab,
    bool HoverClose,
    bool HoverNewSession,
    bool ReducedMotion,
    double[] SettleLevels);

/// <summary>Pure layout and hit regions for the session tab strip.</summary>
internal sealed class SessionTabStripComponent
    : CellComponent<SessionTabStripProps, TabStripAction>
{
    private const string StatusGlyph = "●";
    private const string PinGlyph = "▪";
    private const string DirtyGlyph = "•";
    private const string MoreLeftGlyph = "<";
    private const string CloseGlyph = "×";
    private const string NewSessionGlyph = "+";
    private const char UnderlineGlyph = '▁';

    private static CellStyle ActiveStyle => new(attrs: StyleAttr.Reverse);
    private static CellStyle InactiveTitleStyle => ChatPalette.Dim;
    private static StyleCatalog TitleCatalog => new(InactiveTitleStyle, Active: ActiveStyle);
    private static CellStyle PinnedStyle => new(ChatPalette.Accent);
    private static CellStyle DirtyStyle => new(ChatPalette.Warning);
    private static CellStyle ErrorMarkerStyle => new(ChatPalette.Error);
    private static CellStyle OverflowStyle => ChatPalette.Dim;
    private static CellStyle CloseStyle => new(ChatPalette.Muted);
    private static CellStyle HoverTitleStyle => new(ChatPalette.Text);
    private static CellStyle HoverCloseStyle => new(ChatPalette.Error, attrs: StyleAttr.Bold);
    private static CellStyle HoverNewSessionStyle => new(ChatPalette.Accent, attrs: StyleAttr.Bold);

    public override CellLayout<TabStripAction> Build(in SessionTabStripProps props, int width)
    {
        int w = Math.Max(1, width);
        int height = Math.Max(1, props.Height);
        var card = new CellCard<TabStripAction>(w);
        card.Fill(0, 0, w, height, new Rune(' '), new CellStyle(bg: ChatPalette.Bg));

        TabStripPlan plan = props.Plan;
        if (!plan.IsVisible)
        {
            return card.Build(height: height);
        }

        bool hoverEnabled = !props.ReducedMotion;
        var cells = plan.Cells;
        for (int i = 0; i < cells.Length; i++)
        {
            TabCell cell = cells[i];
            if (cell.HasPinMarker)
            {
                card.TextAt(PinGlyph, PinnedStyle, cell.X, 0, truncate: false);
            }

            card.TextAt(
                StatusGlyph,
                StatusStyle(cell.Status),
                cell.X + (cell.HasPinMarker ? TabStripLayout.PinWidth : 0),
                0,
                truncate: false);

            bool hoverTab = hoverEnabled && props.HoverTab == cell.Index;
            bool hoverClose = hoverTab && props.HoverClose;
            CellStyle titleStyle = cell.IsActive
                ? StylePriority.Resolve(TitleCatalog, VisualState.Active, disabled: false)
                : hoverTab && !hoverClose
                    ? HoverTitleStyle
                    : StylePriority.Resolve(TitleCatalog, VisualState.None, disabled: false);
            card.TextAt(cell.Title, titleStyle, cell.TitleX, 0, truncate: false);

            double settleLevel = i < props.SettleLevels.Length ? props.SettleLevels[i] : 0.0;
            bool showMarker = cell.HasDirtyMarker || settleLevel > 0;
            if (showMarker)
            {
                CellStyle markerStyle = cell.HasDirtyMarker
                    ? (cell.HasErrorMarker ? ErrorMarkerStyle : DirtyStyle)
                    : (settleLevel >= 0.5 ? DirtyStyle : InactiveTitleStyle);
                card.TextAt(
                    DirtyGlyph,
                    markerStyle,
                    cell.TitleX + cell.TitleCells,
                    0,
                    truncate: false);
            }

            int markerCell = cell.TitleX + cell.TitleCells;
            if (cell.HasCloseGlyph && (!showMarker || cell.CloseX != markerCell))
            {
                card.TextAt(
                    CloseGlyph,
                    hoverClose ? HoverCloseStyle : CloseStyle,
                    cell.CloseX,
                    0,
                    truncate: false);
            }

            card.Hit(cell.X, 0, cell.Width, 1, new TabStripAction(TabStripActionKind.Tab, cell.Index));
        }

        if (plan.MoreLeft)
        {
            card.TextAt(MoreLeftGlyph, OverflowStyle, 0, 0, truncate: false);
        }

        if (plan.OverflowX >= 0)
        {
            Span<char> label = stackalloc char[TabStripLayout.OverflowLabelMaxChars];
            int labelLen = TabStripLayout.FormatOverflowLabel(plan.HiddenRight, label);
            if (labelLen > 0)
            {
                card.TextAt(new string(label[..labelLen]), OverflowStyle, plan.OverflowX, 0, truncate: false);
            }
        }

        if (plan.NewSessionX >= 0)
        {
            bool hovered = props.HoverNewSession && hoverEnabled;
            card.TextAt(
                NewSessionGlyph,
                hovered ? HoverNewSessionStyle : OverflowStyle,
                plan.NewSessionX,
                0,
                truncate: false);
            card.Hit(plan.NewSessionX, 0, 1, 1, new TabStripAction(TabStripActionKind.NewSession));
        }

        if (props.Height >= SessionTabStripPanel.PreferredRows)
        {
            for (int i = 0; i < cells.Length; i++)
            {
                if (!cells[i].IsActive)
                {
                    continue;
                }

                TabCell cell = cells[i];
                if (cell.Width > 0)
                {
                    card.PadTo(1);
                    card.Separator(PinnedStyle, new Rune(UnderlineGlyph), x: cell.X, length: cell.Width);
                }

                break;
            }
        }

        return card.Build(height: height);
    }

    private static CellStyle StatusStyle(string? status)
    {
        if (string.Equals(status, "run", StringComparison.OrdinalIgnoreCase)
            || string.Equals(status, "running", StringComparison.Ordinal))
        {
            return new CellStyle(ChatPalette.Accent);
        }

        if (string.Equals(status, "err", StringComparison.OrdinalIgnoreCase)
            || string.Equals(status, "error", StringComparison.Ordinal))
        {
            return new CellStyle(ChatPalette.Error);
        }

        return new CellStyle(ChatPalette.Muted);
    }
}
