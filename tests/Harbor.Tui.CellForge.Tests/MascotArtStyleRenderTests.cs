using System.Numerics;
using System.Text;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Mascot;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Brand v3 art-direction contract tests: style parsing, four-step cel vs
/// Bayer dithering, crisp outline, foil sweep, card tilt, micro-tags, honest
/// alpha edges, parent background preservation and custom SDF auto-framing.
/// </summary>
[NotInParallel]
public sealed class MascotArtStyleRenderTests
{
    [Test]
    public async Task ArtStyles_ParseResolveAndDefaultToHarborMix()
    {
        byte celOrdinal = (byte)MascotArtStyle.HarborCel;
        byte balatroOrdinal = (byte)MascotArtStyle.BalatroArcade;
        byte mixOrdinal = (byte)MascotArtStyle.HarborMix;
        MascotArtStyle defaultStyle = MascotArtStyles.Default;
        int styleCount = MascotArtStyles.Count;
        await Assert.That(celOrdinal).IsEqualTo((byte)0);
        await Assert.That(balatroOrdinal).IsEqualTo((byte)1);
        await Assert.That(mixOrdinal).IsEqualTo((byte)2);
        await Assert.That(defaultStyle).IsEqualTo(MascotArtStyle.HarborMix);
        await Assert.That(styleCount).IsEqualTo(3);

        await Assert.That(MascotArtStyles.TryParse("cel", out MascotArtStyle cel)).IsTrue();
        await Assert.That(cel).IsEqualTo(MascotArtStyle.HarborCel);
        await Assert.That(MascotArtStyles.TryParse(" BALATRO ", out MascotArtStyle balatro)).IsTrue();
        await Assert.That(balatro).IsEqualTo(MascotArtStyle.BalatroArcade);
        await Assert.That(MascotArtStyles.TryParse("mix", out MascotArtStyle mix)).IsTrue();
        await Assert.That(mix).IsEqualTo(MascotArtStyle.HarborMix);
        await Assert.That(MascotArtStyles.TryParse("harbor-cel", out MascotArtStyle fullCel)).IsTrue();
        await Assert.That(fullCel).IsEqualTo(MascotArtStyle.HarborCel);
        await Assert.That(MascotArtStyles.TryParse("all", out MascotArtStyle all)).IsFalse();
        await Assert.That(all).IsEqualTo(MascotArtStyle.HarborMix);
        await Assert.That(MascotArtStyles.Parse("unknown")).IsEqualTo(MascotArtStyle.HarborMix);
        await Assert.That(MascotArtStyles.Parse(null)).IsEqualTo(MascotArtStyle.HarborMix);
        await Assert.That(MascotArtStyles.Name(MascotArtStyle.HarborCel)).IsEqualTo("cel");
        await Assert.That(MascotArtStyles.Name(MascotArtStyle.BalatroArcade)).IsEqualTo("balatro");
        await Assert.That(MascotArtStyles.Name(MascotArtStyle.HarborMix)).IsEqualTo("mix");
        await Assert.That(MascotArtStyles.At(0)).IsEqualTo(MascotArtStyle.HarborCel);
        await Assert.That(MascotArtStyles.At(1)).IsEqualTo(MascotArtStyle.BalatroArcade);
        await Assert.That(MascotArtStyles.At(2)).IsEqualTo(MascotArtStyle.HarborMix);
        await Assert.That(MascotArtStyles.At(9)).IsEqualTo(MascotArtStyle.HarborMix);
        await Assert.That(MascotArtStyles.Resolve("mix")).IsEqualTo(MascotArtStyle.HarborMix);
        await Assert.That(MascotEnvironment.ResolveArtStyle(_ => null)).IsEqualTo(MascotArtStyle.HarborMix);
        await Assert.That(MascotEnvironment.ResolveArtStyle(k => k == MascotEnvironment.ArtStyleVariable ? "cel" : null))
            .IsEqualTo(MascotArtStyle.HarborCel);
        MascotEngine fromEnvironment = MascotEngine.CreateFromEnvironment(
            lookup: key => key == MascotEnvironment.ArtStyleVariable ? "mix" : null);
        await Assert.That(fromEnvironment.ArtStyle).IsEqualTo(MascotArtStyle.HarborMix);
        var defaultEngine = new MascotEngine();
        await Assert.That(defaultEngine.ArtStyle).IsEqualTo(MascotArtStyle.HarborMix);
        var defaultScene = new MascotHiResScene(MascotCandidateId.Portopus, MascotVisualState.Idle, 0f);
        await Assert.That(defaultScene.ArtStyle).IsEqualTo(MascotArtStyle.HarborMix);
    }

    [Test]
    public async Task CelShading_IsFourStepAndBayerOnlyDithersShadowBoundaries()
    {
        Vector3 light = Vector3.Normalize(new Vector3(-0.45f, 0.72f, 0.58f));
        Vector3 tangent = Vector3.Normalize(new Vector3(0f, -0.58f, 0.72f));
        Vector3 normal = Vector3.Normalize((light * 0.4318f) + (tangent * 0.90199f));
        uint firstCel = 0;
        uint firstBalatro = 0;
        bool celConstant = true;
        bool balatroVaries = false;
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                MascotShadeInput input = new()
                {
                    BaseColor = new Vector3(0.52f, 0.64f, 0.76f),
                    Normal = normal,
                    RimRgb = 0x38BDF8u,
                    Gloss = 18f,
                    SpecularStrength = 0.3f,
                    Brightness = 1f,
                    Emissive = false,
                    PixelX = x,
                    PixelY = y,
                    Time = 0.5f,
                    State = MascotVisualState.Idle,
                };

                uint celColor = MascotStyleKernel.Shade(MascotArtStyle.HarborCel, input);
                uint balatroColor = MascotStyleKernel.Shade(MascotArtStyle.BalatroArcade, input);
                if (x == 0 && y == 0)
                {
                    firstCel = celColor;
                    firstBalatro = balatroColor;
                }
                else
                {
                    celConstant &= celColor == firstCel;
                    balatroVaries |= balatroColor != firstBalatro;
                }

                await Assert.That(celColor >> 24).IsEqualTo(255u);
                await Assert.That(balatroColor >> 24).IsEqualTo(255u);
            }
        }

        await Assert.That(celConstant).IsTrue();
        await Assert.That(balatroVaries).IsTrue();
        var idleScene = new MascotSceneParams { State = MascotVisualState.Idle };
        await Assert.That(MascotStyleBalatro.Transform(idleScene).Tilt).IsEqualTo(0f);
        await Assert.That(MascotStyleMix.Transform(idleScene).Tilt).IsEqualTo(0f);
        var boopScene = new MascotSceneParams { State = MascotVisualState.Boop };
        await Assert.That(MascotStyleBalatro.Transform(boopScene).Tilt).IsGreaterThan(0f);
        await Assert.That(MascotStyleMix.Transform(boopScene).Tilt).IsGreaterThan(0f);
    }

    [Test]
    public async Task AllStyles_RenderDistinctHybridAndHiResFrames_AndKeepColorFallbacks()
    {
        var idleHashes = new HashSet<ulong>();
        var jackpotHashes = new HashSet<ulong>();
        var boopHashes = new HashSet<ulong>();
        foreach (MascotArtStyle style in new[] { MascotArtStyle.HarborCel, MascotArtStyle.BalatroArcade, MascotArtStyle.HarborMix })
        {
            foreach (MascotVisualState state in new[] { MascotVisualState.Idle, MascotVisualState.CacheJackpot, MascotVisualState.Boop })
            {
                var engine = new MascotEngine(MascotCandidateId.Portopus, 28, 9, MascotColorMode.TrueColor, false, style);
                engine.State = state;
                if (state == MascotVisualState.CacheJackpot)
                {
                    engine.SetCacheHitRatio(0.92f);
                }

                engine.Seek(0.6f);
                await Assert.That(engine.Tick(600, true)).IsTrue();
                for (int i = 0; i < engine.Cells.Length; i++)
                {
                    MascotCell cell = engine.Cells[i];
                    await Assert.That(IsHybridRune(cell.Rune)).IsTrue();
                    if (cell.Rune >= 0x2800 && cell.Rune <= 0x28FF)
                    {
                        await Assert.That(cell.Bg.IsDefault).IsTrue();
                    }
                }

                if (state == MascotVisualState.Idle)
                {
                    await Assert.That(idleHashes.Add(engine.FrameHash)).IsTrue();
                }
                else if (state == MascotVisualState.CacheJackpot)
                {
                    await Assert.That(jackpotHashes.Add(engine.FrameHash)).IsTrue();
                }
                else
                {
                    await Assert.That(boopHashes.Add(engine.FrameHash)).IsTrue();
                }

                var ansi256 = new MascotEngine(MascotCandidateId.Portopus, 28, 9, MascotColorMode.Ansi256, false, style);
                _ = ansi256.Tick(0, true);
                for (int i = 0; i < ansi256.Cells.Length; i++)
                {
                    await Assert.That(ansi256.Cells[i].Fg.IsRgb || ansi256.Cells[i].Bg.IsRgb).IsFalse();
                }

                var ansi16 = new MascotEngine(MascotCandidateId.Portopus, 28, 9, MascotColorMode.Ansi16, false, style);
                _ = ansi16.Tick(0, true);
                for (int i = 0; i < ansi16.Cells.Length; i++)
                {
                    MascotCell cell = ansi16.Cells[i];
                    await Assert.That(cell.Fg.IsRgb || cell.Bg.IsRgb).IsFalse();
                    if (!cell.Fg.IsDefault)
                    {
                        await Assert.That(cell.Fg.Index).IsLessThanOrEqualTo((byte)15);
                    }
                }

                var ascii = new MascotEngine(MascotCandidateId.Portopus, 28, 9, MascotColorMode.Ascii, false, style);
                _ = ascii.Tick(0, true);
                bool anyGlyph = false;
                for (int i = 0; i < ascii.Cells.Length; i++)
                {
                    MascotCell cell = ascii.Cells[i];
                    await Assert.That(cell.Rune >= 0x20 && cell.Rune < 0x7F).IsTrue();
                    await Assert.That(cell.Fg.IsDefault && cell.Bg.IsDefault).IsTrue();
                    anyGlyph |= cell.Rune != MascotCell.Space;
                }

                await Assert.That(anyGlyph).IsTrue();
            }
        }

        await Assert.That(idleHashes.Count).IsEqualTo(3);
        await Assert.That(jackpotHashes.Count).IsEqualTo(3);
        await Assert.That(boopHashes.Count).IsEqualTo(3);

        var renderer = new MascotHiResRenderer(96, 64);
        var hiResHashes = new HashSet<ulong>();
        foreach (MascotArtStyle style in new[] { MascotArtStyle.HarborCel, MascotArtStyle.BalatroArcade, MascotArtStyle.HarborMix })
        {
            var scene = new MascotHiResScene(
                MascotCandidateId.Portopus,
                MascotVisualState.CacheJackpot,
                Time: 0.6f,
                CacheHitRatio: 0.92f,
                ArtStyle: style);
            await Assert.That(renderer.Render(scene)).IsTrue();
            await Assert.That(hiResHashes.Add(HashPixels(renderer.Pixels))).IsTrue();
        }

        await Assert.That(hiResHashes.Count).IsEqualTo(3);
        await Assert.That(renderer.FrameInfo.FigureBounds.IsEmpty).IsFalse();
    }

    [Test]
    public async Task HiResOutput_HasHonestAlpha_NoWhiteFringe_AndFadesAtEdges()
    {
        foreach (MascotArtStyle style in new[] { MascotArtStyle.HarborCel, MascotArtStyle.BalatroArcade, MascotArtStyle.HarborMix })
        {
            foreach (MascotCandidateId candidate in new[]
                     {
                         MascotCandidateId.Portopus,
                         MascotCandidateId.HarborSeal,
                         MascotCandidateId.BeaconBuoy,
                         MascotCandidateId.BosunCat,
                         MascotCandidateId.HermitShell,
                     })
            {
                foreach (MascotVisualState state in new[] { MascotVisualState.Idle, MascotVisualState.CacheJackpot, MascotVisualState.Success })
                {
                    var renderer = new MascotHiResRenderer(96, 64);
                    var scene = new MascotHiResScene(
                        candidate,
                        state,
                        Time: 0.6f,
                        CacheHitRatio: state == MascotVisualState.CacheJackpot ? 0.92f : 0f,
                        ArtStyle: style);
                    _ = renderer.Render(scene);
                    ReadOnlySpan<uint> pixels = renderer.Pixels;
                    int width = renderer.Width;
                    int height = renderer.Height;
                    int fringe = CountAlphaFringe(pixels, width, height);
                    int border = CountBorderAlpha(pixels, width, height);
                    int dirtyTransparent = 0;
                    bool anyOpaque = false;
                    for (int i = 0; i < pixels.Length; i++)
                    {
                        uint argb = pixels[i];
                        uint alpha = argb >> 24;
                        if (alpha == 0)
                        {
                            if (argb != 0)
                            {
                                dirtyTransparent++;
                            }
                        }
                        else if (alpha == 255)
                        {
                            anyOpaque = true;
                        }
                    }

                    await Assert.That(fringe).IsEqualTo(0);
                    await Assert.That(border).IsEqualTo(0);
                    await Assert.That(dirtyTransparent).IsEqualTo(0);
                    await Assert.That(anyOpaque).IsTrue();
                }
            }
        }

        await Assert.That(MascotColorMath.BlendRgb(0u, 0xFFFFFFu, 0.001f)).IsEqualTo(0u);
        uint blended = MascotColorMath.BlendRgb(0u, 0x112233u, 0.5f);
        await Assert.That(blended).IsEqualTo(0x80112233u);

        uint[] sanitize = [0x00FFFFFFu, 0x80FFFFFFu, 0u];
        Span<uint> sanitizeSpan = sanitize;
        MascotStyleKit.SanitizeAlpha(sanitizeSpan, 3, 1, 3);
        await Assert.That(sanitize[0]).IsEqualTo(0u);
        await Assert.That(sanitize[1] >> 24).IsEqualTo(255u);
    }

    [Test]
    public async Task OutlineAndFoilAndBoopTilt_AreCrispAndVisible()
    {
        var renderer = new MascotHiResRenderer(112, 72);
        var scene = new MascotHiResScene(
            MascotCandidateId.Portopus,
            MascotVisualState.CacheJackpot,
            Time: 0.6f,
            CacheHitRatio: 0.92f,
            ArtStyle: MascotArtStyle.BalatroArcade);
        _ = renderer.Render(scene);
        ReadOnlySpan<uint> pixels = renderer.Pixels;
        int width = renderer.Width;
        int height = renderer.Height;
        int opaqueBoundary = 0;
        int goldPixels = 0;
        for (int y = 1; y < height - 1; y++)
        {
            for (int x = 1; x < width - 1; x++)
            {
                int index = (y * width) + x;
                uint argb = pixels[index];
                uint alpha = argb >> 24;
                if (alpha != 255)
                {
                    continue;
                }

                if (IsNearWhite(argb & 0x00FF_FFFFu))
                {
                    continue;
                }

                bool boundary = (pixels[index - 1] >> 24) == 0
                    || (pixels[index + 1] >> 24) == 0
                    || (pixels[index - width] >> 24) == 0
                    || (pixels[index + width] >> 24) == 0;
                if (boundary)
                {
                    opaqueBoundary++;
                }

                uint r = (argb >> 16) & 0xFFu;
                uint g = (argb >> 8) & 0xFFu;
                uint b = argb & 0xFFu;
                if (r > 150u && g > 80u && b < 150u)
                {
                    goldPixels++;
                }
            }
        }

        await Assert.That(opaqueBoundary).IsGreaterThan(64);
        await Assert.That(goldPixels).IsGreaterThan(16);

        uint celBoop = RenderHash(MascotCandidateId.Portopus, MascotVisualState.Boop, MascotArtStyle.HarborCel, 112, 72, squash: 0.4f);
        uint balatroBoop = RenderHash(MascotCandidateId.Portopus, MascotVisualState.Boop, MascotArtStyle.BalatroArcade, 112, 72, squash: 0.4f);
        await Assert.That(balatroBoop).IsNotEqualTo(celBoop);
    }

    [Test]
    public async Task Outline_IsOnePixelInKitty_AndTwoSubpixelsInHybrid()
    {
        const int size = 15;
        uint[] thinPixels = new uint[size * size];
        uint[] thickPixels = new uint[size * size];
        byte[] mask = new byte[size * size];
        for (int y = 6; y <= 8; y++)
        {
            for (int x = 6; x <= 8; x++)
            {
                int index = (y * size) + x;
                mask[index] = 1;
                thinPixels[index] = 0xFF203040u;
                thickPixels[index] = 0xFF203040u;
            }
        }

        var input = new MascotSilhouetteInput
        {
            Candidate = MascotCandidateId.Portopus,
            State = MascotVisualState.Idle,
            Time = 0f,
            ReducedMotion = true,
            RimRgb = 0x38BDF8u,
            Width = size,
            Height = size,
            SceneHeight = size,
            OutlineThickness = 1,
        };
        MascotStyleKernel.ApplySilhouette(
            MascotArtStyle.BalatroArcade,
            thinPixels,
            mask,
            size,
            size,
            size,
            input);
        input.OutlineThickness = 2;
        MascotStyleKernel.ApplySilhouette(
            MascotArtStyle.BalatroArcade,
            thickPixels,
            mask,
            size,
            size,
            size,
            input);

        int thinCount = 0;
        int thickCount = 0;
        int hitDefects = 0;
        for (int i = 0; i < mask.Length; i++)
        {
            if (mask[i] != 0)
            {
                if (thinPixels[i] != 0xFF203040u || thickPixels[i] != 0xFF203040u)
                {
                    hitDefects++;
                }

                continue;
            }

            if (thinPixels[i] != 0)
            {
                thinCount++;
            }

            if (thickPixels[i] != 0)
            {
                thickCount++;
            }
        }

        await Assert.That(thinCount).IsEqualTo(16);
        await Assert.That(thickCount).IsGreaterThan(thinCount + 16);
        await Assert.That(thickPixels[(4 * size) + 7] >> 24).IsEqualTo(255u);
        await Assert.That(thinPixels[(4 * size) + 7]).IsEqualTo(0u);
        await Assert.That(hitDefects).IsEqualTo(0);
    }

    [Test]
    public async Task FoilBand_IsNarrowAndPreservesDarkAndLightPixels()
    {
        const int width = 48;
        const int height = 32;
        const uint mid = 0xFF7E8A98u;
        const uint dark = 0xFF0A0E16u;
        const uint light = 0xFFF8F8F0u;
        uint[] pixels = new uint[width * height];
        byte[] mask = new byte[width * height];
        Array.Fill(mask, (byte)1);
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = (i % 7) == 0 ? dark : (i % 11) == 0 ? light : mid;
        }

        var input = new MascotFigurePostInput
        {
            Candidate = MascotCandidateId.Portopus,
            State = MascotVisualState.CacheJackpot,
            Time = 0.6f,
            ReducedMotion = false,
            RimRgb = 0x10B981u,
            Brightness = 1f,
            Width = width,
            Height = height,
            SceneHeight = height,
            FrameScale = 1f,
            FrameTranslateY = 0f,
        };
        MascotStyleKernel.ApplyFigurePost(
            MascotArtStyle.BalatroArcade,
            pixels,
            mask,
            width,
            height,
            width,
            input);

        int changed = 0;
        int preservedDefects = 0;
        for (int i = 0; i < pixels.Length; i++)
        {
            if (pixels[i] != mid)
            {
                changed++;
            }

            if ((i % 7) == 0 && pixels[i] != dark)
            {
                preservedDefects++;
            }

            if ((i % 11) == 0 && (i % 7) != 0 && pixels[i] != light)
            {
                preservedDefects++;
            }
        }

        await Assert.That(changed).IsGreaterThan(0);
        await Assert.That(changed).IsLessThan(pixels.Length / 4);
        await Assert.That(preservedDefects).IsEqualTo(0);
    }

    [Test]
    public async Task MicroTags_ArePlacedRightOfFigure_WithDarkPad_AndNeverClipped()
    {
        uint[] pixels = new uint[168 * 108];
        MascotMicroTags.DrawPlaced(
            pixels,
            168,
            108,
            168,
            figureRight: 100,
            figureTop: 20,
            figureBottom: 60,
            MascotParticleKind.MicroTagPercent,
            92,
            0xFFE58Fu,
            1f);

        int goldPixels = 0;
        int bodyOverlap = 0;
        int borderPixels = 0;
        for (int y = 0; y < 108; y++)
        {
            for (int x = 0; x < 168; x++)
            {
                uint argb = pixels[(y * 168) + x];
                if (x == 0 || x == 167 || y == 0 || y == 107)
                {
                    if ((argb >> 24) != 0)
                    {
                        borderPixels++;
                    }
                }

                if (x <= 100 && (argb >> 24) != 0)
                {
                    bodyOverlap++;
                }

                if ((argb >> 24) == 255 && (argb & 0x00FF_FFFFu) != 0x0A1018u
                    && ((argb >> 16) & 0xFFu) > 150u)
                {
                    goldPixels++;
                }
            }
        }

        await Assert.That(borderPixels).IsEqualTo(0);
        await Assert.That(bodyOverlap).IsEqualTo(0);
        await Assert.That(goldPixels).IsGreaterThan(8);
        await Assert.That(pixels[(20 * 168) + 102]).IsEqualTo(0xFF0A1018u);

        uint[] nearEdge = new uint[168 * 108];
        MascotMicroTags.DrawPlaced(
            nearEdge,
            168,
            108,
            168,
            figureRight: 160,
            figureTop: 30,
            figureBottom: 80,
            MascotParticleKind.MicroTagLightning,
            92,
            0xFFF4D6u,
            1f);
        int nearEdgeBorder = 0;
        for (int x = 0; x < 168; x++)
        {
            nearEdgeBorder += (nearEdge[x] >> 24) != 0 ? 1 : 0;
            nearEdgeBorder += (nearEdge[(107 * 168) + x] >> 24) != 0 ? 1 : 0;
        }

        for (int y = 1; y < 107; y++)
        {
            nearEdgeBorder += (nearEdge[y * 168] >> 24) != 0 ? 1 : 0;
            nearEdgeBorder += (nearEdge[(y * 168) + 167] >> 24) != 0 ? 1 : 0;
        }

        await Assert.That(nearEdgeBorder).IsEqualTo(0);
    }

    [Test]
    public async Task MicroTags_UseParticleRingBuffer_ForPercentCheckAndLightning()
    {
        var particles = new MascotParticleSystem();
        particles.SyncMicroTags(MascotVisualState.CacheJackpot, 92);
        int tags = 0;
        MascotParticleKind tagKind = MascotParticleKind.Bubble;
        byte tagValue = 0;
        for (int i = 0; i < particles.Particles.Length; i++)
        {
            MascotParticle particle = particles.Particles[i];
            if (particle.Alive && (byte)particle.Kind >= (byte)MascotParticleKind.MicroTagPercent)
            {
                tags++;
                tagKind = particle.Kind;
                tagValue = particle.TagValue;
            }
        }

        await Assert.That(tags).IsEqualTo(1);
        await Assert.That(tagKind).IsEqualTo(MascotParticleKind.MicroTagPercent);
        await Assert.That(tagValue).IsEqualTo((byte)92);

        particles.SyncMicroTags(MascotVisualState.Success, 92);
        tags = 0;
        for (int i = 0; i < particles.Particles.Length; i++)
        {
            MascotParticle particle = particles.Particles[i];
            if (particle.Alive && (byte)particle.Kind >= (byte)MascotParticleKind.MicroTagPercent)
            {
                tags++;
                tagKind = particle.Kind;
            }
        }

        await Assert.That(tags).IsEqualTo(1);
        await Assert.That(tagKind).IsEqualTo(MascotParticleKind.MicroTagCheck);

        particles.SyncMicroTags(MascotVisualState.ToolBash, 92);
        tags = 0;
        for (int i = 0; i < particles.Particles.Length; i++)
        {
            MascotParticle particle = particles.Particles[i];
            if (particle.Alive && (byte)particle.Kind >= (byte)MascotParticleKind.MicroTagPercent)
            {
                tags++;
                tagKind = particle.Kind;
            }
        }

        await Assert.That(tags).IsEqualTo(1);
        await Assert.That(tagKind).IsEqualTo(MascotParticleKind.MicroTagLightning);

        Span<int> coords = stackalloc int[128];
        await Assert.That(MascotMicroTags.BuildDotCoords(MascotParticleKind.MicroTagPercent, 92, coords)).IsGreaterThan(0);
        await Assert.That(MascotMicroTags.BuildDotCoords(MascotParticleKind.MicroTagCheck, 92, coords)).IsGreaterThan(0);
        await Assert.That(MascotMicroTags.BuildDotCoords(MascotParticleKind.MicroTagLightning, 92, coords)).IsGreaterThan(0);
    }

    [Test]
    public async Task MascotSurface_PreservesParentRgbBackground_ForHybridAndKitty()
    {
        uint parentRgb = PackedColor.Rgb(0x12, 0x34, 0x56).Value;
        var surface = new MascotSurface(MascotCandidateId.Portopus, MascotColorMode.TrueColor, reducedMotion: true);
        surface.ArtStyle = MascotArtStyle.HarborMix;
        await Assert.That(surface.Engine.ArtStyle).IsEqualTo(MascotArtStyle.HarborMix);
        await Assert.That(surface.ArtStyle).IsEqualTo(MascotArtStyle.HarborMix);
        _ = surface.Tick(0, true);
        var rect = new Rect(0, 0, 40, 20);
        var buffer = TestRender.Buffer(40, 20);
        FillBackground(buffer, parentRgb);
        surface.Paint(buffer, rect);
        for (int y = 0; y < 20; y++)
        {
            for (int x = 0; x < 40; x++)
            {
                Cell cell = buffer.Get(x, y);
                await Assert.That(cell.Bg).IsNotEqualTo(0u);
            }
        }

        await Assert.That(buffer.Get(0, 0).Bg).IsEqualTo(parentRgb);
        await Assert.That(buffer.Get(39, 19).Bg).IsEqualTo(parentRgb);

        var kittyBuffer = TestRender.Buffer(40, 20);
        FillBackground(kittyBuffer, parentRgb);
        var sink = new PlaceOnlySink();
        surface.SetInlineImages(sink, kittyMode: true);
        surface.Paint(kittyBuffer, rect);
        await Assert.That(sink.PlaceCalls).IsEqualTo(1);
        for (int y = 0; y < 9; y++)
        {
            for (int x = 0; x < 28; x++)
            {
                Cell cell = kittyBuffer.Get(6 + x, 5 + y);
                await Assert.That(cell.Bg).IsEqualTo(parentRgb);
                await Assert.That(cell.Rune).IsEqualTo(MascotCell.Space);
            }
        }

        sink.Enabled = false;
        surface.Paint(kittyBuffer, rect);
        await Assert.That(kittyBuffer.Get(0, 0).Bg).IsEqualTo(parentRgb);
    }

    [Test]
    public async Task MascotSurface_PreservesPerCellBackdrop_AndAnchorsToBottom()
    {
        var surface = new MascotSurface(MascotCandidateId.Portopus, MascotColorMode.TrueColor, reducedMotion: true);
        surface.ArtStyle = MascotArtStyle.HarborMix;
        surface.AnchorBottom = true;
        _ = surface.Tick(0, true);
        var rect = new Rect(0, 0, 40, 20);
        var buffer = TestRender.Buffer(40, 20);
        uint[] original = new uint[40 * 20];
        for (int y = 0; y < 20; y++)
        {
            for (int x = 0; x < 40; x++)
            {
                uint bg = PackedColor.Rgb(
                    (byte)(0x10 + (x % 4) * 0x20),
                    (byte)(0x20 + (y % 3) * 0x20),
                    (byte)(0x30 + ((x + y) % 2) * 0x30)).Value;
                original[(y * 40) + x] = bg;
                var style = new CellStyle(bg: PackedColor.FromRaw(bg));
                buffer.SetRune(x, y, new Rune(' '), in style);
            }
        }

        surface.Paint(buffer, rect);
        int rows = surface.Engine.Rows;
        await Assert.That(surface.LastRect.Y).IsEqualTo(20 - rows);
        for (int y = 0; y < 20; y++)
        {
            for (int x = 0; x < 40; x++)
            {
                Cell cell = buffer.Get(x, y);
                if (cell.Rune == ' ' && cell.Width != Cell.WSkip)
                {
                    await Assert.That(cell.Bg).IsEqualTo(original[(y * 40) + x]);
                }
            }
        }
    }

    [Test]
    public async Task CustomSdf_AutoFramesWithMargins_AndCachesTightBounds()
    {
        var model = new MascotSdfModel
        {
            Water = true,
            Particles = false,
            Scale = 0.5f,
            OffsetY = 0.1f,
            Primitives =
            [
                new MascotSdfPrimitive { Kind = MascotSdfPrimitiveKind.Sphere, X = 0f, Y = 2f, Z = 0f, R1 = 0.5f, ColorR = 0.8f, ColorG = 0.5f, ColorB = 0.2f },
                new MascotSdfPrimitive { Kind = MascotSdfPrimitiveKind.Capsule, X = 0f, Y = 0f, Z = 0f, X2 = 2f, Y2 = 0f, Z2 = 0f, R1 = 0.25f, ColorR = 0.3f, ColorG = 0.6f, ColorB = 0.9f },
                new MascotSdfPrimitive { Kind = MascotSdfPrimitiveKind.Ellipsoid, X = 0f, Y = 0f, Z = 0f, R1 = 0.1f, R2 = 0.2f, R3 = 0.3f, ColorR = 0.4f, ColorG = 0.7f, ColorB = 0.4f },
                new MascotSdfPrimitive { Kind = MascotSdfPrimitiveKind.Box, X = 0f, Y = 0f, Z = 0f, R1 = 0.2f, R2 = 0.3f, R3 = 0.4f, ColorR = 0.7f, ColorG = 0.3f, ColorB = 0.6f },
                new MascotSdfPrimitive { Kind = MascotSdfPrimitiveKind.Torus, X = 0f, Y = 0f, Z = 0f, R1 = 0.5f, R2 = 0.1f, ColorR = 0.9f, ColorG = 0.8f, ColorB = 0.1f },
                new MascotSdfPrimitive { Kind = MascotSdfPrimitiveKind.Cone, X = 0f, Y = 0f, Z = 0f, X2 = 0f, Y2 = 1f, Z2 = 0f, R1 = 0.2f, R2 = 0.1f, ColorR = 0.2f, ColorG = 0.8f, ColorB = 0.8f },
            ],
        };
        await Assert.That(model.TryGetWorldBounds(out float minX, out float minY, out float minZ, out float maxX, out float maxY, out float maxZ)).IsTrue();
        await Assert.That((double)minX).IsEqualTo(-0.3).Within(0.001);
        await Assert.That((double)maxX).IsEqualTo(1.125).Within(0.001);
        await Assert.That((double)minY).IsEqualTo(-0.2).Within(0.001);
        await Assert.That((double)maxY).IsEqualTo(1.35).Within(0.001);
        await Assert.That((double)minZ).IsEqualTo(-0.25).Within(0.001);
        await Assert.That((double)maxZ).IsEqualTo(0.25).Within(0.001);
        await Assert.That(model.TryGetWorldBounds(out float minX2, out _, out _, out float maxX2, out _, out _)).IsTrue();
        await Assert.That(minX2).IsEqualTo(minX);
        await Assert.That(maxX2).IsEqualTo(maxX);

        var renderer = new MascotHiResRenderer(112, 72);
        var scene = new MascotHiResScene(
            MascotCandidateId.Portopus,
            MascotVisualState.Idle,
            Time: 0f,
            ReducedMotion: true,
            CustomModel: model,
            ArtStyle: MascotArtStyle.BalatroArcade);
        _ = renderer.Render(scene);
        MascotFrameInfo kittyInfo = renderer.FrameInfo;
        await Assert.That(kittyInfo.FigureBounds.IsEmpty).IsFalse();
        float left = kittyInfo.FigureBounds.Left / 112f;
        float top = kittyInfo.FigureBounds.Top / 72f;
        float right = 1f - (kittyInfo.FigureBounds.Right / 112f);
        float bottom = 1f - (kittyInfo.FigureBounds.Bottom / 72f);
        await Assert.That(left).IsGreaterThan(0.10f);
        await Assert.That(right).IsGreaterThan(0.10f);
        await Assert.That(top).IsGreaterThan(0.08f);
        await Assert.That(bottom).IsGreaterThan(0.15f);
        await Assert.That(CountBorderAlpha(renderer.Pixels, 112, 72)).IsEqualTo(0);

        var hybrid = new MascotEngine(MascotCandidateId.Portopus, 28, 9, MascotColorMode.TrueColor, reducedMotion: true, artStyle: MascotArtStyle.BalatroArcade);
        hybrid.SetCustomModel(model);
        _ = hybrid.Tick(0, true);
        MascotFrameInfo hybridInfo = hybrid.FrameInfo;
        await Assert.That(hybridInfo.FigureBounds.IsEmpty).IsFalse();
        float hybridLeft = hybridInfo.FigureBounds.Left / 56f;
        float hybridTop = hybridInfo.FigureBounds.Top / 18f;
        float hybridRight = hybridInfo.FigureBounds.Right / 56f;
        float hybridBottom = hybridInfo.FigureBounds.Bottom / 18f;
        await Assert.That(MathF.Abs(hybridLeft - left)).IsLessThan(0.12f);
        await Assert.That(MathF.Abs(hybridTop - top)).IsLessThan(0.12f);
        await Assert.That(MathF.Abs(hybridRight - (1f - right))).IsLessThan(0.12f);
        await Assert.That(MathF.Abs(hybridBottom - (1f - bottom))).IsLessThan(0.12f);
        await Assert.That(MathF.Abs(hybridInfo.CentroidX - kittyInfo.CentroidX)).IsLessThan(0.08f);
    }

    [Test]
    public async Task BuiltIn_AllStates_StayInsideFrame_AndKeepLateralAnchorStable()
    {
        var renderer = new MascotHiResRenderer(64, 48);
        double sumCentroid = 0;
        double[] centroids = new double[MascotVisualStateInfo.Count];
        var hashes = new HashSet<ulong>();
        for (int i = 0; i < MascotVisualStateInfo.Count; i++)
        {
            var state = (MascotVisualState)i;
            var scene = new MascotHiResScene(
                MascotCandidateId.Portopus,
                state,
                Time: 0.6f,
                CacheHitRatio: state == MascotVisualState.CacheJackpot ? 0.92f : 0f,
                ArtStyle: MascotArtStyle.BalatroArcade);
            _ = renderer.Render(scene);
            MascotFrameInfo info = renderer.FrameInfo;
            await Assert.That(info.FigureBounds.IsEmpty).IsFalse();
            await Assert.That(CountBorderAlpha(renderer.Pixels, 64, 48)).IsEqualTo(0);
            await Assert.That(info.FigureBounds.Left).IsGreaterThan(0);
            await Assert.That(info.FigureBounds.Top).IsGreaterThan(0);
            await Assert.That(info.FigureBounds.Right).IsLessThan(64);
            await Assert.That(info.FigureBounds.Bottom).IsLessThan(48);
            centroids[i] = info.CentroidX;
            sumCentroid += info.CentroidX;
            await Assert.That(hashes.Add(renderer.FrameHash)).IsTrue();
        }

        double mean = sumCentroid / MascotVisualStateInfo.Count;
        double maxJitterPx = 0;
        for (int i = 0; i < centroids.Length; i++)
        {
            maxJitterPx = Math.Max(maxJitterPx, Math.Abs(centroids[i] - mean) * 64.0);
        }

        await Assert.That(maxJitterPx).IsLessThan(4.0);
        await Assert.That(hashes.Count).IsEqualTo(MascotVisualStateInfo.Count);
    }

    private static bool IsHybridRune(int rune) => rune switch
    {
        MascotCell.Space or MascotCell.UpperHalfBlock or MascotCell.LowerHalfBlock or MascotCell.FullBlock => true,
        >= 0x258C and <= 0x259F => true,
        >= 0x2800 and <= 0x28FF => true,
        _ => false,
    };

    private static uint RenderHash(
        MascotCandidateId candidate,
        MascotVisualState state,
        MascotArtStyle style,
        int width,
        int height,
        float squash)
    {
        var renderer = new MascotHiResRenderer(width, height);
        var scene = new MascotHiResScene(
            candidate,
            state,
            Time: 0.4f,
            Squash: squash,
            CacheHitRatio: state == MascotVisualState.CacheJackpot ? 0.92f : 0f,
            ArtStyle: style);
        _ = renderer.Render(scene);
        return (uint)HashPixels(renderer.Pixels);
    }

    private static ulong HashPixels(ReadOnlySpan<uint> pixels)
    {
        ulong hash = 0xCBF2_9CE4_8422_2325UL;
        for (int i = 0; i < pixels.Length; i++)
        {
            hash = (hash ^ pixels[i]) * 0x0000_0100_0000_01B3UL;
        }

        return hash;
    }

    private static int CountBorderAlpha(ReadOnlySpan<uint> pixels, int width, int height)
    {
        int count = 0;
        for (int x = 0; x < width; x++)
        {
            if ((pixels[x] >> 24) != 0)
            {
                count++;
            }

            if ((pixels[((height - 1) * width) + x] >> 24) != 0)
            {
                count++;
            }
        }

        for (int y = 1; y < height - 1; y++)
        {
            if ((pixels[(y * width)] >> 24) != 0)
            {
                count++;
            }

            if ((pixels[(y * width) + width - 1] >> 24) != 0)
            {
                count++;
            }
        }

        return count;
    }

    private static int CountAlphaFringe(ReadOnlySpan<uint> pixels, int width, int height)
    {
        int fringe = 0;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int index = (y * width) + x;
                uint argb = pixels[index];
                uint alpha = argb >> 24;
                if (alpha == 0)
                {
                    if ((argb & 0x00FF_FFFFu) != 0)
                    {
                        fringe++;
                    }

                    continue;
                }

                if (alpha == 255)
                {
                    continue;
                }

                uint rgb = argb & 0x00FF_FFFFu;
                uint r = (rgb >> 16) & 0xFFu;
                uint g = (rgb >> 8) & 0xFFu;
                uint b = rgb & 0xFFu;
                if (r < 190u || g < 190u || b < 190u)
                {
                    continue;
                }

                bool boundary = (x == 0 || (pixels[index - 1] >> 24) == 0)
                    || (x + 1 >= width || (pixels[index + 1] >> 24) == 0)
                    || (y == 0 || (pixels[index - width] >> 24) == 0)
                    || (y + 1 >= height || (pixels[index + width] >> 24) == 0);
                if (boundary)
                {
                    fringe++;
                }
            }
        }

        return fringe;
    }

    private static bool IsNearWhite(uint rgb)
    {
        uint r = (rgb >> 16) & 0xFFu;
        uint g = (rgb >> 8) & 0xFFu;
        uint b = rgb & 0xFFu;
        return r >= 190u && g >= 190u && b >= 190u;
    }

    private static void FillBackground(ScreenBuffer buffer, uint packedBg)
    {
        var cell = Cell.From(new Rune(' '), new CellStyle(bg: PackedColor.FromRaw(packedBg)));
        buffer.FillAll(in cell);
    }

    private sealed class PlaceOnlySink : IInlineImageSink
    {
        public bool Enabled { get; set; } = true;
        public int PlaceCalls { get; private set; }

        public bool TryEncode(string name, string mimeType, ReadOnlySpan<byte> data, int cols, int rows, out byte[]? payload)
        {
            payload = data.ToArray();
            return data.Length > 0;
        }

        public bool TryEncode(string name, string mimeType, ReadOnlySpan<byte> data, int cols, int rows, int zIndex, out byte[]? payload)
        {
            payload = data.ToArray();
            return data.Length > 0;
        }

        public Rect ClipToFrame(Rect cellRect) => cellRect;

        public void Place(Rect cellRect, ReadOnlyMemory<byte> payload)
        {
            PlaceCalls++;
        }

        public void Place(Rect cellRect, ReadOnlyMemory<byte> payload, int zIndex)
        {
            PlaceCalls++;
        }
    }
}
