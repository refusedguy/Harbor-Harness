using System.Text;
using Harbor.DesignSystem;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Projection;

namespace Harbor.Tui.CellForge.Welcome;

/// <summary>
/// Owns the legacy welcome splash header: its row height, the block HARBOR
/// wordmark glyph/color data, and the compact one-row fallback. The splash
/// panel reserves the header rect and delegates painting here.
/// </summary>
internal static class WelcomeSplashHeader
{
    internal const int HeaderRows = 5;
    internal const int CompactHeaderRows = 1;
    private static readonly MascotCanvasFrame Wordmark = BuildWordmark();

    internal static void Paint(ScreenBuffer buffer, Rect rect, bool compact, Rect clip)
    {
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        if (compact || Wordmark.Width > rect.Width)
        {
            PaintCompactHeader(buffer, rect, clip);
            return;
        }

        int originX = rect.X + ((rect.Width - Wordmark.Width) / 2);
        for (int row = 0; row < Wordmark.Height && row < rect.Height; row++)
        {
            int y = rect.Y + row;
            if (y < clip.Y || y >= clip.Bottom || y < 0 || y >= buffer.Rows)
            {
                continue;
            }

            for (int col = 0; col < Wordmark.Width; col++)
            {
                MascotCanvasCell cell = Wordmark.CellAt(col, row);
                if (cell.Glyph.Value == 0 || cell.Glyph.Value == ' ')
                {
                    continue;
                }

                int x = originX + col;
                if (x < rect.X || x >= rect.Right || x < clip.X || x >= clip.Right || x < 0 || x >= buffer.Cols)
                {
                    continue;
                }

                var style = new CellStyle(ProjectColor(cell.Color), attrs: StyleAttr.Bold);
                buffer.SetRune(x, y, cell.Glyph, in style);
            }
        }
    }

    private static void PaintCompactHeader(ScreenBuffer buffer, Rect rect, Rect clip)
    {
        const int width = 6;
        int x = rect.X + Math.Max(0, (rect.Width - width) / 2);
        int y = rect.Y;
        if (y < clip.Y || y >= clip.Bottom)
        {
            return;
        }

        var left = new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
        var right = new CellStyle(ChatPalette.Warning, attrs: StyleAttr.Bold);
        buffer.SetText(x, y, "HAR", left);
        buffer.SetText(x + 3, y, "BOR", right);
    }

    private static MascotCanvasFrame BuildWordmark()
    {
        string[][] letters =
        [
            [
                "▐▌ ▐▌",
                "▐▌ ▐▌",
                "▐▛▀▜▌",
                "▐▌ ▐▌",
                "▀▘ ▝▀",
            ],
            [
                " ▛▀▜ ",
                "▐▌ ▐▌",
                "▐▛▀▜▌",
                "▐▌ ▐▌",
                "▀▘ ▝▀",
            ],
            [
                "▛▀▀▄ ",
                "▐▌ ▐▌",
                "▛▀▀▘ ",
                "▐▌▐▌ ",
                "▀▘ ▝▀",
            ],
            [
                "▛▀▀▄ ",
                "▐▌ ▐▌",
                "▛▀▀▘ ",
                "▐▌ ▐▌",
                "▀▀▀▘ ",
            ],
            [
                " ▛▀▜ ",
                "▐▌ ▐▌",
                "▐▌ ▐▌",
                "▐▌ ▐▌",
                "▀▘ ▝▀",
            ],
            [
                "▛▀▀▄ ",
                "▐▌ ▐▌",
                "▛▀▀▘ ",
                "▐▌▐▌ ",
                "▀▘ ▝▀",
            ],
        ];

        const int letterWidth = 5;
        const int letterHeight = 5;
        const int gap = 2;
        int width = (letters.Length * letterWidth) + ((letters.Length - 1) * gap);
        var cells = new MascotCanvasCell[width * letterHeight];
        for (int li = 0; li < letters.Length; li++)
        {
            string[] rows = letters[li];
            for (int y = 0; y < letterHeight; y++)
            {
                string row = rows[y];
                for (int cx = 0; cx < letterWidth; cx++)
                {
                    char ch = row[cx];
                    if (ch == ' ')
                    {
                        continue;
                    }

                    int x = (li * (letterWidth + gap)) + cx;
                    float t = (0.68f * (x / (float)(width - 1))) + (0.32f * (y / (float)(letterHeight - 1)));
                    byte r = LerpChannel(0x22, 0xF5, t);
                    byte g = LerpChannel(0xD3, 0x9E, t);
                    byte b = LerpChannel(0xEE, 0x0B, t);
                    if (cx <= 1 && y <= 2)
                    {
                        r = Brighten(r, 0.18f);
                        g = Brighten(g, 0.18f);
                        b = Brighten(b, 0.18f);
                    }

                    if (cx >= 4 || y >= 4)
                    {
                        r = (byte)(r * 0.70f);
                        g = (byte)(g * 0.70f);
                        b = (byte)(b * 0.70f);
                    }

                    if (((x + (y * 3)) % 17) == 0)
                    {
                        r = 0xFE;
                        g = 0xF3;
                        b = 0xC7;
                    }

                    cells[(y * width) + x] = new MascotCanvasCell(new Rune(ch), PackedColor.Rgb(r, g, b));
                }
            }
        }

        return new MascotCanvasFrame(width, letterHeight, cells);
    }

    private static byte Brighten(byte channel, float amount)
    {
        int value = channel + (int)((255 - channel) * amount);
        return (byte)Math.Clamp(value, 0, 255);
    }

    private static PackedColor ProjectColor(PackedColor color)
    {
        if (!color.IsRgb)
        {
            return color;
        }

        (byte r, byte g, byte b) = color.RgbChannels;
        return ProjectRgb(r, g, b);
    }

    private static PackedColor ProjectRgb(byte r, byte g, byte b) =>
        TerminalColorOutput.Project(new RgbColor(r, g, b), TerminalColorPalette.ColorMode);

    private static byte LerpChannel(byte from, byte to, float t)
    {
        float value = from + ((to - from) * t);
        int rounded = (int)MathF.Round(value);
        return (byte)Math.Clamp(rounded, 0, 255);
    }
}
