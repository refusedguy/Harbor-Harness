using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Raster.Drawing;

/// <summary>Gradient fills. Colors are written with SRC_OVER blending.</summary>
public static class Gradients
{
    /// <summary>Fills a rectangle with a two-stop linear gradient from <paramref name="from"/> to <paramref name="to"/> in canvas coordinates.</summary>
    public static void FillLinear(Canvas canvas, Rect bounds, ShapePoint from, ShapePoint to, uint fromColor, uint toColor)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        var clipped = bounds.Intersect(new Rect(0, 0, canvas.Width, canvas.Height));
        float dx = to.X - from.X;
        float dy = to.Y - from.Y;
        float len2 = (dx * dx) + (dy * dy);
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            for (int x = clipped.X; x < clipped.Right; x++)
            {
                float t = len2 <= 0f ? 0f : ((x - from.X) * dx + (y - from.Y) * dy) / len2;
                canvas.Plot(x, y, Blend.Lerp(fromColor, toColor, t));
            }
        }
    }

    /// <summary>Fills a rectangle with a horizontal two-stop gradient.</summary>
    public static void FillHorizontal(Canvas canvas, Rect bounds, uint left, uint right) =>
        FillLinear(canvas, bounds, new ShapePoint(bounds.X, bounds.Y), new ShapePoint(Math.Max(bounds.X, bounds.Right - 1), bounds.Y), left, right);

    /// <summary>Fills a rectangle with a vertical two-stop gradient.</summary>
    public static void FillVertical(Canvas canvas, Rect bounds, uint top, uint bottom) =>
        FillLinear(canvas, bounds, new ShapePoint(bounds.X, bounds.Y), new ShapePoint(bounds.X, Math.Max(bounds.Y, bounds.Bottom - 1)), top, bottom);

    /// <summary>Fills a circle area with a radial gradient, opaque at the center and fading at the rim.</summary>
    public static void FillRadial(Canvas canvas, int cx, int cy, int radius, uint centerColor, uint edgeColor)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (radius <= 0)
        {
            return;
        }

        for (int y = cy - radius; y <= cy + radius; y++)
        {
            for (int x = cx - radius; x <= cx + radius; x++)
            {
                long dx = x - cx;
                long dy = y - cy;
                long d2 = (dx * dx) + (dy * dy);
                if (d2 > (long)radius * radius)
                {
                    continue;
                }

                float t = MathF.Sqrt(d2) / radius;
                canvas.Plot(x, y, Blend.Lerp(centerColor, edgeColor, t));
            }
        }
    }

    /// <summary>Scales alpha across a rectangle along the from-to axis by a factor interpolated from alphaFrom to alphaTo.</summary>
    public static void ApplyAlphaGradient(Canvas canvas, Rect bounds, ShapePoint from, ShapePoint to, float alphaFrom, float alphaTo)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        var clipped = bounds.Intersect(new Rect(0, 0, canvas.Width, canvas.Height));
        float dx = to.X - from.X;
        float dy = to.Y - from.Y;
        float len2 = (dx * dx) + (dy * dy);
        float a0 = Math.Clamp(alphaFrom, 0f, 1f);
        float a1 = Math.Clamp(alphaTo, 0f, 1f);
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            for (int x = clipped.X; x < clipped.Right; x++)
            {
                float t = len2 <= 0f ? 0f : Math.Clamp(((x - from.X) * dx + (y - from.Y) * dy) / len2, 0f, 1f);
                float scale = a0 + ((a1 - a0) * t);
                int index = (y * canvas.Width) + x;
                canvas.Pixels[index] = Blend.WithAlphaScale(canvas.Pixels[index], scale);
            }
        }
    }
}
