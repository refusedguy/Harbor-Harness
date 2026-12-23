using Harbor.Tui.CellForge.Effects;
using Engine = Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Tests;

public sealed class EffectsFadeBasicTests
{
    private static readonly Engine.Rect Area = new(0, 0, 4, 2);

    private static Engine.ScreenBuffer Painted()
    {
        var buffer = new Engine.ScreenBuffer(4, 2);
        uint fg = Engine.PackedColor.Rgb(200, 100, 50).Value;
        uint bg = Engine.PackedColor.Rgb(100, 100, 100).Value;
        Engine.Cell cell = Engine.Cell.FromRaw('A', fg, bg, 0, Engine.Cell.Narrow);
        buffer.Fill(Area, in cell);
        return buffer;
    }

    [Test]
    public async Task FadeTo_Alpha_Zero_Half_One()
    {
        var effect = new FadeTo(0f, 100f);
        Engine.ScreenBuffer buffer = Painted();
        effect.Process(0f, buffer, Area);
        await Assert.That(buffer.Get(0, 0)).IsEqualTo(Painted().Get(0, 0));

        effect.Process(50f, buffer, Area);
        Engine.Cell half = buffer.Get(0, 0);
        await Assert.That(Engine.PackedColor.FromRaw(half.Fg).RgbChannels).IsEqualTo(((byte)100, (byte)50, (byte)25));
        await Assert.That(half.Rune).IsEqualTo((int)'A');

        effect.Process(50f, buffer, Area);
        await Assert.That(buffer.Get(0, 0)).IsEqualTo(Engine.Cell.Blank);
        await Assert.That(effect.Done).IsTrue();
    }

    [Test]
    public async Task FadeFrom_Starts_Transparent_And_Ends_Visible()
    {
        var effect = new FadeFrom(0f, 100f);
        Engine.ScreenBuffer buffer = Painted();
        effect.Process(0f, buffer, Area);
        await Assert.That(buffer.Get(0, 0)).IsEqualTo(Engine.Cell.Blank);
        await Assert.That(effect.Done).IsFalse();

        effect.Process(100f, buffer, Area);
        await Assert.That(buffer.Get(0, 0)).IsEqualTo(Painted().Get(0, 0));
        await Assert.That(effect.Done).IsTrue();
    }

    [Test]
    public async Task FadeToFg_And_FadeFromFg_Blend_Foreground()
    {
        uint red = Engine.PackedColor.Rgb(255, 0, 0).Value;
        Engine.ScreenBuffer to = Painted();
        var fadeTo = new FadeToFg(red, 100f);
        fadeTo.Process(50f, to, Area);
        Engine.Cell mid = to.Get(0, 0);
        (byte r, byte g, byte b) = Engine.PackedColor.FromRaw(mid.Fg).RgbChannels;
        await Assert.That(r).IsEqualTo((byte)228);
        await Assert.That(g).IsEqualTo((byte)50);
        await Assert.That(b).IsEqualTo((byte)25);
        fadeTo.Process(50f, to, Area);
        await Assert.That(to.Get(0, 0).Fg).IsEqualTo(red);

        Engine.ScreenBuffer from = Painted();
        var fadeFrom = new FadeFromFg(red, 100f);
        fadeFrom.Process(0f, from, Area);
        await Assert.That(from.Get(0, 0).Fg).IsEqualTo(red);
        fadeFrom.Process(100f, from, Area);
        await Assert.That(from.Get(0, 0)).IsEqualTo(Painted().Get(0, 0));
    }

    [Test]
    public async Task PaintBg_Applies_Filter_And_Area_Once()
    {
        var buffer = new Engine.ScreenBuffer(4, 2);
        Engine.Cell glyph = Engine.Cell.FromRaw('x', 1u, 0u, 0, Engine.Cell.Narrow);
        buffer.Fill(Area, in glyph);
        uint bg = Engine.PackedColor.Rgb(10, 20, 30).Value;
        var paint = new PaintBg(bg, CellFilter.Area(new Engine.Rect(1, 0, 1, 2)));

        paint.Process(0f, buffer, Area);

        await Assert.That(paint.Done).IsTrue();
        await Assert.That(buffer.Get(0, 0).Bg).IsEqualTo(0u);
        await Assert.That(buffer.Get(1, 0).Bg).IsEqualTo(bg);
        await Assert.That(buffer.Get(1, 1).Bg).IsEqualTo(bg);
        await Assert.That(buffer.Get(2, 0).Bg).IsEqualTo(0u);
        await Assert.That(buffer.Get(1, 0).Rune).IsEqualTo((int)'x');
    }

    [Test]
    public async Task Fade_Respects_Area_Bounds()
    {
        var buffer = new Engine.ScreenBuffer(4, 2);
        Engine.Cell glyph = Engine.Cell.FromRaw('g', Engine.PackedColor.Rgb(200, 200, 200).Value, 0u, 0, Engine.Cell.Narrow);
        buffer.Fill(Area, in glyph);
        var fade = new FadeTo(0f, 100f);
        fade.Process(100f, buffer, Area);
        await Assert.That(buffer.Get(0, 0)).IsEqualTo(Engine.Cell.Blank);
    }
}
