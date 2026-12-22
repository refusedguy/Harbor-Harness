using System;
using System.Numerics;

namespace Harbor.Tui.CellForge.Brand;

/// <summary>
/// BalatroArcade profile: high-contrast four-step cel shading with crisp 4x4
/// ordered Bayer shadow boundaries, a dense ink/rim 1px silhouette, moving
/// gold/cyan/magenta foil on CacheJackpot, 2.5D card squash on Boop and
/// bright arcade micro-tags.
/// </summary>
internal static class MascotStyleBalatro
{
    private const uint InkRgb = 0x060A12;
    private const uint FoilGoldRgb = 0xFFD45Au;
    private const uint FoilMagentaRgb = 0xFF62D2u;
    private const uint FoilCyanRgb = 0x5ADBFFu;
    private const uint FoilHotRgb = 0xFFFFF2u;
    private const uint SuccessGlintRgb = 0xFFE28Au;
    private const uint TagGoldRgb = 0xFFE58Fu;
    private const uint TagCyanRgb = 0x5CEBFFu;
    private const uint TagWhiteRgb = 0xFFF4D6u;
    private const float BayerMaxLit = 0.63f;
    private const float RimThreshold = 0.60f;
    private const float RimMix = 0.82f;
    private const float SpecGlintThreshold = 0.30f;
    private const float SpecHotThreshold = 0.55f;

    private static readonly Vector3 LightDirection = Vector3.Normalize(new Vector3(-0.45f, 0.72f, 0.58f));
    private static readonly Vector3 HalfVector = Vector3.Normalize(LightDirection + Vector3.UnitZ);

    public static MascotStyleTransform Transform(MascotSceneParams scene)
    {
        if (scene.State != MascotVisualState.Boop)
        {
            return MascotStyleTransform.Identity;
        }

        float osc = scene.ReducedMotion ? 0f : MathF.Sin(scene.Time * 5.2f);
        float tilt = 0.10f + (0.06f * osc);
        float scaleX = 1.06f + (0.030f * osc);
        float scaleY = 0.94f - (0.025f * osc);
        return new MascotStyleTransform(tilt, scaleX, scaleY);
    }

    public static uint Shade(MascotShadeInput input)
    {
        Vector3 baseColor = Saturate(input.BaseColor, 1.15f);
        float diffuse = MathF.Max(Vector3.Dot(input.Normal, LightDirection), 0f);
        float lit = input.Emissive ? 0.58f + (0.42f * diffuse) : 0.12f + (0.88f * diffuse);
        int step;
        if (input.Emissive)
        {
            step = Math.Clamp((int)MathF.Floor(lit * 4f), 0, 3);
        }
        else
        {
            float scaled = lit * 4f;
            if (lit < BayerMaxLit)
            {
                scaled += MascotStyleKit.BayerOffset(input.PixelX, input.PixelY);
            }

            step = Math.Clamp((int)MathF.Floor(scaled), 0, 3);
        }

        Vector3 color;
        if (input.Emissive)
        {
            float glow = 0.74f + (0.26f * (step / 3f));
            color = new Vector3(
                baseColor.X * glow,
                baseColor.Y * glow,
                baseColor.Z * glow);
            color += new Vector3(0.10f, 0.09f, 0.06f);
        }
        else
        {
            float level;
            Vector3 tint;
            switch (step)
            {
                case 0:
                    level = 0.24f;
                    tint = new Vector3(0.80f, 0.86f, 1.06f);
                    break;
                case 1:
                    level = 0.48f;
                    tint = new Vector3(0.94f, 0.97f, 1.03f);
                    break;
                case 2:
                    level = 0.76f;
                    tint = new Vector3(1.03f, 1.00f, 0.96f);
                    break;
                default:
                    level = 1.00f;
                    tint = new Vector3(1.08f, 1.04f, 0.95f);
                    break;
            }

            color = new Vector3(
                baseColor.X * level * tint.X,
                baseColor.Y * level * tint.Y,
                baseColor.Z * level * tint.Z);
        }

        float fresnel = 1f - MathF.Max(Vector3.Dot(input.Normal, Vector3.UnitZ), 0f);
        if (fresnel >= RimThreshold)
        {
            Vector3 rim = MascotStyleKit.RgbVector(input.RimRgb);
            rim = new Vector3(
                rim.X + ((1f - rim.X) * 0.12f),
                rim.Y + ((1f - rim.Y) * 0.12f),
                rim.Z + ((1f - rim.Z) * 0.12f));
            color = Vector3.Lerp(color, rim, RimMix);
        }

        if (!input.Emissive)
        {
            float specular = MathF.Pow(
                MathF.Max(Vector3.Dot(input.Normal, HalfVector), 0f),
                MathF.Max(1f, input.Gloss)) * input.SpecularStrength;
            if (specular >= SpecHotThreshold)
            {
                color = Vector3.Lerp(color, new Vector3(1f, 0.99f, 0.92f), 0.92f);
            }
            else if (specular >= SpecGlintThreshold)
            {
                color = Vector3.Lerp(color, new Vector3(1f, 0.96f, 0.84f), 0.62f);
            }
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
        if (width <= 0 || height <= 0 || stride <= 0)
        {
            return;
        }

        if (input.State == MascotVisualState.CacheJackpot)
        {
            ApplyCacheFoil(pixels, hitMask, width, height, stride, input.Time, input.ReducedMotion);
        }
        else if (input.State == MascotVisualState.Success)
        {
            ApplySuccessGlints(pixels, hitMask, width, height, stride, input.Time, input.ReducedMotion);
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
        uint outline = MascotStyleKit.MixRgb(InkRgb, input.RimRgb, 0.46f);
        MascotStyleKit.ApplyOutline(pixels, hitMask, width, height, stride, input.SceneHeight, outline, 1f);
    }

    public static uint MicroTagColor(uint baseRgb)
    {
        uint rgb = baseRgb & 0x00FF_FFFFu;
        return rgb switch
        {
            0xFFC45Au => TagGoldRgb,
            0x10B981u => TagCyanRgb,
            0xFF8A1Eu => TagWhiteRgb,
            _ => MascotStyleKit.MixRgb(rgb, 0xFFFFFFu, 0.40f),
        };
    }

    public static float MicroTagAlpha => 1f;

    private static Vector3 Saturate(Vector3 color, float amount)
    {
        float luma = (0.2126f * color.X) + (0.7152f * color.Y) + (0.0722f * color.Z);
        return new Vector3(
            Math.Clamp(luma + ((color.X - luma) * amount), 0f, 1f),
            Math.Clamp(luma + ((color.Y - luma) * amount), 0f, 1f),
            Math.Clamp(luma + ((color.Z - luma) * amount), 0f, 1f));
    }

    private static void ApplyCacheFoil(
        Span<uint> pixels,
        ReadOnlySpan<byte> hitMask,
        int width,
        int height,
        int stride,
        float time,
        bool reducedMotion)
    {
        int limit = Math.Min(height, Math.Min(hitMask.Length / stride, pixels.Length / stride));
        int rowWidth = Math.Min(width, stride);
        float motion = reducedMotion ? 0f : time;
        for (int y = 0; y < limit; y++)
        {
            int row = y * stride;
            for (int x = 0; x < rowWidth; x++)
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

                float phase = ((x + (y * 0.85f)) * 0.055f) - (motion * 1.35f);
                float wave = 0.5f + (0.5f * MathF.Sin(phase));
                float band = wave * wave * wave;
                float intensity = 0.08f + (0.22f * wave * wave) + (band * 0.78f);
                float hue = (phase * 1.9f) + (y * 0.035f);
                float cycle = hue * (1f / 6.2831853f);
                cycle -= MathF.Floor(cycle);
                float scaledCycle = cycle * 3f;
                int segment = (int)scaledCycle;
                if (segment > 2)
                {
                    segment = 2;
                }

                float local = scaledCycle - segment;
                uint foil = FoilColor(segment, local);
                if (band > 0.62f)
                {
                    float hot = Math.Clamp((band - 0.62f) * 2.2f, 0f, 0.6f);
                    foil = MascotStyleKit.MixRgb(foil, FoilHotRgb, hot);
                }

                uint blended = MascotStyleKit.MixRgb(
                    argb & 0x00FF_FFFFu,
                    foil,
                    Math.Clamp(intensity, 0f, 0.86f));
                pixels[index] = (alpha << 24) | blended;
            }
        }
    }

    private static void ApplySuccessGlints(
        Span<uint> pixels,
        ReadOnlySpan<byte> hitMask,
        int width,
        int height,
        int stride,
        float time,
        bool reducedMotion)
    {
        int limit = Math.Min(height, Math.Min(hitMask.Length / stride, pixels.Length / stride));
        int rowWidth = Math.Min(width, stride);
        float motion = reducedMotion ? 0f : time;
        for (int y = 0; y < limit; y++)
        {
            int row = y * stride;
            for (int x = 0; x < rowWidth; x++)
            {
                int index = row + x;
                if (hitMask[index] == 0 || (((x + y) & 1) != 0))
                {
                    continue;
                }

                uint argb = pixels[index];
                uint alpha = argb >> 24;
                if (alpha == 0)
                {
                    continue;
                }

                uint rgb = argb & 0x00FF_FFFFu;
                if (MascotColorMath.Luminance(rgb) < 110f)
                {
                    continue;
                }

                float phase = ((x * 0.72f) + (y * 0.92f)) * 0.075f - (motion * 0.9f);
                float wave = MathF.Sin(phase);
                if (wave <= 0.65f)
                {
                    continue;
                }

                float glint = (wave - 0.65f) * (wave - 0.65f) * 0.95f;
                if (glint <= 0.01f)
                {
                    continue;
                }

                uint blended = MascotStyleKit.MixRgb(
                    rgb,
                    SuccessGlintRgb,
                    Math.Clamp(glint, 0f, 0.22f));
                pixels[index] = (alpha << 24) | blended;
            }
        }
    }

    private static uint FoilColor(int segment, float local)
    {
        return segment switch
        {
            0 => MascotStyleKit.MixRgb(FoilGoldRgb, FoilMagentaRgb, local),
            1 => MascotStyleKit.MixRgb(FoilMagentaRgb, FoilCyanRgb, local),
            _ => MascotStyleKit.MixRgb(FoilCyanRgb, FoilGoldRgb, local),
        };
    }
}
