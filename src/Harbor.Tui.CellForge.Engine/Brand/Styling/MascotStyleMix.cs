using System;

namespace Harbor.Tui.CellForge.Brand;

/// <summary>
/// HarborMix profile: cel shading with selective Bayer dithering only in deep
/// shadows, a restrained foil sweep and a softer card tilt on Boop.
/// </summary>
internal static class MascotStyleMix
{
    private const uint InkRgb = 0x0B1119;

    public static MascotStyleTransform Transform(MascotSceneParams scene)
    {
        if (scene.State != MascotVisualState.Boop)
        {
            return MascotStyleTransform.Identity;
        }

        return new MascotStyleTransform(0.04f, 1f, 1f);
    }

    public static uint Shade(MascotShadeInput input) => MascotStyleKit.CelShade(
        input,
        bayer: true,
        bayerStrength: 0.55f,
        bayerMaxLit: 0.34f,
        rimThreshold: 0.68f,
        rimMix: 0.65f,
        specThreshold: 0.50f,
        specMix: 0.40f);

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
                0.22f);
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
        uint outline = MascotStyleKit.MixRgb(InkRgb, input.RimRgb, 0.48f);
        MascotStyleKit.ApplyOutline(pixels, hitMask, width, height, stride, input.SceneHeight, outline, 1f);
    }

    public static uint MicroTagColor(uint baseRgb) => MascotStyleKit.MixRgb(baseRgb, 0xE2E8F0u, 0.25f);

    public static float MicroTagAlpha => 0.80f;
}
