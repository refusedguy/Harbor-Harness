using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Raster.Drawing;
using Harbor.Tui.CellForge.Raster.Logo;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>Logo cuts: full welcome, one-row sidebar and monogram. All cuts leave the background transparent.</summary>
public sealed class RasterLogoTests
{
    private const uint Ink = 0xFFFFFFFFu;

    private static (int Count, int MinX, int MinY, int MaxX, int MaxY) Bounds(Canvas canvas)
    {
        int count = 0;
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (int y = 0; y < canvas.Height; y++)
        {
            for (int x = 0; x < canvas.Width; x++)
            {
                if (canvas.GetPixel(x, y) == 0u)
                {
                    continue;
                }

                count++;
                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x);
                maxY = Math.Max(maxY, y);
            }
        }

        return (count, minX, minY, maxX, maxY);
    }

    [Test]
    public async Task HarborPlateFullCut_IsTransparentOutsideTheWordmark()
    {
        var canvas = new Canvas(220, 48);
        var logo = new HarborPlate();
        logo.Draw(canvas, new EngineCells.Rect(10, 4, 200, 40), Ink);
        var (count, minX, minY, maxX, maxY) = Bounds(canvas);
        await Assert.That(count).IsGreaterThan(200);
        await Assert.That(canvas.GetPixel(0, 0)).IsEqualTo(0u);
        await Assert.That(canvas.GetPixel(219, 47)).IsEqualTo(0u);
        await Assert.That(minX >= 10 && maxX < 210 && minY >= 4 && maxY < 44).IsTrue();
        await Assert.That(logo.Name).IsEqualTo("harbor-plate");
    }

    [Test]
    public async Task HarborPlateSidebarCut_StaysInsideOneRowBounds()
    {
        var canvas = new Canvas(220, 32);
        var logo = new HarborPlate();
        logo.DrawSidebarCut(canvas, new EngineCells.Rect(12, 9, 196, 14), Ink);
        var (count, _, minY, _, maxY) = Bounds(canvas);
        await Assert.That(count).IsGreaterThan(50);
        await Assert.That(minY >= 9 && maxY < 23).IsTrue();
        await Assert.That(canvas.GetPixel(12, 9)).IsEqualTo(0u);
    }

    [Test]
    public async Task HarborPlateMonogram_FitsOneCell()
    {
        var canvas = new Canvas(32, 32);
        new HarborPlate().DrawMonogram(canvas, new EngineCells.Rect(0, 0, 32, 32), Ink);
        var (count, minX, minY, maxX, maxY) = Bounds(canvas);
        await Assert.That(count).IsGreaterThan(20);
        await Assert.That(maxX - minX < 32 && maxY - minY < 32).IsTrue();
        await Assert.That(canvas.GetPixel(0, 0)).IsEqualTo(0u);
        await Assert.That(canvas.GetPixel(31, 31)).IsEqualTo(0u);
    }

    [Test]
    public async Task BeamMarkFullCut_HasBeamAndWaves_TransparentCorners()
    {
        var canvas = new Canvas(160, 64);
        var logo = new BeamMark();
        logo.Draw(canvas, new EngineCells.Rect(0, 0, 160, 64), Ink);
        var (count, _, _, maxX, _) = Bounds(canvas);
        await Assert.That(count).IsGreaterThan(200);
        await Assert.That(maxX).IsGreaterThan(150);
        await Assert.That(canvas.GetPixel(0, 0)).IsEqualTo(0u);
        await Assert.That(canvas.GetPixel(159, 0)).IsEqualTo(0u);
        await Assert.That(logo.Name).IsEqualTo("beam-mark");
    }

    [Test]
    public async Task BeamMarkCuts_DrawInSidebarAndMonogramBounds()
    {
        var logo = new BeamMark();

        var sidebar = new Canvas(160, 24);
        logo.DrawSidebarCut(sidebar, new EngineCells.Rect(0, 5, 160, 14), Ink);
        var (sidebarCount, _, sidebarMinY, _, sidebarMaxY) = Bounds(sidebar);
        await Assert.That(sidebarCount).IsGreaterThan(50);
        await Assert.That(sidebarMinY >= 5 && sidebarMaxY < 19).IsTrue();

        var mono = new Canvas(24, 24);
        logo.DrawMonogram(mono, new EngineCells.Rect(0, 0, 24, 24), Ink);
        var (monoCount, _, _, _, _) = Bounds(mono);
        await Assert.That(monoCount).IsGreaterThan(10);
        await Assert.That(mono.GetPixel(0, 0)).IsEqualTo(0u);
    }

    [Test]
    public async Task TextVector_MeasuresAndMapsLowercase()
    {
        await Assert.That(TextVector.Measure("HARBOR", 1)).IsEqualTo(35);
        await Assert.That(TextVector.Measure("HARBOR", 2)).IsEqualTo(70);
        await Assert.That(TextVector.Measure("", 3)).IsEqualTo(0);
        await Assert.That(TextVector.Height(2)).IsEqualTo(14);

        var upper = new Canvas(48, 16);
        var lower = new Canvas(48, 16);
        TextVector.Draw(upper, 1, 1, "HARBOR", 2, Ink);
        TextVector.Draw(lower, 1, 1, "harbor", 2, Ink);
        await Assert.That(upper.ComputeHash()).IsEqualTo(lower.ComputeHash());
    }
}
