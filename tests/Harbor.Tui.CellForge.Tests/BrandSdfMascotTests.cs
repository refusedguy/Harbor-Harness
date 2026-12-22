using System;
using System.Text;
using Harbor.Tui.CellForge.Brand;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Brand mascot engine contract tests: fixed 8-cell footers, adaptive color
/// fallbacks, deterministic frame output, paused/reduced-motion behavior,
/// micro-physics easter eggs, baked frame tables/player and Kitty guard.
/// </summary>
public sealed class BrandSdfMascotTests
{
    [Test]
    public async Task FooterGlyphs_AreExactPlanGlyphs_PaddedToEightCells()
    {
        await Assert.That(MascotCandidates.FooterGlyph(MascotCandidateId.HarborSeal, MascotVisualState.Idle).TrimEnd())
            .IsEqualTo("( •ᴥ• )");
        await Assert.That(MascotCandidates.FooterGlyph(MascotCandidateId.HarborSeal, MascotVisualState.Approval).TrimEnd())
            .IsEqualTo("( ■ᴥ■ )");
        await Assert.That(MascotCandidates.FooterGlyph(MascotCandidateId.HarborSeal, MascotVisualState.Sleep).TrimEnd())
            .IsEqualTo("( -ᴥ- )z");
        await Assert.That(MascotCandidates.FooterGlyph(MascotCandidateId.Portopus, MascotVisualState.Idle).TrimEnd())
            .IsEqualTo("~[•_•]~");
        await Assert.That(MascotCandidates.FooterGlyph(MascotCandidateId.Portopus, MascotVisualState.Approval).TrimEnd())
            .IsEqualTo("~[◎_◎]~");
        await Assert.That(MascotCandidates.FooterGlyph(MascotCandidateId.BeaconBuoy, MascotVisualState.Idle).TrimEnd())
            .IsEqualTo("[(•_•)]");
        await Assert.That(MascotCandidates.FooterGlyph(MascotCandidateId.BeaconBuoy, MascotVisualState.Reconnecting).TrimEnd())
            .IsEqualTo("[!_!]");
        await Assert.That(MascotCandidates.ApprovalCaption(MascotCandidateId.HarborSeal))
            .IsEqualTo("SEAL OF APPROVAL");

        for (int candidate = 0; candidate < MascotCandidates.Count; candidate++)
        {
            for (int state = 0; state < MascotVisualStateInfo.Count; state++)
            {
                var c = (MascotCandidateId)candidate;
                var s = (MascotVisualState)state;
                string glyph = MascotCandidates.FooterGlyph(c, s);
                string ascii = MascotCandidates.FooterAsciiGlyph(c, s);
                await Assert.That(glyph.Length).IsEqualTo(MascotCandidates.FooterWidth);
                await Assert.That(ascii.Length).IsEqualTo(MascotCandidates.FooterWidth);
                for (int i = 0; i < ascii.Length; i++)
                {
                    await Assert.That(ascii[i] < 0x80).IsTrue();
                }
            }
        }

        char[] buffer = new char[MascotCandidates.FooterWidth];
        int written = MascotCandidates.WriteFooter(
            buffer,
            MascotCandidateId.HarborSeal,
            MascotVisualState.Idle);
        await Assert.That(written).IsEqualTo(MascotCandidates.FooterWidth);
        await Assert.That(new string(buffer)).IsEqualTo(MascotCandidates.FooterGlyph(MascotCandidateId.HarborSeal, MascotVisualState.Idle));
    }

    [Test]
    public async Task ColorModeDetector_AdaptsFromEnvironmentAndReducedMotion()
    {
        await Assert.That(MascotEnvironment.DetectColorMode(Lookup(("COLORTERM", "truecolor"), ("TERM", "xterm-256color"))))
            .IsEqualTo(MascotColorMode.TrueColor);
        await Assert.That(MascotEnvironment.DetectColorMode(Lookup(("COLORTERM", "24bit"), ("TERM", "xterm-256color"))))
            .IsEqualTo(MascotColorMode.TrueColor);
        await Assert.That(MascotEnvironment.DetectColorMode(Lookup(("TERM", "xterm-256color"))))
            .IsEqualTo(MascotColorMode.Ansi256);
        await Assert.That(MascotEnvironment.DetectColorMode(Lookup(("TERM", "xterm"))))
            .IsEqualTo(MascotColorMode.Ansi16);
        await Assert.That(MascotEnvironment.DetectColorMode(Lookup(("NO_COLOR", "1"), ("COLORTERM", "truecolor"))))
            .IsEqualTo(MascotColorMode.Ascii);
        await Assert.That(MascotEnvironment.DetectColorMode(Lookup(("TERM", "dumb"))))
            .IsEqualTo(MascotColorMode.Ascii);
        await Assert.That(MascotEnvironment.DetectColorMode(Lookup(("HARBOR_MASCOT_ASCII", "1"), ("COLORTERM", "truecolor"))))
            .IsEqualTo(MascotColorMode.Ascii);

        await Assert.That(MascotEnvironment.ResolveReducedMotion(Lookup((MascotEnvironment.ReducedMotionVariable, "1")))).IsTrue();
        await Assert.That(MascotEnvironment.ResolveReducedMotion(Lookup((MascotEnvironment.ReducedMotionVariable, " true ")))).IsTrue();
        await Assert.That(MascotEnvironment.ResolveReducedMotion(Lookup((MascotEnvironment.ReducedMotionVariable, "0")))).IsFalse();
        await Assert.That(MascotEnvironment.ResolveReducedMotion(Lookup((MascotEnvironment.ReducedMotionVariable, "off")))).IsFalse();
        await Assert.That(MascotEnvironment.ResolveReducedMotion(Lookup())).IsFalse();

        MascotEngine fromEnvironment = MascotEngine.CreateFromEnvironment(
            lookup: Lookup(
                (MascotEnvironment.ReducedMotionVariable, "1"),
                ("COLORTERM", "truecolor")));
        await Assert.That(fromEnvironment.ReducedMotion).IsTrue();
        await Assert.That(fromEnvironment.ColorMode).IsEqualTo(MascotColorMode.TrueColor);
    }

    [Test]
    public async Task RimColors_FollowStateAndCacheThreshold()
    {
        await Assert.That(MascotPalette.RimColor(MascotVisualState.Thinking)).IsEqualTo(MascotPalette.Cyan);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.Working)).IsEqualTo(MascotPalette.Cyan);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.Approval)).IsEqualTo(MascotPalette.Amber);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.Success)).IsEqualTo(MascotPalette.Emerald);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.Idle, 0.90f)).IsEqualTo(MascotPalette.Emerald);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.Idle, 0.80f)).IsNotEqualTo(MascotPalette.Emerald);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.Reconnecting)).IsEqualTo(MascotPalette.Red);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.Error)).IsEqualTo(MascotPalette.Red);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.Sleep)).IsEqualTo(MascotPalette.Muted);
    }

    [Test]
    public async Task Engine_RendersHalfBlockTrueColorForAllThreeCandidates()
    {
        ulong sealHash = 0;
        for (int candidate = 0; candidate < MascotCandidates.Count; candidate++)
        {
            var engine = new MascotEngine((MascotCandidateId)candidate, 28, 9, MascotColorMode.TrueColor);
            bool changed = engine.Tick(1_000, true);
            await Assert.That(changed).IsTrue();
            await Assert.That(engine.HasFrame).IsTrue();
            await Assert.That(engine.Cols).IsEqualTo(28);
            await Assert.That(engine.Rows).IsEqualTo(9);
            await Assert.That(engine.Cells.Length).IsEqualTo(28 * 9);

            bool anyRgb = false;
            int rune0 = engine.Cells[0].Rune;
            for (int i = 0; i < engine.Cells.Length; i++)
            {
                MascotCell cell = engine.Cells[i];
                await Assert.That(
                    cell.Rune == MascotCell.UpperHalfBlock
                    || cell.Rune == MascotCell.LowerHalfBlock
                    || cell.Rune == MascotCell.FullBlock).IsTrue();
                anyRgb |= cell.Fg.IsRgb || cell.Bg.IsRgb;
            }

            await Assert.That(anyRgb).IsTrue();
            await Assert.That(rune0 == MascotCell.UpperHalfBlock
                || rune0 == MascotCell.LowerHalfBlock
                || rune0 == MascotCell.FullBlock).IsTrue();
            if (candidate == 0)
            {
                sealHash = engine.FrameHash;
            }
            else
            {
                await Assert.That(engine.FrameHash != sealHash).IsTrue();
            }

            int footerWritten = WriteFooterIntoBuffer(engine);
            await Assert.That(footerWritten).IsEqualTo(MascotCandidates.FooterWidth);
        }
    }

    [Test]
    public async Task ColorFallbacks_EmitIndexed256And16AndAsciiOnly()
    {
        var ansi256 = new MascotEngine(MascotCandidateId.HarborSeal, 28, 9, MascotColorMode.Ansi256);
        await Assert.That(ansi256.Tick(0, true)).IsTrue();
        bool anyIndexed256 = false;
        for (int i = 0; i < ansi256.Cells.Length; i++)
        {
            MascotCell cell = ansi256.Cells[i];
            await Assert.That(cell.Fg.IsRgb || cell.Bg.IsRgb).IsFalse();
            if (!cell.Fg.IsDefault)
            {
                anyIndexed256 = true;
                await Assert.That(cell.Fg.Index <= 255).IsTrue();
            }
        }

        await Assert.That(anyIndexed256).IsTrue();

        var ansi16 = new MascotEngine(MascotCandidateId.HarborSeal, 28, 9, MascotColorMode.Ansi16);
        await Assert.That(ansi16.Tick(0, true)).IsTrue();
        bool anyIndexed16 = false;
        for (int i = 0; i < ansi16.Cells.Length; i++)
        {
            MascotCell cell = ansi16.Cells[i];
            await Assert.That(cell.Fg.IsRgb || cell.Bg.IsRgb).IsFalse();
            if (!cell.Fg.IsDefault)
            {
                anyIndexed16 = true;
                await Assert.That(cell.Fg.Index <= 15).IsTrue();
            }

            if (!cell.Bg.IsDefault)
            {
                await Assert.That(cell.Bg.Index <= 15).IsTrue();
            }
        }

        await Assert.That(anyIndexed16).IsTrue();

        var ascii = new MascotEngine(MascotCandidateId.HarborSeal, 28, 9, MascotColorMode.Ascii);
        await Assert.That(ascii.Tick(0, true)).IsTrue();
        bool anyNonSpace = false;
        for (int i = 0; i < ascii.Cells.Length; i++)
        {
            MascotCell cell = ascii.Cells[i];
            await Assert.That(cell.Rune >= 0x20 && cell.Rune < 0x7F).IsTrue();
            await Assert.That(cell.Fg.IsDefault).IsTrue();
            await Assert.That(cell.Bg.IsDefault).IsTrue();
            anyNonSpace |= cell.Rune != MascotCell.Space;
        }

        await Assert.That(anyNonSpace).IsTrue();
        await Assert.That(ascii.FooterGlyph()).Contains("o.o");
        for (int i = 0; i < ascii.FooterGlyph().Length; i++)
        {
            await Assert.That(ascii.FooterGlyph()[i] < 0x80).IsTrue();
        }
    }

    [Test]
    public async Task ReducedMotion_RendersStaticFrameAndNeverTicks()
    {
        var engine = new MascotEngine(MascotCandidateId.HarborSeal, 28, 9, MascotColorMode.TrueColor, reducedMotion: true);
        await Assert.That(engine.ReducedMotion).IsTrue();
        await Assert.That(engine.Tick(0, true)).IsTrue();
        MascotCell[] snapshot = Capture(engine);
        ulong hash = engine.FrameHash;
        await Assert.That(engine.Tick(85, true)).IsFalse();
        await Assert.That(engine.Tick(5_000, true)).IsFalse();
        await Assert.That(engine.FrameHash).IsEqualTo(hash);
        await Assert.That(AreEqual(engine.Cells, snapshot)).IsTrue();

        var second = new MascotEngine(MascotCandidateId.HarborSeal, 28, 9, MascotColorMode.TrueColor, reducedMotion: true);
        await Assert.That(second.Tick(9_999, true)).IsTrue();
        await Assert.That(AreEqual(second.Cells, snapshot)).IsTrue();
        await Assert.That(second.FrameHash).IsEqualTo(hash);
    }

    [Test]
    public async Task TickCadence_IsTenToTwelveFps_AndPausesOffFocusAndSleep()
    {
        long interval = MascotEngine.TickIntervalMs;
        await Assert.That(interval >= 80 && interval <= 100).IsTrue();
        var engine = new MascotEngine(MascotCandidateId.HarborSeal, 28, 9, MascotColorMode.TrueColor);
        await Assert.That(engine.Tick(0, true)).IsTrue();
        await Assert.That(engine.Tick(40, true)).IsFalse();
        await Assert.That(engine.Tick(84, true)).IsFalse();
        await Assert.That(engine.Tick(85, true)).IsTrue();
        await Assert.That(engine.Tick(100, true)).IsFalse();
        await Assert.That(engine.Tick(170, true)).IsTrue();

        MascotCell[] before = Capture(engine);
        ulong hash = engine.FrameHash;
        await Assert.That(engine.Tick(255, false)).IsFalse();
        await Assert.That(engine.Tick(400, false)).IsFalse();
        await Assert.That(engine.FrameHash).IsEqualTo(hash);
        await Assert.That(AreEqual(engine.Cells, before)).IsTrue();

        await Assert.That(engine.Tick(485, true)).IsTrue();
        engine.State = MascotVisualState.Sleep;
        await Assert.That(engine.Tick(570, true)).IsTrue();
        MascotCell[] sleeping = Capture(engine);
        ulong sleepHash = engine.FrameHash;
        await Assert.That(engine.Tick(655, true)).IsFalse();
        await Assert.That(engine.Tick(2_000, true)).IsFalse();
        await Assert.That(engine.FrameHash).IsEqualTo(sleepHash);
        await Assert.That(AreEqual(engine.Cells, sleeping)).IsTrue();
        await Assert.That(engine.Paused).IsTrue();
    }

    [Test]
    public async Task WaterRows_AnimateWhileStateFrameIsCachedUntilDirty()
    {
        var engine = new MascotEngine(MascotCandidateId.HarborSeal, 28, 9, MascotColorMode.TrueColor);
        await Assert.That(engine.Tick(0, true)).IsTrue();
        ulong hash0 = engine.FrameHash;
        await Assert.That(engine.Tick(0, true)).IsFalse();
        await Assert.That(engine.FrameHash).IsEqualTo(hash0);
        await Assert.That(engine.Tick(85, true)).IsTrue();
        await Assert.That(engine.FrameHash != hash0).IsTrue();

        int waterStart = (engine.Rows - 2) * engine.Cols;
        var engine2 = new MascotEngine(MascotCandidateId.HarborSeal, 28, 9, MascotColorMode.TrueColor);
        _ = engine2.Tick(0, true);
        MascotCell[] water0 = CaptureRegion(engine2, waterStart, 2 * engine2.Cols);
        _ = engine2.Tick(85, true);
        MascotCell[] water1 = CaptureRegion(engine2, waterStart, 2 * engine2.Cols);
        await Assert.That(AreEqual(water0, water1)).IsFalse();
    }

    [Test]
    public async Task ClickBoop_SpringsAndSpawnsParticles_AndDecays()
    {
        var engine = new MascotEngine(MascotCandidateId.HarborSeal, 28, 9, MascotColorMode.TrueColor);
        await Assert.That(engine.Tick(0, true)).IsTrue();
        await Assert.That(engine.HandleClick(-1f, 4f, 0)).IsFalse();
        await Assert.That(engine.HandleClick(27f, 8f, 0)).IsFalse();
        await Assert.That(engine.HandleClick(14f, 4f, 0)).IsTrue();
        await Assert.That(engine.ParticleCount > 0).IsTrue();
        await Assert.That(engine.Tick(0, true)).IsTrue();
        await Assert.That(engine.Tick(85, true)).IsTrue();
        await Assert.That(MathF.Abs(engine.Squash) > 0.01f).IsTrue();

        long now = 85;
        for (int i = 0; i < 60; i++)
        {
            now += MascotEngine.TickIntervalMs;
            engine.Tick(now, true);
        }

        await Assert.That(MathF.Abs(engine.Squash) < 0.05f).IsTrue();
    }

    [Test]
    public async Task FiveFastClicksAndBoopCommand_TriggerDealWithItForThreeSeconds()
    {
        var engine = new MascotEngine(MascotCandidateId.HarborSeal, 28, 9, MascotColorMode.TrueColor);
        await Assert.That(engine.Tick(0, true)).IsTrue();
        for (int i = 0; i < 5; i++)
        {
            await Assert.That(engine.HandleClick(14f, 4f, i * 100L)).IsTrue();
        }

        await Assert.That(engine.IsDealWithItActive(400)).IsTrue();
        await Assert.That(engine.IsDealWithItActive(3_399)).IsTrue();
        await Assert.That(engine.IsDealWithItActive(3_400)).IsFalse();
        await Assert.That(engine.Tick(400, true)).IsTrue();
        await Assert.That(engine.Tick(600, true)).IsTrue();
        await Assert.That(engine.Tick(3_400, true)).IsTrue();
        await Assert.That(engine.IsDealWithItActive(3_400)).IsFalse();

        engine.BoopCommand(5_000);
        await Assert.That(engine.IsDealWithItActive(5_000)).IsTrue();
        _ = engine.Tick(5_000, true);
        await Assert.That(engine.IsDealWithItActive(7_999)).IsTrue();
        await Assert.That(engine.IsDealWithItActive(8_000)).IsFalse();

        var slow = new MascotEngine(MascotCandidateId.HarborSeal, 28, 9, MascotColorMode.TrueColor);
        _ = slow.Tick(0, true);
        for (int i = 0; i < 5; i++)
        {
            await Assert.That(slow.HandleClick(14f, 4f, i * 500L)).IsTrue();
        }

        await Assert.That(slow.IsDealWithItActive(2_000)).IsFalse();
    }

    [Test]
    public async Task PointerLookSubagentsAndTools_ChangeRenderedFrame()
    {
        var engine = new MascotEngine(MascotCandidateId.HarborSeal, 28, 9, MascotColorMode.TrueColor);
        await Assert.That(engine.Tick(0, true)).IsTrue();
        bool changed = engine.Tick(0, true);
        await Assert.That(changed).IsFalse();
        engine.SetPointerLook(-1f, 0f);
        await Assert.That(engine.LookX).IsEqualTo(-1f);
        await Assert.That(engine.Tick(0, true)).IsTrue();
        ulong leftHash = engine.FrameHash;
        engine.SetPointerLook(1f, 0.5f);
        await Assert.That(engine.Tick(0, true)).IsTrue();
        await Assert.That(engine.FrameHash != leftHash).IsTrue();

        engine.SetActiveSubagents(2);
        await Assert.That(engine.Tick(0, true)).IsTrue();
        await Assert.That(engine.OrbiterCount).IsEqualTo(2);
        await Assert.That(engine.ParticleCount >= 2).IsTrue();
        engine.SetActiveSubagents(0);
        await Assert.That(engine.Tick(0, true)).IsTrue();
        await Assert.That(engine.OrbiterCount).IsEqualTo(0);

        engine.SetActiveTools(3);
        await Assert.That(engine.ActiveTools).IsEqualTo(3);
        engine.SetActiveTools(99);
        await Assert.That(engine.ActiveTools).IsEqualTo(6);
        engine.SetCacheHitRatio(0.92f);
        await Assert.That(engine.CacheHitRatio).IsEqualTo(0.92f);
    }

    [Test]
    public async Task ApprovalAndErrorStates_ProduceDistinctSealFramesAndDive()
    {
        var idle = new MascotEngine(MascotCandidateId.HarborSeal, 28, 9, MascotColorMode.TrueColor);
        _ = idle.Tick(0, true);
        ulong idleHash = idle.FrameHash;
        var approval = new MascotEngine(MascotCandidateId.HarborSeal, 28, 9, MascotColorMode.TrueColor);
        approval.State = MascotVisualState.Approval;
        _ = approval.Tick(0, true);
        await Assert.That(approval.FrameHash != idleHash).IsTrue();
        var error = new MascotEngine(MascotCandidateId.HarborSeal, 28, 9, MascotColorMode.TrueColor);
        error.State = MascotVisualState.Error;
        _ = error.Tick(0, true);
        await Assert.That(error.FrameHash != idleHash).IsTrue();
        await Assert.That(error.FrameHash != approval.FrameHash).IsTrue();
        _ = error.Tick(85, true);
        _ = error.Tick(170, true);
        await Assert.That(error.Tick(255, true)).IsTrue();
        await Assert.That(error.ParticleCount > 0).IsTrue();
    }

    [Test]
    public async Task Resize_ClampsAndReusesFixedBuffers()
    {
        var engine = new MascotEngine(MascotCandidateId.HarborSeal, 28, 9, MascotColorMode.TrueColor);
        _ = engine.Tick(0, true);
        engine.Resize(20, 8);
        await Assert.That(engine.Cols).IsEqualTo(20);
        await Assert.That(engine.Rows).IsEqualTo(8);
        await Assert.That(engine.Tick(0, true)).IsTrue();
        await Assert.That(engine.Cells.Length).IsEqualTo(160);
        engine.Resize(1_000, 1_000);
        await Assert.That(engine.Cols).IsEqualTo(48);
        await Assert.That(engine.Rows).IsEqualTo(24);
        await Assert.That(engine.Cells.Length).IsEqualTo(48 * 24);
    }

    [Test]
    public async Task BakedFrameTable_IsImmutableAndPlayerUsesPerMoodFps()
    {
        MascotCell[] source =
        [
            new MascotCell('A', MascotColor.Rgb(1, 2, 3)),
            new MascotCell('B', MascotColor.Rgb(4, 5, 6)),
        ];
        BakedFrameTable idleTable = BakedFrameTable.Create(1, 1, 10, BakedGlyphStyle.Ascii, source);
        source[0] = new MascotCell('Z');
        await Assert.That(idleTable.FrameCount).IsEqualTo(2);
        await Assert.That(idleTable.Frame(0)[0].Rune).IsEqualTo((int)'A');
        await Assert.That(idleTable.Frame(1)[0].Rune).IsEqualTo((int)'B');
        await Assert.That(idleTable.Frame(2).IsEmpty).IsTrue();

        MascotCell[] thinkingSource =
        [
            new MascotCell('C'),
            new MascotCell('D'),
        ];
        BakedFrameTable thinkingTable = BakedFrameTable.Create(1, 1, 4, BakedGlyphStyle.HalfBlock, thinkingSource);
        var player = new BakedFramePlayer();
        player.Register(MascotVisualState.Idle, idleTable);
        player.Register(MascotVisualState.Thinking, thinkingTable);
        await Assert.That(player.Advance(0, MascotVisualState.Idle)).IsTrue();
        await Assert.That(player.CurrentFrameIndex).IsEqualTo(0);
        await Assert.That(player.Style).IsEqualTo(BakedGlyphStyle.Ascii);
        await Assert.That(player.Advance(99, MascotVisualState.Idle)).IsFalse();
        await Assert.That(player.Advance(100, MascotVisualState.Idle)).IsTrue();
        await Assert.That(player.CurrentFrame[0].Rune).IsEqualTo((int)'B');
        await Assert.That(player.Advance(200, MascotVisualState.Idle)).IsTrue();
        await Assert.That(player.CurrentFrame[0].Rune).IsEqualTo((int)'A');
        await Assert.That(player.Advance(200, MascotVisualState.Thinking)).IsTrue();
        await Assert.That(player.Fps).IsEqualTo(4);
        await Assert.That(player.CurrentFrame[0].Rune).IsEqualTo((int)'C');
        await Assert.That(player.Advance(450, MascotVisualState.Thinking)).IsTrue();
        await Assert.That(player.CurrentFrame[0].Rune).IsEqualTo((int)'D');
        await Assert.That(player.Advance(700, MascotVisualState.Thinking)).IsTrue();
        await Assert.That(player.CurrentFrame[0].Rune).IsEqualTo((int)'C');

        MascotCell[] copy = new MascotCell[1];
        await Assert.That(player.CopyCurrentFrame(copy)).IsTrue();
        await Assert.That(copy[0].Rune).IsEqualTo((int)'C');
        await Assert.That(player.Advance(800, MascotVisualState.Working)).IsTrue();
        await Assert.That(player.CurrentFrame.IsEmpty).IsTrue();

        bool threw = false;
        try
        {
            _ = BakedFrameTable.Create(0, 1, 10, BakedGlyphStyle.Ascii, source);
        }
        catch (ArgumentOutOfRangeException)
        {
            threw = true;
        }

        await Assert.That(threw).IsTrue();
        threw = false;
        try
        {
            _ = BakedFrameTable.Create(2, 2, 10, BakedGlyphStyle.Ascii, source);
        }
        catch (ArgumentException)
        {
            threw = true;
        }

        await Assert.That(threw).IsTrue();
    }

    [Test]
    public async Task KittyGuard_RejectsTmuxSshAndWritesDeleteSequence()
    {
        await Assert.That(KittyGraphicsAdapter.ShouldFallback(false, "xterm-kitty", null, null)).IsTrue();
        await Assert.That(KittyGraphicsAdapter.ShouldFallback(true, "xterm-kitty", null, null)).IsFalse();
        await Assert.That(KittyGraphicsAdapter.ShouldFallback(true, "xterm-kitty", "tmux", null)).IsTrue();
        await Assert.That(KittyGraphicsAdapter.ShouldFallback(true, "xterm-kitty", null, "ssh")).IsTrue();
        await Assert.That(KittyGraphicsAdapter.ShouldFallback(true, "dumb", null, null)).IsTrue();
        await Assert.That(KittyGraphicsAdapter.ShouldFallback(true, "tmux-256color", null, null)).IsTrue();

        byte[] buffer = new byte[KittyGraphicsAdapter.MaxDeleteSequenceBytes];
        int written = KittyGraphicsAdapter.WriteDelete(buffer, 42);
        string sequence = Encoding.ASCII.GetString(buffer, 0, written);
        await Assert.That(sequence).IsEqualTo("\u001b_Ga=d,d=I,i=42\u001b\\");
        await Assert.That(KittyGraphicsAdapter.WriteDelete(buffer, 0)).IsEqualTo(0);
        byte[] small = new byte[4];
        await Assert.That(KittyGraphicsAdapter.WriteDelete(small, 42)).IsEqualTo(0);
    }

    private static Func<string, string?> Lookup(params (string Key, string Value)[] entries) =>
        key =>
        {
            for (int i = 0; i < entries.Length; i++)
            {
                if (string.Equals(entries[i].Key, key, StringComparison.Ordinal))
                {
                    return entries[i].Value;
                }
            }

            return null;
        };

    private static MascotCell[] Capture(MascotEngine engine)
    {
        var copy = new MascotCell[engine.Cells.Length];
        engine.Cells.CopyTo(copy);
        return copy;
    }

    private static int WriteFooterIntoBuffer(MascotEngine engine)
    {
        char[] buffer = new char[MascotCandidates.FooterWidth];
        return engine.WriteFooter(buffer);
    }

    private static MascotCell[] CaptureRegion(MascotEngine engine, int start, int length)
    {
        var copy = new MascotCell[length];
        for (int i = 0; i < length; i++)
        {
            copy[i] = engine.Cells[start + i];
        }

        return copy;
    }

    private static bool AreEqual(ReadOnlySpan<MascotCell> left, ReadOnlySpan<MascotCell> right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        for (int i = 0; i < left.Length; i++)
        {
            if (left[i] != right[i])
            {
                return false;
            }
        }

        return true;
    }
}
