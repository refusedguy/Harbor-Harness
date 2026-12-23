using Harbor.Tui.CellForge.Effects;
using Engine = Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Tests;

public sealed class EffectsFilterTests
{
    private static readonly Engine.Rect Bounds = new(0, 0, 10, 10);

    private static Engine.Cell Make(int rune, uint fg = 0, uint bg = 0, byte width = Engine.Cell.Narrow) =>
        Engine.Cell.FromRaw(rune, fg, bg, 0, width);

    [Test]
    public async Task All_Matches_Every_Cell()
    {
        Engine.Cell cell = Make('a');
        await Assert.That(CellFilter.All.Matches(in cell, 0, 0, Bounds)).IsTrue();
    }

    [Test]
    public async Task Area_Matches_Only_Inside_Rect()
    {
        Engine.Cell cell = Make('a');
        CellFilter filter = CellFilter.Area(new Engine.Rect(2, 3, 4, 5));
        await Assert.That(filter.Matches(in cell, 0, 0, Bounds)).IsFalse();
        await Assert.That(filter.Matches(in cell, 2, 3, Bounds)).IsTrue();
        await Assert.That(filter.Matches(in cell, 5, 7, Bounds)).IsTrue();
        await Assert.That(filter.Matches(in cell, 6, 7, Bounds)).IsFalse();
        await Assert.That(filter.Matches(in cell, 5, 8, Bounds)).IsFalse();
    }

    [Test]
    public async Task Inner_And_Outer_Split_Rect_Border_From_Content()
    {
        var rect = new Engine.Rect(2, 2, 6, 6);
        CellFilter inner = CellFilter.Inner(rect);
        CellFilter outer = CellFilter.Outer(rect);
        Engine.Cell cell = Make('x');
        await Assert.That(inner.Matches(in cell, 2, 2, Bounds)).IsFalse();
        await Assert.That(inner.Matches(in cell, 3, 3, Bounds)).IsTrue();
        await Assert.That(outer.Matches(in cell, 2, 2, Bounds)).IsTrue();
        await Assert.That(outer.Matches(in cell, 3, 3, Bounds)).IsFalse();
        await Assert.That(outer.Matches(in cell, 1, 1, Bounds)).IsFalse();
    }

    [Test]
    public async Task Text_And_NonEmpty_Distinguish_Blanks_And_Styles()
    {
        Engine.Cell space = Make(' ');
        Engine.Cell styledSpace = Make(' ', fg: 1);
        Engine.Cell glyph = Make('g');
        Engine.Cell tail = Make(0, width: Engine.Cell.WSkip);
        await Assert.That(CellFilter.Text.Matches(in space, 0, 0, Bounds)).IsFalse();
        await Assert.That(CellFilter.Text.Matches(in styledSpace, 0, 0, Bounds)).IsFalse();
        await Assert.That(CellFilter.Text.Matches(in glyph, 0, 0, Bounds)).IsTrue();
        await Assert.That(CellFilter.Text.Matches(in tail, 0, 0, Bounds)).IsFalse();
        await Assert.That(CellFilter.NonEmpty.Matches(in space, 0, 0, Bounds)).IsFalse();
        await Assert.That(CellFilter.NonEmpty.Matches(in styledSpace, 0, 0, Bounds)).IsTrue();
        await Assert.That(CellFilter.NonEmpty.Matches(in glyph, 0, 0, Bounds)).IsTrue();
    }

    [Test]
    public async Task Color_Filters_Match_Packed_Values()
    {
        Engine.Cell cell = Make('c', fg: 0x8001_0203u, bg: 42u);
        await Assert.That(CellFilter.FgColor(0x8001_0203u).Matches(in cell, 0, 0, Bounds)).IsTrue();
        await Assert.That(CellFilter.FgColor(42u).Matches(in cell, 0, 0, Bounds)).IsFalse();
        await Assert.That(CellFilter.BgColor(42u).Matches(in cell, 0, 0, Bounds)).IsTrue();
        await Assert.That(CellFilter.BgColor(0x8001_0203u).Matches(in cell, 0, 0, Bounds)).IsFalse();
    }

    [Test]
    public async Task Combined_Filters_Compose_All_Any_Not()
    {
        var rect = new Engine.Rect(0, 0, 4, 4);
        Engine.Cell glyph = Make('g', fg: 7u);
        CellFilter all = CellFilter.AllOf(CellFilter.Area(rect), CellFilter.Text, CellFilter.FgColor(7u));
        await Assert.That(all.Matches(in glyph, 1, 1, Bounds)).IsTrue();
        await Assert.That(all.Matches(in glyph, 5, 1, Bounds)).IsFalse();
        CellFilter any = CellFilter.AnyOf(CellFilter.FgColor(1u), CellFilter.FgColor(7u));
        await Assert.That(any.Matches(in glyph, 1, 1, Bounds)).IsTrue();
        CellFilter emptyAny = CellFilter.AnyOf();
        await Assert.That(emptyAny.Matches(in glyph, 1, 1, Bounds)).IsFalse();
        CellFilter not = CellFilter.Not(CellFilter.Text);
        await Assert.That(not.Matches(in glyph, 1, 1, Bounds)).IsFalse();
        Engine.Cell space = Make(' ');
        await Assert.That(not.Matches(in space, 1, 1, Bounds)).IsTrue();
    }
}
