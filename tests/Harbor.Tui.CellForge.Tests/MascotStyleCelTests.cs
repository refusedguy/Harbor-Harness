using System;
using System.Numerics;
using Harbor.Tui.CellForge.Brand;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// HarborCel profile contract: crisp four-step shading, no ordered Bayer
/// dithering, colored rim and outline, clean specular and alpha, and a
/// restrained CacheJackpot glint.
/// </summary>
[NotInParallel]
public sealed class MascotStyleCelTests
{
    private static readonly Vector3 Light = Vector3.Normalize(new Vector3(-0.45f, 0.72f, 0.58f));
    private static readonly Vector3 Tangent = Vector3.Normalize(new Vector3(0f, -0.58f, 0.72f));
    private static readonly Vector3 Half = Vector3.Normalize(Light + Vector3.UnitZ);
    private static readonly Vector3 HalfTangent = Vector3.Normalize(Vector3.Cross(Half, Vector3.UnitY));
    private static readonly Vector3 BaseColor = new(0.52f, 0.64f, 0.76f);

    [Test]
    public async Task CelShade_HasNoBayerPattern_OnShadowBoundaryNeighbors()
    {
        Vector3 normal = NormalForDiffuse(0.4318f);
        uint firstCel = 0;
        uint firstBalatro = 0;
        bool celConstant = true;
        bool celOpaque = true;
        bool balatroVaries = false;
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                MascotShadeInput input = MakeInput(normal, x, y);
                uint cel = MascotStyleCel.Shade(input);
                uint balatro = MascotStyleBalatro.Shade(input);
                celOpaque &= (cel >> 24) == 255u;
                if (x == 0 && y == 0)
                {
                    firstCel = cel;
                    firstBalatro = balatro;
                }
                else
                {
                    celConstant &= cel == firstCel;
                    balatroVaries |= balatro != firstBalatro;
                }
            }
        }

        uint shifted = MascotStyleCel.Shade(MakeInput(normal, 37, 19));
        uint repeated = MascotStyleCel.Shade(MakeInput(normal, 2, 3));
        uint repeatedAgain = MascotStyleCel.Shade(MakeInput(normal, 2, 3));
        await Assert.That(celConstant).IsTrue();
        await Assert.That(celOpaque).IsTrue();
        await Assert.That(shifted).IsEqualTo(firstCel);
        await Assert.That(repeated).IsEqualTo(repeatedAgain);
        await Assert.That(balatroVaries).IsTrue();
    }

    [Test]
    public async Task CelShade_UsesFourCrispReadableBands()
    {
        uint band0 = ShadeBand(0.05f);
        uint band1 = ShadeBand(0.28f);
        uint band2 = ShadeBand(0.55f);
        uint band3 = ShadeBand(0.90f);

        await Assert.That(band0).IsNotEqualTo(band1);
        await Assert.That(band1).IsNotEqualTo(band2);
        await Assert.That(band2).IsNotEqualTo(band3);

        int lum0 = LumaSum(band0);
        int lum1 = LumaSum(band1);
        int lum2 = LumaSum(band2);
        int lum3 = LumaSum(band3);
        await Assert.That(lum0).IsLessThan(lum1);
        await Assert.That(lum1).IsLessThan(lum2);
        await Assert.That(lum2).IsLessThan(lum3);
        await Assert.That(lum3).IsGreaterThan(lum0 * 3);

        await Assert.That(ShadeBand(0.48f)).IsEqualTo(band2);
        await Assert.That(ShadeBand(0.65f)).IsEqualTo(band2);
        await Assert.That(ShadeBand(0.22f)).IsEqualTo(band1);
        await Assert.That(ShadeBand(0.38f)).IsEqualTo(band1);
        await Assert.That(band0 >> 24).IsEqualTo(255u);
        await Assert.That(band3 >> 24).IsEqualTo(255u);
    }

    [Test]
    public async Task CelShade_GivesCrispGlossAndColoredRim()
    {
        Vector3 glassBase = new(0.02f, 0.07f, 0.12f);
        Vector3 offNormal = NormalForHalfDot(0.80f);
        uint glassOn = MascotStyleCel.Shade(MakeInput(Half, 0, 0, glassBase, gloss: 64f, specular: 1.05f));
        uint glassOff = MascotStyleCel.Shade(MakeInput(offNormal, 0, 0, glassBase, gloss: 64f, specular: 1.05f));
        await Assert.That(LumaSum(glassOn)).IsGreaterThan(LumaSum(glassOff) + 300);
        await Assert.That(LumaSum(glassOff)).IsLessThan(120);
        await Assert.That(glassOn >> 24).IsEqualTo(255u);

        Vector3 eyeBase = new(0.78f, 0.97f, 1f);
        uint eyeOn = MascotStyleCel.Shade(MakeInput(Half, 0, 0, eyeBase, emissive: true, gloss: 7f, specular: 0.16f));
        uint eyeOff = MascotStyleCel.Shade(MakeInput(offNormal, 0, 0, eyeBase, emissive: true, gloss: 7f, specular: 0.16f));
        await Assert.That(LumaSum(eyeOn)).IsGreaterThan(LumaSum(eyeOff) + 15);
        await Assert.That(RgbOf(eyeOn, 0)).IsGreaterThan(RgbOf(eyeOff, 0) + 20);
        await Assert.That(eyeOn >> 24).IsEqualTo(255u);

        Vector3 baseColor = new(0.4f, 0.5f, 0.6f);
        Vector3 rimNormal = Vector3.Normalize(new Vector3(0.9799f, 0f, 0.2f));
        Vector3 frontShadow = Vector3.Normalize(new Vector3(0.9f, 0f, 0.43589f));
        uint rimmed = MascotStyleCel.Shade(MakeInput(rimNormal, 0, 0, baseColor));
        uint plain = MascotStyleCel.Shade(MakeInput(frontShadow, 0, 0, baseColor));
        await Assert.That(rimmed).IsNotEqualTo(plain);
        await Assert.That(LumaSum(rimmed)).IsGreaterThan(LumaSum(plain));
        await Assert.That(RgbOf(rimmed, 2)).IsGreaterThan(RgbOf(rimmed, 0) + 40);
        await Assert.That(rimmed >> 24).IsEqualTo(255u);

        uint whiteRim = MascotStyleCel.Shade(MakeInput(rimNormal, 0, 0, baseColor, rimRgb: 0xE2E8F0u));
        await Assert.That(IsNearWhite(whiteRim)).IsFalse();
    }

    [Test]
    public async Task CelShade_DiffersFromBalatroAndMix_AndKeepsIdentityTransform()
    {
        MascotShadeInput input = MakeInput(NormalForDiffuse(0.90f), 1, 2);
        uint cel = MascotStyleCel.Shade(input);
        uint balatro = MascotStyleBalatro.Shade(input);
        uint mix = MascotStyleMix.Shade(input);
        await Assert.That(cel).IsNotEqualTo(balatro);
        await Assert.That(cel).IsNotEqualTo(mix);

        var boop = new MascotSceneParams { State = MascotVisualState.Boop };
        MascotStyleTransform transform = MascotStyleCel.Transform(boop);
        await Assert.That(transform.Tilt).IsEqualTo(0f);
        await Assert.That(transform.ScaleX).IsEqualTo(1f);
        await Assert.That(transform.ScaleY).IsEqualTo(1f);
    }

    [Test]
    public async Task Outline_IsCrispColoredOpaqueAndNotWhite()
    {
        const int size = 7;
        uint[] pixels = new uint[size * size];
        byte[] hitMask = new byte[size * size];
        for (int y = 2; y <= 4; y++)
        {
            for (int x = 2; x <= 4; x++)
            {
                pixels[(y * size) + x] = 0xFF203040u;
                hitMask[(y * size) + x] = 1;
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
        };
        MascotStyleCel.ApplySilhouette(pixels.AsSpan(), hitMask.AsSpan(), size, size, size, input);
        int outlineCount = 0;
        int untouched = 0;
        int defects = 0;
        uint outlineRgb = 0;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int index = (y * size) + x;
                if (hitMask[index] != 0)
                {
                    if (pixels[index] != 0xFF203040u) defects++;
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

                        if (hitMask[(ny * size) + nx] != 0)
                        {
                            neighbor = true;
                            break;
                        }
                    }
                }
                if (neighbor)
                {
                    if ((pixels[index] >> 24) != 255u) defects++;
                    uint rgb = pixels[index] & 0x00FF_FFFFu;
                    if (outlineCount == 0) outlineRgb = rgb;
                    else if (rgb != outlineRgb) defects++;
                    outlineCount++;
                }
                else if (pixels[index] == 0u)
                {
                    untouched++;
                }
            }
        }

        await Assert.That(outlineCount).IsEqualTo(16);
        await Assert.That(defects).IsEqualTo(0);
        await Assert.That(untouched).IsEqualTo(24);
        await Assert.That(RgbOf(outlineRgb, 2)).IsGreaterThan(RgbOf(outlineRgb, 0) + 30);
        await Assert.That(IsNearWhite(outlineRgb)).IsFalse();

        uint[] whitePixels = new uint[size * size];
        byte[] whiteMask = new byte[size * size];
        for (int y = 2; y <= 4; y++)
        {
            for (int x = 2; x <= 4; x++)
            {
                whitePixels[(y * size) + x] = 0xFF203040u;
                whiteMask[(y * size) + x] = 1;
            }
        }

        input.RimRgb = 0xE2E8F0u;
        MascotStyleCel.ApplySilhouette(whitePixels.AsSpan(), whiteMask.AsSpan(), size, size, size, input);
        uint whiteOutline = whitePixels[(2 * size) + 1];
        await Assert.That(whiteOutline >> 24).IsEqualTo(255u);
        await Assert.That(IsNearWhite(whiteOutline & 0x00FF_FFFFu)).IsFalse();
    }

    [Test]
    public async Task CacheJackpotGlint_IsRestrainedDeterministicAndWeakerThanBalatro()
    {
        const int size = 24;
        const uint basePixel = 0xFF4A6A8Au;
        uint[] celPixels = FillPixels(size, basePixel);
        uint[] balatroPixels = FillPixels(size, basePixel);
        uint[] idlePixels = FillPixels(size, basePixel);
        byte[] hitMask = new byte[size * size];
        Array.Fill(hitMask, (byte)1);
        var jackpot = new MascotFigurePostInput
        {
            Candidate = MascotCandidateId.Portopus,
            State = MascotVisualState.CacheJackpot,
            Time = 0.6f,
            ReducedMotion = false,
            RimRgb = 0x10B981u,
            Brightness = 1f,
            Width = size,
            Height = size,
            SceneHeight = size,
            FrameScale = 1f,
            FrameTranslateY = 0f,
        };
        MascotStyleCel.ApplyFigurePost(celPixels.AsSpan(), hitMask.AsSpan(), size, size, size, jackpot);
        MascotStyleBalatro.ApplyFigurePost(balatroPixels.AsSpan(), hitMask.AsSpan(), size, size, size, jackpot);
        MascotFigurePostInput idle = jackpot;
        idle.State = MascotVisualState.Idle;
        MascotStyleCel.ApplyFigurePost(idlePixels.AsSpan(), hitMask.AsSpan(), size, size, size, idle);

        int celChanged = 0;
        int celMaxDelta = 0;
        int balatroMaxDelta = 0;
        int alphaDefects = 0;
        int idleDefects = 0;
        for (int i = 0; i < celPixels.Length; i++)
        {
            celMaxDelta = Math.Max(celMaxDelta, MaxChannelDelta(celPixels[i], basePixel));
            balatroMaxDelta = Math.Max(balatroMaxDelta, MaxChannelDelta(balatroPixels[i], basePixel));
            if (celPixels[i] != basePixel)
            {
                celChanged++;
                if ((celPixels[i] >> 24) != 255u) alphaDefects++;
            }

            if (idlePixels[i] != basePixel) idleDefects++;
        }

        await Assert.That(celChanged).IsGreaterThan(0);
        await Assert.That(celMaxDelta).IsGreaterThan(0);
        await Assert.That(celMaxDelta).IsLessThanOrEqualTo(48);
        await Assert.That(balatroMaxDelta).IsGreaterThan(celMaxDelta);
        await Assert.That(alphaDefects).IsEqualTo(0);
        await Assert.That(idleDefects).IsEqualTo(0);

        uint[] reducedA = FillPixels(size, basePixel);
        uint[] reducedB = FillPixels(size, basePixel);
        MascotFigurePostInput reducedAInput = jackpot;
        reducedAInput.ReducedMotion = true;
        reducedAInput.Time = 0f;
        MascotFigurePostInput reducedBInput = jackpot;
        reducedBInput.ReducedMotion = true;
        reducedBInput.Time = 11.3f;
        MascotStyleCel.ApplyFigurePost(reducedA.AsSpan(), hitMask.AsSpan(), size, size, size, reducedAInput);
        MascotStyleCel.ApplyFigurePost(reducedB.AsSpan(), hitMask.AsSpan(), size, size, size, reducedBInput);
        bool reducedEqual = true;
        for (int i = 0; i < reducedA.Length; i++)
        {
            reducedEqual &= reducedA[i] == reducedB[i];
        }

        await Assert.That(reducedEqual).IsTrue();
    }

    [Test]
    public async Task CelRender_KeepsCleanAlphaAndNoWhiteFringe()
    {
        var renderer = new MascotHiResRenderer(96, 64);
        var scene = new MascotHiResScene(
            MascotCandidateId.Portopus,
            MascotVisualState.CacheJackpot,
            Time: 0.6f,
            CacheHitRatio: 0.92f,
            ArtStyle: MascotArtStyle.HarborCel);
        await Assert.That(renderer.Render(scene)).IsTrue();
        uint[] pixels = renderer.Pixels.ToArray();
        int width = renderer.Width;
        int height = renderer.Height;
        int dirtyTransparent = 0;
        int fringe = 0;
        int opaque = 0;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int index = (y * width) + x;
                uint argb = pixels[index];
                uint alpha = argb >> 24;
                if (alpha == 0)
                {
                    if (argb != 0) dirtyTransparent++;
                    continue;
                }

                if (alpha == 255)
                {
                    opaque++;
                    continue;
                }

                uint rgb = argb & 0x00FF_FFFFu;
                if (!IsNearWhite(rgb)) continue;
                bool boundary = (x == 0 || (pixels[index - 1] >> 24) == 0)
                    || (x + 1 >= width || (pixels[index + 1] >> 24) == 0)
                    || (y == 0 || (pixels[index - width] >> 24) == 0)
                    || (y + 1 >= height || (pixels[index + width] >> 24) == 0);
                if (boundary) fringe++;
            }
        }

        await Assert.That(dirtyTransparent).IsEqualTo(0);
        await Assert.That(fringe).IsEqualTo(0);
        await Assert.That(opaque).IsGreaterThan(0);
    }

    [Test]
    public async Task MicroTags_KeepReadableAccentColorAndCleanAlpha()
    {
        uint[] bases = [0xFFC45Au, 0x10B981u, 0xFF8A1Eu];
        for (int i = 0; i < bases.Length; i++)
        {
            uint baseRgb = bases[i];
            uint cel = MascotStyleCel.MicroTagColor(baseRgb);
            uint balatro = MascotStyleBalatro.MicroTagColor(baseRgb);
            uint mix = MascotStyleMix.MicroTagColor(baseRgb);
            await Assert.That(cel).IsEqualTo(baseRgb);
            await Assert.That(cel).IsNotEqualTo(balatro);
            await Assert.That(cel).IsNotEqualTo(mix);
        }

        await Assert.That(MascotStyleCel.MicroTagAlpha).IsGreaterThan(0.8f);
        await Assert.That(MascotStyleCel.MicroTagAlpha).IsLessThanOrEqualTo(1f);
    }

    private static Vector3 NormalForDiffuse(float diffuse)
    {
        float side = MathF.Sqrt(MathF.Max(0f, 1f - (diffuse * diffuse)));
        return Vector3.Normalize((Light * diffuse) + (Tangent * side));
    }

    private static Vector3 NormalForHalfDot(float value)
    {
        float side = MathF.Sqrt(MathF.Max(0f, 1f - (value * value)));
        return Vector3.Normalize((Half * value) + (HalfTangent * side));
    }

    private static uint ShadeBand(float diffuse) => MascotStyleCel.Shade(MakeInput(NormalForDiffuse(diffuse), 0, 0));

    private static MascotShadeInput MakeInput(
        Vector3 normal,
        int x,
        int y,
        Vector3? baseColor = null,
        bool emissive = false,
        float gloss = 12f,
        float specular = 0f,
        uint rimRgb = 0x38BDF8u) => new()
        {
            BaseColor = baseColor ?? BaseColor,
            Normal = normal,
            RimRgb = rimRgb,
            Gloss = gloss,
            SpecularStrength = specular,
            Brightness = 1f,
            Emissive = emissive,
            PixelX = x,
            PixelY = y,
            Time = 0.6f,
            State = MascotVisualState.Idle,
        };

    private static uint[] FillPixels(int size, uint pixel)
    {
        uint[] pixels = new uint[size * size];
        Array.Fill(pixels, pixel);
        return pixels;
    }

    private static int RgbOf(uint argb, int channel) => channel switch
    {
        0 => (int)((argb >> 16) & 0xFFu),
        1 => (int)((argb >> 8) & 0xFFu),
        _ => (int)(argb & 0xFFu),
    };

    private static int LumaSum(uint argb) => RgbOf(argb, 0) + RgbOf(argb, 1) + RgbOf(argb, 2);

    private static int MaxChannelDelta(uint a, uint b)
    {
        int dr = Math.Abs(RgbOf(a, 0) - RgbOf(b, 0));
        int dg = Math.Abs(RgbOf(a, 1) - RgbOf(b, 1));
        int db = Math.Abs(RgbOf(a, 2) - RgbOf(b, 2));
        return Math.Max(dr, Math.Max(dg, db));
    }

    private static bool IsNearWhite(uint rgb) =>
        RgbOf(rgb, 0) >= 190 && RgbOf(rgb, 1) >= 190 && RgbOf(rgb, 2) >= 190;
}
