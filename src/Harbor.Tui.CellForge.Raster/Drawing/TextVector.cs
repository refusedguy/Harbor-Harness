namespace Harbor.Tui.CellForge.Raster.Drawing;

/// <summary>Scalable block vector text. Each glyph pixel becomes a scale-by-scale square. Lowercase maps to uppercase.</summary>
public static class TextVector
{
    /// <summary>Width in pixels of <paramref name="text"/> at the given block scale.</summary>
    public static int Measure(string text, int scale, int tracking = 1)
    {
        ArgumentNullException.ThrowIfNull(text);
        int block = Math.Max(1, scale);
        int gap = Math.Max(0, tracking);
        if (text.Length == 0)
        {
            return 0;
        }

        return ((text.Length * (TextVectorGlyphs.GlyphWidth + gap)) - gap) * block;
    }

    /// <summary>Height in pixels at the given block scale.</summary>
    public static int Height(int scale) => TextVectorGlyphs.GlyphHeight * Math.Max(1, scale);

    /// <summary>Draws text with its top-left corner at (x,y). Unknown characters draw as spaces.</summary>
    public static void Draw(Canvas canvas, int x, int y, string text, int scale, uint color, int tracking = 1)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(text);
        int block = Math.Max(1, scale);
        int gap = Math.Max(0, tracking);
        int advance = (TextVectorGlyphs.GlyphWidth + gap) * block;
        for (int i = 0; i < text.Length; i++)
        {
            string rows = TextVectorGlyphs.RowString(text[i]);
            int glyphX = x + (i * advance);
            for (int row = 0; row < TextVectorGlyphs.GlyphHeight; row++)
            {
                int rowStart = row * (TextVectorGlyphs.GlyphWidth + 1);
                for (int col = 0; col < TextVectorGlyphs.GlyphWidth; col++)
                {
                    if (rows[rowStart + col] != '1')
                    {
                        continue;
                    }

                    int px = glyphX + (col * block);
                    int py = y + (row * block);
                    for (int dy = 0; dy < block; dy++)
                    {
                        for (int dx = 0; dx < block; dx++)
                        {
                            canvas.Plot(px + dx, py + dy, color);
                        }
                    }
                }
            }
        }
    }

    /// <summary>Draws text centered horizontally inside a pixel span.</summary>
    public static void DrawCentered(Canvas canvas, int centerX, int y, string text, int scale, uint color, int tracking = 1)
    {
        int width = Measure(text, scale, tracking);
        Draw(canvas, centerX - (width / 2), y, text, scale, color, tracking);
    }
}
