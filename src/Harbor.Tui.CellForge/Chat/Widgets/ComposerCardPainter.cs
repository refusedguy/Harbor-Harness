using System.Buffers;
using System.Text;
using Harbor.Tui.CellForge.Layout;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.Framework.Rendering.Widgets;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Shared composer card look for the workspace composer (T5) and the welcome
/// input card (T4a): elevated surface, rounded border, left accent rail,
/// padded prompt area with a reverse-video caret. Painters are allocation-free
/// on steady frames: they read the live <see cref="PromptBuffer.AsSpan"/> view
/// and never materialise a snapshot string.
/// </summary>
public static class ComposerCardPainter
{
    /// <summary>Card surface background (theme Surface slot).</summary>
    public static PackedColor Surface => ChatPalette.Surface;

    /// <summary>Prompt text style on the card surface.</summary>
    public static CellStyle PromptStyle => new(ChatPalette.Text, ChatPalette.Surface);

    /// <summary>Placeholder text style on the card surface.</summary>
    public static CellStyle PlaceholderStyle => new(ChatPalette.Muted, ChatPalette.Surface);

    /// <summary>Focused caret style: accent foreground reversed over the surface.</summary>
    public static CellStyle CaretStyle => new(ChatPalette.Accent, ChatPalette.Surface, StyleAttr.Reverse);

    /// <summary>Blurred caret style: muted foreground reversed over the surface.</summary>
    public static CellStyle BlurredCaretStyle => new(ChatPalette.Muted, ChatPalette.Surface, StyleAttr.Reverse);

    public static CellStyle BorderStyle => new(ChatPalette.Border, ChatPalette.Surface);

    /// <summary>
    /// Content area inside the card border and padding: one border row top and
    /// bottom, an inner accent rail plus one padding column on the left, border
    /// plus one padding column on the right.
    /// </summary>
    public static Rect ContentInset(Rect card)
    {
        if (card.Width <= 0 || card.Height <= 0)
        {
            return default;
        }

        int width = Math.Max(0, card.Width - 5);
        int height = Math.Max(0, card.Height - 2);
        return new Rect(card.X + 3, card.Y + 1, width, height);
    }

    /// <summary>
    /// Fills the card surface and draws the border plus the left accent rail.
    /// The accent rail is always present (accent when focused, hairline when
    /// not) so focused and blurred cards keep identical text geometry.
    /// </summary>
    public static void PaintSurface(ScreenBuffer buffer, Rect card, bool focused) =>
        PaintSurface(buffer, card, focused, new ComposerCardSurfaceComponent());

    internal static void PaintSurface(
        ScreenBuffer buffer,
        Rect card,
        bool focused,
        ComposerCardSurfaceComponent component)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (card.Width <= 0 || card.Height <= 0)
        {
            return;
        }

        CellLayout<ComposerCardAction> layout = component.Layout(
            new ComposerCardSurfaceProps(focused, card.Height),
            card.Width);
        layout.Paint(buffer, card);
    }

    /// <summary>
    /// Paints the live prompt (or its placeholder) plus the caret into
    /// <paramref name="content"/>. Wide runes never split across the right
    /// edge, the caret never lands inside a wide tail, and an empty buffer
    /// shows the placeholder with the caret on its first cell.
    /// </summary>
    public static void PaintPrompt(
        ScreenBuffer buffer,
        Rect content,
        ComposerController composer,
        string? placeholder,
        bool focused)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(composer);
        if (content.Width <= 0 || content.Height <= 0)
        {
            return;
        }

        ReadOnlySpan<char> snapshot = composer.Buffer.AsSpan();
        int caret = composer.Buffer.Cursor;
        int caretStyleX;
        int caretRow = 0;
        int caretCol = 0;
        bool showCaret = true;

        if (snapshot.IsEmpty)
        {
            if (!string.IsNullOrEmpty(placeholder) && content.Width > 1)
            {
                PaintFitted(buffer, content.X + 1, content.Y, placeholder, content.Width - 1, PlaceholderStyle);
            }

            caretStyleX = content.X;
        }
        else if (snapshot.IndexOf('\n') < 0)
        {
            // Single logical line: head-clipped view, matching ComposerPanel.
            int shownChars = FitDisplayCells(snapshot, content.Width);
            buffer.SetText(content.X, content.Y, snapshot[..shownChars], PromptStyle);
            if (caret <= shownChars)
            {
                caretCol = PromptBuffer.DisplayCells(snapshot[..Math.Clamp(caret, 0, shownChars)]);
                showCaret = caretCol <= content.Width;
            }
            else
            {
                showCaret = false;
            }

            caretStyleX = content.X + caretCol;
        }
        else
        {
            int totalRows = MeasureWrappedCaret(snapshot, caret, content.Width, out caretRow, out caretCol);
            int scrollTop = totalRows > content.Height
                ? Math.Clamp(caretRow - content.Height + 1, 0, totalRows - content.Height)
                : 0;
            PaintWrappedText(buffer, snapshot, content.X, content.Y, content.Width, content.Height, scrollTop);
            caretRow -= scrollTop;
            caretStyleX = content.X + caretCol;
        }

        if (showCaret && caretRow >= 0 && caretRow < content.Height && caretStyleX < content.Right)
        {
            int x = Math.Clamp(caretStyleX, content.X, content.Right - 1);
            buffer.SetStyleAt(x, content.Y + caretRow, focused ? CaretStyle : BlurredCaretStyle);
        }
    }

    /// <summary>Paints text fitted to <paramref name="maxCells"/> display cells, left aligned.</summary>
    public static void PaintFitted(ScreenBuffer buffer, int x, int y, string? text, int maxCells, in CellStyle style)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (string.IsNullOrEmpty(text) || maxCells <= 0)
        {
            return;
        }

        ReadOnlySpan<char> span = text.AsSpan();
        int chars = FitDisplayCells(span, maxCells);
        buffer.SetText(x, y, span[..chars], style);
    }

    /// <summary>Paints text fitted to <paramref name="row"/>, centered inside the row.</summary>
    public static void PaintFittedCentered(ScreenBuffer buffer, Rect row, string? text, in CellStyle style)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (string.IsNullOrEmpty(text) || row.Width <= 0 || row.Height <= 0)
        {
            return;
        }

        ReadOnlySpan<char> span = text.AsSpan();
        int chars = FitDisplayCells(span, row.Width);
        int width = PromptBuffer.DisplayCells(span[..chars]);
        int x = row.X + Math.Max(0, (row.Width - width) / 2);
        buffer.SetText(x, row.Y, span[..chars], style);
    }

    /// <summary>Count of opening chars whose display width fits <paramref name="maxCells"/>.</summary>
    internal static int FitDisplayCells(ReadOnlySpan<char> text, int maxCells)
    {
        int cells = 0;
        int consumed = 0;
        var rest = text;
        while (!rest.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(rest, out var rune, out int size) != OperationStatus.Done)
            {
                rune = Rune.ReplacementChar;
                size = 1;
            }

            int w = UnicodeWidth.Width(rune);
            if (cells + w > maxCells)
            {
                break;
            }

            cells += w;
            consumed += size;
            rest = rest[size..];
        }

        return consumed;
    }

    private static int MeasureWrappedCaret(
        ReadOnlySpan<char> snapshot, int caret, int width, out int caretRow, out int caretCol)
    {
        caretRow = 0;
        caretCol = 0;
        int row = 0;
        bool placed = false;
        int lineStart = 0;
        while (true)
        {
            int nl = snapshot[lineStart..].IndexOf('\n');
            int lineEnd = nl < 0 ? snapshot.Length : lineStart + nl;
            int segStart = lineStart;
            while (true)
            {
                int pos = segStart;
                int cells = 0;
                while (pos < lineEnd)
                {
                    var rest = snapshot[pos..lineEnd];
                    if (Rune.DecodeFromUtf16(rest, out var rune, out int size) != OperationStatus.Done)
                    {
                        rune = Rune.ReplacementChar;
                        size = 1;
                    }

                    int w = UnicodeWidth.Width(rune);
                    if (cells + w > width && pos > segStart)
                    {
                        break;
                    }

                    cells += w;
                    pos += size;
                }

                int segEnd = pos;
                if (!placed && caret >= segStart && caret <= lineEnd
                    && (caret < segEnd || segEnd == lineEnd || segEnd == segStart))
                {
                    caretRow = row;
                    caretCol = PromptBuffer.DisplayCells(snapshot[segStart..Math.Clamp(caret, segStart, segEnd)]);
                    placed = true;
                }

                row++;
                if (segEnd >= lineEnd)
                {
                    break;
                }

                segStart = segEnd;
            }

            if (nl < 0)
            {
                break;
            }

            lineStart = lineEnd + 1;
        }

        return Math.Max(1, row);
    }

    private static void PaintWrappedText(
        ScreenBuffer buffer, ReadOnlySpan<char> snapshot, int x, int y, int width, int rows, int scrollTop)
    {
        int row = 0;
        int endRow = scrollTop + rows;
        int lineStart = 0;
        while (row < endRow)
        {
            int nl = snapshot[lineStart..].IndexOf('\n');
            int lineEnd = nl < 0 ? snapshot.Length : lineStart + nl;
            int segStart = lineStart;
            while (true)
            {
                int pos = segStart;
                int cells = 0;
                while (pos < lineEnd)
                {
                    var rest = snapshot[pos..lineEnd];
                    if (Rune.DecodeFromUtf16(rest, out var rune, out int size) != OperationStatus.Done)
                    {
                        rune = Rune.ReplacementChar;
                        size = 1;
                    }

                    int w = UnicodeWidth.Width(rune);
                    if (cells + w > width && pos > segStart)
                    {
                        break;
                    }

                    cells += w;
                    pos += size;
                }

                if (row >= scrollTop)
                {
                    buffer.SetText(x, y + (row - scrollTop), snapshot[segStart..pos], PromptStyle);
                }

                row++;
                if (pos >= lineEnd || row >= endRow)
                {
                    break;
                }

                segStart = pos;
            }

            if (nl < 0 || row >= endRow)
            {
                break;
            }

            lineStart = lineEnd + 1;
        }
    }

    // T5 workspace composer card surface API

    public const int Inset = 1;
    public const int BorderWidth = 1;
    public const int PadLeft = 2;
    public const int Gutter = 2;
    public const int MaxTextRows = 3;
    public const int MinHeight = 3;
    public const int MinWidth = 8;

    public static CellStyle CanvasStyle => new(bg: ChatPalette.Bg);
    public static CellStyle SurfaceStyle => new(bg: ChatPalette.Surface);
    public static CellStyle TitleStyle => new(ChatPalette.Accent, ChatPalette.Surface, StyleAttr.Bold);
    public static CellStyle AccentRailStyle => new(ChatPalette.Accent, ChatPalette.Surface, StyleAttr.Bold);
    public static CellStyle BlurRailStyle => new(ChatPalette.Border, ChatPalette.Surface);

    public static bool Fits(Rect area) => area.Width >= MinWidth && area.Height >= MinHeight;

    public static Rect CardRect(Rect area)
    {
        int vertical = area.Height >= MinHeight + 4 ? Inset : 0;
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
        CellStyle? queuedStyle = null) =>
        Paint(
            buffer,
            area,
            focused,
            title,
            badge,
            badgeStyle,
            queuedText,
            queuedStyle,
            new ComposerCardComponent());

    internal static Rect Paint(
        ScreenBuffer buffer,
        Rect area,
        bool focused,
        string title,
        string? badge,
        CellStyle? badgeStyle,
        string? queuedText,
        CellStyle? queuedStyle,
        ComposerCardComponent component)
    {
        CellLayout<ComposerCardAction> layout = component.Layout(
            new ComposerCardProps(
                area.Height,
                focused,
                title,
                badge,
                badgeStyle.HasValue,
                badgeStyle ?? default,
                queuedText,
                queuedStyle.HasValue,
                queuedStyle ?? default),
            area.Width);
        layout.Paint(buffer, area);
        return Fits(area) ? ContentRect(area) : area;
    }

}
