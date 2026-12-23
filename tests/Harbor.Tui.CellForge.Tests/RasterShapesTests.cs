using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Raster.Drawing;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>Shape painter sanity: rects, rounded rects, circles, capsules, polygons, polylines, beziers.</summary>
public sealed class RasterShapesTests
{
    private const uint Ink = 0xFFFFFFFFu;

    private static int Count(Canvas canvas, uint color)
    {
        int count = 0;
        foreach (uint pixel in canvas.Pixels)
        {
            if (pixel == color)
            {
                count++;
            }
        }

        return count;
    }

    [Test]
    public async Task FillRect_AndStrokeRect()
    {
        var canvas = new Canvas(20, 12);
        Shapes.FillRect(canvas, new EngineCells.Rect(2, 3, 6, 4), Ink);
        await Assert.That(Count(canvas, Ink)).IsEqualTo(24);
        await Assert.That(canvas.GetPixel(1, 3)).IsEqualTo(0u);
        await Assert.That(canvas.GetPixel(8, 3)).IsEqualTo(0u);

        var outline = new Canvas(20, 12);
        Shapes.StrokeRect(outline, new EngineCells.Rect(2, 2, 6, 5), Ink, 1);
        await Assert.That(outline.GetPixel(2, 2)).IsEqualTo(Ink);
        await Assert.That(outline.GetPixel(4, 4)).IsEqualTo(0u);
        await Assert.That(Count(outline, Ink)).IsEqualTo(18);
    }

    [Test]
    public async Task RoundedRect_Capsule_Circle()
    {
        var canvas = new Canvas(24, 16);
        Shapes.FillRoundedRect(canvas, new EngineCells.Rect(0, 0, 24, 16), 8, Ink);
        await Assert.That(canvas.GetPixel(0, 0)).IsEqualTo(0u);
        await Assert.That(canvas.GetPixel(12, 8)).IsEqualTo(Ink);

        var capsule = new Canvas(24, 8);
        Shapes.FillCapsule(capsule, new EngineCells.Rect(0, 0, 24, 8), Ink);
        await Assert.That(capsule.GetPixel(0, 0)).IsEqualTo(0u);
        await Assert.That(capsule.GetPixel(12, 4)).IsEqualTo(Ink);
        await Assert.That(capsule.GetPixel(0, 4)).IsEqualTo(Ink);

        var circle = new Canvas(21, 21);
        Shapes.FillCircle(circle, 10, 10, 5, Ink);
        await Assert.That(circle.GetPixel(10, 10)).IsEqualTo(Ink);
        await Assert.That(circle.GetPixel(15, 10)).IsEqualTo(Ink);
        await Assert.That(circle.GetPixel(16, 10)).IsEqualTo(0u);
        await Assert.That(circle.GetPixel(10, 4)).IsEqualTo(0u);
    }

    [Test]
    public async Task Polygon_AndPolyline()
    {
        var canvas = new Canvas(20, 20);
        Span<ShapePoint> triangle = [new(2, 17), new(17, 17), new(9, 2)];
        Shapes.FillPolygon(canvas, triangle, Ink);
        await Assert.That(canvas.GetPixel(9, 10)).IsEqualTo(Ink);
        await Assert.That(canvas.GetPixel(2, 2)).IsEqualTo(0u);
        await Assert.That(Count(canvas, Ink)).IsGreaterThan(50);

        var line = new Canvas(20, 20);
        Span<ShapePoint> path = [new(1, 18), new(9, 9), new(18, 18)];
        Shapes.StrokePolyline(line, path, Ink, 2f);
        await Assert.That(line.GetPixel(9, 9)).IsEqualTo(Ink);
        await Assert.That(line.GetPixel(1, 1)).IsEqualTo(0u);
    }

    [Test]
    public async Task Beziers_PaintThroughTheirMidpoints()
    {
        var cubic = new Canvas(32, 24);
        Shapes.StrokeCubicBezier(cubic, new ShapePoint(1, 20), new ShapePoint(8, 2), new ShapePoint(24, 2), new ShapePoint(31, 20), Ink, 2f);
        await Assert.That(Count(cubic, Ink)).IsGreaterThan(20);
        await Assert.That(cubic.GetPixel(16, 6) == Ink || cubic.GetPixel(16, 7) == Ink || cubic.GetPixel(15, 6) == Ink).IsTrue();

        var quad = new Canvas(32, 24);
        Shapes.StrokeQuadraticBezier(quad, new ShapePoint(1, 4), new ShapePoint(16, 22), new ShapePoint(31, 4), Ink, 2f);
        await Assert.That(Count(quad, Ink)).IsGreaterThan(20);
        await Assert.That(quad.GetPixel(16, 13) == Ink || quad.GetPixel(16, 12) == Ink || quad.GetPixel(16, 14) == Ink).IsTrue();
    }
}
