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
/// WP6b: <see cref="WelcomeSplashHeader" /> owns the splash header sizing,
/// wordmark/font data and compact fallback; the panel delegates painting.
/// </summary>
[NotInParallel]
public sealed class WelcomeSplashHeaderTests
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

    private static WelcomeSplashPanel NewPanel(long nowMs)
    {
        MotionPreference.SetOverrideForTests(false);
        return new WelcomeSplashPanel
        {
            Enabled = true,
            Pack = MascotPack.BuiltIn,
            Quips = MascotQuips.Disabled,
            Backdrop = WelcomeBackdropMode.Off,
            ColorModeOverride = MascotColorMode.TrueColor,
            WindowFocused = true,
            NowMs = nowMs,
        };
    }

    private static bool SameCell(Cell a, Cell b) =>
        a.Rune == b.Rune && a.Fg == b.Fg && a.Bg == b.Bg && a.Flags == b.Flags && a.Width == b.Width;

    private static string? FirstHeaderMismatch(ScreenBuffer actual, ScreenBuffer expected, Rect rect)
    {
        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            for (int x = rect.X; x < rect.Right; x++)
            {
                if (!SameCell(actual.Get(x, y), expected.Get(x, y)))
                {
                    return $"header cell ({x},{y}) differs from owner paint";
                }
            }
        }

        return null;
    }

    private static int FullHeaderRows() => WelcomeSplashHeader.HeaderRows;

    private static int CompactHeaderRows() => WelcomeSplashHeader.CompactHeaderRows;

    [Test]
    public async Task Header_OwnsRowHeights()
    {
        await Assert.That(FullHeaderRows()).IsEqualTo(5);
        await Assert.That(CompactHeaderRows()).IsEqualTo(1);
    }

    [Test]
    public async Task Paint_FullHeader_MatchesPanelHeaderBytes()
    {
        const int cols = 140;
        const int rows = 36;
        var area = new Rect(0, 0, cols, rows);
        WelcomeSplashPanel panel = NewPanel(1000);
        ScreenBuffer panelBuffer = FreshBuffer(cols, rows);
        panel.Paint(panelBuffer, area, empty: true);

        await Assert.That(panel.Visible).IsTrue();
        await Assert.That(panel.HeaderRect.Height).IsEqualTo(WelcomeSplashHeader.HeaderRows);
        await Assert.That(panel.HeaderRect.Width).IsGreaterThanOrEqualTo(40);
        await Assert.That(panel.HeaderRect.X >= area.X && panel.HeaderRect.Right <= area.Right).IsTrue();
        await Assert.That(panel.HeaderRect.Y >= area.Y && panel.HeaderRect.Bottom <= area.Bottom).IsTrue();

        ScreenBuffer expected = FreshBuffer(cols, rows);
        WelcomeSplashHeader.Paint(expected, panel.HeaderRect, compact: false, area);
        string? mismatch = FirstHeaderMismatch(panelBuffer, expected, panel.HeaderRect);
        await Assert.That(mismatch).IsNull().Because(mismatch ?? string.Empty);
    }

    [Test]
    public async Task Paint_CompactHeader_MatchesPanelHeaderBytes()
    {
        const int cols = 60;
        const int rows = 18;
        var area = new Rect(0, 0, cols, rows);
        WelcomeSplashPanel panel = NewPanel(1000);
        ScreenBuffer panelBuffer = FreshBuffer(cols, rows);
        panel.Paint(panelBuffer, area, empty: true);

        await Assert.That(panel.Visible).IsTrue();
        await Assert.That(panel.HeaderRect.Height).IsEqualTo(WelcomeSplashHeader.CompactHeaderRows);

        ScreenBuffer expected = FreshBuffer(cols, rows);
        WelcomeSplashHeader.Paint(expected, panel.HeaderRect, compact: true, area);
        string? mismatch = FirstHeaderMismatch(panelBuffer, expected, panel.HeaderRect);
        await Assert.That(mismatch).IsNull().Because(mismatch ?? string.Empty);
        await Assert.That(TestRender.Art(panelBuffer)).Contains("HARBOR");
    }

    [Test]
    public async Task Paint_Compact_MarksHarAccentAndBorWarningInBold()
    {
        ScreenBuffer buffer = FreshBuffer(12, 2);
        WelcomeSplashHeader.Paint(buffer, new Rect(0, 0, 12, 1), compact: true, clip: new Rect(0, 0, 12, 2));

        int x = 3;
        Cell har = buffer.Get(x, 0);
        Cell bor = buffer.Get(x + 3, 0);
        await Assert.That(har.Rune).IsEqualTo((int)'H');
        await Assert.That(bor.Rune).IsEqualTo((int)'B');
        await Assert.That(PackedColor.FromRaw(har.Fg)).IsEqualTo(ChatPalette.Accent);
        await Assert.That(PackedColor.FromRaw(bor.Fg)).IsEqualTo(ChatPalette.Warning);
        await Assert.That(har.Flags).IsEqualTo((ushort)StyleAttr.Bold);
        await Assert.That(bor.Flags).IsEqualTo((ushort)StyleAttr.Bold);
        await Assert.That(buffer.Get(0, 1).Rune).IsEqualTo((int)' ');
    }

    [Test]
    public async Task Paint_NarrowRect_FallsBackToCompactHeader()
    {
        ScreenBuffer buffer = FreshBuffer(20, 2);
        WelcomeSplashHeader.Paint(buffer, new Rect(0, 0, 20, 5), compact: false, clip: new Rect(0, 0, 20, 2));

        await Assert.That(TestRender.Art(buffer)).Contains("HARBOR");
        bool sawAccent = false;
        bool sawWarning = false;
        for (int x = 0; x < 20; x++)
        {
            PackedColor fg = PackedColor.FromRaw(buffer.Get(x, 0).Fg);
            sawAccent |= fg == ChatPalette.Accent;
            sawWarning |= fg == ChatPalette.Warning;
        }

        await Assert.That(sawAccent).IsTrue();
        await Assert.That(sawWarning).IsTrue();
    }

    [Test]
    public async Task Paint_Header_ClipsToBufferAndClipRect()
    {
        const int cols = 12;
        const int rows = 3;
        var clip = new Rect(0, 0, 6, 2);
        ScreenBuffer baseline = FreshBuffer(cols, rows);
        ScreenBuffer buffer = FreshBuffer(cols, rows);
        WelcomeSplashHeader.Paint(buffer, new Rect(-5, -2, 40, 5), compact: false, clip);

        string? mismatch = null;
        bool sawGlyph = false;
        for (int y = 0; y < rows && mismatch is null; y++)
        {
            for (int x = 0; x < cols; x++)
            {
                bool inside = x >= clip.X && x < clip.Right && y >= clip.Y && y < clip.Bottom;
                if (!inside)
                {
                    if (!SameCell(buffer.Get(x, y), baseline.Get(x, y)))
                    {
                        mismatch = $"header painted outside clip at ({x},{y})";
                        break;
                    }
                }
                else if (buffer.Get(x, y).Rune != (int)' ')
                {
                    sawGlyph = true;
                }
            }
        }

        await Assert.That(mismatch).IsNull().Because(mismatch ?? string.Empty);
        await Assert.That(sawGlyph).IsTrue();
    }
}
