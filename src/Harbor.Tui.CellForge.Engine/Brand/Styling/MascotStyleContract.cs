using System;
using System.Numerics;

namespace Harbor.Tui.CellForge.Brand;

/// <summary>Selectable art-direction profile for the 3D mascot renderer.</summary>
public enum MascotArtStyle : byte
{
    /// <summary>Clean four-step cel shading with a crisp colored rim and no Bayer dithering.</summary>
    HarborCel = 0,

    /// <summary>Four-step cel shading with 4x4 Bayer dithering, dense outline, foil sweep and arcade tags.</summary>
    BalatroArcade = 1,

    /// <summary>Cel shading with selective deep-shadow Bayer dithering and restrained foil.</summary>
    HarborMix = 2,
}

/// <summary>Style names and parsing helpers.</summary>
public static class MascotArtStyles
{
    /// <summary>Default art style when none is selected.</summary>
    public const MascotArtStyle Default = MascotArtStyle.HarborMix;

    /// <summary>Number of declared art styles.</summary>
    public const int Count = 3;

    /// <summary>Parses <c>cel</c>, <c>balatro</c>, or <c>mix</c> (plus their full names).</summary>
    public static bool TryParse(string? raw, out MascotArtStyle style)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            style = Default;
            return false;
        }

        ReadOnlySpan<char> value = raw.AsSpan().Trim();
        if (value.Equals("cel".AsSpan(), StringComparison.OrdinalIgnoreCase)
            || value.Equals("harborcel".AsSpan(), StringComparison.OrdinalIgnoreCase)
            || value.Equals("harbor-cel".AsSpan(), StringComparison.OrdinalIgnoreCase))
        {
            style = MascotArtStyle.HarborCel;
            return true;
        }

        if (value.Equals("balatro".AsSpan(), StringComparison.OrdinalIgnoreCase)
            || value.Equals("balatroarcade".AsSpan(), StringComparison.OrdinalIgnoreCase)
            || value.Equals("balatro-arcade".AsSpan(), StringComparison.OrdinalIgnoreCase)
            || value.Equals("arcade".AsSpan(), StringComparison.OrdinalIgnoreCase))
        {
            style = MascotArtStyle.BalatroArcade;
            return true;
        }

        if (value.Equals("mix".AsSpan(), StringComparison.OrdinalIgnoreCase)
            || value.Equals("harbormix".AsSpan(), StringComparison.OrdinalIgnoreCase)
            || value.Equals("harbor-mix".AsSpan(), StringComparison.OrdinalIgnoreCase))
        {
            style = MascotArtStyle.HarborMix;
            return true;
        }

        style = Default;
        return false;
    }

    /// <summary>Parses a style name; unknown or empty values default to <see cref="Default" />.</summary>
    public static MascotArtStyle Parse(string? raw) =>
        TryParse(raw, out MascotArtStyle style) ? style : Default;

    /// <summary>Alias for <see cref="Parse" /> used by environment and CLI resolution.</summary>
    public static MascotArtStyle Resolve(string? raw) => Parse(raw);

    /// <summary>Short wire name for a style.</summary>
    public static string Name(MascotArtStyle style) => style switch
    {
        MascotArtStyle.HarborCel => "cel",
        MascotArtStyle.HarborMix => "mix",
        _ => "balatro",
    };

    /// <summary>Style at an ordinal index, wrapping out-of-range values to the default.</summary>
    public static MascotArtStyle At(int index) => index switch
    {
        0 => MascotArtStyle.HarborCel,
        1 => MascotArtStyle.BalatroArcade,
        2 => MascotArtStyle.HarborMix,
        _ => Default,
    };
}

/// <summary>Per-pixel shading input handed to a style profile.</summary>
internal struct MascotShadeInput
{
    public Vector3 BaseColor;
    public Vector3 Normal;
    public uint RimRgb;
    public float Gloss;
    public float SpecularStrength;
    public float Brightness;
    public bool Emissive;
    public int PixelX;
    public int PixelY;
    public float Time;
    public MascotVisualState State;
}

/// <summary>Scene-level transform adjustment contributed by a style profile.</summary>
internal readonly struct MascotStyleTransform
{
    public readonly float Tilt;
    public readonly float ScaleX;
    public readonly float ScaleY;

    public MascotStyleTransform(float tilt, float scaleX, float scaleY)
    {
        Tilt = tilt;
        ScaleX = scaleX;
        ScaleY = scaleY;
    }

    public static MascotStyleTransform Identity => new(0f, 1f, 1f);
}

/// <summary>Input for the style figure post pass (foil, accent sweeps).</summary>
internal struct MascotFigurePostInput
{
    public MascotCandidateId Candidate;
    public MascotVisualState State;
    public float Time;
    public bool ReducedMotion;
    public uint RimRgb;
    public float Brightness;
    public int Width;
    public int Height;
    public int SceneHeight;
    public float FrameScale;
    public float FrameTranslateY;
}

/// <summary>Input for the style silhouette outline pass.</summary>
internal struct MascotSilhouetteInput
{
    public MascotCandidateId Candidate;
    public MascotVisualState State;
    public float Time;
    public bool ReducedMotion;
    public uint RimRgb;
    public int Width;
    public int Height;
    public int SceneHeight;
    public int OutlineThickness;
    public uint OutlineRgb;
}

/// <summary>
/// Style profile contract: each style file implements Transform, Shade,
/// ApplyFigurePost, ApplySilhouette, MicroTagColor and MicroTagAlpha with the
/// exact signatures below. All methods are allocation-free.
/// </summary>
internal static class MascotStyleKernel
{
    public static MascotStyleTransform Transform(MascotArtStyle style, MascotSceneParams scene) => style switch
    {
        MascotArtStyle.HarborCel => MascotStyleCel.Transform(scene),
        MascotArtStyle.HarborMix => MascotStyleMix.Transform(scene),
        _ => MascotStyleBalatro.Transform(scene),
    };

    public static uint Shade(MascotArtStyle style, MascotShadeInput input) => style switch
    {
        MascotArtStyle.HarborCel => MascotStyleCel.Shade(input),
        MascotArtStyle.HarborMix => MascotStyleMix.Shade(input),
        _ => MascotStyleBalatro.Shade(input),
    };

    public static void ApplyFigurePost(
        MascotArtStyle style,
        Span<uint> pixels,
        ReadOnlySpan<byte> hitMask,
        int width,
        int height,
        int stride,
        MascotFigurePostInput input)
    {
        switch (style)
        {
            case MascotArtStyle.HarborCel:
                MascotStyleCel.ApplyFigurePost(pixels, hitMask, width, height, stride, input);
                break;
            case MascotArtStyle.HarborMix:
                MascotStyleMix.ApplyFigurePost(pixels, hitMask, width, height, stride, input);
                break;
            default:
                MascotStyleBalatro.ApplyFigurePost(pixels, hitMask, width, height, stride, input);
                break;
        }
    }

    public static void ApplySilhouette(
        MascotArtStyle style,
        Span<uint> pixels,
        ReadOnlySpan<byte> hitMask,
        int width,
        int height,
        int stride,
        MascotSilhouetteInput input)
    {
        switch (style)
        {
            case MascotArtStyle.HarborCel:
                MascotStyleCel.ApplySilhouette(pixels, hitMask, width, height, stride, input);
                break;
            case MascotArtStyle.HarborMix:
                MascotStyleMix.ApplySilhouette(pixels, hitMask, width, height, stride, input);
                break;
            default:
                MascotStyleBalatro.ApplySilhouette(pixels, hitMask, width, height, stride, input);
                break;
        }
    }

    public static uint MicroTagColor(MascotArtStyle style, uint baseRgb) => style switch
    {
        MascotArtStyle.HarborCel => MascotStyleCel.MicroTagColor(baseRgb),
        MascotArtStyle.HarborMix => MascotStyleMix.MicroTagColor(baseRgb),
        _ => MascotStyleBalatro.MicroTagColor(baseRgb),
    };

    public static float MicroTagAlpha(MascotArtStyle style) => style switch
    {
        MascotArtStyle.HarborCel => MascotStyleCel.MicroTagAlpha,
        MascotArtStyle.HarborMix => MascotStyleMix.MicroTagAlpha,
        _ => MascotStyleBalatro.MicroTagAlpha,
    };
}

/// <summary>Shared allocation-free shading, dithering and post helpers used by all style profiles.</summary>
internal static class MascotStyleKit
{
    private static readonly Vector3 LightDirection = Vector3.Normalize(new Vector3(-0.45f, 0.72f, 0.58f));
    private static readonly Vector3 ViewDirection = Vector3.UnitZ;
    private static readonly Vector3 HalfVector = Vector3.Normalize(LightDirection + ViewDirection);
    private static readonly float[] CelLevels = [0.30f, 0.53f, 0.78f, 1.00f];

    private static readonly byte[] Bayer4x4 =
    [
        0, 8, 2, 10,
        12, 4, 14, 6,
        3, 11, 1, 9,
        15, 7, 13, 5,
    ];

    private const uint FoilGoldRgb = 0xFFC45Au;
    private const uint FoilMagentaRgb = 0xFF6AD5u;
    private const uint FoilCyanRgb = 0x5AD8FFu;
    private const uint FoilLimeRgb = 0x7DFF8Au;

    public static float BayerOffset(int x, int y)
    {
        int ix = x & 3;
        int iy = y & 3;
        return ((Bayer4x4[(iy * 4) + ix] + 0.5f) * (1f / 16f)) - 0.5f;
    }

    public static int QuantizeCelStep(float lit, int x, int y, bool bayer, float strength, float maxLit)
    {
        float value = Math.Clamp(lit, 0f, 1f);
        float scaled = value * 4f;
        if (bayer && value < maxLit)
        {
            scaled += BayerOffset(x, y) * strength;
        }

        int step = (int)MathF.Floor(scaled);
        return Math.Clamp(step, 0, 3);
    }

    public static float CelLevel(int step) => CelLevels[Math.Clamp(step, 0, 3)];

    public static Vector3 RgbVector(uint rgb) => new(
        ((rgb >> 16) & 0xFFu) / 255f,
        ((rgb >> 8) & 0xFFu) / 255f,
        (rgb & 0xFFu) / 255f);

    public static uint CelShade(
        MascotShadeInput input,
        bool bayer,
        float bayerStrength,
        float bayerMaxLit,
        float rimThreshold,
        float rimMix,
        float specThreshold,
        float specMix)
    {
        float diffuse = MathF.Max(Vector3.Dot(input.Normal, LightDirection), 0f);
        float lit = input.Emissive ? 0.58f + (0.42f * diffuse) : 0.12f + (0.88f * diffuse);
        int step = QuantizeCelStep(lit, input.PixelX, input.PixelY, bayer, bayerStrength, bayerMaxLit);
        float level = input.Emissive ? 0.72f + (0.28f * (step / 3f)) : CelLevel(step);
        Vector3 color = input.BaseColor * level;
        if (input.Emissive)
        {
            color += new Vector3(0.08f, 0.08f, 0.08f);
        }

        float specular = MathF.Pow(MathF.Max(Vector3.Dot(input.Normal, HalfVector), 0f), MathF.Max(1f, input.Gloss))
            * input.SpecularStrength;
        if (!input.Emissive && specular >= specThreshold)
        {
            color = Vector3.Lerp(color, Vector3.One, specMix);
        }

        float fresnel = 1f - MathF.Max(Vector3.Dot(input.Normal, ViewDirection), 0f);
        if (fresnel >= rimThreshold)
        {
            Vector3 rim = RgbVector(input.RimRgb);
            color = Vector3.Lerp(color, rim, rimMix);
        }

        color *= input.Brightness;
        return MascotColorMath.Opaque(MascotColorMath.Pack(color));
    }

    public static uint MixRgb(uint a, uint b, float t)
    {
        float clamped = Math.Clamp(t, 0f, 1f);
        int ar = (int)((a >> 16) & 0xFFu);
        int ag = (int)((a >> 8) & 0xFFu);
        int ab = (int)(a & 0xFFu);
        int br = (int)((b >> 16) & 0xFFu);
        int bg = (int)((b >> 8) & 0xFFu);
        int bb = (int)(b & 0xFFu);
        int r = (int)(ar + ((br - ar) * clamped) + 0.5f);
        int g = (int)(ag + ((bg - ag) * clamped) + 0.5f);
        int bl = (int)(ab + ((bb - ab) * clamped) + 0.5f);
        return MascotColorMath.Pack((byte)Math.Clamp(r, 0, 255), (byte)Math.Clamp(g, 0, 255), (byte)Math.Clamp(bl, 0, 255));
    }

    public static uint ScaleRgb(uint rgb, float factor)
    {
        int r = (int)(((rgb >> 16) & 0xFFu) * factor);
        int g = (int)(((rgb >> 8) & 0xFFu) * factor);
        int b = (int)((rgb & 0xFFu) * factor);
        return MascotColorMath.Pack((byte)Math.Clamp(r, 0, 255), (byte)Math.Clamp(g, 0, 255), (byte)Math.Clamp(b, 0, 255));
    }

    public static void ApplyFoilBand(
        Span<uint> pixels,
        ReadOnlySpan<byte> hitMask,
        int width,
        int height,
        int stride,
        float time,
        bool reducedMotion,
        float strength,
        bool goldCyanOnly)
    {
        if (strength <= 0f || width <= 0 || height <= 0 || stride <= 0)
        {
            return;
        }

        float span = width + (height * 0.85f);
        if (span <= 1f)
        {
            return;
        }

        float travel = reducedMotion ? 0.42f : (time * 0.35f) % 1f;
        if (travel < 0f)
        {
            travel += 1f;
        }

        float center = travel * span;
        float halfWidth = MathF.Max(1.2f, width * 0.012f);
        int limit = Math.Min(height, Math.Min(hitMask.Length / stride, pixels.Length / stride));
        int rowWidth = Math.Min(width, stride);
        for (int y = 0; y < limit; y++)
        {
            int row = y * stride;
            float rowDiag = y * 0.85f;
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

                float delta = (x + rowDiag) - center;
                float distance = MathF.Abs(delta);
                if (distance >= halfWidth)
                {
                    continue;
                }

                float edge = 1f - (distance / halfWidth);
                float intensity = edge * edge * strength;
                if (intensity <= 0.01f)
                {
                    continue;
                }

                uint rgb = argb & 0x00FF_FFFFu;
                float luma = MascotColorMath.Luminance(rgb);
                if (luma < 42f || luma > 205f)
                {
                    continue;
                }

                float along = x - (y * 0.85f);
                uint blend;
                if (goldCyanOnly)
                {
                    float hue = 0.5f + (0.5f * MathF.Sin(along * 0.35f));
                    blend = MixRgb(FoilGoldRgb, FoilCyanRgb, hue);
                }
                else
                {
                    blend = FoilRampColor(along * 0.12f);
                    if (edge > 0.72f)
                    {
                        blend = MixRgb(blend, 0xFFFFF2u, (edge - 0.72f) * 0.9f);
                    }
                }

                uint blended = MixRgb(rgb, blend, Math.Clamp(intensity, 0f, 0.86f));
                pixels[index] = (alpha << 24) | blended;
            }
        }
    }

    public static uint FoilRampColor(float position)
    {
        float wrapped = position - MathF.Floor(position);
        float scaled = wrapped * 4f;
        int segment = (int)scaled;
        if (segment > 3)
        {
            segment = 3;
        }

        float local = scaled - segment;
        uint a = segment switch
        {
            0 => FoilGoldRgb,
            1 => FoilMagentaRgb,
            2 => FoilCyanRgb,
            _ => FoilLimeRgb,
        };
        uint b = segment switch
        {
            0 => FoilMagentaRgb,
            1 => FoilCyanRgb,
            2 => FoilLimeRgb,
            _ => FoilGoldRgb,
        };
        return MixRgb(a, b, local);
    }

    public static void ApplyOverlayDither(
        Span<uint> pixels,
        ReadOnlySpan<byte> hitMask,
        int width,
        int height,
        int stride)
    {
        if (width <= 0 || height <= 0 || stride <= 0)
        {
            return;
        }

        int limit = Math.Min(height, Math.Min(hitMask.Length / stride, pixels.Length / stride));
        int rowWidth = Math.Min(width, stride);
        for (int y = 0; y < limit; y++)
        {
            int row = y * stride;
            for (int x = 0; x < rowWidth; x++)
            {
                int index = row + x;
                if (hitMask[index] != 0)
                {
                    continue;
                }

                uint argb = pixels[index];
                uint alpha = argb >> 24;
                if (alpha <= 72u || alpha >= 180u)
                {
                    continue;
                }

                float threshold = BayerOffset(x, y) + 0.5f;
                float value = (alpha / 255f) * 8f;
                int step = Math.Clamp((int)MathF.Floor(value + threshold), 0, 8);
                if (step == 0)
                {
                    pixels[index] = 0;
                    continue;
                }

                uint quantized = (uint)((step * 255) / 8);
                pixels[index] = (quantized << 24) | (argb & 0x00FF_FFFFu);
            }
        }
    }

    public static void ApplyOutline(
        Span<uint> pixels,
        ReadOnlySpan<byte> hitMask,
        int width,
        int height,
        int stride,
        int sceneHeight,
        uint outlineRgb,
        float alpha,
        int thickness = 1)
    {
        int radius = Math.Clamp(thickness, 1, 4);
        int yLimit = Math.Min(height, Math.Min(sceneHeight, hitMask.Length / Math.Max(1, stride)));
        uint a = (uint)Math.Clamp((int)(Math.Clamp(alpha, 0f, 1f) * 255f + 0.5f), 0, 255);
        if (a == 0)
        {
            return;
        }

        uint packed = (a << 24) | (outlineRgb & 0x00FF_FFFFu);
        for (int y = 0; y < yLimit; y++)
        {
            int row = y * stride;
            for (int x = 0; x < width; x++)
            {
                int index = row + x;
                if (hitMask[index] != 0)
                {
                    continue;
                }

                bool neighbor = false;
                int minY = Math.Max(0, y - radius);
                int maxY = Math.Min(yLimit - 1, y + radius);
                for (int ny = minY; ny <= maxY && !neighbor; ny++)
                {
                    int nrow = ny * stride;
                    int minX = Math.Max(0, x - radius);
                    int maxX = Math.Min(width - 1, x + radius);
                    for (int nx = minX; nx <= maxX; nx++)
                    {
                        if (hitMask[nrow + nx] != 0)
                        {
                            neighbor = true;
                            break;
                        }
                    }
                }

                if (neighbor)
                {
                    pixels[index] = packed;
                }
            }
        }
    }

    public static void ApplyEdgeFade(
        Span<uint> pixels,
        ReadOnlySpan<byte> hitMask,
        int width,
        int height,
        int stride,
        float fadePx)
    {
        if (fadePx <= 0f)
        {
            return;
        }

        int limit = Math.Min(height, Math.Min(pixels.Length / Math.Max(1, stride), hitMask.Length / Math.Max(1, stride)));
        for (int y = 0; y < limit; y++)
        {
            int row = y * stride;
            int edgeY = Math.Min(y, height - 1 - y);
            for (int x = 0; x < width; x++)
            {
                int index = row + x;
                if (hitMask[index] != 0)
                {
                    continue;
                }

                uint argb = pixels[index];
                uint alpha = argb >> 24;
                if (alpha == 0)
                {
                    if (argb != 0)
                    {
                        pixels[index] = 0;
                    }

                    continue;
                }

                int edgeX = Math.Min(x, width - 1 - x);
                int distance = Math.Min(edgeX, edgeY);
                if (distance <= 0)
                {
                    pixels[index] = 0;
                    continue;
                }

                if (distance >= fadePx)
                {
                    continue;
                }

                float t = distance / fadePx;
                float factor = t * t * (3f - (2f * t));
                int faded = (int)((alpha * factor) + 0.5f);
                if (faded <= 0)
                {
                    pixels[index] = 0;
                }
                else
                {
                    pixels[index] = ((uint)Math.Min(faded, 255) << 24) | (argb & 0x00FF_FFFFu);
                }
            }
        }
    }

    public static void SanitizeAlpha(Span<uint> pixels, int width, int height, int stride)
    {
        int limit = Math.Min(height, pixels.Length / Math.Max(1, stride));
        for (int y = 0; y < limit; y++)
        {
            int row = y * stride;
            for (int x = 0; x < width; x++)
            {
                int index = row + x;
                uint argb = pixels[index];
                uint alpha = argb >> 24;
                if (alpha == 0)
                {
                    if (argb != 0)
                    {
                        pixels[index] = 0;
                    }

                    continue;
                }

                if (alpha < 8)
                {
                    pixels[index] = 0;
                    continue;
                }

                if (alpha == 255)
                {
                    continue;
                }

                uint rgb = argb & 0x00FF_FFFFu;
                uint r = (rgb >> 16) & 0xFFu;
                uint g = (rgb >> 8) & 0xFFu;
                uint b = rgb & 0xFFu;
                if (r < 190u || g < 190u || b < 190u)
                {
                    continue;
                }

                bool boundary = (x == 0 || (pixels[index - 1] >> 24) < 8)
                    || (x + 1 >= width || (pixels[index + 1] >> 24) < 8)
                    || (y == 0 || (pixels[index - stride] >> 24) < 8)
                    || (y + 1 >= height || (pixels[index + stride] >> 24) < 8);
                if (boundary)
                {
                    pixels[index] = (255u << 24) | rgb;
                }
            }
        }
    }
}
