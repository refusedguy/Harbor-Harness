using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Raster.Drawing;

/// <summary>Ordered Bayer dithering, level quantization and hash dissolve.</summary>
public static class Dither
{
    private static readonly byte[] Bayer4Matrix =
    [
        0, 8, 2, 10,
        12, 4, 14, 6,
        3, 11, 1, 9,
        15, 7, 13, 5,
    ];

    /// <summary>Bayer 4x4 threshold at (x,y), in 0..15.</summary>
    public static int Bayer4(int x, int y) => Bayer4Matrix[(((y & 3) << 2) + (x & 3))];

    /// <summary>Ordered-dithers the whole canvas down to <paramref name="levelsPerChannel"/> steps per RGB channel.</summary>
    public static void Ordered(Canvas canvas, int levelsPerChannel)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        OrderedArea(canvas, new Rect(0, 0, canvas.Width, canvas.Height), levelsPerChannel);
    }

    /// <summary>Ordered-dithers a rectangle down to the given levels per RGB channel (at least 2).</summary>
    public static void OrderedArea(Canvas canvas, Rect bounds, int levelsPerChannel)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        int levels = Math.Max(2, levelsPerChannel);
        var clipped = bounds.Intersect(new Rect(0, 0, canvas.Width, canvas.Height));
        int steps = levels - 1;
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            for (int x = clipped.X; x < clipped.Right; x++)
            {
                int index = (y * canvas.Width) + x;
                uint pixel = canvas.Pixels[index];
                if ((pixel >> 24) == 0)
                {
                    continue;
                }

                float offset = (Bayer4(x, y) / 16f - 0.5f) / steps;
                canvas.Pixels[index] = Blend.Argb(
                    Blend.AlphaOf(pixel),
                    Quantize(Blend.RedOf(pixel), offset, steps),
                    Quantize(Blend.GreenOf(pixel), offset, steps),
                    Quantize(Blend.BlueOf(pixel), offset, steps));
            }
        }
    }

    private static byte Quantize(byte value, float offset, int steps)
    {
        float unit = value / 255f + offset;
        float snapped = MathF.Round(Math.Clamp(unit, 0f, 1f) * steps) / steps;
        return (byte)MathF.Round(snapped * 255f);
    }

    /// <summary>
    /// Dissolves pixels away: a pixel becomes transparent when its hash noise is at or above
    /// <paramref name="threshold"/> (0..1). Threshold 0 clears everything, 1 keeps everything.
    /// Prior art here is the effects package dissolve pattern, applied to pixels instead of cells.
    /// </summary>
    public static void Dissolve(Canvas canvas, float threshold, uint seed)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        DissolveArea(canvas, new Rect(0, 0, canvas.Width, canvas.Height), threshold, seed);
    }

    /// <summary>Dissolves pixels inside a rectangle. See <see cref="Dissolve"/>.</summary>
    public static void DissolveArea(Canvas canvas, Rect bounds, float threshold, uint seed)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        float clamped = Math.Clamp(threshold, 0f, 1f);
        var clipped = bounds.Intersect(new Rect(0, 0, canvas.Width, canvas.Height));
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            for (int x = clipped.X; x < clipped.Right; x++)
            {
                if (Grain.Noise01(x, y, seed) >= clamped)
                {
                    canvas.Pixels[(y * canvas.Width) + x] = 0u;
                }
            }
        }
    }
}
