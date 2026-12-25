using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Harbor.Tui.CellForge.Brand;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Brand mascot engine contract tests: fixed 8-cell footers, adaptive color
/// fallbacks, deterministic frame output, paused/reduced-motion behavior,
/// micro-physics easter eggs, baked frame tables/player, custom SDF model,
/// hi-res PNG/Kitty encoding and the Kitty environment guard.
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
        await Assert.That(MascotCandidates.FooterGlyph(MascotCandidateId.BosunCat, MascotVisualState.Approval).TrimEnd())
            .IsEqualTo("( ★ᴥ★ )");
        await Assert.That(MascotCandidates.FooterGlyph(MascotCandidateId.BosunCat, MascotVisualState.Sleep).TrimEnd())
            .IsEqualTo("( -ᴥ- )z");
        await Assert.That(MascotCandidates.FooterGlyph(MascotCandidateId.HermitShell, MascotVisualState.Idle).TrimEnd())
            .IsEqualTo(">[_•_]>");
        await Assert.That(MascotCandidates.FooterGlyph(MascotCandidateId.HermitShell, MascotVisualState.Approval).TrimEnd())
            .IsEqualTo(">[>_<]>");
        await Assert.That(MascotCandidates.ApprovalCaption(MascotCandidateId.HarborSeal))
            .IsEqualTo("SEAL OF APPROVAL");
        await Assert.That(MascotCandidates.Name(MascotCandidateId.BosunCat)).IsEqualTo("Bosun-Cat");
        await Assert.That(MascotCandidates.Name(MascotCandidateId.HermitShell)).IsEqualTo("Hermit-Shell");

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
    public async Task CandidateContract_DefaultsToPortopus_AndAcceptsAliases()
    {
        int candidateCount = MascotCandidates.Count;
        int portopusId = (int)MascotCandidateId.Portopus;
        int beaconId = (int)MascotCandidateId.BeaconBuoy;
        int bosunId = (int)MascotCandidateId.BosunCat;
        int hermitId = (int)MascotCandidateId.HermitShell;
        int sealId = (int)MascotCandidateId.HarborSeal;
        await Assert.That(candidateCount).IsEqualTo(5);
        await Assert.That(portopusId).IsEqualTo(0);
        await Assert.That(beaconId).IsEqualTo(1);
        await Assert.That(bosunId).IsEqualTo(2);
        await Assert.That(hermitId).IsEqualTo(3);
        await Assert.That(sealId).IsEqualTo(4);

        await Assert.That(MascotEnvironment.ResolveCandidate(_ => null)).IsEqualTo(MascotCandidateId.Portopus);
        await Assert.That(MascotEnvironment.ResolveCandidate(k => k == MascotEnvironment.CandidateVariable ? "unknown" : null))
            .IsEqualTo(MascotCandidateId.Portopus);
        await Assert.That(MascotCandidates.Parse(null)).IsEqualTo(MascotCandidateId.Portopus);
        await Assert.That(MascotCandidates.Parse("bogus")).IsEqualTo(MascotCandidateId.Portopus);
        await Assert.That(MascotCandidates.TryParse("nope", out MascotCandidateId unknown)).IsFalse();
        await Assert.That(unknown).IsEqualTo(MascotCandidateId.Portopus);
        await Assert.That(MascotCandidates.TryParse("", out MascotCandidateId empty)).IsFalse();
        await Assert.That(empty).IsEqualTo(MascotCandidateId.Portopus);

        (string Raw, MascotCandidateId Expected)[] aliases =
        [
            ("portopus", MascotCandidateId.Portopus),
            ("octopus", MascotCandidateId.Portopus),
            ("beacon", MascotCandidateId.BeaconBuoy),
            ("beacon-buoy", MascotCandidateId.BeaconBuoy),
            ("buoy", MascotCandidateId.BeaconBuoy),
            ("bosun-cat", MascotCandidateId.BosunCat),
            ("bosuncat", MascotCandidateId.BosunCat),
            ("cat", MascotCandidateId.BosunCat),
            ("hermit-shell", MascotCandidateId.HermitShell),
            ("hermitshell", MascotCandidateId.HermitShell),
            ("crab", MascotCandidateId.HermitShell),
            ("hermit", MascotCandidateId.HermitShell),
            ("seal", MascotCandidateId.HarborSeal),
            ("harbor-seal", MascotCandidateId.HarborSeal),
        ];
        foreach ((string raw, MascotCandidateId expected) in aliases)
        {
            await Assert.That(MascotCandidates.TryParse(raw, out MascotCandidateId parsed)).IsTrue();
            await Assert.That(parsed).IsEqualTo(expected);
            await Assert.That(MascotCandidates.Parse(" " + raw.ToUpperInvariant() + " ")).IsEqualTo(expected);
        }
    }

    [Test]
    public async Task VisualStateContract_HasTwentyOneStatesAndMetadata()
    {
        int stateCount = MascotVisualStateInfo.Count;
        int userTyping = (int)MascotVisualState.UserTyping;
        int streaming = (int)MascotVisualState.Streaming;
        int toolRead = (int)MascotVisualState.ToolRead;
        int toolEdit = (int)MascotVisualState.ToolEdit;
        int toolBash = (int)MascotVisualState.ToolBash;
        int cacheJackpot = (int)MascotVisualState.CacheJackpot;
        int highContext = (int)MascotVisualState.HighContext;
        int compacting = (int)MascotVisualState.Compacting;
        int restored = (int)MascotVisualState.Restored;
        int undo = (int)MascotVisualState.Undo;
        int abort = (int)MascotVisualState.Abort;
        await Assert.That(stateCount).IsEqualTo(21);
        await Assert.That(userTyping).IsEqualTo(10);
        await Assert.That(streaming).IsEqualTo(11);
        await Assert.That(toolRead).IsEqualTo(12);
        await Assert.That(toolEdit).IsEqualTo(13);
        await Assert.That(toolBash).IsEqualTo(14);
        await Assert.That(cacheJackpot).IsEqualTo(15);
        await Assert.That(highContext).IsEqualTo(16);
        await Assert.That(compacting).IsEqualTo(17);
        await Assert.That(restored).IsEqualTo(18);
        await Assert.That(undo).IsEqualTo(19);
        await Assert.That(abort).IsEqualTo(20);

        await Assert.That(MascotVisualStateInfo.IsStreaming(MascotVisualState.Streaming)).IsTrue();
        await Assert.That(MascotVisualStateInfo.IsStreaming(MascotVisualState.ToolRead)).IsTrue();
        await Assert.That(MascotVisualStateInfo.IsStreaming(MascotVisualState.ToolEdit)).IsTrue();
        await Assert.That(MascotVisualStateInfo.IsStreaming(MascotVisualState.ToolBash)).IsTrue();
        await Assert.That(MascotVisualStateInfo.IsStreaming(MascotVisualState.Sleep)).IsFalse();
        await Assert.That(MascotVisualStateInfo.IsAlert(MascotVisualState.Abort)).IsTrue();
        await Assert.That(MascotVisualStateInfo.IsAlert(MascotVisualState.HighContext)).IsFalse();
        await Assert.That(MascotVisualStateInfo.Index((MascotVisualState)200)).IsEqualTo(0);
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
        await Assert.That(fromEnvironment.Candidate).IsEqualTo(MascotCandidateId.Portopus);
    }

    [Test]
    public async Task RimColors_FollowStateAndCacheThreshold()
    {
        await Assert.That(MascotPalette.RimColor(MascotVisualState.Thinking)).IsEqualTo(MascotPalette.Cyan);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.Working)).IsEqualTo(MascotPalette.Cyan);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.Approval)).IsEqualTo(MascotPalette.Amber);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.Success)).IsEqualTo(MascotPalette.Emerald);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.Idle)).IsEqualTo(MascotPalette.IdleRim);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.Idle)).IsNotEqualTo(MascotPalette.White);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.Idle, 0.90f)).IsEqualTo(MascotPalette.Emerald);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.Idle, 0.80f)).IsNotEqualTo(MascotPalette.Emerald);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.Reconnecting)).IsEqualTo(MascotPalette.Red);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.Error)).IsEqualTo(MascotPalette.Red);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.Sleep)).IsEqualTo(MascotPalette.Muted);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.CacheJackpot)).IsEqualTo(MascotPalette.Emerald);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.HighContext)).IsEqualTo(MascotPalette.Red);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.Compacting)).IsEqualTo(MascotPalette.Amber);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.ToolEdit)).IsEqualTo(MascotPalette.Cyan);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.ToolBash)).IsEqualTo(MascotPalette.Amber);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.Undo)).IsEqualTo(MascotPalette.Red);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.Abort)).IsEqualTo(MascotPalette.Red);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.Restored)).IsEqualTo(MascotPalette.Emerald);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.UserTyping)).IsEqualTo(MascotPalette.Cyan);
        await Assert.That(MascotPalette.RimColor(MascotVisualState.Streaming)).IsEqualTo(MascotPalette.Cyan);
    }

    [Test]
    public async Task Engine_RendersHybridGlyphsForAllFiveCandidates()
    {
        var outerHashes = new HashSet<ulong>();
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
            bool anyNonBlank = false;
            for (int i = 0; i < engine.Cells.Length; i++)
            {
                MascotCell cell = engine.Cells[i];
                await Assert.That(IsHybridRune(cell.Rune)).IsTrue();
                anyRgb |= cell.Fg.IsRgb || cell.Bg.IsRgb;
                anyNonBlank |= cell.Rune != MascotCell.Space || !cell.Fg.IsDefault || !cell.Bg.IsDefault;
            }

            await Assert.That(anyRgb).IsTrue();
            await Assert.That(anyNonBlank).IsTrue();
            await Assert.That(outerHashes.Add(engine.FrameHash)).IsTrue();

            int footerWritten = WriteFooterIntoBuffer(engine);
            await Assert.That(footerWritten).IsEqualTo(MascotCandidates.FooterWidth);
        }

        await Assert.That(outerHashes.Count).IsEqualTo(MascotCandidates.Count);
    }

    [Test]
    public async Task BackgroundIsTransparent_AndHybridEmitsQuadrantsAndBraille()
    {
        var engine = new MascotEngine(MascotCandidateId.Portopus, 28, 9, MascotColorMode.TrueColor);
        await Assert.That(engine.Tick(0, true)).IsTrue();
        MascotCell corner = engine.Cells[0];
        await Assert.That(corner.Rune).IsEqualTo(MascotCell.Space);
        await Assert.That(corner.Fg.IsDefault).IsTrue();
        await Assert.That(corner.Bg.IsDefault).IsTrue();

        bool anyQuadrant = false;
        bool anyBraille = false;
        int transparentCells = 0;
        for (int i = 0; i < engine.Cells.Length; i++)
        {
            MascotCell cell = engine.Cells[i];
            if (cell.Rune >= 0x2596 && cell.Rune <= 0x259F)
            {
                anyQuadrant = true;
            }

            if (cell.Rune >= 0x2800 && cell.Rune <= 0x28FF)
            {
                anyBraille = true;
                await Assert.That(cell.Bg.IsDefault).IsTrue();
            }

            if (cell.Rune == MascotCell.Space && cell.Fg.IsDefault && cell.Bg.IsDefault)
            {
                transparentCells++;
            }
        }

        await Assert.That(anyQuadrant).IsTrue();
        await Assert.That(anyBraille).IsTrue();
        await Assert.That(transparentCells).IsGreaterThan(0);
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
        await Assert.That(engine.IdleMicroScene).IsEqualTo(0);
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
    public async Task IdleMicroScenes_AreDeterministicAndChangeOnSchedule()
    {
        int microSceneCount = MascotEngine.IdleMicroSceneCount;
        await Assert.That(microSceneCount).IsEqualTo(4);
        await Assert.That(MascotEngine.ResolveIdleMicroScene(0f)).IsEqualTo(0);
        await Assert.That(MascotEngine.ResolveIdleMicroScene(17.9f)).IsEqualTo(0);
        await Assert.That(MascotEngine.ResolveIdleMicroScene(18.1f)).IsEqualTo(1);
        await Assert.That(MascotEngine.ResolveIdleMicroScene(40.1f)).IsEqualTo(2);
        await Assert.That(MascotEngine.ResolveIdleMicroScene(56.1f)).IsEqualTo(3);
        await Assert.That(MascotEngine.ResolveIdleMicroScene(80.1f)).IsEqualTo(0);

        var first = new MascotEngine(MascotCandidateId.Portopus, 28, 9, MascotColorMode.TrueColor);
        var second = new MascotEngine(MascotCandidateId.Portopus, 28, 9, MascotColorMode.TrueColor);
        await Assert.That(first.IdleMicroScene).IsEqualTo(0);
        _ = first.Tick(0, true);
        _ = second.Tick(0, true);
        await Assert.That(first.FrameHash).IsEqualTo(second.FrameHash);
        await Assert.That(AreEqual(first.Cells, second.Cells)).IsTrue();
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
    public async Task AllVisualStates_ProduceDistinctFramesForDefaultCandidate()
    {
        var hashes = new HashSet<ulong>();
        for (int state = 0; state < MascotVisualStateInfo.Count; state++)
        {
            var engine = new MascotEngine(MascotCandidateId.Portopus, 28, 9, MascotColorMode.TrueColor);
            engine.State = (MascotVisualState)state;
            _ = engine.Tick(0, true);
            await Assert.That(hashes.Add(engine.FrameHash))
                .IsTrue()
                .Because($"state {(MascotVisualState)state} collided with a previous state frame");
        }

        await Assert.That(hashes.Count).IsEqualTo(MascotVisualStateInfo.Count);
    }

    [Test]
    public async Task CustomModel_RendersThroughSameRaymarch_AndEmptyModelIsSafe()
    {
        var model = new MascotSdfModel
        {
            Water = true,
            Particles = false,
            Primitives =
            [
                new MascotSdfPrimitive
                {
                    Kind = MascotSdfPrimitiveKind.Sphere,
                    X = 0f,
                    Y = 0.02f,
                    Z = 0.10f,
                    R1 = 0.22f,
                    ColorR = 0.95f,
                    ColorG = 0.25f,
                    ColorB = 0.20f,
                    Gloss = 32f,
                },
            ],
        };
        var engine = new MascotEngine(MascotCandidateId.Portopus, 28, 9, MascotColorMode.TrueColor, reducedMotion: true);
        _ = engine.Tick(0, true);
        ulong baseline = engine.FrameHash;
        engine.SetCustomModel(model);
        await Assert.That(engine.CustomModel).IsEqualTo(model);
        await Assert.That(engine.Tick(0, true)).IsTrue();
        await Assert.That(engine.FrameHash != baseline).IsTrue();
        bool anyRgb = false;
        for (int i = 0; i < engine.Cells.Length; i++)
        {
            anyRgb |= engine.Cells[i].Fg.IsRgb;
        }

        await Assert.That(anyRgb).IsTrue();

        var empty = new MascotSdfModel
        {
            Water = false,
            Particles = false,
            Primitives = [],
        };
        engine.SetCustomModel(empty);
        await Assert.That(engine.Tick(0, true)).IsTrue();
        for (int i = 0; i < engine.Cells.Length; i++)
        {
            MascotCell cell = engine.Cells[i];
            await Assert.That(cell.Rune).IsEqualTo(MascotCell.Space);
            await Assert.That(cell.Fg.IsDefault).IsTrue();
            await Assert.That(cell.Bg.IsDefault).IsTrue();
        }

        var withParticles = new MascotEngine(MascotCandidateId.Portopus, 28, 9, MascotColorMode.TrueColor);
        withParticles.SetActiveSubagents(2);
        withParticles.SetCustomModel(new MascotSdfModel { Water = false, Particles = true, Primitives = [] });
        _ = withParticles.Tick(0, true);
        var withoutParticles = new MascotEngine(MascotCandidateId.Portopus, 28, 9, MascotColorMode.TrueColor);
        withoutParticles.SetActiveSubagents(2);
        withoutParticles.SetCustomModel(new MascotSdfModel { Water = false, Particles = false, Primitives = [] });
        _ = withoutParticles.Tick(0, true);
        await Assert.That(withParticles.FrameHash).IsNotEqualTo(withoutParticles.FrameHash);
    }

    [Test]
    public async Task HiResRenderer_ReturnsValidTransparentPngOnlyOnChange()
    {
        var engine = new MascotEngine(MascotCandidateId.Portopus, 28, 9, MascotColorMode.TrueColor);
        _ = engine.Tick(0, true);
        var renderer = new MascotHiResRenderer();
        await Assert.That(renderer.Width).IsEqualTo(MascotHiResRenderer.DefaultWidth);
        await Assert.That(renderer.Height).IsEqualTo(MascotHiResRenderer.DefaultHeight);
        byte[]? first = renderer.RenderPng(engine);
        await Assert.That(first).IsNotNull();
        byte[] png = first!;
        await Assert.That(png.Length > 32).IsTrue();
        byte[] signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        await Assert.That(png.AsSpan(0, 8).SequenceEqual(signature)).IsTrue();
        await Assert.That(png[12] == (byte)'I' && png[13] == (byte)'H' && png[14] == (byte)'D' && png[15] == (byte)'R').IsTrue();
        await Assert.That(BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4))).IsEqualTo(192);
        await Assert.That(BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4))).IsEqualTo(128);
        await Assert.That(png[24]).IsEqualTo((byte)8);
        await Assert.That(png[25]).IsEqualTo((byte)6);
        await Assert.That(png[^8] == (byte)'I' && png[^7] == (byte)'E' && png[^6] == (byte)'N' && png[^5] == (byte)'D').IsTrue();

        bool anyTransparent = false;
        bool anyOpaque = false;
        for (int i = 0; i < renderer.Pixels.Length; i++)
        {
            uint alpha = renderer.Pixels[i] >> 24;
            anyTransparent |= alpha == 0;
            anyOpaque |= alpha > 0;
        }

        await Assert.That(anyTransparent).IsTrue();
        await Assert.That(anyOpaque).IsTrue();
        await Assert.That(renderer.RenderPng(engine)).IsNull();

        engine.State = MascotVisualState.Success;
        byte[]? changed = renderer.RenderPng(engine);
        await Assert.That(changed).IsNotNull();
        renderer.Resize(96, 64);
        byte[]? resized = renderer.RenderPng(engine);
        await Assert.That(resized).IsNotNull();
        await Assert.That(BinaryPrimitives.ReadInt32BigEndian(resized!.AsSpan(16, 4))).IsEqualTo(96);
        await Assert.That(BinaryPrimitives.ReadInt32BigEndian(resized.AsSpan(20, 4))).IsEqualTo(64);

        var sceneRenderer = new MascotHiResRenderer(64, 64);
        var scene = new MascotHiResScene(
            MascotCandidateId.BeaconBuoy,
            MascotVisualState.CacheJackpot,
            Time: 1.5f,
            ReducedMotion: true);
        byte[]? scenePng = sceneRenderer.RenderPng(scene);
        await Assert.That(scenePng).IsNotNull();
        await Assert.That(sceneRenderer.RenderPng(scene)).IsNull();
        await Assert.That(sceneRenderer.Render(scene)).IsFalse();
        await Assert.That(sceneRenderer.EncodePng().Length > 32).IsTrue();
    }

    [Test]
    public async Task PngEncoder_EmitsRgbaColorType6_WithAlphaChannel()
    {
        uint[] pixels = new uint[] { 0x00FF0000u, 0x8000FF00u, 0x000000FFu, 0xFFFFFFFFu };
        byte[] png = MascotPngEncoder.EncodeArgb(pixels, 2, 2);
        await Assert.That(png.Length > 40).IsTrue();
        await Assert.That(png[25]).IsEqualTo((byte)6);
        await Assert.That(png[24]).IsEqualTo((byte)8);

        int offset = 8;
        int idatStart = -1;
        int idatLength = 0;
        while (offset + 12 <= png.Length)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset, 4));
            string type = Encoding.ASCII.GetString(png, offset + 4, 4);
            if (type == "IDAT")
            {
                idatStart = offset + 8;
                idatLength = length;
                break;
            }

            offset += 12 + length;
        }

        await Assert.That(idatStart >= 0).IsTrue();
        using var compressed = new MemoryStream(png, idatStart, idatLength, writable: false);
        using var zlib = new ZLibStream(compressed, CompressionMode.Decompress);
        using var raw = new MemoryStream();
        zlib.CopyTo(raw);
        byte[] decompressed = raw.ToArray();
        await Assert.That(decompressed.Length).IsEqualTo(2 * (1 + (2 * 4)));
        await Assert.That(decompressed[0]).IsEqualTo((byte)0);
        await Assert.That(decompressed[1]).IsEqualTo((byte)0xFF);
        await Assert.That(decompressed[2]).IsEqualTo((byte)0x00);
        await Assert.That(decompressed[3]).IsEqualTo((byte)0x00);
        await Assert.That(decompressed[4]).IsEqualTo((byte)0x00);
        await Assert.That(decompressed[5]).IsEqualTo((byte)0x00);
        await Assert.That(decompressed[6]).IsEqualTo((byte)0xFF);
        await Assert.That(decompressed[7]).IsEqualTo((byte)0x00);
        await Assert.That(decompressed[8]).IsEqualTo((byte)0x80);

        byte[] rgbaPng = MascotPngEncoder.EncodeRgba(new byte[] { 0xFF, 0x00, 0x00, 0x00 }, 1, 1);
        await Assert.That(rgbaPng.AsSpan(0, 8).SequenceEqual(MascotPngEncoder.Signature)).IsTrue();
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
        engine.Resize(128, 64);
        await Assert.That(engine.Cols).IsEqualTo(64);
        await Assert.That(engine.Rows).IsEqualTo(32);
        await Assert.That(engine.Cells.Length).IsEqualTo(64 * 32);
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
    public async Task KittyGuard_RejectsTmuxSshAndWritesRealPlacementSequences()
    {
        await Assert.That(KittyGraphicsAdapter.ShouldFallback(false, "xterm-kitty", null, null)).IsTrue();
        await Assert.That(KittyGraphicsAdapter.ShouldFallback(true, "xterm-kitty", null, null)).IsFalse();
        await Assert.That(KittyGraphicsAdapter.ShouldFallback(true, "xterm-kitty", "tmux", null)).IsTrue();
        await Assert.That(KittyGraphicsAdapter.ShouldFallback(true, "xterm-kitty", null, "ssh")).IsTrue();
        await Assert.That(KittyGraphicsAdapter.ShouldFallback(true, "dumb", null, null)).IsTrue();
        await Assert.That(KittyGraphicsAdapter.ShouldFallback(true, "tmux-256color", null, null)).IsTrue();

        await Assert.That(KittyGraphicsAdapter.ShouldFallback(Lookup(("TERM", "xterm-kitty")))).IsFalse();
        await Assert.That(KittyGraphicsAdapter.ShouldFallback(Lookup(("TERM", "xterm-ghostty")))).IsFalse();
        await Assert.That(KittyGraphicsAdapter.ShouldFallback(Lookup(("TERM_PROGRAM", "ghostty"), ("TERM", "xterm-256color")))).IsFalse();
        await Assert.That(KittyGraphicsAdapter.ShouldFallback(Lookup(("TERM", "xterm-kitty"), ("TMUX", "/tmp/tmux-1/default,1,0")))).IsTrue();
        await Assert.That(KittyGraphicsAdapter.ShouldFallback(Lookup(("TERM", "xterm-kitty"), ("SSH_CONNECTION", "1 2 3 4")))).IsTrue();
        await Assert.That(KittyGraphicsAdapter.ShouldFallback(Lookup(("TERM", "xterm-256color")))).IsTrue();
        await Assert.That(KittyGraphicsAdapter.IsKittyEnvironment(Lookup(("TERM", "xterm-kitty")))).IsTrue();

        byte[] buffer = new byte[KittyGraphicsAdapter.MaxDeleteSequenceBytes];
        int written = KittyGraphicsAdapter.WriteDelete(buffer, 42);
        string sequence = Encoding.ASCII.GetString(buffer, 0, written);
        await Assert.That(sequence).IsEqualTo("\u001b_Ga=d,d=I,i=42\u001b\\");
        await Assert.That(KittyGraphicsAdapter.WriteDelete(buffer, 0)).IsEqualTo(0);
        byte[] small = new byte[4];
        await Assert.That(KittyGraphicsAdapter.WriteDelete(small, 42)).IsEqualTo(0);
        await Assert.That(Encoding.ASCII.GetString(KittyGraphicsAdapter.DeleteSequence(42))).IsEqualTo(sequence);

        byte[] png = MascotPngEncoder.EncodeArgb(
            new uint[] { 0xFF112233u, 0x00000000u, 0xFF445566u, 0x80AABBCCu },
            2,
            2);
        byte[] placement = KittyGraphicsAdapter.PngPlacement(png, 4, 3, 42, 2);
        string apc = Encoding.ASCII.GetString(placement);
        await Assert.That(apc).Contains("\u001b_Gf=100,a=T,q=2,C=1,i=42,c=4,r=3,z=2,m=0;");
        await Assert.That(apc.EndsWith("\u001b\\", StringComparison.Ordinal)).IsTrue();
        byte[] at = KittyGraphicsAdapter.PngPlacementAt(png, 7, 5, 4, 3, 42, 2);
        await Assert.That(Encoding.ASCII.GetString(at)).StartsWith("\u001b[5;7H\u001b_G", StringComparison.Ordinal);

        byte[] largePng = new byte[4000];
        largePng[0] = 0x89;
        largePng[1] = (byte)'P';
        largePng[2] = (byte)'N';
        largePng[3] = (byte)'G';
        largePng[4] = 0x0D;
        largePng[5] = 0x0A;
        largePng[6] = 0x1A;
        largePng[7] = 0x0A;
        largePng[12] = (byte)'I';
        largePng[13] = (byte)'H';
        largePng[14] = (byte)'D';
        largePng[15] = (byte)'R';
        BinaryPrimitives.WriteInt32BigEndian(largePng.AsSpan(16, 4), 32);
        BinaryPrimitives.WriteInt32BigEndian(largePng.AsSpan(20, 4), 32);
        string chunked = Encoding.ASCII.GetString(KittyGraphicsAdapter.PngPlacement(largePng, 8, 4, 9));
        int chunks = 0;
        int index = 0;
        while ((index = chunked.IndexOf("\u001b_G", index, StringComparison.Ordinal)) >= 0)
        {
            chunks++;
            index += 3;
        }

        await Assert.That(chunks).IsEqualTo(2);
        int chunkLimit = KittyGraphicsAdapter.ChunkBase64Chars;
        await Assert.That(chunkLimit).IsEqualTo(4096);
        await Assert.That(chunked).Contains("i=9,c=8,r=4,z=0,m=1;");
        await Assert.That(chunked).Contains("i=9,c=8,r=4,z=0,m=0;");
        await Assert.That(KittyGraphicsAdapter.PngPlacement(new byte[] { 1, 2, 3 }, 4, 3, 1).Length).IsEqualTo(0);
    }

    private static bool IsHybridRune(int rune) =>
        rune == MascotCell.Space
        || rune == MascotCell.UpperHalfBlock
        || rune == MascotCell.LowerHalfBlock
        || rune == MascotCell.FullBlock
        || (rune >= 0x258C && rune <= 0x259F)
        || (rune >= 0x2800 && rune <= 0x28FF);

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
