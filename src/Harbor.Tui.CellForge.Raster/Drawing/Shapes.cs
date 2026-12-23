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
        var clipped = bounds.Intersect(new Rect(0, 0, canvas.Width, canvas.Height));
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            for (int x = clipped.X; x < clipped.Right; x++)
            {
                canvas.Plot(x, y, color);
            }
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

        int r = Math.Clamp(radius, 0, Math.Min(bounds.Width, bounds.Height) / 2);
        var clipped = bounds.Intersect(new Rect(0, 0, canvas.Width, canvas.Height));
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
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

        long r2 = (long)radius * radius;
        for (int y = cy - radius; y <= cy + radius; y++)
        {
            for (int x = cx - radius; x <= cx + radius; x++)
            {
                long dx = x - cx;
                long dy = y - cy;
                if ((dx * dx) + (dy * dy) <= r2)
                {
                    canvas.Plot(x, y, color);
                }
            }
        }
    }

    /// <summary>Strokes a circle outline. Width grows the band inward.</summary>
    public static void StrokeCircle(Canvas canvas, int cx, int cy, int radius, uint color, int width = 1)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (radius < 0)
        {
            return;
        }

        int w = Math.Max(1, width);
        long outer = (long)radius * radius;
        long innerHalf = radius - w;
        long inner = innerHalf > 0 ? innerHalf * innerHalf : -1;
        for (int y = cy - radius; y <= cy + radius; y++)
        {
            for (int x = cx - radius; x <= cx + radius; x++)
            {
                long dx = x - cx;
                long dy = y - cy;
                long d2 = (dx * dx) + (dy * dy);
                if (d2 <= outer && d2 > inner)
                {
                    canvas.Plot(x, y, color);
                }
            }
        }
    }

    /// <summary>Fills a polygon with the even-odd rule, scanning pixel centers.</summary>
    public static void FillPolygon(Canvas canvas, ReadOnlySpan<ShapePoint> points, uint color)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (points.Length < 3)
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
        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                if (PointInPolygon(x + 0.5f, y + 0.5f, points))
                {
                    canvas.Plot(x, y, color);
                }
            }
        }
    }

    /// <summary>Strokes a polyline. A pixel is painted when its center is within width/2 of a segment.</summary>
    public static void StrokePolyline(Canvas canvas, ReadOnlySpan<ShapePoint> points, uint color, float width = 1f)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (points.Length == 0)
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
        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                float px = x + 0.5f;
                float py = y + 0.5f;
                for (int i = 1; i < points.Length; i++)
                {
                    if (DistanceToSegment(px, py, points[i - 1], points[i]) <= half)
                    {
                        canvas.Plot(x, y, color);
                        break;
                    }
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

    private static bool PointInPolygon(float px, float py, ReadOnlySpan<ShapePoint> points)
    {
        bool inside = false;
        for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
        {
            ShapePoint a = points[i];
            ShapePoint b = points[j];
            bool crosses = (a.Y > py) != (b.Y > py);
            if (crosses)
            {
                float xAtY = a.X + ((py - a.Y) / (b.Y - a.Y)) * (b.X - a.X);
                if (px < xAtY)
                {
                    inside = !inside;
                }
            }
        }

        return inside;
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
