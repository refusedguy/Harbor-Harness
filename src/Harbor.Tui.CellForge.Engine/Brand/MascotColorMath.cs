using System;
using System.Numerics;

namespace Harbor.Tui.CellForge.Brand;

/// <summary>Internal RGB24 helpers, alpha-independent and allocation-free.</summary>
internal static class MascotColorMath
{
    public const string AsciiRamp = " .:-=+*#%@";

    private static readonly byte[] Ansi16 =
    [
        0x00, 0x00, 0x00,
        0x80, 0x00, 0x00,
        0x00, 0x80, 0x00,
        0x80, 0x80, 0x00,
        0x00, 0x00, 0x80,
        0x80, 0x00, 0x80,
        0x00, 0x80, 0x80,
        0xC0, 0xC0, 0xC0,
        0x80, 0x80, 0x80,
        0xFF, 0x00, 0x00,
        0x00, 0xFF, 0x00,
        0xFF, 0xFF, 0x00,
        0x00, 0x00, 0xFF,
        0xFF, 0x00, 0xFF,
        0x00, 0xFF, 0xFF,
        0xFF, 0xFF, 0xFF,
    ];

    public static uint Pack(byte r, byte g, byte b) =>
        ((uint)r << 16) | ((uint)g << 8) | b;

    public static uint Opaque(uint rgb) => 0xFF00_0000u | (rgb & 0x00FF_FFFFu);

    public static uint PackArgb(uint rgb, float alpha)
    {
        int a = (int)MathF.Round(Math.Clamp(alpha, 0f, 1f) * 255f);
        return ((uint)a << 24) | (rgb & 0x00FF_FFFFu);
    }

    public static uint Alpha(uint argb) => argb >> 24;

    public static float AlphaFloat(uint argb) => (argb >> 24) / 255f;

    public static uint RgbOf(uint argb) => argb & 0x00FF_FFFFu;

    /// <summary>
    /// Composites opaque <paramref name="srcRgb"/> with <paramref name="alpha"/>
    /// over straight-alpha ARGB <paramref name="dst"/>. Fully transparent results
    /// are emitted as exactly 0x00000000 so no dirty RGB survives on alpha 0.
    /// </summary>
    public static uint BlendRgb(uint dst, uint srcRgb, float alpha)
    {
        float sa = Math.Clamp(alpha, 0f, 1f);
        if (sa <= 0f)
        {
            return dst >> 24 == 0 ? 0u : dst;
        }

        if (sa >= 1f)
        {
            return Opaque(srcRgb);
        }

        uint daBits = dst >> 24;
        float da = daBits / 255f;
        float outA = sa + (da * (1f - sa));
        if (outA <= 1e-5f)
        {
            return 0;
        }

        int a = (int)((outA * 255f) + 0.5f);
        if (a <= 0)
        {
            return 0;
        }

        int dr = (int)((dst >> 16) & 0xFFu);
        int dg = (int)((dst >> 8) & 0xFFu);
        int db = (int)(dst & 0xFFu);
        int sr = (int)((srcRgb >> 16) & 0xFFu);
        int sg = (int)((srcRgb >> 8) & 0xFFu);
        int sb = (int)(srcRgb & 0xFFu);
        float dw = da * (1f - sa);
        int r = (int)(((sr * sa) + (dr * dw)) / outA + 0.5f);
        int g = (int)(((sg * sa) + (dg * dw)) / outA + 0.5f);
        int b = (int)(((sb * sa) + (db * dw)) / outA + 0.5f);
        int clampedA = Math.Clamp(a, 0, 255);
        if (clampedA == 0)
        {
            return 0;
        }

        return ((uint)clampedA << 24)
            | ((uint)Math.Clamp(r, 0, 255) << 16)
            | ((uint)Math.Clamp(g, 0, 255) << 8)
            | (uint)Math.Clamp(b, 0, 255);
    }

    public static uint ScaleRgb(uint rgb, float factor)
    {
        float f = Math.Clamp(factor, 0f, 2f);
        int r = (int)((int)((rgb >> 16) & 0xFFu) * f);
        int g = (int)((int)((rgb >> 8) & 0xFFu) * f);
        int b = (int)((int)(rgb & 0xFFu) * f);
        return Pack((byte)Math.Clamp(r, 0, 255), (byte)Math.Clamp(g, 0, 255), (byte)Math.Clamp(b, 0, 255));
    }

    public static uint AverageArgb(uint a, uint b)
    {
        uint aa = a >> 24;
        uint ab = b >> 24;
        if (aa == 0)
        {
            return b;
        }

        if (ab == 0)
        {
            return a;
        }

        float weightA = aa;
        float weightB = ab;
        float total = weightA + weightB;
        int r = (int)((int)((a >> 16) & 0xFFu) * weightA + (int)((b >> 16) & 0xFFu) * weightB) / (int)total;
        int g = (int)((int)((a >> 8) & 0xFFu) * weightA + (int)((b >> 8) & 0xFFu) * weightB) / (int)total;
        int bl = (int)((int)(a & 0xFFu) * weightA + (int)(b & 0xFFu) * weightB) / (int)total;
        int alpha = (int)((aa + ab) * 0.5f + 0.5f);
        return ((uint)alpha << 24) | ((uint)r << 16) | ((uint)g << 8) | (uint)bl;
    }

    public static uint Pack(Vector3 color)
    {
        int r = (int)MathF.Round(Math.Clamp(color.X, 0f, 1f) * 255f);
        int g = (int)MathF.Round(Math.Clamp(color.Y, 0f, 1f) * 255f);
        int b = (int)MathF.Round(Math.Clamp(color.Z, 0f, 1f) * 255f);
        return Pack((byte)r, (byte)g, (byte)b);
    }

    public static Vector3 ToVector(MascotColor color)
    {
        if (!color.IsRgb)
        {
            return Vector3.Zero;
        }

        (byte r, byte g, byte b) = color.RgbChannels;
        return new Vector3(r / 255f, g / 255f, b / 255f);
    }

    public static Vector3 ToVector(uint rgb) => new(
        ((rgb >> 16) & 0xFFu) / 255f,
        ((rgb >> 8) & 0xFFu) / 255f,
        (rgb & 0xFFu) / 255f);

    public static uint Blend(uint dst, uint src, float alpha)
    {
        float t = Math.Clamp(alpha, 0f, 1f);
        if (t <= 0f)
        {
            return dst;
        }

        if (t >= 1f)
        {
            return src;
        }

        int dr = (int)((dst >> 16) & 0xFFu);
        int dg = (int)((dst >> 8) & 0xFFu);
        int db = (int)(dst & 0xFFu);
        int sr = (int)((src >> 16) & 0xFFu);
        int sg = (int)((src >> 8) & 0xFFu);
        int sb = (int)(src & 0xFFu);
        int r = dr + (int)((sr - dr) * t);
        int g = dg + (int)((sg - dg) * t);
        int b = db + (int)((sb - db) * t);
        return Pack((byte)r, (byte)g, (byte)b);
    }

    public static float Luminance(uint rgb)
    {
        float r = (rgb >> 16) & 0xFFu;
        float g = (rgb >> 8) & 0xFFu;
        float b = rgb & 0xFFu;
        return (0.2126f * r) + (0.7152f * g) + (0.0722f * b);
    }

    public static MascotColor ToMascotColor(uint rgb, MascotColorMode mode) => mode switch
    {
        MascotColorMode.TrueColor => MascotColor.Rgb((byte)((rgb >> 16) & 0xFFu), (byte)((rgb >> 8) & 0xFFu), (byte)(rgb & 0xFFu)),
        MascotColorMode.Ansi256 => MascotColor.Indexed(Quantize256(rgb)),
        MascotColorMode.Ansi16 => MascotColor.Indexed(Quantize16(rgb)),
        _ => MascotColor.Default,
    };

    public static byte Quantize256(uint rgb)
    {
        int r = (int)((rgb >> 16) & 0xFFu);
        int g = (int)((rgb >> 8) & 0xFFu);
        int b = (int)(rgb & 0xFFu);

        int ri = (r * 5 + 127) / 255;
        int gi = (g * 5 + 127) / 255;
        int bi = (b * 5 + 127) / 255;
        int cubeR = ri * 51;
        int cubeG = gi * 51;
        int cubeB = bi * 51;
        int cubeIndex = 16 + (36 * ri) + (6 * gi) + bi;
        int cubeDistance = ((r - cubeR) * (r - cubeR))
            + ((g - cubeG) * (g - cubeG))
            + ((b - cubeB) * (b - cubeB));

        int grayLevel = Math.Clamp((int)MathF.Round(((r + g + b) / 3f - 8f) / 10f), 0, 23);
        int gray = 8 + (grayLevel * 10);
        int grayIndex = 232 + grayLevel;
        int grayDistance = ((r - gray) * (r - gray))
            + ((g - gray) * (g - gray))
            + ((b - gray) * (b - gray));

        return (byte)(grayDistance < cubeDistance ? grayIndex : cubeIndex);
    }

    public static byte Quantize16(uint rgb)
    {
        int r = (int)((rgb >> 16) & 0xFFu);
        int g = (int)((rgb >> 8) & 0xFFu);
        int b = (int)(rgb & 0xFFu);
        int best = 0;
        int bestDistance = int.MaxValue;
        for (int index = 0; index < 16; index++)
        {
            int offset = index * 3;
            int pr = Ansi16[offset];
            int pg = Ansi16[offset + 1];
            int pb = Ansi16[offset + 2];
            int distance = ((r - pr) * (r - pr))
                + ((g - pg) * (g - pg))
                + ((b - pb) * (b - pb));
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = index;
            }
        }

        return (byte)best;
    }
}
