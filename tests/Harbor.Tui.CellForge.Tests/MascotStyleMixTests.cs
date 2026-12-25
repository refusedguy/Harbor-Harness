using System;
using System.Numerics;
using Harbor.Tui.CellForge.Brand;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// HarborMix (Harbor Indie Mix) art-direction checks: clean cel lit areas,
/// deep-shadow-only Bayer dithering, restrained gold-cyan jackpot foil,
/// gentler Boop tilt, crisp non-white outline and readable gold/cyan tags.
/// </summary>
[NotInParallel]
public sealed class MascotStyleMixTests
{
    private static readonly Vector3 Light = Vector3.Normalize(new Vector3(-0.45f, 0.72f, 0.58f));
    private static readonly Vector3 Tangent = Vector3.Normalize(new Vector3(0f, -0.58f, 0.72f));

    [Test]
    public async Task Mix_DiffersFromCelAndBalatro_WhenRendered()
    {
        MascotVisualState[] states =
        [
            MascotVisualState.Idle,
            MascotVisualState.CacheJackpot,
            MascotVisualState.Boop,
        ];
        foreach (MascotVisualState state in states)
        {
            ulong cel = RenderHash(MascotArtStyle.HarborCel, state);
            ulong balatro = RenderHash(MascotArtStyle.BalatroArcade, state);
            ulong mix = RenderHash(MascotArtStyle.HarborMix, state);
            await Assert.That(mix).IsNotEqualTo(cel);
            await Assert.That(mix).IsNotEqualTo(balatro);
            await Assert.That(cel).IsNotEqualTo(balatro);
            await Assert.That(RenderHash(MascotArtStyle.HarborMix, state)).IsEqualTo(mix);
        }
    }

    [Test]
    public async Task LitAreas_StayCleanCel_WithoutBayer()
    {
        uint[] cel = SampleShadeGrid(MascotArtStyle.HarborCel, 1.0f);
        uint[] mix = SampleShadeGrid(MascotArtStyle.HarborMix, 1.0f);
        await Assert.That(AllEqual(cel, cel[0])).IsTrue();
        await Assert.That(AllEqual(mix, mix[0])).IsTrue();
        await Assert.That(CountDistinct(mix)).IsEqualTo(1);
        await Assert.That(mix[0] >> 24).IsEqualTo(255u);

        uint[] mixMid = SampleShadeGrid(MascotArtStyle.HarborMix, 0.45f);
        await Assert.That(AllEqual(mixMid, mixMid[0])).IsTrue();
    }

    [Test]
    public async Task DeepShadows_UseOrderedBayer_WhileCelStaysFlat()
    {
        uint[] cel = SampleShadeGrid(MascotArtStyle.HarborCel, 0.3125f);
        uint[] mix = SampleShadeGrid(MascotArtStyle.HarborMix, 0.3125f);
        uint[] balatro = SampleShadeGrid(MascotArtStyle.BalatroArcade, 0.3125f);

        await Assert.That(AllEqual(cel, cel[0])).IsTrue();
        await Assert.That(CountDistinct(mix)).IsGreaterThan(1);
        await Assert.That(HasAnyDifferent(mix, cel)).IsTrue();
        await Assert.That(HasAnyDifferent(mix, balatro)).IsTrue();

        uint[] repeat = SampleShadeGrid(MascotArtStyle.HarborMix, 0.3125f);
        bool deterministic = true;
        for (int i = 0; i < mix.Length; i++)
        {
            deterministic &= mix[i] == repeat[i];
            await Assert.That(mix[i] >> 24).IsEqualTo(255u);
        }

        await Assert.That(deterministic).IsTrue();
    }

    [Test]
    public async Task JackpotFoil_IsRestrainedGoldCyan_AndAbsentOnIdle()
    {
        const int width = 32;
        const int height = 32;
        uint[] basePixels = new uint[width * height];
        byte[] mask = new byte[width * height];
        for (int i = 0; i < basePixels.Length; i++)
        {
            basePixels[i] = 0xFF6080A0u;
            mask[i] = 1;
        }

        uint[] idlePixels = (uint[])basePixels.Clone();
        MascotStyleMix.ApplyFigurePost(
            idlePixels,
            mask,
            width,
            height,
            width,
            new MascotFigurePostInput
            {
                State = MascotVisualState.Idle,
                Time = 0.6f,
                ReducedMotion = false,
                Width = width,
                Height = height,
                SceneHeight = height,
            });
        bool idleUnchanged = true;
        for (int i = 0; i < basePixels.Length; i++)
        {
            idleUnchanged &= idlePixels[i] == basePixels[i];
        }

        await Assert.That(idleUnchanged).IsTrue();

        uint[] mixPixels = (uint[])basePixels.Clone();
        MascotStyleMix.ApplyFigurePost(
            mixPixels,
            mask,
            width,
            height,
            width,
            new MascotFigurePostInput
            {
                State = MascotVisualState.CacheJackpot,
                Time = 0.6f,
                ReducedMotion = false,
                Width = width,
                Height = height,
                SceneHeight = height,
            });
        uint[] balatroPixels = (uint[])basePixels.Clone();
        MascotStyleBalatro.ApplyFigurePost(
            balatroPixels,
            mask,
            width,
            height,
            width,
            new MascotFigurePostInput
            {
                State = MascotVisualState.CacheJackpot,
                Time = 0.6f,
                ReducedMotion = false,
                Width = width,
                Height = height,
                SceneHeight = height,
            });

        long mixDelta = 0;
        long balatroDelta = 0;
        int changed = 0;
        bool warmShift = false;
        bool coolShift = false;
        bool opaque = true;
        bool nearWhite = false;
        for (int i = 0; i < basePixels.Length; i++)
        {
            if (mixPixels[i] != basePixels[i])
            {
                changed++;
            }

            mixDelta += ChannelDelta(mixPixels[i], basePixels[i]);
            balatroDelta += ChannelDelta(balatroPixels[i], basePixels[i]);
            opaque &= (mixPixels[i] >> 24) == 255u;
            nearWhite |= IsNearWhite(mixPixels[i] & 0x00FF_FFFFu);

            int redDelta = Channel(mixPixels[i], 16) - Channel(basePixels[i], 16);
            int greenDelta = Channel(mixPixels[i], 8) - Channel(basePixels[i], 8);
            int blueDelta = Channel(mixPixels[i], 0) - Channel(basePixels[i], 0);
            warmShift |= redDelta > 0 && blueDelta < 0;
            coolShift |= blueDelta > 0 && greenDelta > 0;
        }

        await Assert.That(changed).IsGreaterThan(20);
        await Assert.That(changed).IsLessThan(basePixels.Length / 3);
        await Assert.That(mixDelta).IsGreaterThan(0L);
        await Assert.That(mixDelta * 4L).IsLessThan(balatroDelta * 3L);
        await Assert.That(warmShift).IsTrue();
        await Assert.That(coolShift).IsTrue();
        await Assert.That(opaque).IsTrue();
        await Assert.That(nearWhite).IsFalse();
    }

    [Test]
    public async Task BoopTilt_IsGentlerThanBalatro_AndIdleIsIdentity()
    {
        var idle = new MascotSceneParams { State = MascotVisualState.Idle };
        MascotStyleTransform mixIdle = MascotStyleMix.Transform(idle);
        await Assert.That(mixIdle.Tilt).IsEqualTo(0f);
        await Assert.That(mixIdle.ScaleX).IsEqualTo(1f);
        await Assert.That(mixIdle.ScaleY).IsEqualTo(1f);

        float[] times = [0f, 0.6f, 1.7f, 4.2f];
        foreach (float time in times)
        {
            var boop = new MascotSceneParams { State = MascotVisualState.Boop, Time = time };
            MascotStyleTransform mix = MascotStyleMix.Transform(boop);
            MascotStyleTransform balatro = MascotStyleBalatro.Transform(boop);
            await Assert.That(mix.Tilt).IsGreaterThan(0f);
            await Assert.That(mix.Tilt).IsLessThan(balatro.Tilt);
            await Assert.That(MathF.Abs(mix.ScaleX - 1f)).IsLessThan(MathF.Abs(balatro.ScaleX - 1f));
            await Assert.That(MathF.Abs(mix.ScaleY - 1f)).IsLessThan(MathF.Abs(balatro.ScaleY - 1f));

            var reduced = new MascotSceneParams
            {
                State = MascotVisualState.Boop,
                Time = time,
                ReducedMotion = true,
            };
            await Assert.That(MascotStyleMix.Transform(reduced).Tilt).IsGreaterThan(0f);
        }
    }

    [Test]
    public async Task Outline_IsDarkCrispOpaqueOnePixel_AcrossStyles()
    {
        const int size = 7;
        byte[] mask = new byte[size * size];
        for (int y = 2; y <= 4; y++)
        {
            for (int x = 2; x <= 4; x++)
            {
                mask[(y * size) + x] = 1;
            }
        }

        uint[] mixPixels = new uint[size * size];
        uint[] balatroPixels = new uint[size * size];
        uint[] celPixels = new uint[size * size];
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
        };
        MascotStyleMix.ApplySilhouette(mixPixels, mask, size, size, size, input);
        MascotStyleBalatro.ApplySilhouette(balatroPixels, mask, size, size, size, input);
        MascotStyleCel.ApplySilhouette(celPixels, mask, size, size, size, input);

        int outlined = 0;
        bool opaque = true;
        bool sameRgb = true;
        bool crispSinglePixel = true;
        uint outlineRgb = 0;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int index = (y * size) + x;
                if (mask[index] != 0)
                {
                    crispSinglePixel &= mixPixels[index] == 0u;
                    continue;
                }

                bool neighbor = false;
                for (int dy = -1; dy <= 1 && !neighbor; dy++)
                {
                    int ny = y + dy;
                    if (ny < 0 || ny >= size)
                    {
                        continue;
                    }

                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx;
                        if (nx < 0 || nx >= size)
                        {
                            continue;
                        }

                        if (mask[(ny * size) + nx] != 0)
                        {
                            neighbor = true;
                            break;
                        }
                    }
                }
                if (neighbor)
                {
                    uint argb = mixPixels[index];
                    opaque &= (argb >> 24) == 255u;
                    uint rgb = argb & 0x00FF_FFFFu;
                    if (outlined == 0)
                    {
                        outlineRgb = rgb;
                    }
                    else
                    {
                        sameRgb &= rgb == outlineRgb;
                    }

                    outlined++;
                }
                else
                {
                    crispSinglePixel &= mixPixels[index] == 0u;
                }
            }
        }

        uint balatroOutline = balatroPixels[(1 * size) + 2] & 0x00FF_FFFFu;
        uint celOutline = celPixels[(1 * size) + 2] & 0x00FF_FFFFu;
        float mixLum = MascotColorMath.Luminance(outlineRgb);
        float balatroLum = MascotColorMath.Luminance(balatroOutline);
        float celLum = MascotColorMath.Luminance(celOutline);

        await Assert.That(outlined).IsEqualTo(16);
        await Assert.That(opaque).IsTrue();
        await Assert.That(sameRgb).IsTrue();
        await Assert.That(crispSinglePixel).IsTrue();
        await Assert.That(IsNearWhite(outlineRgb)).IsFalse();
        await Assert.That(mixLum).IsLessThan(100f);
        await Assert.That(balatroLum).IsLessThan(100f);
        await Assert.That(celLum).IsLessThan(100f);
    }

    [Test]
    public async Task MicroTags_AreReadableGoldCyanWithMediumHighAlpha()
    {
        float alpha = MascotStyleMix.MicroTagAlpha;
        await Assert.That(alpha).IsGreaterThanOrEqualTo(0.85f);
        await Assert.That(alpha).IsLessThanOrEqualTo(0.95f);

        uint percentTag = MascotStyleMix.MicroTagColor(0xFFC45Au);
        uint checkTag = MascotStyleMix.MicroTagColor(0x10B981u);
        uint lightningTag = MascotStyleMix.MicroTagColor(0xFF8A1Eu);

        await Assert.That(MascotColorMath.Luminance(percentTag)).IsGreaterThan(120f);
        await Assert.That(MascotColorMath.Luminance(checkTag)).IsGreaterThan(120f);
        await Assert.That(MascotColorMath.Luminance(lightningTag)).IsGreaterThan(120f);
        await Assert.That(Channel(percentTag, 16)).IsGreaterThan(Channel(percentTag, 0));
        await Assert.That(Channel(lightningTag, 16)).IsGreaterThan(Channel(lightningTag, 0));
        await Assert.That(Channel(checkTag, 8)).IsGreaterThan(160);
        await Assert.That(Channel(checkTag, 0)).IsGreaterThan(140);
        await Assert.That(Channel(checkTag, 16)).IsLessThan(100);
    }

    [Test]
    public async Task HiResMix_HasNoWhiteFringeOrDirtyTransparentPixels()
    {
        var renderer = new MascotHiResRenderer(96, 64);
        foreach (MascotVisualState state in new[] { MascotVisualState.Idle, MascotVisualState.CacheJackpot })
        {
            var scene = new MascotHiResScene(
                MascotCandidateId.Portopus,
                state,
                Time: 0.6f,
                CacheHitRatio: state == MascotVisualState.CacheJackpot ? 0.92f : 0f,
                ArtStyle: MascotArtStyle.HarborMix);
            _ = renderer.Render(scene);
            await Assert.That(CountWhiteFringe(renderer.Pixels, renderer.Width, renderer.Height)).IsEqualTo(0);
            await Assert.That(CountDirtyTransparent(renderer.Pixels)).IsEqualTo(0);
        }
    }

    [Test]
    public async Task IdleSealRim_IsMutedBlueGrey_AndDoesNotReadAsWhiteOutline()
    {
        MascotColor idleRim = MascotPalette.RimColor(MascotVisualState.Idle);
        (byte r, byte g, byte b) = idleRim.RgbChannels;
        uint rimRgb = idleRim.Raw & 0x00FF_FFFFu;
        await Assert.That(idleRim).IsNotEqualTo(MascotPalette.White);
        await Assert.That(b).IsGreaterThan(r);
        await Assert.That((int)Math.Max(r, Math.Max(g, b))).IsLessThan(190);

        Vector3 litRimNormal = Vector3.Normalize(new Vector3(0.438f, 0.700f, 0f));
        Vector3[] sealBases =
        [
            new Vector3(0.42f, 0.56f, 0.68f),
            new Vector3(0.86f, 0.89f, 0.86f),
        ];
        foreach (Vector3 baseColor in sealBases)
        {
            uint litShade = MascotStyleMix.Shade(RimShadeInput(litRimNormal, baseColor, rimRgb));
            await Assert.That(MaxChannel(litShade)).IsLessThan(190);
        }

        Vector3 darkRimNormal = Vector3.Normalize(new Vector3(0.9799f, 0f, 0.2f));
        uint darkShade = MascotStyleMix.Shade(RimShadeInput(
            darkRimNormal,
            new Vector3(0.42f, 0.56f, 0.68f) * MascotStyleKit.CelLevel(0),
            rimRgb));
        await Assert.That(IsNearWhite(darkShade & 0x00FF_FFFFu)).IsFalse();
        await Assert.That(Channel(darkShade, 0)).IsLessThan(150);
    }

    private static MascotShadeInput RimShadeInput(Vector3 normal, Vector3 baseColor, uint rimRgb) => new()
    {
        BaseColor = baseColor,
        Normal = normal,
        RimRgb = rimRgb,
        Gloss = 9f,
        SpecularStrength = 0.18f,
        Brightness = 1f,
        Emissive = false,
        PixelX = 0,
        PixelY = 0,
        Time = 0.6f,
        State = MascotVisualState.Idle,
    };

    private static MascotShadeInput CreateShadeInput(float lit, int x, int y)
    {
        float diffuse = (lit - 0.12f) / 0.88f;
        float tangentScale = MathF.Sqrt(MathF.Max(0f, 1f - (diffuse * diffuse)));
        Vector3 normal = Vector3.Normalize((Light * diffuse) + (Tangent * tangentScale));
        return new MascotShadeInput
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
    }

    private static uint[] SampleShadeGrid(MascotArtStyle style, float lit)
    {
        uint[] colors = new uint[16];
        int index = 0;
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                colors[index++] = MascotStyleKernel.Shade(style, CreateShadeInput(lit, x, y));
            }
        }

        return colors;
    }

    private static bool AllEqual(uint[] values, uint expected)
    {
        for (int i = 0; i < values.Length; i++)
        {
            if (values[i] != expected)
            {
                return false;
            }
        }

        return true;
    }

    private static int CountDistinct(uint[] values)
    {
        int distinct = 0;
        for (int i = 0; i < values.Length; i++)
        {
            bool seen = false;
            for (int j = 0; j < i; j++)
            {
                if (values[j] == values[i])
                {
                    seen = true;
                    break;
                }
            }

            if (!seen)
            {
                distinct++;
            }
        }

        return distinct;
    }

    private static bool HasAnyDifferent(uint[] a, uint[] b)
    {
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] != b[i])
            {
                return true;
            }
        }

        return false;
    }

    private static ulong RenderHash(MascotArtStyle style, MascotVisualState state)
    {
        var renderer = new MascotHiResRenderer(96, 64);
        var scene = new MascotHiResScene(
            MascotCandidateId.Portopus,
            state,
            Time: 0.6f,
            CacheHitRatio: state == MascotVisualState.CacheJackpot ? 0.92f : 0f,
            ArtStyle: style);
        _ = renderer.Render(scene);
        return renderer.FrameHash;
    }

    private static int Channel(uint argb, int shift) => (int)((argb >> shift) & 0xFFu);

    private static int MaxChannel(uint argb) =>
        Math.Max(Channel(argb, 16), Math.Max(Channel(argb, 8), Channel(argb, 0)));

    private static long ChannelDelta(uint a, uint b)
    {
        long delta = Math.Abs(Channel(a, 16) - Channel(b, 16));
        delta += Math.Abs(Channel(a, 8) - Channel(b, 8));
        delta += Math.Abs(Channel(a, 0) - Channel(b, 0));
        return delta;
    }

    private static bool IsNearWhite(uint rgb) =>
        Channel(rgb, 16) >= 190 && Channel(rgb, 8) >= 190 && Channel(rgb, 0) >= 190;

    private static int CountWhiteFringe(ReadOnlySpan<uint> pixels, int width, int height)
    {
        int fringe = 0;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int index = (y * width) + x;
                uint argb = pixels[index];
                uint alpha = argb >> 24;
                if (alpha == 0 || alpha == 255)
                {
                    continue;
                }

                if (!IsNearWhite(argb & 0x00FF_FFFFu))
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

    private static int CountDirtyTransparent(ReadOnlySpan<uint> pixels)
    {
        int dirty = 0;
        for (int i = 0; i < pixels.Length; i++)
        {
            if ((pixels[i] >> 24) == 0 && pixels[i] != 0)
            {
                dirty++;
            }
        }

        return dirty;
    }
}
