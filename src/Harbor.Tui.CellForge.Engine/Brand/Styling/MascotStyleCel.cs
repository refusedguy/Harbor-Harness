using System;

namespace Harbor.Tui.CellForge.Brand;

/// <summary>
/// HarborCel profile: clean four-step cel shading with a crisp colored rim,
/// no Bayer dithering and no foil sweep.
/// </summary>
internal static class MascotStyleCel
{
    public static MascotStyleTransform Transform(MascotSceneParams scene)
    {
        _ = scene;
        return MascotStyleTransform.Identity;
    }

    public static uint Shade(MascotShadeInput input) => MascotStyleKit.CelShade(
        input,
        bayer: false,
        bayerStrength: 0f,
        bayerMaxLit: 0f,
        rimThreshold: 0.66f,
        rimMix: 0.78f,
        specThreshold: 0.45f,
        specMix: 0.55f);

    public static void ApplyFigurePost(
        Span<uint> pixels,
        ReadOnlySpan<byte> hitMask,
        int width,
        int height,
        int stride,
        MascotFigurePostInput input)
    {
        _ = pixels;
        _ = hitMask;
        _ = width;
        _ = height;
        _ = stride;
        _ = input;
    }

    public static void ApplySilhouette(
        Span<uint> pixels,
        ReadOnlySpan<byte> hitMask,
        int width,
        int height,
        int stride,
        MascotSilhouetteInput input)
    {
        uint outline = MascotStyleKit.ScaleRgb(input.RimRgb, 0.72f);
        MascotStyleKit.ApplyOutline(pixels, hitMask, width, height, stride, input.SceneHeight, outline, 1f);
    }

    public static uint MicroTagColor(uint baseRgb) => baseRgb;

    public static float MicroTagAlpha => 0.90f;
}
