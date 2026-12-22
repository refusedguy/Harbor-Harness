using System;

namespace Harbor.Tui.CellForge.Brand;

/// <summary>
/// BalatroArcade profile: four-step cel shading with 4x4 ordered Bayer
/// dithering on shadow boundaries, a dense dark 1px outline, Foil/Polychrome
/// sweep on CacheJackpot, 2.5D card tilt on Boop and full-strength micro-tags.
/// </summary>
internal static class MascotStyleBalatro
{
    private const uint InkRgb = 0x090D14;

    public static MascotStyleTransform Transform(MascotSceneParams scene)
    {
        if (scene.State != MascotVisualState.Boop)
        {
            return MascotStyleTransform.Identity;
        }

        float time = scene.ReducedMotion ? 0f : scene.Time;
        float tilt = 0.09f + (scene.ReducedMotion ? 0f : 0.05f * MathF.Sin(time * 4.2f));
        return new MascotStyleTransform(tilt, 1.04f, 0.96f);
    }

    public static uint Shade(MascotShadeInput input) => MascotStyleKit.CelShade(
        input,
        bayer: true,
        bayerStrength: 0.95f,
        bayerMaxLit: 0.62f,
        rimThreshold: 0.62f,
        rimMix: 0.85f,
        specThreshold: 0.40f,
        specMix: 0.60f);

    public static void ApplyFigurePost(
        Span<uint> pixels,
        ReadOnlySpan<byte> hitMask,
        int width,
        int height,
        int stride,
        MascotFigurePostInput input)
    {
        if (input.State == MascotVisualState.CacheJackpot)
        {
            MascotStyleKit.ApplyFoilSweep(
                pixels,
                hitMask,
                width,
                height,
                stride,
                input.Time,
                input.ReducedMotion,
                0.48f);
        }
    }

    public static void ApplySilhouette(
        Span<uint> pixels,
        ReadOnlySpan<byte> hitMask,
        int width,
        int height,
        int stride,
        MascotSilhouetteInput input)
    {
        uint outline = MascotStyleKit.MixRgb(InkRgb, input.RimRgb, 0.22f);
        MascotStyleKit.ApplyOutline(pixels, hitMask, width, height, stride, input.SceneHeight, outline, 1f);
    }

    public static uint MicroTagColor(uint baseRgb) => MascotStyleKit.MixRgb(baseRgb, 0xFFFFFFu, 0.18f);

    public static float MicroTagAlpha => 1f;
}
