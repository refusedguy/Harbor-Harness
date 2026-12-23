using Harbor.Tui.CellForge.Effects;
using Engine = Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Tests;

public sealed class EffectsGlitchTests
{
    private static readonly Engine.Rect Area = new(0, 0, 8, 2);
    private static readonly uint Fg = Engine.PackedColor.Rgb(200, 100, 50).Value;

    private static Engine.ScreenBuffer Painted()
    {
        var buffer = new Engine.ScreenBuffer(8, 2);
        for (int y = 0; y < 2; y++)
        {
            for (int x = 0; x < 8; x++) buffer.At(x, y) = Engine.Cell.FromRaw('A' + x, Fg, 0u, 0, Engine.Cell.Narrow);
        }

        return buffer;
    }

    private static Engine.ScreenBuffer Uniform()
    {
        var buffer = new Engine.ScreenBuffer(8, 2);
        Engine.Cell cell = Engine.Cell.FromRaw('A', Fg, 0u, 0, Engine.Cell.Narrow);
        buffer.Fill(Area, in cell);
        return buffer;
    }

    private static async Task SameCells(Engine.ScreenBuffer actual, Engine.ScreenBuffer expected, Engine.Rect area)
    {
        for (int y = area.Y; y < area.Bottom; y++)
        {
            for (int x = area.X; x < area.Right; x++)
            {
                await Assert.That(actual.Get(x, y)).IsEqualTo(expected.Get(x, y));
            }
        }
    }

    [Test]
    public async Task Identity_At_Envelope_Start_And_Zero_Intensity()
    {
        Engine.ScreenBuffer buffer = Painted();
        new GlitchEffect(100f, 1f, seed: 7).Process(0f, buffer, Area);
        await SameCells(buffer, Painted(), Area);

        Engine.ScreenBuffer off = Painted();
        new GlitchEffect(100f, 0f, seed: 7).Process(50f, off, Area);
        await SameCells(off, Painted(), Area);
    }

    [Test]
    public async Task Midpoint_Rotates_Every_Row_And_Distorts_Red_Channel()
    {
        Engine.ScreenBuffer buffer = Painted();
        new GlitchEffect(100f, 1f, seed: 12345).Process(50f, buffer, Area);
        for (int y = 0; y < 2; y++)
        {
            var runes = new char[8];
            for (int x = 0; x < 8; x++) runes[x] = (char)buffer.Get(x, y).Rune;

            await Assert.That(new string(runes)).IsNotEqualTo("ABCDEFGH");
            var sorted = (char[])runes.Clone();
            Array.Sort(sorted);
            await Assert.That(new string(sorted)).IsEqualTo("ABCDEFGH");
        }

        Engine.ScreenBuffer uniform = Uniform();
        new GlitchEffect(100f, 1f, seed: 12345).Process(50f, uniform, Area);
        bool redLifted = false;
        for (int y = 0; y < 2; y++)
        {
            for (int x = 0; x < 8; x++)
            {
                (byte r, byte g, _) = Engine.PackedColor.FromRaw(uniform.Get(x, y).Fg).RgbChannels;
                await Assert.That(g).IsEqualTo((byte)100);
                redLifted |= r > 200;
            }
        }

        await Assert.That(redLifted).IsTrue();
    }

    [Test]
    public async Task Same_Seed_Replays_Deterministically()
    {
        Engine.ScreenBuffer first = Painted();
        Engine.ScreenBuffer second = Painted();
        var a = new GlitchEffect(100f, 1f, seed: 99);
        var b = new GlitchEffect(100f, 1f, seed: 99);
        a.Process(30f, first, Area);
        b.Process(30f, second, Area);
        a.Process(30f, first, Area);
        b.Process(30f, second, Area);
        await SameCells(first, second, Area);
        await Assert.That(a.Frame).IsEqualTo(b.Frame);
    }

    [Test]
    public async Task TextFilter_Skips_Blank_Row_And_Area_Clips_Output()
    {
        var buffer = new Engine.ScreenBuffer(8, 2);
        Engine.Cell text = Engine.Cell.FromRaw('A', Fg, 0u, 0, Engine.Cell.Narrow);
        Engine.Cell blank = Engine.Cell.FromRaw(' ', Fg, 0u, 0, Engine.Cell.Narrow);
        buffer.Fill(new Engine.Rect(0, 0, 8, 1), in text);
        buffer.Fill(new Engine.Rect(0, 1, 8, 1), in blank);
        new GlitchEffect(100f, 1f, seed: 5, filter: CellFilter.Text).Process(50f, buffer, Area);
        for (int x = 0; x < 8; x++) await Assert.That(buffer.Get(x, 1).Fg).IsEqualTo(Fg);

        Engine.ScreenBuffer clippedBuf = Painted();
        Engine.ScreenBuffer expected = Painted();
        new GlitchEffect(100f, 1f, seed: 5).Process(50f, clippedBuf, new Engine.Rect(0, 0, 4, 2));
        await SameCells(clippedBuf, expected, new Engine.Rect(4, 0, 4, 2));
    }

    [Test]
    public async Task WidePairs_Stay_Valid_And_Timer_Completes()
    {
        var area = new Engine.Rect(0, 0, 6, 2);
        var buffer = new Engine.ScreenBuffer(6, 2);
        Engine.Cell wide = Engine.Cell.FromRaw('界', 7u, 1u, 0, Engine.Cell.Wide);
        buffer.Fill(new Engine.Rect(0, 0, 6, 1), in wide);
        var glitch = new GlitchEffect(100f, 1f, seed: 3);
        glitch.Process(50f, buffer, area);
        for (int x = 0; x < 6; x++)
        {
            Engine.Cell cell = buffer.Get(x, 0);
            if (cell.Width == Engine.Cell.Wide)
            {
                await Assert.That(x + 1).IsLessThan(6);
                await Assert.That(buffer.Get(x + 1, 0).Width).IsEqualTo(Engine.Cell.WSkip);
            }

            if (cell.Width == Engine.Cell.WSkip)
            {
                await Assert.That(x).IsGreaterThan(0);
                await Assert.That(buffer.Get(x - 1, 0).Width).IsEqualTo(Engine.Cell.Wide);
            }
        }

        await Assert.That(glitch.Done).IsFalse();
        glitch.Process(50f, buffer, area);
        await Assert.That(glitch.Done).IsTrue();
        glitch.Reset();
        await Assert.That(glitch.Done).IsFalse();
        await Assert.That(glitch.Frame).IsEqualTo(0u);
    }
}
