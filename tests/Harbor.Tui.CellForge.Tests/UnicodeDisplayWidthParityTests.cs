using System.Text;
using Harbor.Abstractions.Extensions;
using TUnit.Assertions;
using EngineWidth = Harbor.Tui.CellForge.Rendering.UnicodeWidth;
using UiWidth = Harbor.Ui.Framework.Rendering.UnicodeWidth;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Issue #2646: the Contracts helper owns the width table for the table
/// formatter/measurer, the rendering facade delegates to it, and the CellForge
/// engine keeps its own BCL-only copy. This guard makes all three copies
/// mechanically checkable instead of hand-synced: a drift in any table fails
/// here rather than silently desyncing a GFM grid or a CellForge screen.
/// </summary>
public class UnicodeDisplayWidthParityTests
{
    private static readonly int[] AstralSamples =
    [
        0x10000, 0x1F004, 0x1F300, 0x1F600, 0x1F642, 0x1F64F,
        0x1F680, 0x1F6FC, 0x1F900, 0x1FAFF, 0x20000, 0x2FFFD,
        0x30000, 0x3FFFD, 0xE0000, 0xE007F, 0xE0100, 0xE01EF, 0x10FFFF
    ];

    [Test]
    public async Task Helper_MatchesFacade_ForEveryBmpScalar()
    {
        for (int v = 0; v <= 0xFFFF; v++)
        {
            if (v is >= 0xD800 and <= 0xDFFF)
            {
                continue; // lone surrogates are not scalar values
            }

            var rune = new Rune(v);
            int expected = UnicodeDisplayWidth.Width(rune);
            await Assert.That(UiWidth.Width(rune)).IsEqualTo(expected);
            await Assert.That(EngineWidth.Width(rune)).IsEqualTo(expected);
        }
    }

    [Test]
    public async Task Helper_MatchesFacade_ForAstralRangeBoundaries()
    {
        foreach (int v in AstralSamples)
        {
            var rune = new Rune(v);
            int expected = UnicodeDisplayWidth.Width(rune);
            await Assert.That(UiWidth.Width(rune)).IsEqualTo(expected);
            await Assert.That(EngineWidth.Width(rune)).IsEqualTo(expected);
        }
    }
}
