using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Raster.Drawing;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>Raster canvas geometry, hash determinism, reuse and steady-state allocation.</summary>
public sealed class RasterCanvasTests
{
    private const uint Red = 0xFFFF0000u;
    private const uint Blue = 0xFF0000FFu;
    private const uint Black = 0xFF000000u;

    [Test]
    public async Task Dimensions_AreValidated()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Canvas(0, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Canvas(10, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Canvas(Canvas.MaxWidth + 1, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Canvas(10, Canvas.MaxHeight + 1));
        await Assert.That(new Canvas(3, 2).PixelCount).IsEqualTo(6);
    }

    [Test]
    public async Task Resize_ReusesBackingArray_WhenShrinking()
    {
        var canvas = new Canvas(64, 48);
        uint[] backing = canvas.BackingForTests;
        canvas.Clear(Red);
        canvas.Resize(32, 24);
        await Assert.That(ReferenceEquals(backing, canvas.BackingForTests)).IsTrue();
        await Assert.That(canvas.Width).IsEqualTo(32);
        await Assert.That(canvas.GetPixel(0, 0)).IsEqualTo(0u);
        canvas.Resize(128, 96);
        await Assert.That(canvas.Capacity).IsGreaterThanOrEqualTo(128 * 96);
    }

    [Test]
    public async Task Hash_IsDeterministic_AndSensitiveToPixels()
    {
        var a = new Canvas(8, 8);
        var b = new Canvas(8, 8);
        a.Clear(Red);
        b.Clear(Red);
        ulong hashA = a.ComputeHash();
        await Assert.That(hashA).IsEqualTo(b.ComputeHash());
        b.SetPixel(3, 3, Blue);
        await Assert.That(b.ComputeHash()).IsNotEqualTo(hashA);
        await Assert.That(a.ComputeHash()).IsEqualTo(hashA);
    }

    [Test]
    public async Task GetSetPixel_AndClippedBlit()
    {
        var canvas = new Canvas(4, 4);
        canvas.Clear(Black);
        canvas.SetPixel(1, 1, Red);
        canvas.SetPixel(-5, 99, Blue);
        await Assert.That(canvas.GetPixel(1, 1)).IsEqualTo(Red);
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = canvas.GetPixel(4, 0));

        uint[] source = [Red, Blue, Blue, Red];
        canvas.Blit(source, 2, 2, 3, 3);
        await Assert.That(canvas.GetPixel(3, 3)).IsEqualTo(Red);
        await Assert.That(canvas.GetPixel(0, 3)).IsEqualTo(Black);
    }

    [Test]
    public async Task Blend_Modes()
    {
        await Assert.That(Blend.Over(Black, Red)).IsEqualTo(Red);
        await Assert.That(Blend.Over(Red, 0u)).IsEqualTo(Red);
        uint half = Blend.Over(Black, Blend.WithAlpha(Red, 128));
        await Assert.That(Blend.RedOf(half) > 100 && Blend.RedOf(half) < 160).IsTrue();
        await Assert.That(Blend.Additive(Black, Red)).IsEqualTo(Red);
        uint hot = Blend.Additive(0xFF804040u, Red);
        await Assert.That(Blend.RedOf(hot)).IsEqualTo((byte)255);
        await Assert.That(Blend.Lerp(Red, Blue, 0f)).IsEqualTo(Red);
        await Assert.That(Blend.Lerp(Red, Blue, 1f)).IsEqualTo(Blue);
        await Assert.That(Blend.Lerp(Red, Blue, 0.5f)).IsEqualTo(0xFF800080u);
    }

    [Test]
    public async Task SteadyShapePaint_AllocatesNothing()
    {
        var canvas = new Canvas(64, 48);
        canvas.Clear(Black);
        var rect = new EngineCells.Rect(2, 2, 40, 20);

        for (int i = 0; i < 200; i++)
        {
            Shapes.FillRect(canvas, rect, Red);
            Shapes.FillCircle(canvas, 30, 24, 8, Blue);
            TextVector.Draw(canvas, 4, 32, "HARBOR", 1, Red);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 2_000; i++)
        {
            Shapes.FillRect(canvas, rect, Red);
            Shapes.FillCircle(canvas, 30, 24, 8, Blue);
            TextVector.Draw(canvas, 4, 32, "HARBOR", 1, Red);
        }

        var after = GC.GetAllocatedBytesForCurrentThread();
        await Assert.That(after - before).IsEqualTo(0);
    }
}
