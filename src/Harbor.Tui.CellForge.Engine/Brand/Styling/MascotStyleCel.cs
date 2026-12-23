using System;
using System.Numerics;

namespace Harbor.Tui.CellForge.Brand;

/// <summary>
/// HarborCel profile: clean four-step cel shading with hue-shifted shadow and
/// light bands, crisp specular shapes, a colored rim and 1px silhouette, no
/// Bayer dithering and a restrained gold glint on CacheJackpot.
/// </summary>
internal static class MascotStyleCel
{
    private const uint InkRgb = 0x0A1220u;
    private const uint CacheGlintRgb = 0xFFD27Au;
    private const float CacheGlintStrength = 0.16f;
    private const float CacheGlintWidth = 0.085f;
    private const float RimThreshold = 0.66f;
    private const float RimMix = 0.70f;

    private static readonly Vector3 LightDirection = Vector3.Normalize(new Vector3(-0.45f, 0.72f, 0.58f));
    private static readonly Vector3 ViewDirection = Vector3.UnitZ;
    private static readonly Vector3 HalfVector = Vector3.Normalize(LightDirection + ViewDirection);
    private static readonly Vector3 SpecularRgb = new(1f, 0.985f, 0.95f);
    private static readonly Vector3 DeepShadowTint = new(0.82f, 0.91f, 1.12f);
    private static readonly Vector3 ShadowTint = new(0.93f, 0.97f, 1.05f);
    private static readonly Vector3 LightTint = new(1.04f, 1.015f, 0.97f);

    public static MascotStyleTransform Transform(MascotSceneParams scene)
    {
        _ = scene;
        return MascotStyleTransform.Identity;
    }

    public static uint Shade(MascotShadeInput input)
    {
        float diffuse = MathF.Max(Vector3.Dot(input.Normal, LightDirection), 0f);
        int band = diffuse >= 0.70f ? 3 : diffuse >= 0.42f ? 2 : diffuse >= 0.16f ? 1 : 0;
        Vector3 color;
        if (input.Emissive)
        {
            float glowLevel = 0.72f + (0.28f * (band / 3f));
            color = (input.BaseColor * glowLevel) + new Vector3(0.08f, 0.08f, 0.08f);
        }
        else
        {
            float level = band switch
            {
                0 => 0.24f,
                1 => 0.48f,
                2 => 0.78f,
                _ => 1.00f,
            };
            Vector3 tint = band switch
            {
                0 => DeepShadowTint,
                1 => ShadowTint,
                3 => LightTint,
                _ => Vector3.One,
            };
            color = input.BaseColor * level;
            color = new Vector3(color.X * tint.X, color.Y * tint.Y, color.Z * tint.Z);
        }

        float halfDot = MathF.Max(Vector3.Dot(input.Normal, HalfVector), 0f);
        bool specular;
        if (input.SpecularStrength >= 0.5f)
        {
            float lobe = MathF.Pow(halfDot, MathF.Max(8f, input.Gloss * 0.5f)) * input.SpecularStrength;
            specular = lobe >= 0.36f;
        }
        else
        {
            specular = input.Emissive && halfDot >= 0.93f;
        }

        if (specular)
        {
            color = Vector3.Lerp(color, SpecularRgb, 0.82f);
        }

        float fresnel = 1f - Math.Clamp(Vector3.Dot(input.Normal, ViewDirection), 0f, 1f);
        if (fresnel >= RimThreshold)
        {
            Vector3 rim = Vector3.Lerp(MascotStyleKit.RgbVector(input.RimRgb), input.BaseColor, 0.22f);
            color = Vector3.Lerp(color, rim, RimMix);
        }

        color *= input.Brightness;
        return MascotColorMath.Opaque(MascotColorMath.Pack(color));
    }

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

        int rowStride = Math.Max(1, stride);
        int rowLimit = Math.Min(height, Math.Min(pixels.Length / rowStride, hitMask.Length / rowStride));
        int xLimit = Math.Min(width, rowStride);
        if (rowLimit <= 0 || xLimit <= 0)
        {
            return;
        }

        float time = input.ReducedMotion ? 0f : input.Time;
        float span = width + (height * 1.7f);
        if (span <= 1f)
        {
            span = 1.7f;
        }

        float shift = time * span * 0.16f;
        for (int y = 0; y < rowLimit; y++)
        {
            int row = y * rowStride;
            for (int x = 0; x < xLimit; x++)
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

                float phase = (x + (y * 1.7f) - shift) / span;
                phase -= MathF.Floor(phase);
                float distance = MathF.Abs(phase - 0.5f) * 2f;
                if (distance >= CacheGlintWidth)
                {
                    continue;
                }

                float glint = 1f - (distance / CacheGlintWidth);
                float strength = glint * glint * CacheGlintStrength;
                if (strength <= 0.004f)
                {
                    continue;
                }

                uint blended = MascotStyleKit.MixRgb(argb & 0x00FF_FFFFu, CacheGlintRgb, strength);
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
        uint outline = MascotStyleKit.MixRgb(InkRgb, input.RimRgb, 0.30f);
        outline = MascotStyleKit.ScaleRgb(outline, 0.90f);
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

    public static uint MicroTagColor(uint baseRgb) => baseRgb;

    public static float MicroTagAlpha => 0.92f;
}
