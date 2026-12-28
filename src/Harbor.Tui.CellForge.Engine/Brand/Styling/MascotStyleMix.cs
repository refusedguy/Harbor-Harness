using System;

namespace Harbor.Tui.CellForge.Brand;

/// <summary>
/// HarborMix profile: Harbor Indie Mix art direction. Four-step cel bands with
/// 4x4 Bayer dithering only in deep shadows, a crisp colored outline, a
/// restrained gold-cyan foil shimmer on CacheJackpot and a softer Boop tilt.
/// </summary>
internal static class MascotStyleMix
{
    private const uint InkRgb = 0x0B1119;
    private const uint TagGoldRgb = 0xFFD166u;
    private const uint TagCyanRgb = 0x67E8F9u;
    private const uint TagWhiteRgb = 0xFFF4D6u;
    private const float FoilStrength = 0.34f;

    public static MascotStyleTransform Transform(MascotSceneParams scene)
    {
        if (scene.State != MascotVisualState.Boop)
        {
            return MascotStyleTransform.Identity;
        }

        float time = scene.ReducedMotion ? 0f : scene.Time;
        float tilt = 0.040f + (scene.ReducedMotion ? 0f : 0.008f * MathF.Sin(time * 3.8f));
        return new MascotStyleTransform(tilt, 1.025f, 0.975f);
    }

    public static uint Shade(MascotShadeInput input) => MascotStyleKit.CelShade(
        input,
        bayer: true,
        bayerStrength: 0.72f,
        bayerMaxLit: 0.38f,
        rimThreshold: 0.68f,
        rimMix: 0.62f,
        specThreshold: 0.43f,
        specMix: 0.57f);

    public static void ApplyFigurePost(
        Span<uint> pixels,
        ReadOnlySpan<byte> hitMask,
        int width,
        int height,
        int stride,
        MascotFigurePostInput input)
    {
        if (input.State != MascotVisualState.CacheJackpot)
        {
            return;
        }

        MascotStyleKit.ApplyFoilBand(
            pixels,
            hitMask,
            width,
            height,
            stride,
            input.Time,
            input.ReducedMotion,
            FoilStrength,
            goldCyanOnly: true);
    }

    public static void ApplySilhouette(
        Span<uint> pixels,
        ReadOnlySpan<byte> hitMask,
        int width,
        int height,
        int stride,
        MascotSilhouetteInput input)
    {
        uint outline = input.OutlineRgb != 0 ? input.OutlineRgb : 0x08122Eu;
        MascotStyleKit.ApplyOutline(
            pixels,
            hitMask,
            width,
            height,
            stride,
            input.SceneHeight,
            outline,
            1f,
            input.OutlineThickness);
    }

    public static uint MicroTagColor(uint baseRgb)
    {
        uint rgb = baseRgb & 0x00FF_FFFFu;
        if (rgb == 0xFF8A1Eu)
        {
            return TagWhiteRgb;
        }

        uint red = (baseRgb >> 16) & 0xFFu;
        uint blue = baseRgb & 0xFFu;
        uint accent = red >= blue ? TagGoldRgb : TagCyanRgb;
        return MascotStyleKit.MixRgb(baseRgb, accent, 0.35f);
    }

    public static float MicroTagAlpha => 0.90f;
}
