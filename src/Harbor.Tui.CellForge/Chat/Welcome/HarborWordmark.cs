using System.Text;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.Framework.Rendering.Widgets;

namespace Harbor.Tui.CellForge.Welcome;

/// <summary>
/// Three-row half-block HARBOR wordmark. Six pixel rows are folded into three
/// terminal rows of <c>█</c>, <c>▀</c> and <c>▄</c> cells; empty pixels stay
/// transparent so the welcome scene shows through the counters.
/// </summary>
internal static class HarborWordmark
{
    internal const int Width = 29;
    internal const int Height = 3;

    // Pixel rows, '#' = ink, '.' = transparent. Glyphs are 4 columns wide with
    // a 1-column gap; HAR occupies columns 0..13, BOR columns 15..28.
    private static readonly string[] PixelRows =
    [
        "#..#..##..###..###...##..###.",
        "#..#.#..#.#..#.#..#.#..#.#..#",
        "####.#..#.#..#.###..#..#.#..#",
        "####.####.###..#..#.#..#.###.",
        "#..#.#..#.#.#..#..#.#..#.#.#.",
        "#..#.#..#.#..#.###...##..#..#",
    ];

    private const int SplitColumn = 15;
    private const int ShadowPixelRow = 5;
    private const int HighlightPixelRow = 0;

    private static readonly Rune FullBlock = new(0x2588);
    private static readonly Rune UpperHalf = new(0x2580);
    private static readonly Rune LowerHalf = new(0x2584);

    /// <summary>
    /// Paints the wordmark centered inside <paramref name="logo"/> and returns
    /// the exact cells it occupies, or default when the rect is too small.
    /// </summary>
    internal static Rect Paint(ScreenBuffer buffer, Rect logo)
    {
        if (logo.Width < Width || logo.Height < Height)
        {
            return default;
        }

        int startX = logo.X + Math.Max(0, (logo.Width - Width) / 2);
        int startY = logo.Y + Math.Max(0, (logo.Height - Height) / 2);
        if (startX < 0 || startX + Width > buffer.Cols || startY < 0 || startY + Height > buffer.Rows)
        {
            return default;
        }

        PackedColor accent = ChatPalette.Accent;
        PackedColor warning = ChatPalette.Warning;
        PackedColor cream = ChatPalette.Text;
        PackedColor muted = ChatPalette.Muted;

        for (int row = 0; row < Height; row++)
        {
            int topPixelRow = row * 2;
            int bottomPixelRow = topPixelRow + 1;
            string topMask = PixelRows[topPixelRow];
            string bottomMask = PixelRows[bottomPixelRow];
            for (int column = 0; column < Width; column++)
            {
                bool top = topMask[column] == '#';
                bool bottom = bottomMask[column] == '#';
                if (!top && !bottom)
                {
                    continue;
                }

                PackedColor topTone = Tone(column, topPixelRow, accent, warning, cream, muted);
                PackedColor bottomTone = Tone(column, bottomPixelRow, accent, warning, cream, muted);
                Rune rune;
                PackedColor fg;
                PackedColor bg = default;
                if (top && bottom)
                {
                    if (topTone == bottomTone)
                    {
                        rune = FullBlock;
                        fg = topTone;
                    }
                    else
                    {
                        rune = UpperHalf;
                        fg = topTone;
                        bg = bottomTone;
                    }
                }
                else if (top)
                {
                    rune = UpperHalf;
                    fg = topTone;
                }
                else
                {
                    rune = LowerHalf;
                    fg = bottomTone;
                }

                var style = new CellStyle(fg, bg);
                buffer.SetRune(startX + column, startY + row, rune, in style);
            }
        }

        return new Rect(startX, startY, Width, Height);
    }

    private static PackedColor Tone(
        int column,
        int pixelRow,
        PackedColor accent,
        PackedColor warning,
        PackedColor cream,
        PackedColor muted)
    {
        if (pixelRow == ShadowPixelRow)
        {
            return muted;
        }

        if (column < SplitColumn)
        {
            return accent;
        }

        return pixelRow == HighlightPixelRow ? cream : warning;
    }
}
