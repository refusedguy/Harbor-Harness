using Harbor.Tui.CellForge.Effects;
using Engine = Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Tests;

public sealed class EffectsWideBasicTests
{
    private static readonly Engine.Rect Area = new(0, 0, 6, 2);

    private static Engine.Cell Wide(int rune) =>
        Engine.Cell.FromRaw(rune, 7u, 1u, 0, Engine.Cell.Wide);

    [Test]
    public async Task Guard_Repairs_Missing_Tail_On_Wide_Lead()
    {
        var buffer = new Engine.ScreenBuffer(6, 2);
        buffer.At(1, 0) = Wide('界');
        buffer.At(2, 0) = Engine.Cell.Blank;

        WideCellGuard.Repair(buffer, Area);

        await Assert.That(buffer.Get(1, 0).Width).IsEqualTo(Engine.Cell.Wide);
        await Assert.That(buffer.Get(2, 0).Width).IsEqualTo(Engine.Cell.WSkip);
    }

    [Test]
    public async Task Guard_Blanks_Orphan_Tail_And_Row_Edge_Wide()
    {
        var buffer = new Engine.ScreenBuffer(6, 2);
        buffer.At(1, 0) = Wide('界');
        buffer.At(2, 0) = Engine.Cell.WideTail;
        buffer.At(4, 0) = Engine.Cell.WideTail;
        buffer.At(5, 0) = Wide('界');

        WideCellGuard.Repair(buffer, Area);

        await Assert.That(buffer.Get(4, 0)).IsEqualTo(Engine.Cell.Blank);
        await Assert.That(buffer.Get(5, 0)).IsEqualTo(Engine.Cell.Blank);
        await Assert.That(buffer.Get(2, 0).Width).IsEqualTo(Engine.Cell.WSkip);
    }

    [Test]
    public async Task FadeTo_Zero_Blanks_Pair_Through_Guard()
    {
        var buffer = new Engine.ScreenBuffer(6, 2);
        buffer.At(0, 0) = Wide('汉');
        buffer.At(1, 0) = Engine.Cell.WideTail;
        buffer.At(2, 0) = Wide('字');
        buffer.At(3, 0) = Engine.Cell.WideTail;

        var fade = new FadeTo(0f, 100f);
        fade.Process(100f, buffer, Area);

        for (int x = 0; x < 4; x++)
        {
            await Assert.That(buffer.Get(x, 0)).IsEqualTo(Engine.Cell.Blank);
        }
    }

    [Test]
    public async Task SlideAndDissolve_Preserve_WidePair_Invariant()
    {
        foreach (Effect effect in new Effect[]
        {
            new SlideOut(Direction.Right, 100f),
            new Dissolve(100f, Pattern.Sweep),
        })
        {
            var buffer = new Engine.ScreenBuffer(6, 2);
            buffer.Fill(new Engine.Rect(0, 0, 6, 1), Wide('界'));
            effect.Process(37f, buffer, Area);

            for (int y = 0; y < 2; y++)
            {
                for (int x = 0; x < 6; x++)
                {
                    Engine.Cell cell = buffer.Get(x, y);
                    if (cell.Width == Engine.Cell.Wide)
                    {
                        await Assert.That(x + 1).IsLessThan(6);
                        await Assert.That(buffer.Get(x + 1, y).Width).IsEqualTo(Engine.Cell.WSkip);
                    }
                    if (cell.Width == Engine.Cell.WSkip)
                    {
                        await Assert.That(x).IsGreaterThan(0);
                        await Assert.That(buffer.Get(x - 1, y).Width).IsEqualTo(Engine.Cell.Wide);
                    }
                }
            }
        }
    }
}
