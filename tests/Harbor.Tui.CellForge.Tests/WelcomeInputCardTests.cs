using System.Text;
using Harbor.DesignSystem;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Widgets;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>Welcome input card layout, centered logo and card, live prompt paint.</summary>
[NotInParallel]
public sealed class WelcomeInputCardTests
{
    [After(Test)]
    public void RestoreGlobals()
    {
        MotionPreference.SetOverrideForTests(null);
        ChatPalette.UnpinFrame();
        TerminalColorPalette.Apply(HarborTheme.HarborDark);
    }

    private static bool Overlaps(Rect a, Rect b) =>
        a.Width > 0 && b.Width > 0 && a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom;

    private static int ScaleRef(int value, int part, int whole) => (value * part + (whole / 2)) / whole;

    [Test]
    public async Task Layout_CenteredAtWidths_LogoAboveCardLinesBelow()
    {
        (int W, int H)[] sizes = [(80, 24), (120, 36), (160, 50)];
        foreach ((int w, int h) in sizes)
        {
            var composer = new ComposerController();
            var area = new Rect(0, 0, w, h);
            WelcomeOverlayLayout layout = WelcomeInputCard.ComputeLayout(area, composer);

            int cardLeftMargin = layout.Card.X - area.X;
            int cardRightMargin = area.Right - layout.Card.Right;
            await Assert.That(Math.Abs(cardLeftMargin - cardRightMargin) <= 1).IsTrue();
            int logoLeftMargin = layout.Logo.X - area.X;
            int logoRightMargin = area.Right - layout.Logo.Right;
            await Assert.That(Math.Abs(logoLeftMargin - logoRightMargin) <= 1).IsTrue();

            await Assert.That(layout.Logo.Bottom <= layout.Card.Y).IsTrue();
            await Assert.That(layout.Card.Bottom <= layout.ModelLine.Y).IsTrue();
            await Assert.That(layout.ModelLine.Bottom <= layout.Hints.Y).IsTrue();
            await Assert.That(layout.Hints.Bottom <= area.Bottom).IsTrue();
            await Assert.That(Overlaps(layout.Logo, layout.Card)).IsFalse();
            await Assert.That(Overlaps(layout.Card, layout.ModelLine)).IsFalse();
            await Assert.That(Overlaps(layout.Card, layout.Hints)).IsFalse();
            await Assert.That(Overlaps(layout.Logo, layout.Hints)).IsFalse();

            // Reference stack proportions (150 by 40): card spans columns 54 to 96.
            int expectedCardX = ScaleRef(w, 54, 150);
            int expectedCardRight = ScaleRef(w, 96, 150);
            await Assert.That(Math.Abs(layout.Card.X - expectedCardX) <= 2).IsTrue();
            await Assert.That(Math.Abs(layout.Card.Right - expectedCardRight) <= 2).IsTrue();
        }
    }

    [Test]
    public async Task Paint_ShowsOnlyHarborsLogo_NoTagline()
    {
        var composer = new ComposerController();
        var card = new WelcomeInputCard { ModelLine = "model-x · idle" };
        var buffer = TestRender.Buffer(120, 36);
        buffer.FillAll(Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg)));
        card.Paint(buffer, new Rect(0, 0, 120, 36), composer);

        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("HARBOR");
        await Assert.That(art).Contains("model-x");
        await Assert.That(art).DoesNotContain("Welcome to Harbor");
        await Assert.That(art).DoesNotContain("modular AI");
        await Assert.That(art).DoesNotContain("cellforge");
        await Assert.That(card.Visible).IsTrue();
        await Assert.That(card.LastLayout.IsValid).IsTrue();
    }

    [Test]
    public async Task Paint_LivePromptCaretPlaceholderAndAccent()
    {
        var composer = new ComposerController();
        var card = new WelcomeInputCard();
        var buffer = TestRender.Buffer(120, 36);
        buffer.FillAll(Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg)));
        card.Paint(buffer, new Rect(0, 0, 120, 36), composer);
        await Assert.That(TestRender.Art(buffer)).Contains("Ask anything");

        composer.Buffer.InsertText("hello harbor");
        var typed = TestRender.Buffer(120, 36);
        typed.FillAll(Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg)));
        card.Paint(typed, new Rect(0, 0, 120, 36), composer);
        await Assert.That(TestRender.Art(typed)).Contains("hello harbor");

        WelcomeOverlayLayout layout = card.LastLayout;
        // Inner accent rail on a prompt row; the rounded border stays intact.
        int accentY = layout.PromptContent.Y;
        await Assert.That(typed.Get(layout.Card.X, accentY).Rune).IsEqualTo((int)'│');
        await Assert.That(typed.Get(layout.Card.X + 1, accentY).Rune).IsEqualTo((int)'▌');
        // Caret sits right after the typed text, reversed.
        int caretX = layout.PromptContent.X + PromptBuffer.DisplayCells("hello harbor".AsSpan());
        await Assert.That((typed.Get(caretX, accentY).Style.Attrs & StyleAttr.Reverse) != 0).IsTrue();
        // Card interior rides the Surface color.
        await Assert.That(PackedColor.FromRaw(typed.Get(layout.Card.X + 1, layout.Card.Y + 1).Bg))
            .IsEqualTo(ChatPalette.Surface);
    }

    [Test]
    public async Task Paint_WideAndCyrillicText_KeepsCaretOnCellBoundary()
    {
        var composer = new ComposerController();
        composer.Buffer.InsertText("привет 世界");
        var card = new WelcomeInputCard();
        var buffer = TestRender.Buffer(120, 36);
        buffer.FillAll(Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg)));
        card.Paint(buffer, new Rect(0, 0, 120, 36), composer);

        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("привет");
        await Assert.That(art).Contains("世界");

        WelcomeOverlayLayout layout = card.LastLayout;
        int caretX = layout.PromptContent.X + PromptBuffer.DisplayCells("привет 世界".AsSpan());
        Cell caret = buffer.Get(caretX, layout.PromptContent.Y);
        await Assert.That(caret.Width == Cell.WSkip).IsFalse();
        await Assert.That((caret.Style.Attrs & StyleAttr.Reverse) != 0).IsTrue();
    }

    [Test]
    public async Task Layout_ModelLinesFollowCardWidth_WithReadableFloor()
    {
        foreach ((int w, int h) in new[] { (60, 30), (100, 30), (120, 36), (150, 40), (160, 50) })
        {
            var area = new Rect(0, 0, w, h);
            WelcomeOverlayLayout layout = WelcomeInputCard.ComputeLayout(area);

            int expectedWidth = Math.Max(layout.Card.Width, 24);
            await Assert.That(layout.ModelLine.Width).IsEqualTo(expectedWidth);
            await Assert.That(layout.Hints.Width).IsEqualTo(expectedWidth);
            if (w >= 100)
            {
                await Assert.That(layout.ModelLine.Width).IsEqualTo(layout.Card.Width);
                await Assert.That(layout.Hints.Width).IsEqualTo(layout.Card.Width);
            }
            else
            {
                await Assert.That(layout.ModelLine.Width > layout.Card.Width).IsTrue();
            }
            await Assert.That(Math.Abs((layout.ModelLine.X - area.X) - (area.Right - layout.ModelLine.Right)) <= 1).IsTrue();
            await Assert.That(Math.Abs((layout.Hints.X - area.X) - (area.Right - layout.Hints.Right)) <= 1).IsTrue();
        }
    }

    [Test]
    public async Task Paint_ModelLineStaysFullAt60And150Columns()
    {
        var composer = new ComposerController();
        var narrow = new WelcomeInputCard { ModelLine = "model: mock/test-model" };
        var narrowBuffer = TestRender.Buffer(60, 30);
        narrowBuffer.FillAll(Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg)));
        narrow.Paint(narrowBuffer, new Rect(0, 0, 60, 30), composer);
        await Assert.That(TestRender.Art(narrowBuffer)).Contains("model: mock/test-model");

        var wide = new WelcomeInputCard { ModelLine = "model: kilocode/tencent/hy3:free" };
        var wideBuffer = TestRender.Buffer(150, 40);
        wideBuffer.FillAll(Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg)));
        wide.Paint(wideBuffer, new Rect(0, 0, 150, 40), composer);
        await Assert.That(TestRender.Art(wideBuffer)).Contains("model: kilocode/tencent/hy3:free");
    }

    [Test]
    public async Task Layout_OffsetArea_StaysCenteredInsideArea()
    {
        var composer = new ComposerController();
        var area = new Rect(10, 5, 120, 36);
        WelcomeOverlayLayout layout = WelcomeInputCard.ComputeLayout(area, composer);
        int left = layout.Card.X - area.X;
        int right = area.Right - layout.Card.Right;
        await Assert.That(Math.Abs(left - right) <= 1).IsTrue();
        await Assert.That(layout.Card.X >= area.X && layout.Card.Right <= area.Right).IsTrue();
        await Assert.That(layout.Logo.Y >= area.Y && layout.Hints.Bottom <= area.Bottom).IsTrue();
    }
}
