using System.Text;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Shared composer card look: a padded surface inset from its pane edges
/// with a rounded border, accent focus rail and title/badge rail. Used by the
/// workspace composer and reusable by the welcome input card.
/// </summary>
public static class ComposerCardPainter
{
    public const int Inset = 1;
    public const int BorderWidth = 1;
    public const int PadLeft = 2;
    public const int Gutter = 2;
    public const int MaxTextRows = 3;
    public const int MinHeight = 3;
    public const int MinWidth = 8;

    public static CellStyle CanvasStyle => new(bg: ChatPalette.Bg);
    public static CellStyle SurfaceStyle => new(bg: ChatPalette.Surface);
    public static CellStyle BorderStyle => new(ChatPalette.Border, ChatPalette.Surface);
    public static CellStyle TitleStyle => new(ChatPalette.Accent, ChatPalette.Surface, StyleAttr.Bold);
    public static CellStyle AccentRailStyle => new(ChatPalette.Accent, ChatPalette.Surface, StyleAttr.Bold);
    public static CellStyle BlurRailStyle => new(ChatPalette.Border, ChatPalette.Surface);

    public static bool Fits(Rect area) => area.Width >= MinWidth && area.Height >= MinHeight;

    public static Rect CardRect(Rect area)
    {
        int vertical = area.Height >= MinHeight + 2 ? Inset : 0;
        return PanelChrome.Inset(area, Inset, vertical, Inset, vertical);
    }

    public static Rect ContentRect(Rect area)
    {
        Rect card = CardRect(area);
        return PanelChrome.Inset(card, BorderWidth, BorderWidth, BorderWidth, BorderWidth);
    }

    /// <summary>
    /// Paints the card chrome into <paramref name="area"/> and returns the
    /// inner content rect. The whole area is cleared to the canvas surface so
    /// the card reads as a distinct inset panel.
    /// </summary>
    public static Rect Paint(
        ScreenBuffer buffer,
        Rect area,
        bool focused,
        string title,
        string? badge = null,
        CellStyle? badgeStyle = null,
        string? queuedText = null,
        CellStyle? queuedStyle = null)
    {
        buffer.Fill(area, Cell.From(new Rune(' '), CanvasStyle));
        if (!Fits(area))
        {
            return area;
        }

        Rect card = CardRect(area);
        buffer.Fill(card, Cell.From(new Rune(' '), SurfaceStyle));

        if (card.Width < 2 || card.Height < 2)
        {
            return ContentRect(area);
        }

        var border = BorderStyle;
        int x1 = card.X;
        int y1 = card.Y;
        int x2 = card.Right - 1;
        int y2 = card.Bottom - 1;
        buffer.SetRune(x1, y1, new Rune('╭'), border);
        buffer.SetRune(x2, y1, new Rune('╮'), border);
        buffer.SetRune(x1, y2, new Rune('╰'), border);
        buffer.SetRune(x2, y2, new Rune('╯'), border);

        var rule = new Rune(PanelChrome.RuleGlyph);
        for (int x = x1 + 1; x < x2; x++)
        {
            buffer.SetRune(x, y1, rule, border);
            buffer.SetRune(x, y2, rule, border);
        }

        var side = new Rune(PanelChrome.SideGlyph);
        for (int y = y1 + 1; y < y2; y++)
        {
            buffer.SetRune(x1, y, side, border);
            buffer.SetRune(x2, y, side, border);
        }

        int titleX = x1 + 2;
        int titleAvail = Math.Max(0, x2 - 1 - titleX);
        if (titleAvail > 0 && !string.IsNullOrEmpty(title))
        {
            int titleLen = Math.Min(title.Length, titleAvail);
            buffer.SetText(titleX, y1, title.AsSpan(0, titleLen), TitleStyle);
        }

        if (!string.IsNullOrEmpty(badge) && badgeStyle is { } style)
        {
            int badgeX = titleX + title.Length + 1;
            int avail = x2 - badgeX;
            if (avail > 0)
            {
                buffer.SetText(badgeX, y1, badge.AsSpan(0, Math.Min(avail, badge.Length)), style);
            }
        }

        if (!string.IsNullOrEmpty(queuedText))
        {
            int width = PromptBuffer.DisplayCells(queuedText.AsSpan());
            int qx = Math.Max(x1 + 1, x2 - width);
            if (qx > x1 + 1)
            {
                buffer.SetText(qx, y1, queuedText, queuedStyle ?? ChatPalette.ToolRunning);
            }
        }

        Rect content = ContentRect(area);
        if (content.Width > 0 && content.Height > 0)
        {
            var railStyle = focused ? AccentRailStyle : BlurRailStyle;
            var railGlyph = new Rune(focused ? PanelChrome.FocusBarGlyph : PanelChrome.SideGlyph);
            for (int y = content.Y; y < content.Bottom; y++)
            {
                buffer.SetRune(content.X, y, railGlyph, railStyle);
            }
        }

        return content;
    }
}
