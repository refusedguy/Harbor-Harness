using System.Text;
using Harbor.DesignSystem;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Ui.App.Welcome;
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
        HarborWordmark.SetOverrideForTests(null);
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
            await Assert.That(layout.Logo.Width).IsEqualTo(layout.Card.Width);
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
        var card = new WelcomeInputCard();
        var input = WelcomeInputProjection.Default with { ModelLine = "model-x · idle" };
        var buffer = TestRender.Buffer(120, 36);
        buffer.FillAll(Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg)));
        card.Paint(buffer, new Rect(0, 0, 120, 36), composer, input);

        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("model-x");
        await Assert.That(art).DoesNotContain("HARBOR");
        await Assert.That(art).DoesNotContain("Welcome to Harbor");
        await Assert.That(art).DoesNotContain("modular AI");
        await Assert.That(art).DoesNotContain("cellforge");
        await Assert.That(card.Visible).IsTrue();
        await Assert.That(card.LastLayout.IsValid).IsTrue();
        Rect logo = card.LastLogoPaint;
        await Assert.That(logo.Width).IsEqualTo(card.LastLayout.Card.Width);
        await Assert.That(logo.Height).IsEqualTo(card.LastLayout.Logo.Height);
        bool sawHalfBlock = false;
        for (int y = logo.Y; y < logo.Bottom; y++)
        {
            for (int x = logo.X; x < logo.Right; x++)
            {
                int rune = buffer.Get(x, y).Rune;
                sawHalfBlock |= rune is 0x2588 or 0x2580 or 0x2584;
            }
        }

        await Assert.That(sawHalfBlock).IsTrue();
    }

    [Test]
    public async Task Paint_ReferenceSize_PaintsSplitHalfBlockWordmark()
    {
        var composer = new ComposerController();
        var card = new WelcomeInputCard();
        var input = WelcomeInputProjection.Default with { ModelLine = "model-x · idle" };
        var buffer = TestRender.Buffer(150, 40);
        buffer.FillAll(Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg)));
        card.Paint(buffer, new Rect(0, 0, 150, 40), composer, input);

        string art = TestRender.Art(buffer);
        await Assert.That(art).DoesNotContain("HARBOR");
        await Assert.That(art).Contains("model-x");

        Rect logo = card.LastLogoPaint;
        await Assert.That(logo.Width).IsEqualTo(42);
        await Assert.That(logo.Height).IsEqualTo(4);
        await Assert.That(logo.Width).IsEqualTo(card.LastLayout.Card.Width);
        await Assert.That(logo.X >= card.LastLayout.Logo.X && logo.Right <= card.LastLayout.Logo.Right).IsTrue();
        await Assert.That(logo.Y >= card.LastLayout.Logo.Y && logo.Bottom <= card.LastLayout.Logo.Bottom).IsTrue();
        int leftMargin = logo.X;
        int rightMargin = 150 - logo.Right;
        await Assert.That(Math.Abs(leftMargin - rightMargin) <= 1).IsTrue();

        bool sawFull = false;
        bool sawUpper = false;
        bool sawLower = false;
        bool sawHarAccent = false;
        bool sawHarMuted = false;
        bool sawBorWarning = false;
        bool sawBorCream = false;
        for (int y = logo.Y; y < logo.Bottom; y++)
        {
            for (int x = logo.X; x < logo.Right; x++)
            {
                Cell cell = buffer.Get(x, y);
                if (cell.Rune == ' ')
                {
                    continue;
                }

                await Assert.That(cell.Rune is 0x2588 or 0x2580 or 0x2584).IsTrue()
                    .Because($"pixel wordmark cell ({x},{y}) used rune U+{cell.Rune:X4}");
                sawFull |= cell.Rune == 0x2588;
                sawUpper |= cell.Rune == 0x2580;
                sawLower |= cell.Rune == 0x2584;

                PackedColor fg = PackedColor.FromRaw(cell.Fg);
                PackedColor bg = PackedColor.FromRaw(cell.Bg);
                if (x - logo.X < 20)
                {
                    sawHarAccent |= fg == ChatPalette.Accent || bg == ChatPalette.Accent;
                    sawHarMuted |= fg == ChatPalette.Muted || bg == ChatPalette.Muted;
                }
                else
                {
                    sawBorWarning |= fg == ChatPalette.Warning || bg == ChatPalette.Warning;
                    sawBorCream |= fg == ChatPalette.Text || bg == ChatPalette.Text;
                }
            }
        }

        await Assert.That(sawFull).IsTrue();
        await Assert.That(sawUpper).IsTrue();
        await Assert.That(sawLower).IsTrue();
        await Assert.That(sawHarAccent).IsTrue();
        await Assert.That(sawHarMuted).IsTrue();
        await Assert.That(sawBorWarning).IsTrue();
        await Assert.That(sawBorCream).IsTrue();
    }

    [Test]
    public async Task Paint_AdaptiveWordmark_FillsCardWidthAtReferenceSizes()
    {
        var composer = new ComposerController();
        var card = new WelcomeInputCard();
        var arts = new HashSet<string>();
        foreach ((int w, int h) in new[] { (100, 30), (150, 40), (180, 50) })
        {
            var buffer = TestRender.Buffer(w, h);
            PackedColor sentinel = PackedColor.Rgb(0x12, 0x34, 0x56);
            buffer.FillAll(Cell.From(new Rune(' '), new CellStyle(bg: sentinel)));
            card.Paint(buffer, new Rect(0, 0, w, h), composer, WelcomeInputProjection.Default);

            WelcomeOverlayLayout layout = card.LastLayout;
            Rect logo = card.LastLogoPaint;
            await Assert.That(logo.Width).IsEqualTo(layout.Card.Width)
                .Because($"logo at {w}x{h} must fill the {layout.Card.Width}-wide card");
            await Assert.That(logo.Width).IsEqualTo(layout.Logo.Width);
            await Assert.That(logo.Height).IsEqualTo(layout.Logo.Height);
            await Assert.That(logo.X).IsEqualTo(layout.Logo.X);
            await Assert.That(logo.Y).IsEqualTo(layout.Logo.Y);
            await Assert.That(TestRender.Art(buffer)).DoesNotContain("HARBOR");

            bool sawInk = false;
            bool sawTransparent = false;
            bool sawLeftEdge = false;
            bool sawRightEdge = false;
            for (int y = logo.Y; y < logo.Bottom; y++)
            {
                for (int x = logo.X; x < logo.Right; x++)
                {
                    Cell cell = buffer.Get(x, y);
                    if (cell.Rune == ' ')
                    {
                        sawTransparent = true;
                        await Assert.That(PackedColor.FromRaw(cell.Bg)).IsEqualTo(sentinel)
                            .Because($"adaptive wordmark painted a background plate at ({x},{y})");
                        continue;
                    }

                    await Assert.That(cell.Rune is 0x2588 or 0x2580 or 0x2584).IsTrue()
                        .Because($"adaptive wordmark cell ({x},{y}) used rune U+{cell.Rune:X4}");
                    sawInk = true;
                    sawLeftEdge |= x == logo.X;
                    sawRightEdge |= x == logo.Right - 1;
                }
            }

            await Assert.That(sawInk).IsTrue();
            await Assert.That(sawTransparent).IsTrue();
            await Assert.That(sawLeftEdge).IsTrue();
            await Assert.That(sawRightEdge).IsTrue();
            arts.Add(TestRender.Art(buffer));
        }

        await Assert.That(arts.Count).IsEqualTo(3);
    }

    [Test]
    public async Task Paint_SmallLogoRect_FallsBackToPlainWordmark()
    {
        var composer = new ComposerController();
        var card = new WelcomeInputCard();
        foreach ((int w, int h) in new[] { (19, 30), (100, 20), (150, 20) })
        {
            var buffer = TestRender.Buffer(w, h);
            buffer.FillAll(Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg)));
            card.Paint(buffer, new Rect(0, 0, w, h), composer, WelcomeInputProjection.Default);
            string art = TestRender.Art(buffer);
            await Assert.That(art).Contains("HARBOR");
            await Assert.That(card.LastLogoPaint.Width).IsEqualTo(6);
            await Assert.That(card.LastLogoPaint.Height).IsEqualTo(1);
        }
    }

    [Test]
    public async Task Wordmark_VariantsAreDistinct_HalfBlockAndInsideLogoRect()
    {
        HarborLogoVariant[] variants =
        [
            HarborLogoVariant.Flat,
            HarborLogoVariant.Extruded,
            HarborLogoVariant.Chunky,
            HarborLogoVariant.Beacon,
        ];
        var arts = new HashSet<string>();
        foreach (HarborLogoVariant variant in variants)
        {
            HarborWordmark.SetOverrideForTests(variant);
            var composer = new ComposerController();
            var card = new WelcomeInputCard();
            var buffer = TestRender.Buffer(150, 40);
            PackedColor sentinel = PackedColor.Rgb(0x12, 0x34, 0x56);
            buffer.FillAll(Cell.From(new Rune(' '), new CellStyle(bg: sentinel)));
            card.Paint(buffer, new Rect(0, 0, 150, 40), composer, WelcomeInputProjection.Default);

            Rect logo = card.LastLogoPaint;
            await Assert.That(logo.Width).IsEqualTo(42);
            await Assert.That(logo.Height).IsEqualTo(4);
            await Assert.That(logo.X >= card.LastLayout.Logo.X && logo.Right <= card.LastLayout.Logo.Right).IsTrue();
            await Assert.That(logo.Y >= card.LastLayout.Logo.Y && logo.Bottom <= card.LastLayout.Logo.Bottom).IsTrue();

            bool sawInk = false;
            bool sawTransparent = false;
            for (int y = logo.Y; y < logo.Bottom; y++)
            {
                for (int x = logo.X; x < logo.Right; x++)
                {
                    Cell cell = buffer.Get(x, y);
                    if (cell.Rune == ' ')
                    {
                        sawTransparent = true;
                        await Assert.That(PackedColor.FromRaw(cell.Bg)).IsEqualTo(sentinel)
                            .Because($"{variant} painted a background plate at ({x},{y})");
                        continue;
                    }

                    await Assert.That(cell.Rune is 0x2588 or 0x2580 or 0x2584).IsTrue()
                        .Because($"{variant} cell ({x},{y}) used rune U+{cell.Rune:X4}");
                    sawInk = true;
                }
            }

            await Assert.That(sawInk).IsTrue();
            await Assert.That(sawTransparent).IsTrue();
            arts.Add(TestRender.Art(buffer));
        }

        await Assert.That(arts.Count).IsEqualTo(variants.Length);
    }

    [Test]
    public async Task Wordmark_ChunkyKeepsColorAndBeaconShowsWaveUnderline()
    {
        HarborWordmark.SetOverrideForTests(HarborLogoVariant.Chunky);
        var composer = new ComposerController();
        var card = new WelcomeInputCard();
        var buffer = TestRender.Buffer(150, 40);
        buffer.FillAll(Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg)));
        card.Paint(buffer, new Rect(0, 0, 150, 40), composer, WelcomeInputProjection.Default);
        Rect chunkyLogo = card.LastLogoPaint;
        bool chunkyAccent = false;
        bool chunkyWarning = false;
        bool chunkyCream = false;
        for (int y = chunkyLogo.Y; y < chunkyLogo.Y + chunkyLogo.Height - 1; y++)
        {
            for (int x = chunkyLogo.X; x < chunkyLogo.Right; x++)
            {
                Cell cell = buffer.Get(x, y);
                if (cell.Rune == ' ')
                {
                    continue;
                }

                PackedColor fg = PackedColor.FromRaw(cell.Fg);
                PackedColor bg = PackedColor.FromRaw(cell.Bg);
                await Assert.That(fg == ChatPalette.Muted || bg == ChatPalette.Muted).IsFalse()
                    .Because($"Chunky should not grey out glyph row {y - chunkyLogo.Y} at column {x - chunkyLogo.X}");
                chunkyAccent |= fg == ChatPalette.Accent || bg == ChatPalette.Accent;
                chunkyWarning |= fg == ChatPalette.Warning || bg == ChatPalette.Warning;
                chunkyCream |= fg == ChatPalette.Text || bg == ChatPalette.Text;
            }
        }

        await Assert.That(chunkyAccent).IsTrue();
        await Assert.That(chunkyWarning).IsTrue();
        await Assert.That(chunkyCream).IsTrue();

        HarborWordmark.SetOverrideForTests(HarborLogoVariant.Beacon);
        foreach ((int w, int h) in new[] { (100, 30), (150, 40) })
        {
            var waveBuffer = TestRender.Buffer(w, h);
            waveBuffer.FillAll(Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg)));
            card.Paint(waveBuffer, new Rect(0, 0, w, h), composer, WelcomeInputProjection.Default);
            Rect beaconLogo = card.LastLogoPaint;
            int waveY = beaconLogo.Bottom - 1;
            bool waveAccent = false;
            bool waveWarning = false;
            bool waveCream = false;
            for (int x = beaconLogo.X; x < beaconLogo.Right; x++)
            {
                Cell cell = waveBuffer.Get(x, waveY);
                await Assert.That(cell.Rune).IsNotEqualTo((int)' ')
                    .Because($"Beacon wave underline must span column {x} at {w}x{h}");
                await Assert.That(cell.Rune is 0x2588 or 0x2580 or 0x2584).IsTrue();
                PackedColor fg = PackedColor.FromRaw(cell.Fg);
                PackedColor bg = PackedColor.FromRaw(cell.Bg);
                waveAccent |= fg == ChatPalette.Accent || bg == ChatPalette.Accent;
                waveWarning |= fg == ChatPalette.Warning || bg == ChatPalette.Warning;
                waveCream |= fg == ChatPalette.Text || bg == ChatPalette.Text;
            }

            await Assert.That(waveAccent).IsTrue();
            await Assert.That(waveWarning).IsTrue();
            await Assert.That(waveCream).IsTrue();
        }
    }

    [Test]
    public async Task Wordmark_AllVariantsAdaptAcrossReferenceSizes()
    {
        HarborLogoVariant[] variants =
        [
            HarborLogoVariant.Flat,
            HarborLogoVariant.Extruded,
            HarborLogoVariant.Chunky,
            HarborLogoVariant.Beacon,
        ];
        var composer = new ComposerController();
        var card = new WelcomeInputCard();
        foreach (HarborLogoVariant variant in variants)
        {
            HarborWordmark.SetOverrideForTests(variant);
            foreach ((int w, int h) in new[] { (100, 30), (150, 40), (180, 50) })
            {
                var buffer = TestRender.Buffer(w, h);
                PackedColor sentinel = PackedColor.Rgb(0x21, 0x43, 0x65);
                buffer.FillAll(Cell.From(new Rune(' '), new CellStyle(bg: sentinel)));
                card.Paint(buffer, new Rect(0, 0, w, h), composer, WelcomeInputProjection.Default);
                WelcomeOverlayLayout layout = card.LastLayout;
                Rect logo = card.LastLogoPaint;
                await Assert.That(logo.Width).IsEqualTo(layout.Card.Width);
                await Assert.That(logo.Height).IsEqualTo(layout.Logo.Height);
                await Assert.That(TestRender.Art(buffer)).DoesNotContain("HARBOR");

                bool sawInk = false;
                bool sawTransparent = false;
                for (int y = logo.Y; y < logo.Bottom; y++)
                {
                    for (int x = logo.X; x < logo.Right; x++)
                    {
                        Cell cell = buffer.Get(x, y);
                        if (cell.Rune == ' ')
                        {
                            sawTransparent = true;
                            await Assert.That(PackedColor.FromRaw(cell.Bg)).IsEqualTo(sentinel)
                                .Because($"{variant} painted a plate at {w}x{h} ({x},{y})");
                            continue;
                        }

                        await Assert.That(cell.Rune is 0x2588 or 0x2580 or 0x2584).IsTrue()
                            .Because($"{variant} at {w}x{h} cell ({x},{y}) used U+{cell.Rune:X4}");
                        sawInk = true;
                    }
                }

                await Assert.That(sawInk).IsTrue();
                await Assert.That(sawTransparent).IsTrue();
            }
        }
    }

    [Test]
    public async Task Wordmark_VariantEnvResolvesWithFlatDefault()
    {
        int wordmarkWidth = HarborWordmark.Width;
        int wordmarkHeight = HarborWordmark.Height;
        await Assert.That(wordmarkWidth).IsEqualTo(42);
        await Assert.That(wordmarkHeight).IsEqualTo(4);
        await Assert.That(HarborWordmark.ResolveVariant(null)).IsEqualTo(HarborLogoVariant.Flat);
        await Assert.That(HarborWordmark.ResolveVariant("")).IsEqualTo(HarborLogoVariant.Flat);
        await Assert.That(HarborWordmark.ResolveVariant("0")).IsEqualTo(HarborLogoVariant.Flat);
        await Assert.That(HarborWordmark.ResolveVariant(" 1 ")).IsEqualTo(HarborLogoVariant.Extruded);
        await Assert.That(HarborWordmark.ResolveVariant("2")).IsEqualTo(HarborLogoVariant.Chunky);
        await Assert.That(HarborWordmark.ResolveVariant("3")).IsEqualTo(HarborLogoVariant.Beacon);
        await Assert.That(HarborWordmark.ResolveVariant("4")).IsEqualTo(HarborLogoVariant.Flat);
        await Assert.That(HarborWordmark.ResolveVariant("bogus")).IsEqualTo(HarborLogoVariant.Flat);
    }

    [Test]
    public async Task PixelWordmark_UsesProjectedThemeTokens()
    {
        TerminalColorPalette.Apply(HarborTheme.HarborLight);
        var composer = new ComposerController();
        var card = new WelcomeInputCard();
        var buffer = TestRender.Buffer(150, 40);
        buffer.FillAll(Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg)));
        card.Paint(buffer, new Rect(0, 0, 150, 40), composer, WelcomeInputProjection.Default);

        Rect logo = card.LastLogoPaint;
        bool sawAccent = false;
        bool sawWarning = false;
        bool sawText = false;
        bool sawMuted = false;
        for (int y = logo.Y; y < logo.Bottom; y++)
        {
            for (int x = logo.X; x < logo.Right; x++)
            {
                Cell cell = buffer.Get(x, y);
                if (cell.Rune == ' ')
                {
                    continue;
                }

                PackedColor fg = PackedColor.FromRaw(cell.Fg);
                PackedColor bg = PackedColor.FromRaw(cell.Bg);
                sawAccent |= fg == ChatPalette.Accent || bg == ChatPalette.Accent;
                sawWarning |= fg == ChatPalette.Warning || bg == ChatPalette.Warning;
                sawText |= fg == ChatPalette.Text || bg == ChatPalette.Text;
                sawMuted |= fg == ChatPalette.Muted || bg == ChatPalette.Muted;
            }
        }

        await Assert.That(sawAccent).IsTrue();
        await Assert.That(sawWarning).IsTrue();
        await Assert.That(sawText).IsTrue();
        await Assert.That(sawMuted).IsTrue();
    }

    [Test]
    public async Task PixelWordmark_Paint_IsAllocationFree()
    {
        foreach ((int w, int h) in new[] { (28, 3), (42, 4), (50, 4) })
        {
            var buffer = TestRender.Buffer(w, h);
            var logo = new Rect(0, 0, w, h);
            for (int i = 0; i < 8; i++)
            {
                HarborWordmark.Paint(buffer, logo);
            }

            GC.WaitForPendingFinalizers();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 40; i++)
            {
                HarborWordmark.Paint(buffer, logo);
            }

            long after = GC.GetAllocatedBytesForCurrentThread();
            await Assert.That(after - before).IsEqualTo(0);
        }
    }

    [Test]
    public async Task Paint_LivePromptCaretPlaceholderAndAccent()
    {
        var composer = new ComposerController();
        var card = new WelcomeInputCard();
        var buffer = TestRender.Buffer(120, 36);
        buffer.FillAll(Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg)));
        card.Paint(buffer, new Rect(0, 0, 120, 36), composer, WelcomeInputProjection.Default);
        await Assert.That(TestRender.Art(buffer)).Contains("Ask anything");

        composer.Buffer.InsertText("hello harbor");
        var typed = TestRender.Buffer(120, 36);
        typed.FillAll(Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg)));
        card.Paint(typed, new Rect(0, 0, 120, 36), composer, WelcomeInputProjection.Default);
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
        card.Paint(buffer, new Rect(0, 0, 120, 36), composer, WelcomeInputProjection.Default);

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
        var narrow = new WelcomeInputCard();
        var narrowInput = WelcomeInputProjection.Default with { ModelLine = "model: mock/test-model" };
        var narrowBuffer = TestRender.Buffer(60, 30);
        narrowBuffer.FillAll(Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg)));
        narrow.Paint(narrowBuffer, new Rect(0, 0, 60, 30), composer, narrowInput);
        await Assert.That(TestRender.Art(narrowBuffer)).Contains("model: mock/test-model");

        var wide = new WelcomeInputCard();
        var wideInput = WelcomeInputProjection.Default with { ModelLine = "model: kilocode/tencent/hy3:free" };
        var wideBuffer = TestRender.Buffer(150, 40);
        wideBuffer.FillAll(Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg)));
        wide.Paint(wideBuffer, new Rect(0, 0, 150, 40), composer, wideInput);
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
