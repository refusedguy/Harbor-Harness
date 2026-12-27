using System.Text;
using Harbor.DesignSystem;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.App.Settings;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// WP6b: <see cref="WelcomeBackdropPainter" /> owns the backdrop effect
/// phase math, palettes and water horizon. The splash panel delegates to it
/// byte-for-byte.
/// </summary>
[NotInParallel]
public sealed class WelcomeBackdropPainterTests
{
    [After(Test)]
    public void RestoreGlobals()
    {
        MotionPreference.SetOverrideForTests(null);
        TerminalColorPalette.Apply(HarborTheme.HarborDark);
    }

    private static ScreenBuffer FreshBuffer(int cols, int rows)
    {
        var buffer = TestRender.Buffer(cols, rows);
        buffer.FillAll(Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg)));
        return buffer;
    }

    private static WelcomeSplashPanel NewPanel(WelcomeBackdropMode mode, long nowMs)
    {
        MotionPreference.SetOverrideForTests(false);
        return new WelcomeSplashPanel
        {
            Enabled = true,
            Pack = MascotPack.BuiltIn,
            Quips = MascotQuips.Disabled,
            Backdrop = mode,
            ColorModeOverride = MascotColorMode.TrueColor,
            WindowFocused = true,
            NowMs = nowMs,
        };
    }

    private static bool SameCell(Cell a, Cell b) =>
        a.Rune == b.Rune && a.Fg == b.Fg && a.Bg == b.Bg && a.Flags == b.Flags && a.Width == b.Width;

    private static bool Inside(Rect rect, int x, int y) =>
        rect.Width > 0 && rect.Height > 0 && x >= rect.X && x < rect.Right && y >= rect.Y && y < rect.Bottom;

    private static bool Masked(Rect[] masks, int x, int y)
    {
        foreach (Rect rect in masks)
        {
            if (Inside(rect, x, y))
            {
                return true;
            }
        }

        return false;
    }

    [Test]
    public async Task Panel_DelegatesBackdropAndWaterToOwnersByteForByte()
    {
        const int cols = 140;
        const int rows = 36;
        var area = new Rect(0, 0, cols, rows);
        WelcomeBackdropMode[] modes =
        [
            WelcomeBackdropMode.Off,
            WelcomeBackdropMode.Swirl,
            WelcomeBackdropMode.Waves,
            WelcomeBackdropMode.Fireplace,
            WelcomeBackdropMode.DoomFire,
            WelcomeBackdropMode.Matrix,
            WelcomeBackdropMode.Confetti,
        ];

        foreach (WelcomeBackdropMode mode in modes)
        {
            WelcomeSplashPanel panel = NewPanel(mode, 2000);
            ScreenBuffer panelBuffer = FreshBuffer(cols, rows);
            panel.Paint(panelBuffer, area, empty: true);

            ScreenBuffer expected = FreshBuffer(cols, rows);
            WelcomeBackdropPainter.Paint(expected, area, mode, 2000);
            Rect[] overlays =
            [
                panel.HeaderRect,
                panel.MascotRect,
                panel.BubbleRect,
                panel.WaterRect,
                panel.BannerRect,
                panel.CheatSheetRect,
            ];

            string? mismatch = null;
            for (int y = 0; y < rows && mismatch is null; y++)
            {
                for (int x = 0; x < cols; x++)
                {
                    if (Masked(overlays, x, y))
                    {
                        continue;
                    }

                    if (!SameCell(panelBuffer.Get(x, y), expected.Get(x, y)))
                    {
                        mismatch = $"{mode} backdrop cell ({x},{y}) differs from owner paint";
                        break;
                    }
                }
            }

            await Assert.That(mismatch).IsNull().Because(mismatch ?? string.Empty);

            if (mode != WelcomeBackdropMode.Off)
            {
                ScreenBuffer waterExpected = FreshBuffer(cols, rows);
                WelcomeBackdropPainter.PaintWater(waterExpected, panel.WaterRect, panel.MascotRect, 2000);
                string? waterMismatch = null;
                for (int y = panel.WaterRect.Y; y < panel.WaterRect.Bottom && waterMismatch is null; y++)
                {
                    for (int x = panel.WaterRect.X; x < panel.WaterRect.Right; x++)
                    {
                        if (!SameCell(panelBuffer.Get(x, y), waterExpected.Get(x, y)))
                        {
                            waterMismatch = $"{mode} water cell ({x},{y}) differs from owner paint";
                            break;
                        }
                    }
                }

                await Assert.That(waterMismatch).IsNull().Because(waterMismatch ?? string.Empty);
            }
        }
    }

    [Test]
    public async Task Paint_OffAndWaves_LeaveBackdropCanvasUntouched()
    {
        const int cols = 80;
        const int rows = 20;
        var area = new Rect(0, 0, cols, rows);
        string untouched = GridDump.Cells(FreshBuffer(cols, rows));
        foreach (WelcomeBackdropMode mode in new[] { WelcomeBackdropMode.Off, WelcomeBackdropMode.Waves })
        {
            ScreenBuffer buffer = FreshBuffer(cols, rows);
            WelcomeBackdropPainter.Paint(buffer, area, mode, 2000);
            await Assert.That(GridDump.Cells(buffer)).IsEqualTo(untouched).Because(mode.ToString());
        }
    }

    [Test]
    public async Task Paint_ModesAreDistinct_AndReducedMotionFreezesFrames()
    {
        WelcomeBackdropMode[] animated =
        [
            WelcomeBackdropMode.Swirl,
            WelcomeBackdropMode.Fireplace,
            WelcomeBackdropMode.DoomFire,
            WelcomeBackdropMode.Matrix,
            WelcomeBackdropMode.Confetti,
        ];
        const int cols = 100;
        const int rows = 24;
        var area = new Rect(0, 0, cols, rows);
        var arts = new List<string>();
        foreach (WelcomeBackdropMode mode in animated)
        {
            MotionPreference.SetOverrideForTests(false);
            ScreenBuffer first = FreshBuffer(cols, rows);
            WelcomeBackdropPainter.Paint(first, area, mode, 1000);
            ScreenBuffer second = FreshBuffer(cols, rows);
            WelcomeBackdropPainter.Paint(second, area, mode, 9000);
            string firstArt = GridDump.Cells(first);
            string secondArt = GridDump.Cells(second);
            await Assert.That(secondArt).IsNotEqualTo(firstArt).Because($"{mode} animates with the clock");
            arts.Add(firstArt);

            MotionPreference.SetOverrideForTests(true);
            ScreenBuffer reducedA = FreshBuffer(cols, rows);
            WelcomeBackdropPainter.Paint(reducedA, area, mode, 1000);
            ScreenBuffer reducedB = FreshBuffer(cols, rows);
            WelcomeBackdropPainter.Paint(reducedB, area, mode, 9000);
            string reducedArt = GridDump.Cells(reducedA);
            await Assert.That(GridDump.Cells(reducedB)).IsEqualTo(reducedArt).Because($"{mode} reduced motion");
        }

        await Assert.That(arts.Distinct().Count()).IsEqualTo(animated.Length);
    }

    [Test]
    public async Task Paint_ClipsToArea_AndInvalidWaterRectsAreNoOps()
    {
        const int cols = 30;
        const int rows = 12;
        var area = new Rect(5, 3, 20, 8);
        ScreenBuffer baseline = FreshBuffer(cols, rows);
        WelcomeBackdropMode[] modes =
        [
            WelcomeBackdropMode.Swirl,
            WelcomeBackdropMode.Fireplace,
            WelcomeBackdropMode.DoomFire,
            WelcomeBackdropMode.Matrix,
            WelcomeBackdropMode.Confetti,
        ];

        MotionPreference.SetOverrideForTests(false);
        foreach (WelcomeBackdropMode mode in modes)
        {
            ScreenBuffer buffer = FreshBuffer(cols, rows);
            WelcomeBackdropPainter.Paint(buffer, area, mode, 2000);
            string? mismatch = null;
            for (int y = 0; y < rows && mismatch is null; y++)
            {
                for (int x = 0; x < cols; x++)
                {
                    if (Inside(area, x, y))
                    {
                        continue;
                    }

                    if (!SameCell(buffer.Get(x, y), baseline.Get(x, y)))
                    {
                        mismatch = $"{mode} painted outside its area at ({x},{y})";
                        break;
                    }
                }
            }

            await Assert.That(mismatch).IsNull().Because(mismatch ?? string.Empty);
        }

        ScreenBuffer untouched = FreshBuffer(cols, rows);
        WelcomeBackdropPainter.Paint(untouched, new Rect(0, 0, 0, 5), WelcomeBackdropMode.Fireplace, 1000);
        WelcomeBackdropPainter.PaintWater(untouched, new Rect(0, 0, 0, 3), default, 1000);
        WelcomeBackdropPainter.PaintWater(untouched, new Rect(-10, -10, 5, 5), default, 1000);
        await Assert.That(GridDump.Cells(untouched)).IsEqualTo(GridDump.Cells(baseline));
    }

    [Test]
    public async Task PaintWater_TracksMascotCenter_AndReducedMotionIsStatic()
    {
        var water = new Rect(0, 0, 80, 3);
        var mascotA = new Rect(20, 0, 20, 4);
        var mascotB = new Rect(40, 0, 20, 4);
        MotionPreference.SetOverrideForTests(false);
        ScreenBuffer a = FreshBuffer(80, 4);
        WelcomeBackdropPainter.PaintWater(a, water, mascotA, 2000);
        ScreenBuffer b = FreshBuffer(80, 4);
        WelcomeBackdropPainter.PaintWater(b, water, mascotB, 2000);
        await Assert.That(GridDump.Cells(a)).IsNotEqualTo(GridDump.Cells(b));

        MotionPreference.SetOverrideForTests(true);
        ScreenBuffer reducedA = FreshBuffer(80, 4);
        WelcomeBackdropPainter.PaintWater(reducedA, water, mascotA, 1000);
        ScreenBuffer reducedB = FreshBuffer(80, 4);
        WelcomeBackdropPainter.PaintWater(reducedB, water, mascotA, 9000);
        await Assert.That(GridDump.Cells(reducedB)).IsEqualTo(GridDump.Cells(reducedA));
    }
}
