using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Raster.Drawing;

namespace Harbor.Tui.CellForge.Raster.Logo;

/// <summary>
/// Beam Mark asset: a beacon ring with a widening beam wedge, over harbor
/// wave lines in the full cut. Transparent output: only mark pixels are written.
/// </summary>
public sealed class BeamMark : IHarborLogo
{
    /// <inheritdoc />
    public string Name => "beam-mark";

    /// <summary>Full welcome cut: beacon, beam wedge and two wave lines.</summary>
    public void Draw(Canvas canvas, Rect bounds, uint color)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        int waveHeight = Math.Max(2, bounds.Height / 5);
        var markBounds = new Rect(bounds.X, bounds.Y, bounds.Width, Math.Max(1, bounds.Height - waveHeight));
        DrawBeam(canvas, markBounds, color);
        int waveTop = bounds.Bottom - waveHeight;
        DrawWave(canvas, bounds.X, waveTop + 1, bounds.Width, Math.Max(1, waveHeight / 3), color);
        DrawWave(canvas, bounds.X, waveTop + waveHeight - 1, bounds.Width, Math.Max(1, waveHeight / 3), color);
    }

    /// <summary>Sidebar cut: beacon and beam wedge only, compressed to one-row height.</summary>
    public void DrawSidebarCut(Canvas canvas, Rect bounds, uint color)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        DrawBeam(canvas, bounds, color);
    }

    /// <summary>Monogram cut: beacon ring with a short beam stub, for one-cell placements.</summary>
    public void DrawMonogram(Canvas canvas, Rect bounds, uint color)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        int radius = Math.Max(1, Math.Min(bounds.Width, bounds.Height) / 3);
        int cx = bounds.X + radius;
        int cy = bounds.Y + (bounds.Height / 2);
        Shapes.StrokeCircle(canvas, cx, cy, radius, color, Math.Max(1, radius / 2));
        Span<ShapePoint> stub =
        [
            new(cx + radius, cy - (radius / 2)),
            new(bounds.Right - 1, cy),
            new(cx + radius, cy + Math.Max(1, radius / 2)),
        ];
        Shapes.FillPolygon(canvas, stub, color);
    }

    private static void DrawBeam(Canvas canvas, Rect bounds, uint color)
    {
        int radius = Math.Max(1, Math.Min(bounds.Height / 3, bounds.Width / 4));
        int cx = bounds.X + radius;
        int cy = bounds.Y + (bounds.Height / 2);
        int spread = Math.Max(1, bounds.Height / 4);
        Span<ShapePoint> beam =
        [
            new(cx, cy - (radius / 2)),
            new(bounds.Right - 1, cy - spread),
            new(bounds.Right - 1, cy + spread),
            new(cx, cy + Math.Max(1, radius / 2)),
        ];
        Shapes.FillPolygon(canvas, beam, color);
        Shapes.StrokeCircle(canvas, cx, cy, radius, color, Math.Max(1, radius / 2));
        Shapes.FillCircle(canvas, cx, cy, Math.Max(1, radius / 3), color);
    }

    private static void DrawWave(Canvas canvas, int x, int y, int width, int amplitude, uint color)
    {
        if (width <= 1)
        {
            return;
        }

        int segments = 16;
        Span<ShapePoint> points = stackalloc ShapePoint[segments + 1];
        for (int i = 0; i <= segments; i++)
        {
            float t = i / (float)segments;
            float wave = MathF.Sin(t * MathF.PI * 4f) * amplitude;
            points[i] = new ShapePoint(x + (t * (width - 1)), y - wave);
        }

        Shapes.StrokePolyline(canvas, points, color, 1f);
    }
}
