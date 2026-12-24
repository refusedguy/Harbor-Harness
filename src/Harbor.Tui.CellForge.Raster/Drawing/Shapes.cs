using System.Buffers;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Raster.Drawing;

/// <summary>A point in canvas pixel coordinates.</summary>
public readonly record struct ShapePoint(float X, float Y);

/// <summary>Filled and stroked shape painters. Every painter clips to the canvas and blends over.</summary>
public static class Shapes
{
    /// <summary>Fills an axis-aligned rectangle.</summary>
    public static void FillRect(Canvas canvas, Rect bounds, uint color)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if ((color >> 24) == 0u)
        {
            return;
        }

        var clipped = bounds.Intersect(new Rect(0, 0, canvas.Width, canvas.Height));
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            FillSpan(canvas, y, clipped.X, clipped.Right, color);
        }
    }

    private static void FillSpan(Canvas canvas, int y, int x0, int x1, uint color)
    {
        if (x1 <= x0)
        {
            return;
        }

        if ((color >> 24) == 0u)
        {
            return;
        }

        int width = canvas.Width;
        int offset = (y * width) + x0;
        int count = x1 - x0;
        if ((color >> 24) == 0xFFu)
        {
            canvas.Pixels.Slice(offset, count).Fill(color);
            return;
        }

        Span<uint> pixels = canvas.Pixels;
        for (int i = 0; i < count; i++)
        {
            pixels[offset + i] = Blend.Over(pixels[offset + i], color);
        }
    }

    /// <summary>Strokes the outline of a rectangle with the given thickness in pixels.</summary>
    public static void StrokeRect(Canvas canvas, Rect bounds, uint color, int thickness = 1)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        int t = Math.Max(1, thickness);
        FillRect(canvas, new Rect(bounds.X, bounds.Y, bounds.Width, t), color);
        FillRect(canvas, new Rect(bounds.X, bounds.Bottom - t, bounds.Width, t), color);
        FillRect(canvas, new Rect(bounds.X, bounds.Y, t, bounds.Height), color);
        FillRect(canvas, new Rect(bounds.Right - t, bounds.Y, t, bounds.Height), color);
    }

    /// <summary>Fills a rounded rectangle. Radius is clamped to half the smaller side.</summary>
    public static void FillRoundedRect(Canvas canvas, Rect bounds, int radius, uint color)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        if ((color >> 24) == 0u)
        {
            return;
        }

        int r = Math.Clamp(radius, 0, Math.Min(bounds.Width, bounds.Height) / 2);
        var clipped = bounds.Intersect(new Rect(0, 0, canvas.Width, canvas.Height));
        float top = bounds.Y + r;
        float bottom = bounds.Bottom - r;
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            float fy = y + 0.5f;
            if (r <= 0 || (fy >= top && fy <= bottom))
            {
                FillSpan(canvas, y, clipped.X, clipped.Right, color);
                continue;
            }

            for (int x = clipped.X; x < clipped.Right; x++)
            {
                if (InsideRounded(x, y, bounds, r))
                {
                    canvas.Plot(x, y, color);
                }
            }
        }
    }

    /// <summary>Fills a capsule (stadium): a rounded rectangle with radius half the smaller side.</summary>
    public static void FillCapsule(Canvas canvas, Rect bounds, uint color)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        int r = Math.Min(bounds.Width, bounds.Height) / 2;
        FillRoundedRect(canvas, bounds, r, color);
    }

    /// <summary>Fills a circle centered at (cx,cy) with the given radius.</summary>
    public static void FillCircle(Canvas canvas, int cx, int cy, int radius, uint color)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (radius < 0)
        {
            return;
        }

        if ((color >> 24) == 0u)
        {
            return;
        }

        long r2 = (long)radius * radius;
        int top = Math.Max(0, cy - radius);
        int bottom = Math.Min(canvas.Height - 1, cy + radius);
        int width = canvas.Width;
        for (int y = top; y <= bottom; y++)
        {
            long dy = y - cy;
            long rem = r2 - (dy * dy);
            if (rem < 0)
            {
                continue;
            }

            int maxDx = IntegerSqrt(rem);
            int x0 = Math.Max(0, cx - maxDx);
            int x1 = Math.Min(width - 1, cx + maxDx);
            if (x0 <= x1)
            {
                FillSpan(canvas, y, x0, x1 + 1, color);
            }
        }
    }

    private static int IntegerSqrt(long value)
    {
        if (value <= 0)
        {
            return 0;
        }

        int root = (int)Math.Sqrt(value);
        while ((long)(root + 1) * (root + 1) <= value)
        {
            root++;
        }

        while ((long)root * root > value)
        {
            root--;
        }

        return root;
    }

    /// <summary>Strokes a circle outline. Width grows the band inward.</summary>
    public static void StrokeCircle(Canvas canvas, int cx, int cy, int radius, uint color, int width = 1)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (radius < 0)
        {
            return;
        }

        if ((color >> 24) == 0u)
        {
            return;
        }

        int w = Math.Max(1, width);
        long outer = (long)radius * radius;
        long innerHalf = radius - w;
        long inner = innerHalf > 0 ? innerHalf * innerHalf : -1;
        int top = Math.Max(0, cy - radius);
        int bottom = Math.Min(canvas.Height - 1, cy + radius);
        int canvasWidth = canvas.Width;
        for (int y = top; y <= bottom; y++)
        {
            long dy = y - cy;
            long remOuter = outer - (dy * dy);
            if (remOuter < 0)
            {
                continue;
            }

            int maxOuter = IntegerSqrt(remOuter);
            int x0 = Math.Max(0, cx - maxOuter);
            int x1 = Math.Min(canvasWidth - 1, cx + maxOuter);
            if (x0 > x1)
            {
                continue;
            }

            long remInner = inner - (dy * dy);
            if (remInner < 0)
            {
                FillSpan(canvas, y, x0, x1 + 1, color);
                continue;
            }

            int maxInner = IntegerSqrt(remInner);
            int ix0 = Math.Max(x0, cx - maxInner);
            int ix1 = Math.Min(x1, cx + maxInner);
            if (ix0 > ix1)
            {
                FillSpan(canvas, y, x0, x1 + 1, color);
                continue;
            }

            FillSpan(canvas, y, x0, ix0, color);
            FillSpan(canvas, y, ix1 + 1, x1 + 1, color);
        }
    }

    /// <summary>Fills a polygon with the even-odd rule, scanning pixel centers.</summary>
    public static void FillPolygon(Canvas canvas, ReadOnlySpan<ShapePoint> points, uint color)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (points.Length < 3 || (color >> 24) == 0u)
        {
            return;
        }

        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (ShapePoint p in points)
        {
            minX = Math.Min(minX, p.X);
            minY = Math.Min(minY, p.Y);
            maxX = Math.Max(maxX, p.X);
            maxY = Math.Max(maxY, p.Y);
        }

        int x0 = Math.Max(0, (int)MathF.Floor(minX));
        int x1 = Math.Min(canvas.Width - 1, (int)MathF.Ceiling(maxX));
        int y0 = Math.Max(0, (int)MathF.Floor(minY));
        int y1 = Math.Min(canvas.Height - 1, (int)MathF.Ceiling(maxY));
        if (x0 > x1 || y0 > y1)
        {
            return;
        }

        Span<float> xs;
        float[]? rented = null;
        if (points.Length <= 256)
        {
            xs = stackalloc float[256];
        }
        else
        {
            rented = ArrayPool<float>.Shared.Rent(points.Length);
            xs = rented;
        }

        try
        {
            for (int y = y0; y <= y1; y++)
            {
                float py = y + 0.5f;
                int count = 0;
                for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
                {
                    ShapePoint a = points[i];
                    ShapePoint b = points[j];
                    if ((a.Y > py) != (b.Y > py))
                    {
                        xs[count++] = a.X + (((py - a.Y) / (b.Y - a.Y)) * (b.X - a.X));
                    }
                }

                if (count == 0)
                {
                    continue;
                }

                xs[..count].Sort();
                bool inside = (count & 1) == 1;
                int next = 0;
                int runStart = -1;
                for (int x = x0; x <= x1; x++)
                {
                    float px = x + 0.5f;
                    while (next < count && !(px < xs[next]))
                    {
                        inside = !inside;
                        next++;
                    }

                    if (inside)
                    {
                        if (runStart < 0)
                        {
                            runStart = x;
                        }
                    }
                    else if (runStart >= 0)
                    {
                        FillSpan(canvas, y, runStart, x, color);
                        runStart = -1;
                    }
                }

                if (runStart >= 0)
                {
                    FillSpan(canvas, y, runStart, x1 + 1, color);
                }
            }
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<float>.Shared.Return(rented);
            }
        }
    }

    /// <summary>Strokes a polyline. A pixel is painted when its center is within width/2 of a segment.</summary>
    public static void StrokePolyline(Canvas canvas, ReadOnlySpan<ShapePoint> points, uint color, float width = 1f)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (points.Length == 0 || (color >> 24) == 0u)
        {
            return;
        }

        float half = Math.Max(0.5f, width) * 0.5f;
        if (points.Length == 1)
        {
            canvas.Plot((int)MathF.Round(points[0].X), (int)MathF.Round(points[0].Y), color);
            return;
        }

        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (ShapePoint p in points)
        {
            minX = Math.Min(minX, p.X);
            minY = Math.Min(minY, p.Y);
            maxX = Math.Max(maxX, p.X);
            maxY = Math.Max(maxY, p.Y);
        }

        int x0 = Math.Max(0, (int)MathF.Floor(minX - half));
        int x1 = Math.Min(canvas.Width - 1, (int)MathF.Ceiling(maxX + half));
        int y0 = Math.Max(0, (int)MathF.Floor(minY - half));
        int y1 = Math.Min(canvas.Height - 1, (int)MathF.Ceiling(maxY + half));
        if (x0 > x1 || y0 > y1)
        {
            return;
        }

        int rowWidth = x1 - x0 + 1;
        Span<byte> hit = stackalloc byte[Canvas.MaxWidth];
        for (int y = y0; y <= y1; y++)
        {
            float py = y + 0.5f;
            Span<byte> row = hit[..rowWidth];
            row.Clear();
            bool any = false;
            for (int i = 1; i < points.Length; i++)
            {
                ShapePoint a = points[i - 1];
                ShapePoint b = points[i];
                float segMinY = Math.Min(a.Y, b.Y) - half;
                float segMaxY = Math.Max(a.Y, b.Y) + half;
                if (py < segMinY || py > segMaxY)
                {
                    continue;
                }

                int sx0 = Math.Max(x0, (int)MathF.Floor(Math.Min(a.X, b.X) - half));
                int sx1 = Math.Min(x1, (int)MathF.Ceiling(Math.Max(a.X, b.X) + half));
                for (int x = sx0; x <= sx1; x++)
                {
                    int local = x - x0;
                    if (row[local] == 0 && DistanceToSegment(x + 0.5f, py, a, b) <= half)
                    {
                        row[local] = 1;
                        any = true;
                    }
                }
            }

            if (!any)
            {
                continue;
            }

            for (int x = x0; x <= x1; x++)
            {
                if (row[x - x0] != 0)
                {
                    canvas.Plot(x, y, color);
                }
            }
        }
    }

    /// <summary>Strokes a two-point line. Same distance rule as <see cref="StrokePolyline"/>.</summary>
    public static void StrokeLine(Canvas canvas, ShapePoint from, ShapePoint to, uint color, float width = 1f)
    {
        Span<ShapePoint> pair = [from, to];
        StrokePolyline(canvas, pair, color, width);
    }

    /// <summary>Strokes a cubic bezier by sampling it into a polyline.</summary>
    public static void StrokeCubicBezier(
        Canvas canvas, ShapePoint p0, ShapePoint p1, ShapePoint p2, ShapePoint p3, uint color, float width = 1f, int segments = 32)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        int steps = Math.Clamp(segments, 2, 256);
        Span<ShapePoint> sampled = stackalloc ShapePoint[257];
        for (int i = 0; i <= steps; i++)
        {
            float t = i / (float)steps;
            float u = 1f - t;
            float x = u * u * u * p0.X + 3f * u * u * t * p1.X + 3f * u * t * t * p2.X + t * t * t * p3.X;
            float y = u * u * u * p0.Y + 3f * u * u * t * p1.Y + 3f * u * t * t * p2.Y + t * t * t * p3.Y;
            sampled[i] = new ShapePoint(x, y);
        }

        StrokePolyline(canvas, sampled[..(steps + 1)], color, width);
    }

    /// <summary>Strokes a quadratic bezier by sampling it into a polyline.</summary>
    public static void StrokeQuadraticBezier(
        Canvas canvas, ShapePoint p0, ShapePoint p1, ShapePoint p2, uint color, float width = 1f, int segments = 24)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        int steps = Math.Clamp(segments, 2, 256);
        Span<ShapePoint> sampled = stackalloc ShapePoint[257];
        for (int i = 0; i <= steps; i++)
        {
            float t = i / (float)steps;
            float u = 1f - t;
            float x = u * u * p0.X + 2f * u * t * p1.X + t * t * p2.X;
            float y = u * u * p0.Y + 2f * u * t * p1.Y + t * t * p2.Y;
            sampled[i] = new ShapePoint(x, y);
        }

        StrokePolyline(canvas, sampled[..(steps + 1)], color, width);
    }

    private static float DistanceToSegment(float px, float py, ShapePoint a, ShapePoint b)
    {
        float dx = b.X - a.X;
        float dy = b.Y - a.Y;
        float len2 = (dx * dx) + (dy * dy);
        float t = len2 <= 0f ? 0f : Math.Clamp(((px - a.X) * dx + (py - a.Y) * dy) / len2, 0f, 1f);
        float cx = a.X + (t * dx);
        float cy = a.Y + (t * dy);
        float ox = px - cx;
        float oy = py - cy;
        return MathF.Sqrt((ox * ox) + (oy * oy));
    }

    private static bool InsideRounded(int x, int y, Rect bounds, int r)
    {
        if (r <= 0)
        {
            return true;
        }

        float fx = x + 0.5f;
        float fy = y + 0.5f;
        float left = bounds.X + r;
        float right = bounds.Right - r;
        float top = bounds.Y + r;
        float bottom = bounds.Bottom - r;
        float cx = fx < left ? left : fx > right ? right : fx;
        float cy = fy < top ? top : fy > bottom ? bottom : fy;
        float dx = fx - cx;
        float dy = fy - cy;
        return (dx * dx) + (dy * dy) <= (float)r * r;
    }
}
