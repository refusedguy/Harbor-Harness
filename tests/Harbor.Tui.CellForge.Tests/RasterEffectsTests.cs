using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Raster.Drawing;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>Gradients, glow blur and bloom, grain determinism, dither and dissolve.</summary>
public sealed class RasterEffectsTests
{
    private const uint Black = 0xFF000000u;
    private const uint White = 0xFFFFFFFFu;

    [Test]
    public async Task LinearAndRadialGradients_HitTheirStops()
    {
        var canvas = new Canvas(16, 4);
        Gradients.FillHorizontal(canvas, new EngineCells.Rect(0, 0, 16, 4), 0xFFFF0000u, 0xFF0000FFu);
        await Assert.That(canvas.GetPixel(0, 0)).IsEqualTo(0xFFFF0000u);
        await Assert.That(canvas.GetPixel(15, 0)).IsEqualTo(0xFF0000FFu);
        byte midRed = Blend.RedOf(canvas.GetPixel(8, 0));
        await Assert.That(midRed > 90 && midRed < 170).IsTrue();

        var radial = new Canvas(21, 21);
        Gradients.FillRadial(radial, 10, 10, 10, White, Black);
        await Assert.That(radial.GetPixel(10, 10)).IsEqualTo(White);
        await Assert.That(radial.GetPixel(20, 10)).IsEqualTo(Black);
        await Assert.That(radial.GetPixel(0, 0)).IsEqualTo(0u);
    }

    [Test]
    public async Task AlphaGradient_FadesAcrossTheRect()
    {
        var canvas = new Canvas(16, 2);
        canvas.Clear(White);
        Gradients.ApplyAlphaGradient(canvas, new EngineCells.Rect(0, 0, 16, 2), new ShapePoint(0, 0), new ShapePoint(15, 0), 1f, 0f);
        await Assert.That(Blend.AlphaOf(canvas.GetPixel(0, 0))).IsEqualTo((byte)255);
        await Assert.That(Blend.AlphaOf(canvas.GetPixel(15, 0))).IsEqualTo((byte)0);
    }

    [Test]
    public async Task BoxBlur_SpreadsASingleBrightPixel()
    {
        var canvas = new Canvas(9, 9);
        canvas.Clear(Black);
        canvas.SetPixel(4, 4, White);
        uint[] scratch = new uint[9];
        Glow.BoxBlur(canvas, 1, scratch);
        await Assert.That(Blend.Luminance(canvas.GetPixel(4, 4))).IsGreaterThan(0);
        await Assert.That(Blend.Luminance(canvas.GetPixel(4, 4)) < 255).IsTrue();
        await Assert.That(Blend.Luminance(canvas.GetPixel(5, 4))).IsGreaterThan(0);
        await Assert.That(Blend.Luminance(canvas.GetPixel(0, 0))).IsEqualTo(0);
    }

    [Test]
    public async Task Bloom_AddsGlowAroundBrightPixels()
    {
        var canvas = new Canvas(15, 15);
        canvas.Clear(Black);
        canvas.SetPixel(7, 7, White);
        var glowTarget = new Canvas(15, 15);
        canvas.Pixels.CopyTo(glowTarget.Pixels);
        var scratch = new Canvas(15, 15);
        uint[] row = new uint[15];
        Glow.Bloom(glowTarget, scratch, 2, 200, 1f, row);
        await Assert.That(Blend.Luminance(glowTarget.GetPixel(7, 7))).IsEqualTo(255);
        await Assert.That(Blend.Luminance(glowTarget.GetPixel(9, 7))).IsGreaterThan(0);
        await Assert.That(Blend.Luminance(glowTarget.GetPixel(0, 0))).IsEqualTo(0);
    }

    [Test]
    public async Task Grain_IsSeedDeterministic_AndSkipsTransparent()
    {
        var a = new Canvas(16, 16);
        var b = new Canvas(16, 16);
        a.Clear(0xFF808080u);
        b.Clear(0xFF808080u);
        Grain.Apply(a, 42u, 0.5f);
        Grain.Apply(b, 42u, 0.5f);
        await Assert.That(a.ComputeHash()).IsEqualTo(b.ComputeHash());

        var c = new Canvas(16, 16);
        c.Clear(0xFF808080u);
        Grain.Apply(c, 43u, 0.5f);
        await Assert.That(c.ComputeHash()).IsNotEqualTo(a.ComputeHash());

        var transparent = new Canvas(4, 4);
        Grain.Apply(transparent, 42u, 1f);
        await Assert.That(transparent.ComputeHash()).IsEqualTo(new Canvas(4, 4).ComputeHash());
    }

    [Test]
    public async Task OrderedDither_SnapsToLevels_AndBayerRanges()
    {
        await Assert.That(Dither.Bayer4(0, 0)).IsEqualTo(0);
        await Assert.That(Dither.Bayer4(1, 0)).IsEqualTo(8);
        await Assert.That(Dither.Bayer4(3, 3)).IsEqualTo(5);

        var canvas = new Canvas(16, 16);
        canvas.Clear(0xFF808080u);
        Dither.Ordered(canvas, 2);
        bool sawBlack = false;
        bool sawWhite = false;
        bool snapped = true;
        foreach (uint pixel in canvas.Pixels)
        {
            byte r = Blend.RedOf(pixel);
            snapped &= r == 0 || r == 255;
            sawBlack |= r == 0;
            sawWhite |= r == 255;
        }

        await Assert.That(snapped).IsTrue();
        await Assert.That(sawBlack && sawWhite).IsTrue();
    }

    [Test]
    public async Task Dissolve_ThresholdEnds()
    {
        var kept = new Canvas(8, 8);
        kept.Clear(White);
        Dither.Dissolve(kept, 1f, 7u);
        await Assert.That(kept.GetPixel(0, 0)).IsEqualTo(White);
        await Assert.That(kept.GetPixel(7, 7)).IsEqualTo(White);

        var gone = new Canvas(8, 8);
        gone.Clear(White);
        Dither.Dissolve(gone, 0f, 7u);
        await Assert.That(gone.GetPixel(0, 0)).IsEqualTo(0u);
        await Assert.That(gone.GetPixel(7, 7)).IsEqualTo(0u);
    }
}
