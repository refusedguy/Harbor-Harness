using System.Text;
using Harbor.Tui.CellForge.Brand;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Generic 1-2 line speech bubble primitive. It owns only wrapped lines and
/// paint geometry; quip selection, cooldowns and event mapping live in the
/// chat shell, so this widget stays free of chat and LLM vocabulary.
/// </summary>
public sealed class SpeechBubble
{
    /// <summary>Maximum text rows a bubble may display.</summary>
    public const int MaxLines = 2;

    /// <summary>Minimum bubble width including the frame.</summary>
    public const int MinWidth = 12;

    private string[] _lines = Array.Empty<string>();

    /// <summary>Wrapped lines currently displayed; empty when hidden.</summary>
    public IReadOnlyList<string> Lines => _lines;

    /// <summary>True while the bubble has text to paint.</summary>
    public bool IsVisible => _lines.Length > 0;

    /// <summary>Rectangle painted by the last <see cref="Paint"/> call.</summary>
    public Rect LastRect { get; private set; }

    /// <summary>Sets bubble text wrapped into at most two lines.</summary>
    public void Set(string text, int maxWidth)
    {
        if (string.IsNullOrWhiteSpace(text) || maxWidth <= 2)
        {
            _lines = Array.Empty<string>();
            return;
        }

        string[] wrapped = PanelChrome.WrapOverlayText(text, Math.Max(1, maxWidth - 2));
        if (wrapped.Length == 0)
        {
            _lines = Array.Empty<string>();
            return;
        }

        if (wrapped.Length <= MaxLines)
        {
            _lines = wrapped;
            return;
        }

        _lines = [wrapped[0], wrapped[1]];
    }

    /// <summary>Hides the bubble.</summary>
    public void Clear() => _lines = Array.Empty<string>();

    /// <summary>Returns the box size needed for <paramref name="text"/> within <paramref name="maxWidth"/>.</summary>
    public static Rect Measure(string text, int maxWidth)
    {
        if (string.IsNullOrWhiteSpace(text) || maxWidth < 4)
        {
            return default;
        }

        int inner = Math.Max(1, maxWidth - 2);
        string[] wrapped = PanelChrome.WrapOverlayText(text, inner);
        int lines = Math.Min(MaxLines, Math.Max(1, wrapped.Length));
        int textWidth = 0;
        for (int i = 0; i < lines; i++)
        {
            int width = UnicodeWidth.Width(wrapped[i].AsSpan());
            if (width > textWidth)
            {
                textWidth = width;
            }
        }

        int boxWidth = Math.Min(maxWidth, Math.Max(MinWidth, textWidth + 2));
        return new Rect(0, 0, boxWidth, lines + 2);
    }

    /// <summary>Paints the bubble inside <paramref name="rect"/> (clipped to the rect).</summary>
    public void Paint(ScreenBuffer buffer, Rect rect)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        LastRect = default;
        if (_lines.Length == 0 || rect.Width < 4 || rect.Height < 3)
        {
            return;
        }

        Rect box = new(rect.X, rect.Y, Math.Min(rect.Width, Math.Max(4, UnicodeWidth.Width(_lines[0].AsSpan()) + 2)), Math.Min(rect.Height, _lines.Length + 2));
        PaintFramePreservingBackground(buffer, box);
        LastRect = box;

        int textX = box.X + 1;
        int textWidth = Math.Max(1, box.Width - 2);
        for (int i = 0; i < _lines.Length && i + 1 < box.Height - 1; i++)
        {
            int y = box.Y + 1 + i;
            if (y < 0 || y >= buffer.Rows || textX < 0 || textX >= buffer.Cols)
            {
                continue;
            }

            Cell probe = buffer.Get(textX, y);
            PackedColor background = PackedColor.FromRaw(probe.Bg);
            var style = new CellStyle(ResolveTextColor(background), background, StyleAttr.Bold);
            string line = _lines[i];
            int limit = Math.Min(line.Length, textWidth);
            buffer.SetText(textX, y, line.AsSpan(0, limit), style);
        }
    }

    private static void PaintFramePreservingBackground(ScreenBuffer buffer, Rect box)
    {
        if (box.Width < 2 || box.Height < 2)
        {
            return;
        }

        int x1 = box.X;
        int y1 = box.Y;
        int x2 = box.Right - 1;
        int y2 = box.Bottom - 1;
        var border = GenericPalette.Border;
        PaintGlyph(buffer, x1, y1, '╭', border);
        PaintGlyph(buffer, x2, y1, '╮', border);
        PaintGlyph(buffer, x1, y2, '╰', border);
        PaintGlyph(buffer, x2, y2, '╯', border);
        for (int x = x1 + 1; x < x2; x++)
        {
            PaintGlyph(buffer, x, y1, '─', border);
            PaintGlyph(buffer, x, y2, '─', border);
        }

        for (int y = y1 + 1; y < y2; y++)
        {
            PaintGlyph(buffer, x1, y, '│', border);
            PaintGlyph(buffer, x2, y, '│', border);
        }
    }

    private static void PaintGlyph(ScreenBuffer buffer, int x, int y, char glyph, PackedColor foreground)
    {
        if (x < 0 || x >= buffer.Cols || y < 0 || y >= buffer.Rows)
        {
            return;
        }

        Cell existing = buffer.Get(x, y);
        var style = new CellStyle(foreground, PackedColor.FromRaw(existing.Bg));
        buffer.SetRune(x, y, new Rune(glyph), in style);
    }

    private static PackedColor ResolveTextColor(PackedColor background)
    {
        PackedColor surface = background.IsRgb ? background : GenericPalette.Panel;
        if (surface.IsRgb)
        {
            (byte r, byte g, byte b) = surface.RgbChannels;
            float luminance = ((0.2126f * r) + (0.7152f * g) + (0.0722f * b)) / 255f;
            if (luminance < 0.5f)
            {
                return PackedColor.FromRaw(MascotPalette.White.Raw);
            }
        }

        return GenericPalette.Text;
    }
}
