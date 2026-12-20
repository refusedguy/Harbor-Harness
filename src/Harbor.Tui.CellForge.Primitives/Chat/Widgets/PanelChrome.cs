using System.Text;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Which frame <see cref="PanelChrome.PaintBorderBox"/> draws. Two dialects
/// exist in the chat UI and both are deliberate: modals and pickers speak
/// rounded, the fullscreen image viewer speaks rectilinear.
/// </summary>
public enum BoxStyle : byte
{
    /// <summary>
    /// The dialog language: rounded <c>╭─╮ / │ │ / ╰─╯</c> over a blanked
    /// interior. What every overlay, picker and palette frame uses.
    /// </summary>
    RoundedPanel = 0,

    /// <summary>
    /// The image viewer's rectilinear frame <c>┌─┐ / │ │ / └─┘</c>, drawn over
    /// an interior the CALLER already blanked. The viewer is opaque and
    /// fullscreen: it wipes its own surface first (so no feed cell survives
    /// under the picture), and a second fill here would only repaint blanks
    /// with blanks. Keeping it a parameter rather than a private copy is what
    /// stops the seventh box painter from being born again.
    /// </summary>
    SquareFrame = 1,
}

/// <summary>
/// Panel chrome for the CellForge chat screen: inter-panel borders, panel
/// title rows, chrome backgrounds and inter-message separators (prod-testing
/// feedback: the screen was a single monochrome canvas with no visible zones).
///
/// Single source of truth for chrome STYLES — every color comes from an
/// existing <see cref="GenericPalette"/> / <see cref="TerminalColorPalette"/>
/// slot, never a hardcoded hex or <c>PackedColor.Indexed</c> literal:
/// <list type="bullet">
/// <item>borders / rules → <see cref="GenericPalette.Border"/> (theme Border slot);</item>
/// <item>titles → <see cref="GenericPalette.Accent"/> + bold (same tone as the
/// sidebar SECTION headings in <c>SideBarView</c>);</item>
/// <item>chrome backgrounds → <see cref="GenericPalette.Panel"/> /
/// <see cref="GenericPalette.Surface"/> (theme Panel/Surface slots);</item>
/// <item>message separators → <see cref="GenericPalette.Border"/> (quiet hairline).</item>
/// </list>
/// The chat feed itself keeps the default background as the reference surface —
/// panels read darker/lighter against it, so the eye catches the zones.
///
/// All painters are bounds-safe (clip to the buffer, never throw on tiny or
/// empty rects) and allocation-free on steady-state frames.
///
/// <see cref="PaintBorderBox"/> is the only frame painter for overlays in
/// this layer: the seven private copies it replaced in #553 were the
/// nearest-existing-code trap — whichever one you copied decided whether
/// the degenerate-rect guard came with it. The frame <c>Panel</c> widgets
/// (<c>BorderKind</c>/<c>BorderPanel</c>, in <c>Chat/Rendering/BorderPanel.cs</c>
/// since the #436 move out of the engine) are a deliberately separate owner:
/// four dialects plus title/shadow/focus semantics that overlays do not
/// share — so a new overlay still calls <c>PaintBorderBox</c> instead.
/// </summary>
public static class PanelChrome
{
    /// <summary>Inter-panel border / rule glyph style — theme Border slot.</summary>
    public static CellStyle BorderStyle => new(GenericPalette.Border);

    /// <summary>Panel title style — accent + bold (sidebar SECTION pattern).</summary>
    public static CellStyle TitleStyle => new(GenericPalette.Accent, attrs: StyleAttr.Bold);

    /// <summary>Overlay focus ring style — accent + bold, shared by every modal control.</summary>
    public static CellStyle FocusRingStyle => new(GenericPalette.Accent, attrs: StyleAttr.Bold);

    /// <summary>
    /// Fits overlay text into <paramref name="cells"/> terminal cells without
    /// splitting a wide rune. Adds an ellipsis only when the text is cut.
    /// </summary>
    public static string FitOverlayText(string? text, int cells, bool ellipsis = true) =>
        UnicodeTruncation.Truncate(text, cells, ellipsis ? UnicodeTruncation.Ellipsis : string.Empty);

    /// <summary>
    /// Word-aware display-cell wrap for overlay message bodies: newlines are
    /// preserved, spaces are the break points, and a word wider than the line
    /// is truncated with an ellipsis rather than split mid-word.
    /// </summary>
    public static string[] WrapOverlayText(string? text, int cells)
    {
        if (string.IsNullOrEmpty(text) || cells <= 0)
        {
            return [string.Empty];
        }

        var lines = new List<string>();
        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string[] paragraphs = normalized.Split('\n');
        for (int p = 0; p < paragraphs.Length; p++)
        {
            WrapParagraph(paragraphs[p], cells, lines);
        }

        return lines.Count == 0 ? [string.Empty] : lines.ToArray();
    }

    private static void WrapParagraph(string paragraph, int cells, List<string> lines)
    {
        string remaining = paragraph;
        if (remaining.Length == 0)
        {
            lines.Add(string.Empty);
            return;
        }

        while (remaining.Length > 0)
        {
            if (UnicodeWidth.Width(remaining.AsSpan()) <= cells)
            {
                lines.Add(remaining);
                return;
            }

            ReadOnlySpan<char> span = remaining.AsSpan();
            int fitEnd = 0;
            int lastSpace = -1;
            int width = 0;
            while (fitEnd < span.Length
                   && Rune.DecodeFromUtf16(span[fitEnd..], out Rune rune, out int consumed) == System.Buffers.OperationStatus.Done)
            {
                int w = UnicodeWidth.Width(rune);
                if (width + w > cells)
                {
                    break;
                }

                if (rune.Value == ' ')
                {
                    lastSpace = fitEnd;
                }

                width += w;
                fitEnd += consumed;
            }

            if (lastSpace > 0)
            {
                lines.Add(remaining[..lastSpace]);
                remaining = remaining[(lastSpace + 1)..];
                continue;
            }

            int wordEnd = fitEnd;
            while (wordEnd < remaining.Length && remaining[wordEnd] != ' ')
            {
                wordEnd++;
            }

            lines.Add(UnicodeTruncation.Truncate(remaining[..wordEnd], cells, UnicodeTruncation.Ellipsis));
            remaining = wordEnd < remaining.Length ? remaining[(wordEnd + 1)..] : string.Empty;
        }
    }

    /// <summary>Chrome row background — theme Panel slot.</summary>
    public static PackedColor PanelBackground => GenericPalette.Panel;

    /// <summary>Alternate chrome background — theme Surface slot.</summary>
    public static PackedColor SurfaceBackground => GenericPalette.Surface;

    /// <summary>Inter-message separator style — ultra-subtle theme hairline.</summary>
    public static CellStyle SeparatorStyle => new(GenericPalette.Border);

    /// <summary>No-shift focus-row left bar glyph (focused).</summary>
    public const char FocusBarGlyph = '▌';

    /// <summary>No-shift focus-row left bar glyph (blurred).</summary>
    public const char BlurBarGlyph = '│';

    /// <summary>No-shift focus-row left bar style (focused).</summary>
    public static CellStyle FocusBarStyle => new(GenericPalette.Accent, attrs: StyleAttr.Bold);

    /// <summary>No-shift focus-row left bar style (blurred).</summary>
    public static CellStyle BlurBarStyle => BorderStyle;

    /// <summary>
    /// Paints the focus-row marker in a reserved left column without moving
    /// the row text: focused draws an accent bar, blurred a hairline. Callers
    /// keep their text at <c>x + 1</c> (or further) in both states.
    /// </summary>
    public static void PaintFocusBar(ScreenBuffer buffer, int x, int y, int height, bool focused)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (height <= 0)
        {
            return;
        }

        var style = focused ? FocusBarStyle : BlurBarStyle;
        var glyph = new Rune(focused ? FocusBarGlyph : BlurBarGlyph);
        for (int i = 0; i < height; i++)
        {
            buffer.SetRune(x, y + i, glyph, in style);
        }
    }

    /// <summary>Composer panel title (painted by <c>ComposerPanel</c> when chromed).</summary>
    public const string ComposerTitle = "INPUT";

    /// <summary>Sidebar panel title (painted by <c>SideBarView</c>).</summary>
    public const string SidebarTitle = "CONTEXT";

    /// <summary>Horizontal rule glyph used for top/bottom borders and separators.</summary>
    public const char RuleGlyph = '─';

    /// <summary>Vertical rule glyph used for side borders.</summary>
    public const char SideGlyph = '│';

    /// <summary>
    /// The four corner glyphs of <paramref name="style"/> in paint order —
    /// top-left, top-right, bottom-left, bottom-right. The overlay-frame
    /// glyph table (layout frames keep their own in <c>BorderPanel</c>).
    /// </summary>
    public static ReadOnlySpan<char> CornersFor(BoxStyle style) => style == BoxStyle.SquareFrame
        ? "┌┐└┘"
        : "╭╮╰╯";

    /// <summary>
    /// Paints a horizontal <c>─</c> rule across the top row of
    /// <paramref name="rect"/> in <see cref="BorderStyle"/>. No-op on empty rects.
    /// </summary>
    public static void PaintTopRule(ScreenBuffer buffer, Rect rect)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        PaintRule(buffer, rect.X, rect.Y, rect.Width);
    }

    /// <summary>
    /// Paints a horizontal <c>─</c> rule across the bottom row of
    /// <paramref name="rect"/> in <see cref="BorderStyle"/>. No-op on empty rects.
    /// </summary>
    public static void PaintBottomRule(ScreenBuffer buffer, Rect rect)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (rect.Height <= 0)
        {
            return;
        }

        PaintRule(buffer, rect.X, rect.Bottom - 1, rect.Width);
    }

    /// <summary>
    /// Paints a vertical <c>│</c> rule down the left column of
    /// <paramref name="rect"/> in <see cref="BorderStyle"/>. No-op on empty rects.
    /// </summary>
    public static void PaintLeftRule(ScreenBuffer buffer, Rect rect)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        var style = BorderStyle;
        var glyph = new Rune(SideGlyph);
        for (int i = 0; i < rect.Height; i++)
        {
            buffer.SetRune(rect.X, rect.Y + i, glyph, in style);
        }
    }

    /// <summary>
    /// Paints a titled rule row at (<paramref name="x"/>, <paramref name="y"/>):
    /// <c>─ TITLE ───…</c> — the title in <see cref="TitleStyle"/>, the rules in
    /// <see cref="BorderStyle"/>. Truncates the title when narrower than it;
    /// no-op when <paramref name="width"/> is not positive.
    /// </summary>
    public static void PaintTitleRow(ScreenBuffer buffer, int x, int y, int width, string title)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (width <= 0 || string.IsNullOrEmpty(title))
        {
            return;
        }

        var ruleStyle = BorderStyle;
        var titleStyle = TitleStyle;
        var rule = new Rune(RuleGlyph);

        // Leading rule + space …
        buffer.SetRune(x, y, rule, in ruleStyle);
        buffer.SetRune(x + 1, y, new Rune(' '), in ruleStyle);

        // … title (display-cell truncated to the available width) …
        int titleAvail = Math.Max(0, width - 3);
        int titleCells = 0;
        int titleChars = 0;
        var titleSpan = title.AsSpan();
        while (!titleSpan.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(titleSpan, out var rune, out int consumed) != System.Buffers.OperationStatus.Done)
            {
                rune = Rune.ReplacementChar;
                consumed = 1;
            }

            int w = UnicodeWidth.Width(rune);
            if (titleCells + w > titleAvail)
            {
                break;
            }

            titleCells += w;
            titleChars += consumed;
            titleSpan = titleSpan[consumed..];
        }

        buffer.SetText(x + 2, y, title.AsSpan(0, titleChars), in titleStyle);

        // … trailing rule to the right edge.
        int fillFrom = x + 2 + titleCells + 1;
        int fillTo = x + width;
        for (int cx = fillFrom; cx < fillTo; cx++)
        {
            buffer.SetRune(cx, y, rule, in ruleStyle);
        }

        // Gap between title and trailing rule.
        if (fillFrom < fillTo)
        {
            buffer.SetRune(fillFrom - 1, y, new Rune(' '), in ruleStyle);
        }
    }

    /// <summary>
    /// Paints an inter-message separator: a quiet theme hairline <c>─</c> across
    /// (<paramref name="x"/>, <paramref name="y"/>, <paramref name="width"/>)
    /// in <see cref="SeparatorStyle"/>, keeping the surface already under it.
    /// No-op when <paramref name="width"/> is not positive. Message blocks call
    /// this in their trailing gap row when <see cref="BlockPaintContext.ShowSeparators"/>
    /// is set, so answers stop blending into each other.
    /// </summary>
    public static void PaintMessageSeparator(ScreenBuffer buffer, int x, int y, int width)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (width <= 0 || y < 0 || y >= buffer.Rows)
        {
            return;
        }

        var style = SeparatorStyle;
        var glyph = new Rune(RuleGlyph);
        for (int i = 0; i < width; i++)
        {
            int cx = x + i;
            if (cx < 0 || cx >= buffer.Cols)
            {
                continue;
            }

            Cell existing = buffer.Get(cx, y);
            var cellStyle = existing.Style.Bg.IsDefault
                ? style
                : new CellStyle(style.Fg, existing.Style.Bg, style.Attrs);
            buffer.SetRune(cx, y, glyph, in cellStyle);
        }
    }

    /// <summary>
    /// Fills <paramref name="rect"/> with blank cells on the
    /// <see cref="PanelBackground"/> surface. No-op on empty rects.
    /// </summary>
    public static void FillPanelBackground(ScreenBuffer buffer, Rect rect)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        var cell = Cell.From(new Rune(' '), new CellStyle(bg: PanelBackground));
        buffer.Fill(rect, in cell);
    }

    /// <summary>
    /// Shared chrome subtraction (ratatui <c>Block::inner</c> analogue):
    /// shrinks <paramref name="outer"/> by the given chrome cells per side.
    /// Pure and allocation-free; over-insetting yields an empty rect, never a
    /// negative one. Decorated containers expose this as their
    /// <c>ContentRect</c> so children paint from the inset without knowing
    /// the parent's decor. (Rendering-layer twin: <c>Panel.InsetContent</c> —
    /// the dual Rect vocabulary of #436 keeps one helper per layer.)
    /// </summary>
    public static Rect Inset(Rect outer, int left, int top, int right, int bottom) =>
        new(outer.X + left,
            outer.Y + top,
            Math.Max(0, outer.Width - left - right),
            Math.Max(0, outer.Height - top - bottom));

    /// <summary>
    /// Paints the panel box <paramref name="rect"/>: <see cref="BoxStyle.RoundedPanel"/>
    /// blanks the interior and frames it with the rounded <c>╭╮╰╯</c> set in
    /// <see cref="BorderStyle"/>. Single owner of the dialog frame since #553 —
    /// seven overlays used to hand-roll this method and two of those copies
    /// had lost the degenerate-rect guard below, painting corner glyphs
    /// OUTSIDE the requested rect when it was narrower than two columns (a
    /// squeezed pane or a split-pane drag scribbled into the neighbouring
    /// cell). The guard is now unconditional and lives here, once.
    ///
    /// Bounds-safe twice over: a rect with no room for an interior (below
    /// 2×2) paints nothing at all, and every write clips to the buffer.
    /// Allocation-free on steady-state frames.
    /// </summary>
    /// <param name="buffer">Target grid; <see langword="null"/> throws.</param>
    /// <param name="rect">The box to paint; may be degenerate or off-buffer.</param>
    /// <param name="style">Frame dialect; see <see cref="BoxStyle"/>.</param>
    public static void PaintBorderBox(ScreenBuffer buffer, Rect rect, BoxStyle style = BoxStyle.RoundedPanel)
    {
        ArgumentNullException.ThrowIfNull(buffer);

        if (style == BoxStyle.RoundedPanel)
        {
            FillBoxInterior(buffer, rect);
        }

        // A frame needs one cell on each side of an interior: below 2×2 there
        // is no interior, and x2/y2 already sit outside the rect — so the
        // corner writes would land in the neighbouring cell. Return FIRST,
        // before any corner is written.
        if (rect.Width < 2 || rect.Height < 2)
        {
            return;
        }

        int x1 = rect.X, y1 = rect.Y, x2 = rect.Right - 1, y2 = rect.Bottom - 1;
        ReadOnlySpan<char> corners = CornersFor(style);
        var frame = BorderStyle;

        // SetRune (not the unchecked At(x, y) cell indexer the old copies used)
        // clips to the buffer, so a box hanging off the edge paints what fits
        // instead of writing into the neighbouring row.
        buffer.SetRune(x1, y1, new Rune(corners[0]), in frame);
        buffer.SetRune(x2, y1, new Rune(corners[1]), in frame);
        buffer.SetRune(x1, y2, new Rune(corners[2]), in frame);
        buffer.SetRune(x2, y2, new Rune(corners[3]), in frame);

        var rule = new Rune(RuleGlyph);
        for (int x = x1 + 1; x < x2; x++)
        {
            buffer.SetRune(x, y1, rule, in frame);
            buffer.SetRune(x, y2, rule, in frame);
        }

        var side = new Rune(SideGlyph);
        for (int y = y1 + 1; y < y2; y++)
        {
            buffer.SetRune(x1, y, side, in frame);
            buffer.SetRune(x2, y, side, in frame);
        }
    }

    /// <summary>
    /// Blanks a box interior so no chat cell survives under a frame. The panel
    /// tone rides the FOREGROUND slot of a space cell — inert on screen, and
    /// byte-for-byte what the seven hand-rolled box painters wrote. Moving it
    /// to the background slot (what <see cref="FillPanelBackground"/> does for
    /// chrome rows) would tint every modal interior, so the quirk lives here
    /// once instead of at seven call sites.
    /// </summary>
    private static void FillBoxInterior(ScreenBuffer buffer, Rect rect)
    {
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        var cell = Cell.From(new Rune(' '), new CellStyle(bg: PanelBackground));
        buffer.Fill(rect, in cell);
    }

    private static void PaintRule(ScreenBuffer buffer, int x, int y, int width)
    {
        if (width <= 0)
        {
            return;
        }

        var style = BorderStyle;
        var glyph = new Rune(RuleGlyph);
        for (int i = 0; i < width; i++)
        {
            buffer.SetRune(x + i, y, glyph, in style);
        }
    }
}
