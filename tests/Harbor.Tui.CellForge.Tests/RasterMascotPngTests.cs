using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>Mascot layer blit bounds, keep-out, reduced motion, and PNG output validity.</summary>
public sealed class RasterMascotPngTests
{
    private const uint Black = 0xFF000000u;

    private static MascotHiResScene Scene(float time = 0f, bool reducedMotion = false) =>
        new(MascotCandidateId.Portopus, MascotVisualState.Idle, time, ReducedMotion: reducedMotion);

    private static int NonBlackInside(Canvas canvas, EngineCells.Rect area)
    {
        int count = 0;
        for (int y = area.Y; y < area.Bottom; y++)
        {
            for (int x = area.X; x < area.Right; x++)
            {
                if (canvas.GetPixel(x, y) != Black)
                {
                    count++;
                }
            }
        }

        return count;
    }

    [Test]
    public async Task MascotBlit_StaysInsideDestination()
    {
        var layer = new MascotLayer(32, 32);
        var canvas = new Canvas(64, 48);
        canvas.Clear(Black);
        var dest = new EngineCells.Rect(10, 8, 32, 32);
        layer.Render(canvas, Scene(), 10, 8);
        await Assert.That(NonBlackInside(canvas, dest)).IsGreaterThan(0);

        bool outsideUntouched = true;
        for (int y = 0; y < canvas.Height; y++)
        {
            for (int x = 0; x < canvas.Width; x++)
            {
                if (!dest.Contains(x, y) && canvas.GetPixel(x, y) != Black)
                {
                    outsideUntouched = false;
                }
            }
        }

        await Assert.That(outsideUntouched).IsTrue();
        await Assert.That(layer.FrameHash).IsNotEqualTo(0ul);
    }

    [Test]
    public async Task MascotBlit_ScaledDest_AndKeepOut()
    {
        var layer = new MascotLayer(32, 32);
        var canvas = new Canvas(80, 80);
        canvas.Clear(Black);
        layer.Render(canvas, Scene(), new EngineCells.Rect(4, 4, 64, 64), new EngineCells.Rect(4, 4, 64, 64));
        await Assert.That(NonBlackInside(canvas, new EngineCells.Rect(0, 0, 80, 80))).IsEqualTo(0);

        var partial = new Canvas(64, 48);
        partial.Clear(Black);
        layer.Render(partial, Scene(), new EngineCells.Rect(0, 0, 32, 32), new EngineCells.Rect(16, 0, 16, 32));
        await Assert.That(NonBlackInside(partial, new EngineCells.Rect(16, 0, 16, 32))).IsEqualTo(0);
        await Assert.That(NonBlackInside(partial, new EngineCells.Rect(0, 0, 16, 32))).IsGreaterThan(0);
    }

    [Test]
    public async Task MascotReducedMotion_FreezesTime()
    {
        var layerA = new MascotLayer(32, 32);
        var layerB = new MascotLayer(32, 32);
        var a = new Canvas(48, 48);
        var b = new Canvas(48, 48);
        a.Clear(Black);
        b.Clear(Black);
        layerA.Render(a, Scene(time: 0f, reducedMotion: true), 4, 4);
        layerB.Render(b, Scene(time: 9f, reducedMotion: true), 4, 4);
        await Assert.That(a.ComputeHash()).IsEqualTo(b.ComputeHash());
        await Assert.That(NonBlackInside(a, new EngineCells.Rect(0, 0, 48, 48))).IsGreaterThan(0);
    }

    [Test]
    public async Task MascotLayer_CachesScenePixelsWithinAnimationTick()
    {
        var layer = new MascotLayer(64, 64);
        var dest = new EngineCells.Rect(8, 8, 64, 64);
        var first = new Canvas(96, 96);
        var sameTick = new Canvas(96, 96);
        var later = new Canvas(96, 96);
        first.Clear(Black);
        sameTick.Clear(Black);
        later.Clear(Black);
        layer.Render(first, Scene(time: 0.02f), dest);
        layer.Render(sameTick, Scene(time: 0.04f), dest);
        layer.Render(later, Scene(time: 1.0f), dest);
        await Assert.That(sameTick.ComputeHash()).IsEqualTo(first.ComputeHash());
        await Assert.That(later.ComputeHash()).IsNotEqualTo(first.ComputeHash());
    }

    [Test]
    public async Task PngOutput_ProducesValidPngHeader()
    {
        var canvas = new Canvas(6, 4);
        canvas.Clear(0xFF336699u);
        canvas.SetPixel(0, 0, 0u);
        byte[] png = PngOutput.Encode(canvas);
        await Assert.That(png.Length).IsGreaterThan(40);
        await Assert.That(png.AsSpan(0, 8).SequenceEqual(MascotPngEncoder.Signature)).IsTrue();
        int width = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
        int height = (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23];
        await Assert.That(width).IsEqualTo(6);
        await Assert.That(height).IsEqualTo(4);
        await Assert.That(png[^8]).IsEqualTo((byte)'I');
        await Assert.That(png[^7]).IsEqualTo((byte)'E');
        await Assert.That(png[^6]).IsEqualTo((byte)'N');
        await Assert.That(png[^5]).IsEqualTo((byte)'D');
    }

    [Test]
    public async Task PngOutput_EncodeArgbInto_MatchesAllocatingEncoder()
    {
        var canvas = new Canvas(6, 4);
        canvas.Clear(0xFF336699u);
        canvas.SetPixel(0, 0, 0u);
        canvas.SetPixel(5, 3, 0x80FF0080u);
        byte[] expected = PngOutput.EncodeArgb(canvas.Pixels, 6, 4);
        int capacity = PngOutput.MaxEncodedLength(6, 4);
        byte[] destination = new byte[capacity];
        int length = PngOutput.EncodeArgbInto(canvas.Pixels, 6, 4, destination);
        await Assert.That(length).IsEqualTo(expected.Length);
        await Assert.That(destination.AsSpan(0, length).SequenceEqual(expected)).IsTrue();
    }

    [Test]
    public async Task PngOutputEncodeIfChanged_SkipsSteadyFrames()
    {
        var canvas = new Canvas(6, 4);
        canvas.Clear(Black);
        ulong hash = 0;
        byte[]? first = PngOutput.EncodeIfChanged(canvas, ref hash);
        await Assert.That(first).IsNotNull();
        byte[]? second = PngOutput.EncodeIfChanged(canvas, ref hash);
        await Assert.That(second).IsNull();
        canvas.SetPixel(2, 2, 0xFFFFFFFFu);
        byte[]? third = PngOutput.EncodeIfChanged(canvas, ref hash);
        await Assert.That(third).IsNotNull();
    }
}
