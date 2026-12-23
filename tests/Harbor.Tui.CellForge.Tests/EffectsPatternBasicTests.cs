using Harbor.Tui.CellForge.Effects;
using Engine = Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Tests;

public sealed class EffectsPatternBasicTests
{
    private static readonly Engine.Rect Area = new(0, 0, 6, 4);

    private static Engine.ScreenBuffer Painted()
    {
        var buffer = new Engine.ScreenBuffer(6, 4);
        Engine.Cell cell = Engine.Cell.FromRaw('a', Engine.PackedColor.Rgb(200, 200, 200).Value, 0u, 0, Engine.Cell.Narrow);
        buffer.Fill(Area, in cell);
        return buffer;
    }

    private static int Visible(Engine.ScreenBuffer buffer, Engine.Rect area)
    {
        int count = 0;
        for (int y = area.Y; y < area.Bottom; y++)
        {
            for (int x = area.X; x < area.Right; x++)
            {
                if (!buffer.Get(x, y).IsBlankSpace) count++;
            }
        }
        return count;
    }

    [Test]
    public async Task Dissolve_Is_Deterministic_For_Seed_And_Frame()
    {
        Engine.ScreenBuffer a = Painted();
        Engine.ScreenBuffer b = Painted();
        var da = new Dissolve(100f, Pattern.Dissolve, seed: 42u);
        var db = new Dissolve(100f, Pattern.Dissolve, seed: 42u);
        da.Process(50f, a, Area);
        db.Process(50f, b, Area);
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 6; x++)
            {
                await Assert.That(a.Get(x, y)).IsEqualTo(b.Get(x, y));
            }
        }
        await Assert.That(Visible(a, Area)).IsGreaterThan(0);
        da.Process(50f, a, Area);
        await Assert.That(da.Done).IsTrue();
        await Assert.That(Visible(a, Area)).IsEqualTo(0);
    }

    [Test]
    public async Task Coalesce_Hides_At_Start_And_Reveals_All_At_End()
    {
        var effect = new Coalesce(100f, Pattern.Diagonal);
        Engine.ScreenBuffer buffer = Painted();
        effect.Process(0f, buffer, Area);
        await Assert.That(Visible(buffer, Area)).IsLessThan(36);
        effect.Process(100f, buffer, Area);
        await Assert.That(effect.Done).IsTrue();
        await Assert.That(Visible(buffer, Area)).IsEqualTo(36);
    }

    [Test]
    public async Task Sweep_Respects_Filter_And_Area()
    {
        Engine.ScreenBuffer buffer = Painted();
        var sweep = new SweepOut(Direction.Right, 100f, filter: CellFilter.Area(new Engine.Rect(0, 0, 3, 4)));
        sweep.Process(50f, buffer, Area);
        await Assert.That(buffer.Get(0, 0).IsBlankSpace).IsTrue();
        await Assert.That(buffer.Get(5, 0).IsBlankSpace).IsFalse();
        sweep.Process(50f, buffer, Area);
        await Assert.That(buffer.Get(2, 0).IsBlankSpace).IsTrue();
        await Assert.That(buffer.Get(3, 0).IsBlankSpace).IsFalse();
        await Assert.That(sweep.Done).IsTrue();
    }

    [Test]
    public async Task SlideIn_And_SlideOut_Move_Cells_To_Blank_At_Completion()
    {
        Engine.ScreenBuffer slideOut = Painted();
        var outFx = new SlideOut(Direction.Right, 100f);
        outFx.Process(50f, slideOut, Area);
        await Assert.That(Visible(slideOut, Area)).IsGreaterThan(0);
        outFx.Process(50f, slideOut, Area);
        await Assert.That(outFx.Done).IsTrue();
        await Assert.That(Visible(slideOut, Area)).IsEqualTo(0);

        Engine.ScreenBuffer slideIn = Painted();
        var inFx = new SlideIn(Direction.Right, 100f);
        inFx.Process(100f, slideIn, Area);
        await Assert.That(Visible(slideIn, Area)).IsEqualTo(24);
        await Assert.That(inFx.Done).IsTrue();
    }

    [Test]
    public async Task Expand_And_Stretch_Reveal_Progressively_And_Finish_Visible()
    {
        var expand = new Expand(100f);
        Engine.ScreenBuffer red = Painted();
        expand.Process(50f, red, Area);
        await Assert.That(Visible(red, Area)).IsGreaterThan(0);
        await Assert.That(Visible(red, Area)).IsLessThan(24);
        expand.Process(50f, red, Area);
        await Assert.That(Visible(red, Area)).IsEqualTo(24);
        await Assert.That(expand.Done).IsTrue();

        var stretch = new Stretch(Direction.Right, 100f);
        Engine.ScreenBuffer blue = Painted();
        stretch.Process(50f, blue, Area);
        int early = Visible(blue, Area);
        await Assert.That(early).IsGreaterThan(0);
        await Assert.That(early).IsLessThan(24);
        stretch.Process(100f, blue, Area);
        await Assert.That(Visible(blue, Area)).IsEqualTo(24);
        await Assert.That(stretch.Done).IsTrue();
    }
}
