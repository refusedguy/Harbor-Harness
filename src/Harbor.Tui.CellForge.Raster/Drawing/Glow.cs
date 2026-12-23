using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Raster.Drawing;

/// <summary>Separable box-blur kernel and additive bloom. Caller supplies reusable scratch, so steady calls allocate nothing.</summary>
public static class Glow
{
    /// <summary>Box-blurs the whole canvas in place. <paramref name="rowScratch"/> must hold at least max(width,height) pixels.</summary>
    public static void BoxBlur(Canvas canvas, int radius, Span<uint> rowScratch)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        BlurArea(canvas, radius, rowScratch, new Rect(0, 0, canvas.Width, canvas.Height));
    }

    /// <summary>Box-blurs a rectangle in place using edge-clamped sampling.</summary>
    public static void BlurArea(Canvas canvas, int radius, Span<uint> rowScratch, Rect bounds)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        int r = Math.Max(0, radius);
        if (r == 0 || bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        if (rowScratch.Length < Math.Max(bounds.Width, bounds.Height))
        {
            throw new ArgumentException("Row scratch is smaller than the blur area.", nameof(rowScratch));
        }

        var clipped = bounds.Intersect(new Rect(0, 0, canvas.Width, canvas.Height));
        if (clipped.Width <= 0 || clipped.Height <= 0)
        {
            return;
        }

        int size = (2 * r) + 1;
        // Horizontal pass: column reads stay inside the original row via the scratch copy.
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            int rowOffset = (y * canvas.Width) + clipped.X;
            canvas.Pixels.Slice(rowOffset, clipped.Width).CopyTo(rowScratch);
            for (int x = 0; x < clipped.Width; x++)
            {
                uint a = 0, rr = 0, g = 0, b = 0;
                for (int k = -r; k <= r; k++)
                {
                    int sx = Math.Clamp(x + k, 0, clipped.Width - 1);
                    uint p = rowScratch[sx];
                    a += p >> 24;
                    rr += (p >> 16) & 0xFFu;
                    g += (p >> 8) & 0xFFu;
                    b += p & 0xFFu;
                }

                canvas.Pixels[rowOffset + x] = Blend.Argb((byte)(a / (uint)size), (byte)(rr / (uint)size), (byte)(g / (uint)size), (byte)(b / (uint)size));
            }
        }

        // Vertical pass: same trick per column.
        for (int x = clipped.X; x < clipped.Right; x++)
        {
            for (int y = 0; y < clipped.Height; y++)
            {
                rowScratch[y] = canvas.Pixels[((clipped.Y + y) * canvas.Width) + x];
            }

            for (int y = 0; y < clipped.Height; y++)
            {
                uint a = 0, rr = 0, g = 0, b = 0;
                for (int k = -r; k <= r; k++)
                {
                    int sy = Math.Clamp(y + k, 0, clipped.Height - 1);
                    uint p = rowScratch[sy];
                    a += p >> 24;
                    rr += (p >> 16) & 0xFFu;
                    g += (p >> 8) & 0xFFu;
                    b += p & 0xFFu;
                }

                canvas.Pixels[((clipped.Y + y) * canvas.Width) + x] =
                    Blend.Argb((byte)(a / (uint)size), (byte)(rr / (uint)size), (byte)(g / (uint)size), (byte)(b / (uint)size));
            }
        }
    }

    /// <summary>Two box-blur passes, which approximates a gaussian kernel.</summary>
    public static void GaussianBlur(Canvas canvas, int radius, Span<uint> rowScratch)
    {
        if (radius <= 0)
        {
            return;
        }

        BoxBlur(canvas, radius, rowScratch);
        BoxBlur(canvas, Math.Max(1, radius / 2), rowScratch);
    }

    /// <summary>
    /// Extracts pixels at or above <paramref name="threshold"/> luminance (0..255) into <paramref name="scratch"/>,
    /// blurs that copy and adds it back over <paramref name="target"/> scaled by <paramref name="strength"/>.
    /// Target and scratch must have the same size.
    /// </summary>
    public static void Bloom(Canvas target, Canvas scratch, int radius, int threshold, float strength, Span<uint> rowScratch)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(scratch);
        if (scratch.Width != target.Width || scratch.Height != target.Height)
        {
            throw new ArgumentException("Bloom scratch must match the target size.", nameof(scratch));
        }

        int clampedThreshold = Math.Clamp(threshold, 0, 255);
        float clampedStrength = Math.Clamp(strength, 0f, 2f);
        Span<uint> dst = target.Pixels;
        Span<uint> src = scratch.Pixels;
        for (int i = 0; i < src.Length; i++)
        {
            uint p = dst[i];
            src[i] = Blend.Luminance(p) >= clampedThreshold && (p >> 24) != 0 ? p : 0u;
        }

        GaussianBlur(scratch, radius, rowScratch);
        for (int i = 0; i < dst.Length; i++)
        {
            uint glow = src[i];
            uint glowR = Blend.RedOf(glow);
            uint glowG = Blend.GreenOf(glow);
            uint glowB = Blend.BlueOf(glow);
            if (glowR == 0 && glowG == 0 && glowB == 0)
            {
                continue;
            }

            uint pixel = dst[i];
            uint r = Math.Min(255u, Blend.RedOf(pixel) + (uint)(glowR * clampedStrength));
            uint g = Math.Min(255u, Blend.GreenOf(pixel) + (uint)(glowG * clampedStrength));
            uint b = Math.Min(255u, Blend.BlueOf(pixel) + (uint)(glowB * clampedStrength));
            uint a = Math.Max(pixel >> 24, glow >> 24);
            dst[i] = Blend.Argb((byte)a, (byte)r, (byte)g, (byte)b);
        }
    }

}
