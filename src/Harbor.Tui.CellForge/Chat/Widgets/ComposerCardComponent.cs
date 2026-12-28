using System.Text;
using Harbor.Tui.CellForge.Layout;

namespace Harbor.Tui.CellForge.Widgets;

internal enum ComposerCardAction : byte
{
    None = 0,
}

internal readonly record struct ComposerCardProps(
    int Height,
    bool Focused,
    string Title,
    string? Badge = null,
    bool HasBadgeStyle = false,
    CellStyle BadgeStyle = default,
    string? QueuedText = null,
    bool HasQueuedStyle = false,
    CellStyle QueuedStyle = default);

internal readonly record struct ComposerCardSurfaceProps(bool Focused, int Height);

/// <summary>Pure cell layout for the workspace composer card chrome.</summary>
internal sealed class ComposerCardComponent
    : CellComponent<ComposerCardProps, ComposerCardAction>
{
    private static readonly Rune Space = new(' ');
    private static readonly string TopLeft = PanelChrome.CornersFor(BoxStyle.RoundedPanel)[0].ToString();
    private static readonly string TopRight = PanelChrome.CornersFor(BoxStyle.RoundedPanel)[1].ToString();
    private static readonly string BottomLeft = PanelChrome.CornersFor(BoxStyle.RoundedPanel)[2].ToString();
    private static readonly string BottomRight = PanelChrome.CornersFor(BoxStyle.RoundedPanel)[3].ToString();
    private static readonly Rune SideRune = new(PanelChrome.SideGlyph);

    public override CellLayout<ComposerCardAction> Build(in ComposerCardProps props, int width)
    {
        int w = Math.Max(1, width);
        int h = Math.Max(1, props.Height);
        var card = new CellCard<ComposerCardAction>(w);
        card.Fill(0, 0, w, h, Space, ComposerCardPainter.CanvasStyle);

        var area = new Rect(0, 0, w, h);
        if (!ComposerCardPainter.Fits(area))
        {
            return card.Build(height: h);
        }

        Rect bounds = ComposerCardPainter.CardRect(area);
        card.Fill(bounds.X, bounds.Y, bounds.Width, bounds.Height, Space, ComposerCardPainter.SurfaceStyle);
        if (bounds.Width < 2 || bounds.Height < 2)
        {
            return card.Build(height: h);
        }

        CellStyle border = ComposerCardPainter.BorderStyle;
        int x1 = bounds.X;
        int y1 = bounds.Y;
        int x2 = bounds.Right - 1;
        int y2 = bounds.Bottom - 1;
        int ruleLength = x2 - (x1 + 1);
        if (ruleLength > 0)
        {
            string rule = new(PanelChrome.RuleGlyph, ruleLength);
            card.TextAt(rule, border, x1 + 1, y1, truncate: false);
            card.TextAt(rule, border, x1 + 1, y2, truncate: false);
        }

        int sideHeight = y2 - (y1 + 1);
        if (sideHeight > 0)
        {
            card.Rail(SideRune, border, sideHeight, x1, y: y1 + 1);
            card.Rail(SideRune, border, sideHeight, x2, y: y1 + 1);
        }

        card.TextAt(TopLeft, border, x1, y1, truncate: false);
        card.TextAt(TopRight, border, x2, y1, truncate: false);
        card.TextAt(BottomLeft, border, x1, y2, truncate: false);
        card.TextAt(BottomRight, border, x2, y2, truncate: false);

        int titleX = x1 + 2;
        int titleAvail = Math.Max(0, x2 - 1 - titleX);
        string title = props.Title;
        if (titleAvail > 0 && !string.IsNullOrEmpty(title))
        {
            int titleLength = Math.Min(title.Length, titleAvail);
            card.TextAt(title[..titleLength], ComposerCardPainter.TitleStyle, titleX, y1, truncate: false);
        }

        string? badge = props.Badge;
        if (!string.IsNullOrEmpty(badge) && props.HasBadgeStyle)
        {
            int badgeX = titleX + title.Length + 1;
            int avail = x2 - badgeX;
            if (avail > 0)
            {
                CellStyle badgeStyle = props.BadgeStyle;
                card.TextAt(badge[..Math.Min(avail, badge.Length)], badgeStyle, badgeX, y1, truncate: false);
            }
        }

        string? queued = props.QueuedText;
        if (!string.IsNullOrEmpty(queued))
        {
            int queuedWidth = PromptBuffer.DisplayCells(queued.AsSpan());
            int queuedX = Math.Max(x1 + 1, x2 - queuedWidth);
            if (queuedX > x1 + 1)
            {
                CellStyle queuedStyle = props.HasQueuedStyle ? props.QueuedStyle : ChatPalette.ToolRunning;
                card.TextAt(
                    queued,
                    queuedStyle,
                    queuedX,
                    y1,
                    truncate: false);
            }
        }

        Rect content = ComposerCardPainter.ContentRect(area);
        if (content.Width > 0 && content.Height > 0)
        {
            CellStyle railStyle = props.Focused
                ? ComposerCardPainter.AccentRailStyle
                : ComposerCardPainter.BlurRailStyle;
            var railGlyph = new Rune(props.Focused ? PanelChrome.FocusBarGlyph : PanelChrome.SideGlyph);
            card.Rail(railGlyph, railStyle, content.Height, content.X, y: content.Y);
        }

        return card.Build(height: h);
    }
}

/// <summary>Pure cell layout for the welcome input card surface chrome.</summary>
internal sealed class ComposerCardSurfaceComponent
    : CellComponent<ComposerCardSurfaceProps, ComposerCardAction>
{
    private static readonly Rune Space = new(' ');
    private static readonly Rune Vertical = new('│');
    private static readonly Rune AccentBar = new('▌');
    private static readonly string TopLeft = PanelChrome.CornersFor(BoxStyle.RoundedPanel)[0].ToString();
    private static readonly string TopRight = PanelChrome.CornersFor(BoxStyle.RoundedPanel)[1].ToString();
    private static readonly string BottomLeft = PanelChrome.CornersFor(BoxStyle.RoundedPanel)[2].ToString();
    private static readonly string BottomRight = PanelChrome.CornersFor(BoxStyle.RoundedPanel)[3].ToString();

    public override CellLayout<ComposerCardAction> Build(in ComposerCardSurfaceProps props, int width)
    {
        int w = Math.Max(1, width);
        int h = Math.Max(1, props.Height);
        var card = new CellCard<ComposerCardAction>(w);
        card.Fill(0, 0, w, h, Space, ComposerCardPainter.SurfaceStyle);

        CellStyle border = ComposerCardPainter.BorderStyle;
        CellStyle accent = props.Focused ? ComposerCardPainter.AccentRailStyle : border;
        string horizontal = new('─', w);
        card.TextAt(horizontal, border, 0, 0, truncate: false);
        if (h > 1)
        {
            card.TextAt(horizontal, border, 0, h - 1, truncate: false);
        }

        card.Rail(Vertical, border, h, 0);
        if (w > 1)
        {
            card.Rail(Vertical, border, h, w - 1);
        }

        card.TextAt(TopLeft, border, 0, 0, truncate: false);
        card.TextAt(TopRight, border, w - 1, 0, truncate: false);
        if (h > 1)
        {
            card.TextAt(BottomLeft, border, 0, h - 1, truncate: false);
            card.TextAt(BottomRight, border, w - 1, h - 1, truncate: false);
        }

        int railX = Math.Min(w - 2, 1);
        if (railX >= 0 && h > 2)
        {
            card.Rail(AccentBar, accent, h - 2, railX, y: 1);
        }

        return card.Build(height: h);
    }
}