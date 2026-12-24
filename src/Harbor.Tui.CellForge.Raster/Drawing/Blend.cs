namespace Harbor.Tui.CellForge.Raster.Drawing;

/// <summary>Packed ARGB channel helpers and blend modes. All math is deterministic integer math.</summary>
public static class Blend
{
    /// <summary>Packs alpha, red, green and blue channels.</summary>
    public static uint Argb(byte alpha, byte red, byte green, byte blue) =>
        ((uint)alpha << 24) | ((uint)red << 16) | ((uint)green << 8) | blue;

    /// <summary>Packs opaque RGB channels.</summary>
    public static uint Rgb(byte red, byte green, byte blue) => Argb(0xFF, red, green, blue);

    /// <summary>Returns the alpha channel.</summary>
    public static byte AlphaOf(uint argb) => (byte)(argb >> 24);

    /// <summary>Returns the red channel.</summary>
    public static byte RedOf(uint argb) => (byte)(argb >> 16);

    /// <summary>Returns the green channel.</summary>
    public static byte GreenOf(uint argb) => (byte)(argb >> 8);

    /// <summary>Returns the blue channel.</summary>
    public static byte BlueOf(uint argb) => (byte)argb;

    /// <summary>Replaces the alpha channel, keeping RGB.</summary>
    public static uint WithAlpha(uint argb, byte alpha) => (argb & 0x00FF_FFFFu) | ((uint)alpha << 24);

    /// <summary>Scales the alpha channel by a factor clamped to 0..1.</summary>
    public static uint WithAlphaScale(uint argb, float scale)
    {
        float clamped = Math.Clamp(scale, 0f, 1f);
        return WithAlpha(argb, (byte)MathF.Round(AlphaOf(argb) * clamped));
    }

    /// <summary>Scales RGB channels by a factor clamped to 0..1, keeping alpha.</summary>
    public static uint ScaleRgb(uint argb, float scale)
    {
        float clamped = Math.Clamp(scale, 0f, 1f);
        uint r = (uint)MathF.Round(RedOf(argb) * clamped);
        uint g = (uint)MathF.Round(GreenOf(argb) * clamped);
        uint b = (uint)MathF.Round(BlueOf(argb) * clamped);
        return (argb & 0xFF00_0000u) | (r << 16) | (g << 8) | b;
    }

    /// <summary>SRC_OVER composite of <paramref name="source"/> over <paramref name="destination"/>.</summary>
    public static uint Over(uint destination, uint source)
    {
        uint sa = source >> 24;
        if (sa == 0)
        {
            return destination;
        }

        if (sa == 0xFFu)
        {
            return source;
        }

        uint da = destination >> 24;
        if (da == 0)
        {
            return source;
        }

        uint inv = 255u - sa;
        if (da == 255u)
        {
            uint r = ((RedOf(source) * sa) + (RedOf(destination) * inv)) / 255u;
            uint g = ((GreenOf(source) * sa) + (GreenOf(destination) * inv)) / 255u;
            uint b = ((BlueOf(source) * sa) + (BlueOf(destination) * inv)) / 255u;
            return Argb(0xFF, (byte)r, (byte)g, (byte)b);
        }

        uint outA = sa + (da * inv / 255u);
        uint fr = (RedOf(source) * sa + RedOf(destination) * da * inv / 255u) / outA;
        uint fg = (GreenOf(source) * sa + GreenOf(destination) * da * inv / 255u) / outA;
        uint fb = (BlueOf(source) * sa + BlueOf(destination) * da * inv / 255u) / outA;
        return Argb((byte)outA, (byte)fr, (byte)fg, (byte)fb);
    }

    /// <summary>SRC_OVER with the source alpha scaled by <paramref name="scale"/> (0..1).</summary>
    public static uint Over(uint destination, uint source, float scale) =>
        Over(destination, WithAlphaScale(source, scale));

    /// <summary>Additive blend: destination RGB plus scaled source RGB, alpha kept from destination.</summary>
    public static uint Additive(uint destination, uint source)
    {
        if ((source >> 24) == 0)
        {
            return destination;
        }

        uint r = Math.Min(255u, RedOf(destination) + RedOf(source) * (source >> 24) / 255u);
        uint g = Math.Min(255u, GreenOf(destination) + GreenOf(source) * (source >> 24) / 255u);
        uint b = Math.Min(255u, BlueOf(destination) + BlueOf(source) * (source >> 24) / 255u);
        uint a = Math.Max(destination >> 24, source >> 24);
        return Argb((byte)a, (byte)r, (byte)g, (byte)b);
    }

    /// <summary>Linear interpolation between two ARGB colors. t is clamped to 0..1.</summary>
    public static uint Lerp(uint from, uint to, float t)
    {
        float clamped = Math.Clamp(t, 0f, 1f);
        return Argb(
            Channel(AlphaOf(from), AlphaOf(to), clamped),
            Channel(RedOf(from), RedOf(to), clamped),
            Channel(GreenOf(from), GreenOf(to), clamped),
            Channel(BlueOf(from), BlueOf(to), clamped));
    }

    private static byte Channel(byte from, byte to, float t) => (byte)MathF.Round(from + (to - from) * t);

    /// <summary>Mean luminance of the RGB channels in 0..255.</summary>
    public static int Luminance(uint argb) =>
        (RedOf(argb) * 299 + GreenOf(argb) * 587 + BlueOf(argb) * 114) / 1000;
}
