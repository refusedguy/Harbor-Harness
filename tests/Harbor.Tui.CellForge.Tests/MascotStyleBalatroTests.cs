using System;
using System.Numerics;
using Harbor.Tui.CellForge.Brand;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// BalatroArcade art-direction contract: ordered Bayer shadow boundaries,
/// crisp 1px ink silhouette, CacheJackpot foil, Boop card squash and bright
/// arcade micro-tags.
/// </summary>
public sealed class MascotStyleBalatroTests
{
    [Test]
    public async Task Shade_OrderedBayerInShadowBoundary_IsCrispInHighlight()
    {
        Vector3 light = Vector3.Normalize(new Vector3(-0.45f, 0.72f, 0.58f));
        Vector3 tangent = Vector3.Normalize(new Vector3(0f, -0.58f, 0.72f));
        Vector3 boundaryNormal = Vector3.Normalize((light * 0.4318f) + (tangent * 0.90199f));
        uint[] cel = new uint[16];
        uint[] balatro = new uint[16];
        int index = 0;
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                MascotShadeInput input = CreateShadeInput(boundaryNormal, x, y);
                cel[index] = MascotStyleKernel.Shade(MascotArtStyle.HarborCel, input);
                balatro[index] = MascotStyleKernel.Shade(MascotArtStyle.BalatroArcade, input);
                index++;
            }
        }

        uint celFirst = cel[0];
        uint colorA = balatro[0];
        uint colorB = 0;
        bool foundB = false;
        bool tooManyColors = false;
        for (int i = 0; i < cel.Length; i++)
        {
            await Assert.That(cel[i]).IsEqualTo(celFirst);
            if (balatro[i] == colorA)
            {
                continue;
            }

            if (!foundB)
            {
                colorB = balatro[i];
                foundB = true;
            }
            else if (balatro[i] != colorB)
            {
                tooManyColors = true;
            }
        }

        await Assert.That(foundB).IsTrue();
        await Assert.That(tooManyColors).IsFalse();
        float lumaA = MascotColorMath.Luminance(colorA & 0x00FF_FFFFu);
        float lumaB = MascotColorMath.Luminance(colorB & 0x00FF_FFFFu);
        uint lighter = lumaA > lumaB ? colorA : colorB;
        uint darker = lumaA > lumaB ? colorB : colorA;
        float contrast = MathF.Abs(lumaA - lumaB);
        await Assert.That(contrast).IsGreaterThan(20f);

        int lightCount = 0;
        int darkCount = 0;
        bool ordered = true;
        index = 0;
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                bool expectedLight = MascotStyleKit.BayerOffset(x, y) > 0f;
                bool actualLight = balatro[index] == lighter;
                ordered &= expectedLight == actualLight;
                if (actualLight)
                {
                    lightCount++;
                }
                else
                {
                    darkCount++;
                }

                index++;
            }
        }

        await Assert.That(ordered).IsTrue();
        await Assert.That(lightCount).IsEqualTo(8);
        await Assert.That(darkCount).IsEqualTo(8);
        await Assert.That(darker == lighter).IsFalse();

        Vector3 highlightNormal = Vector3.Normalize((light * 0.83f) + (tangent * 0.5578f));
        uint highlightFirst = 0;
        bool highlightConstant = true;
        index = 0;
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                MascotShadeInput input = CreateShadeInput(highlightNormal, x, y);
                uint color = MascotStyleKernel.Shade(MascotArtStyle.BalatroArcade, input);
                if (index == 0)
                {
                    highlightFirst = color;
                }
                else
                {
                    highlightConstant &= color == highlightFirst;
                }

                index++;
            }
        }

        await Assert.That(highlightConstant).IsTrue();
    }

    [Test]
    public async Task Silhouette_IsCrispOnePixelInkOutline_WithoutWhiteFringe()
    {
        const int width = 16;
        const int height = 12;
        const int stride = 16;
        uint[] pixels = new uint[width * height];
        byte[] mask = new byte[width * height];
        for (int y = 4; y < 8; y++)
        {
            for (int x = 6; x < 10; x++)
            {
                int index = (y * stride) + x;
                pixels[index] = 0xFFFF_FFFFu;
                mask[index] = 1;
            }
        }

        MascotSilhouetteInput input = new()
        {
            Candidate = MascotCandidateId.Portopus,
            State = MascotVisualState.Idle,
            Time = 0.6f,
            ReducedMotion = false,
            RimRgb = 0xE2E8F0u,
            Width = width,
            Height = height,
            SceneHeight = height,
        };
        MascotStyleKernel.ApplySilhouette(
            MascotArtStyle.BalatroArcade,
            pixels,
            mask,
            width,
            height,
            stride,
            input);

        int outlineCount = 0;
        bool outlineComplete = true;
        bool outlineTight = true;
        bool outlineOpaque = true;
        bool outlineNotWhite = true;
        bool outlinePops = true;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int index = (y * stride) + x;
                if (mask[index] != 0)
                {
                    continue;
                }

                bool adjacent = false;
                for (int dy = -1; dy <= 1 && !adjacent; dy++)
                {
                    int ny = y + dy;
                    if (ny < 0 || ny >= height)
                    {
                        continue;
                    }

                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx;
                        if (nx < 0 || nx >= width)
                        {
                            continue;
                        }

                        if (mask[(ny * stride) + nx] != 0)
                        {
                            adjacent = true;
                            break;
                        }
                    }
                }
                uint argb = pixels[index];
                if (adjacent)
                {
                    outlineCount++;
                    if (argb == 0)
                    {
                        outlineComplete = false;
                        continue;
                    }

                    outlineOpaque &= (argb >> 24) == 255u;
                    uint rgb = argb & 0x00FF_FFFFu;
                    outlineNotWhite &= !IsNearWhite(rgb);
                    outlinePops &= MaxChannel(rgb) >= 40;
                }
                else if (argb != 0)
                {
                    outlineTight = false;
                }
            }
        }

        await Assert.That(outlineCount).IsEqualTo(20);
        await Assert.That(outlineComplete).IsTrue();
        await Assert.That(outlineTight).IsTrue();
        await Assert.That(outlineOpaque).IsTrue();
        await Assert.That(outlineNotWhite).IsTrue();
        await Assert.That(outlinePops).IsTrue();
        await Assert.That(pixels[(5 * stride) + 7]).IsEqualTo(0xFFFF_FFFFu);
    }

    [Test]
    public async Task Foil_MovesGoldCyanMagentaOnCacheJackpot_WhileCelStaysFlat()
    {
        const int width = 32;
        const int height = 24;
        const int stride = 32;
        const uint basePixel = 0xFF_7E8A98u;
        byte[] mask = BuildMask(width, height, stride);
        uint[] idleBalatro = FillSprite(width, height, stride, basePixel);
        uint[] jackpotBalatro = FillSprite(width, height, stride, basePixel);
        uint[] repeatBalatro = FillSprite(width, height, stride, basePixel);
        uint[] laterBalatro = FillSprite(width, height, stride, basePixel);
        uint[] reducedA = FillSprite(width, height, stride, basePixel);
        uint[] reducedB = FillSprite(width, height, stride, basePixel);
        uint[] idleCel = FillSprite(width, height, stride, basePixel);
        uint[] jackpotCel = FillSprite(width, height, stride, basePixel);
        uint[] successBalatro = FillSprite(width, height, stride, basePixel);

        MascotStyleKernel.ApplyFigurePost(
            MascotArtStyle.BalatroArcade,
            idleBalatro,
            mask,
            width,
            height,
            stride,
            FigureInput(MascotVisualState.Idle, 0.6f, false));
        MascotStyleKernel.ApplyFigurePost(
            MascotArtStyle.BalatroArcade,
            jackpotBalatro,
            mask,
            width,
            height,
            stride,
            FigureInput(MascotVisualState.CacheJackpot, 0.6f, false));
        MascotStyleKernel.ApplyFigurePost(
            MascotArtStyle.BalatroArcade,
            repeatBalatro,
            mask,
            width,
            height,
            stride,
            FigureInput(MascotVisualState.CacheJackpot, 0.6f, false));
        MascotStyleKernel.ApplyFigurePost(
            MascotArtStyle.BalatroArcade,
            laterBalatro,
            mask,
            width,
            height,
            stride,
            FigureInput(MascotVisualState.CacheJackpot, 1.4f, false));
        MascotStyleKernel.ApplyFigurePost(
            MascotArtStyle.BalatroArcade,
            reducedA,
            mask,
            width,
            height,
            stride,
            FigureInput(MascotVisualState.CacheJackpot, 0.2f, true));
        MascotStyleKernel.ApplyFigurePost(
            MascotArtStyle.BalatroArcade,
            reducedB,
            mask,
            width,
            height,
            stride,
            FigureInput(MascotVisualState.CacheJackpot, 1.7f, true));
        MascotStyleKernel.ApplyFigurePost(
            MascotArtStyle.HarborCel,
            idleCel,
            mask,
            width,
            height,
            stride,
            FigureInput(MascotVisualState.Idle, 0.6f, false));
        MascotStyleKernel.ApplyFigurePost(
            MascotArtStyle.HarborCel,
            jackpotCel,
            mask,
            width,
            height,
            stride,
            FigureInput(MascotVisualState.CacheJackpot, 0.6f, false));
        MascotStyleKernel.ApplyFigurePost(
            MascotArtStyle.BalatroArcade,
            successBalatro,
            mask,
            width,
            height,
            stride,
            FigureInput(MascotVisualState.Success, 0.6f, false));

        int changed = 0;
        int redLift = 0;
        int greenLift = 0;
        int blueLift = 0;
        int idleChanges = 0;
        int repeatMismatch = 0;
        int laterDifferences = 0;
        int reducedMismatch = 0;
        int idleCelChanges = 0;
        int jackpotCelChanges = 0;
        int successChanges = 0;
        int alphaErrors = 0;
        int baseR = (int)((basePixel >> 16) & 0xFFu);
        int baseG = (int)((basePixel >> 8) & 0xFFu);
        int baseB = (int)(basePixel & 0xFFu);
        for (int i = 0; i < jackpotBalatro.Length; i++)
        {
            uint pixel = jackpotBalatro[i];
            if ((pixel >> 24) != 255u)
            {
                alphaErrors++;
            }

            if (pixel != basePixel)
            {
                changed++;
                uint rgb = pixel & 0x00FF_FFFFu;
                if ((int)((rgb >> 16) & 0xFFu) > baseR + 12)
                {
                    redLift++;
                }

                if ((int)((rgb >> 8) & 0xFFu) > baseG + 12)
                {
                    greenLift++;
                }

                if ((int)(rgb & 0xFFu) > baseB + 12)
                {
                    blueLift++;
                }
            }

            idleChanges += idleBalatro[i] != basePixel ? 1 : 0;
            repeatMismatch += repeatBalatro[i] != pixel ? 1 : 0;
            laterDifferences += laterBalatro[i] != pixel ? 1 : 0;
            reducedMismatch += reducedA[i] != reducedB[i] ? 1 : 0;
            idleCelChanges += idleCel[i] != basePixel ? 1 : 0;
            jackpotCelChanges += jackpotCel[i] != basePixel ? 1 : 0;
            successChanges += successBalatro[i] != basePixel ? 1 : 0;
        }

        await Assert.That(changed).IsGreaterThan(12);
        await Assert.That(changed).IsLessThan((width * height) / 3);
        await Assert.That(redLift).IsGreaterThan(3);
        await Assert.That(greenLift).IsGreaterThan(3);
        await Assert.That(blueLift).IsGreaterThan(3);
        await Assert.That(idleChanges).IsEqualTo(0);
        await Assert.That(repeatMismatch).IsEqualTo(0);
        await Assert.That(laterDifferences).IsGreaterThan(12);
        await Assert.That(reducedMismatch).IsEqualTo(0);
        await Assert.That(idleCelChanges).IsEqualTo(0);
        await Assert.That(jackpotCelChanges).IsGreaterThan(0);
        await Assert.That(successChanges).IsGreaterThan(0);
        await Assert.That(alphaErrors).IsEqualTo(0);
    }

    [Test]
    public async Task BoopTransform_AddsCardTiltAndSquash_WhileIdleStaysIdentity()
    {
        MascotStyleTransform idle = MascotStyleBalatro.Transform(new MascotSceneParams
        {
            State = MascotVisualState.Idle,
            Time = 1.25f,
        });
        await Assert.That(idle.Tilt).IsEqualTo(0f);
        await Assert.That(idle.ScaleX).IsEqualTo(1f);
        await Assert.That(idle.ScaleY).IsEqualTo(1f);

        MascotStyleTransform jackpot = MascotStyleBalatro.Transform(new MascotSceneParams
        {
            State = MascotVisualState.CacheJackpot,
            Time = 1.25f,
        });
        await Assert.That(jackpot.Tilt).IsEqualTo(0f);

        bool alwaysTilted = true;
        bool inSquashRange = true;
        bool variesWithTime = false;
        float firstTilt = 0f;
        for (int i = 0; i <= 20; i++)
        {
            float time = i * 0.17f;
            MascotStyleTransform boop = MascotStyleBalatro.Transform(new MascotSceneParams
            {
                State = MascotVisualState.Boop,
                Time = time,
            });
            alwaysTilted &= boop.Tilt > 0f;
            inSquashRange &= boop.ScaleX > 0.9f && boop.ScaleX < 1.2f && boop.ScaleY > 0.8f && boop.ScaleY < 1.1f;
            if (i == 0)
            {
                firstTilt = boop.Tilt;
            }
            else if (MathF.Abs(boop.Tilt - firstTilt) > 1e-4f)
            {
                variesWithTime = true;
            }
        }

        await Assert.That(alwaysTilted).IsTrue();
        await Assert.That(inSquashRange).IsTrue();
        await Assert.That(variesWithTime).IsTrue();

        MascotStyleTransform reducedA = MascotStyleBalatro.Transform(new MascotSceneParams
        {
            State = MascotVisualState.Boop,
            Time = 0.2f,
            ReducedMotion = true,
        });
        MascotStyleTransform reducedB = MascotStyleBalatro.Transform(new MascotSceneParams
        {
            State = MascotVisualState.Boop,
            Time = 1.7f,
            ReducedMotion = true,
        });
        await Assert.That(reducedA.Tilt).IsGreaterThan(0f);
        await Assert.That(reducedA.Tilt).IsEqualTo(reducedB.Tilt);
        await Assert.That(reducedA.ScaleX).IsEqualTo(reducedB.ScaleX);
        await Assert.That(reducedA.ScaleY).IsEqualTo(reducedB.ScaleY);
    }

    [Test]
    public async Task MicroTags_UseBrightArcadeColors_AndHighAlpha()
    {
        float alpha = MascotStyleBalatro.MicroTagAlpha;
        await Assert.That(alpha >= 0.9f).IsTrue();
        await Assert.That(alpha).IsEqualTo(1f);

        uint gold = MascotStyleBalatro.MicroTagColor(MascotMicroTags.BaseColor(MascotParticleKind.MicroTagPercent));
        uint cyan = MascotStyleBalatro.MicroTagColor(MascotMicroTags.BaseColor(MascotParticleKind.MicroTagCheck));
        uint white = MascotStyleBalatro.MicroTagColor(MascotMicroTags.BaseColor(MascotParticleKind.MicroTagLightning));
        float backgroundLuma = MascotColorMath.Luminance(0x070B12u);
        await Assert.That(MascotColorMath.Luminance(gold) - backgroundLuma).IsGreaterThan(180f);
        await Assert.That(MascotColorMath.Luminance(cyan) - backgroundLuma).IsGreaterThan(160f);
        await Assert.That(MascotColorMath.Luminance(white) - backgroundLuma).IsGreaterThan(180f);
        await Assert.That(gold).IsNotEqualTo(cyan);
        await Assert.That(gold).IsNotEqualTo(white);
        await Assert.That(cyan).IsNotEqualTo(white);

        int goldRed = (int)((gold >> 16) & 0xFFu);
        int goldBlue = (int)(gold & 0xFFu);
        int cyanRed = (int)((cyan >> 16) & 0xFFu);
        int cyanBlue = (int)(cyan & 0xFFu);
        int whiteRed = (int)((white >> 16) & 0xFFu);
        int whiteGreen = (int)((white >> 8) & 0xFFu);
        int whiteBlue = (int)(white & 0xFFu);
        await Assert.That(goldRed).IsGreaterThan(goldBlue);
        await Assert.That(cyanBlue).IsGreaterThan(cyanRed);
        await Assert.That(whiteRed >= 200 && whiteGreen >= 200 && whiteBlue >= 200).IsTrue();

        uint fallback = MascotStyleBalatro.MicroTagColor(0x404040u);
        await Assert.That(MascotColorMath.Luminance(fallback)).IsGreaterThan(MascotColorMath.Luminance(0x404040u));
    }

    private static MascotShadeInput CreateShadeInput(Vector3 normal, int x, int y) => new()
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

    private static MascotFigurePostInput FigureInput(MascotVisualState state, float time, bool reducedMotion) => new()
    {
        Candidate = MascotCandidateId.Portopus,
        State = state,
        Time = time,
        ReducedMotion = reducedMotion,
        RimRgb = 0x38BDF8u,
        Brightness = 1f,
        Width = 32,
        Height = 24,
        SceneHeight = 24,
        FrameScale = 1f,
        FrameTranslateY = 0f,
    };

    private static uint[] FillSprite(int width, int height, int stride, uint pixel)
    {
        uint[] pixels = new uint[height * stride];
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = pixel;
        }

        return pixels;
    }

    private static byte[] BuildMask(int width, int height, int stride)
    {
        byte[] mask = new byte[height * stride];
        for (int y = 3; y < height - 3; y++)
        {
            for (int x = 3; x < width - 3; x++)
            {
                mask[(y * stride) + x] = 1;
            }
        }

        return mask;
    }

    private static bool IsNearWhite(uint rgb)
    {
        uint r = (rgb >> 16) & 0xFFu;
        uint g = (rgb >> 8) & 0xFFu;
        uint b = rgb & 0xFFu;
        return r >= 190u && g >= 190u && b >= 190u;
    }

    private static uint MaxChannel(uint rgb)
    {
        uint r = (rgb >> 16) & 0xFFu;
        uint g = (rgb >> 8) & 0xFFu;
        uint b = rgb & 0xFFu;
        uint max = r > g ? r : g;
        return max > b ? max : b;
    }
}
