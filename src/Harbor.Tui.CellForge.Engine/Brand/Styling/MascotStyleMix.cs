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
    private const uint FoilGoldRgb = 0xFFC45Au;
    private const uint FoilCyanRgb = 0x5AD8FFu;
    private const uint TagGoldRgb = 0xFFD166u;
    private const uint TagCyanRgb = 0x67E8F9u;
    private const float FoilStrength = 0.20f;

    public static MascotStyleTransform Transform(MascotSceneParams scene)
    {
        if (scene.State != MascotVisualState.Boop)
        {
            return MascotStyleTransform.Identity;
        }

        float time = scene.ReducedMotion ? 0f : scene.Time;
        float tilt = 0.032f + (scene.ReducedMotion ? 0f : 0.007f * MathF.Sin(time * 3.8f));
        return new MascotStyleTransform(tilt, 1.015f, 0.985f);
    }

    public static uint Shade(MascotShadeInput input) => MascotStyleKit.CelShade(
        input,
        bayer: true,
        bayerStrength: 0.55f,
        bayerMaxLit: 0.34f,
        rimThreshold: 0.64f,
        rimMix: 0.80f,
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

        int limit = Math.Min(height, hitMask.Length / Math.Max(1, stride));
        for (int y = 0; y < limit; y++)
        {
            int row = y * stride;
            for (int x = 0; x < width; x++)
            {
                int index = row + x;
                if (hitMask[index] == 0)
                {
                    continue;
                }

                uint argb = pixels[index];
                uint alpha = argb >> 24;
                if (alpha == 0)
                {
                    continue;
                }

                float phase = ((x + (y * 0.62f)) * 0.022f) - (input.ReducedMotion ? 0f : input.Time * 0.55f);
                float sweep = 0.5f + (0.5f * MathF.Sin(phase * 6.2831853f));
                float band = sweep * sweep * sweep * FoilStrength;
                if (band <= 0.01f)
                {
                    continue;
                }

                float hue = 0.5f + (0.5f * MathF.Sin((phase * 12.5663706f) + 0.7f));
                uint foil = MascotStyleKit.MixRgb(FoilGoldRgb, FoilCyanRgb, hue);
                uint blended = MascotStyleKit.MixRgb(
                    argb & 0x00FF_FFFFu,
                    foil,
                    Math.Clamp(band, 0f, 0.55f));
                pixels[index] = (alpha << 24) | blended;
            }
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

    public static uint MicroTagColor(uint baseRgb)
    {
        uint red = (baseRgb >> 16) & 0xFFu;
        uint blue = baseRgb & 0xFFu;
        uint accent = red >= blue ? TagGoldRgb : TagCyanRgb;
        return MascotStyleKit.MixRgb(baseRgb, accent, 0.35f);
    }

    public static float MicroTagAlpha => 0.90f;
}
