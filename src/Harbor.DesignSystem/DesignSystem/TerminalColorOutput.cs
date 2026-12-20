using Harbor.Ui.Framework.Rendering;

namespace Harbor.DesignSystem;

/// <summary>Terminal colour capability the palette projection should target.</summary>
public enum ColorOutputMode : byte
{
    /// <summary>24-bit RGB output.</summary>
    TrueColor = 0,

    /// <summary>256-colour indexed output.</summary>
    Colors256 = 1,

    /// <summary>16-colour indexed output.</summary>
    Colors16 = 2,

    /// <summary>Monochrome output (NO_COLOR): all colours collapse to terminal default.</summary>
    NoColor = 3,
}

/// <summary>
/// Projects an <see cref="RgbColor" /> onto the active terminal capability.
/// Keeps palette widgets free of hardcoded hex values and gives 256/16/NO_COLOR
/// terminals a deterministic fallback instead of truecolor escapes.
/// </summary>
public static class TerminalColorOutput
{
    private static readonly RgbColor[] Ansi16 =
    [
        new(0, 0, 0), new(128, 0, 0), new(0, 128, 0), new(128, 128, 0),
        new(0, 0, 128), new(128, 0, 128), new(0, 128, 128), new(192, 192, 192),
        new(128, 128, 128), new(255, 0, 0), new(0, 255, 0), new(255, 255, 0),
        new(0, 0, 255), new(255, 0, 255), new(0, 255, 255), new(255, 255, 255),
    ];

    private static readonly int[] CubeLevels = [0, 95, 135, 175, 215, 255];

    /// <summary>Projects a theme colour to the packed colour for <paramref name="mode" />.</summary>
    public static PackedColor Project(RgbColor color, ColorOutputMode mode) => mode switch
    {
        ColorOutputMode.NoColor => PackedColor.Default,
        ColorOutputMode.Colors16 => PackedColor.Indexed((byte)To16(color)),
        ColorOutputMode.Colors256 => PackedColor.Indexed((byte)To256(color)),
        _ => PackedColor.Rgb(color.R, color.G, color.B),
    };

    /// <summary>Nearest xterm-256 palette index.</summary>
    public static int To256(RgbColor color)
    {
        int toCube = (NearestCubeIndex(color.R) << 16) | (NearestCubeIndex(color.G) << 8) | NearestCubeIndex(color.B);
        int r = CubeLevels[NearestCubeIndex(color.R)];
        int g = CubeLevels[NearestCubeIndex(color.G)];
        int b = CubeLevels[NearestCubeIndex(color.B)];
        int cube = 16 + (toCube >> 16) * 36 + ((toCube >> 8) & 0xFF) * 6 + (toCube & 0xFF);

        int grayIndex = (int)Math.Round(((color.R + color.G + color.B) / 3.0 - 8) / 10.0);
        grayIndex = Math.Clamp(grayIndex, 0, 23);
        int gray = 232 + grayIndex;
        int grayLevel = 8 + grayIndex * 10;

        long cubeDist = Dist(color, r, g, b);
        long grayDist = Dist(color, grayLevel, grayLevel, grayLevel);
        return grayDist < cubeDist ? gray : cube;
    }

    /// <summary>Nearest ANSI 16-colour index.</summary>
    public static int To16(RgbColor color)
    {
        int best = 0;
        long bestDist = long.MaxValue;
        for (int i = 0; i < Ansi16.Length; i++)
        {
            long d = Dist(color, Ansi16[i].R, Ansi16[i].G, Ansi16[i].B);
            if (d < bestDist)
            {
                bestDist = d;
                best = i;
            }
        }

        return best;
    }

    private static int NearestCubeIndex(byte channel)
    {
        int best = 0;
        int bestDelta = int.MaxValue;
        for (int i = 0; i < CubeLevels.Length; i++)
        {
            int delta = Math.Abs(CubeLevels[i] - channel);
            if (delta < bestDelta)
            {
                bestDelta = delta;
                best = i;
            }
        }

        return best;
    }

    private static long Dist(RgbColor c, int r, int g, int b)
    {
        long dr = c.R - r, dg = c.G - g, db = c.B - b;
        return dr * dr + dg * dg + db * db;
    }
}
