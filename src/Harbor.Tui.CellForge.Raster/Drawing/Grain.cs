using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Raster.Drawing;

/// <summary>Deterministic hash grain. Same seed and position always give the same value, with no RNG state.</summary>
public static class Grain
{
    /// <summary>Stable 0..1 hash noise for a pixel coordinate and seed.</summary>
    public static float Noise01(int x, int y, uint seed)
    {
        uint h = seed ^ ((uint)x * 0x8DA6B343u) ^ ((uint)y * 0xD8163841u);
        h ^= h >> 16;
        h *= 0x85EBCA6Bu;
        h ^= h >> 13;
        h *= 0xC2B2AE35u;
        h ^= h >> 16;
        return (h & 0xFFFFFFu) / (float)0x1000000u;
    }

    /// <summary>Adds monochrome grain of the given amount (0..1) to opaque pixels.</summary>
    public static void Apply(Canvas canvas, uint seed, float amount)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ApplyArea(canvas, new Rect(0, 0, canvas.Width, canvas.Height), seed, amount);
    }

    /// <summary>Adds monochrome grain inside a rectangle. Transparent pixels stay untouched.</summary>
    public static void ApplyArea(Canvas canvas, Rect bounds, uint seed, float amount)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        float clamped = Math.Clamp(amount, 0f, 1f);
        if (clamped <= 0f)
        {
            return;
        }

        var clipped = bounds.Intersect(new Rect(0, 0, canvas.Width, canvas.Height));
        float scale = clamped * 255f;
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

                float delta = (Noise01(x, y, seed) - 0.5f) * 2f * scale;
                canvas.Pixels[index] = Blend.Argb(
                    Blend.AlphaOf(pixel),
                    Shift(Blend.RedOf(pixel), delta),
                    Shift(Blend.GreenOf(pixel), delta),
                    Shift(Blend.BlueOf(pixel), delta));
            }
        }
    }

    private static byte Shift(byte value, float delta) => (byte)Math.Clamp(MathF.Round(value + delta), 0f, 255f);
}
