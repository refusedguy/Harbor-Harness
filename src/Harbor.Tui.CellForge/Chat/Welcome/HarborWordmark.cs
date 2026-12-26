using System.Text;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.Framework.Rendering.Widgets;

namespace Harbor.Tui.CellForge.Welcome;

/// <summary>Visual candidate for the welcome HARBOR wordmark.</summary>
internal enum HarborLogoVariant : byte
{
    /// <summary>Flat two-tone half-block wordmark with a muted baseline.</summary>
    Flat = 0,

    /// <summary>Extruded 3D bevel wordmark with a block shadow.</summary>
    Extruded = 1,

    /// <summary>Bold block wordmark with cream highlights.</summary>
    Chunky = 2,

    /// <summary>Two-tone wordmark over a tide wave underline.</summary>
    Beacon = 3,
}

/// <summary>
/// Adaptive half-block HARBOR wordmark. The canonical 42 by 8 pixel grid
/// (42 by 4 cells) matches the reference input card width; other logo rects
/// resolve glyph width, spacing and row count so the wordmark fills the card
/// width. Empty pixels stay transparent so the welcome scene shows through.
/// Rects below <see cref="MinimumWidth"/> by <see cref="MinimumHeight"/> are
/// left to the caller's plain-text fallback.
/// </summary>
internal static class HarborWordmark
{
    internal const int Width = 42;
    internal const int Height = 4;
    internal const int MinimumWidth = 20;
    internal const int MinimumHeight = 3;
    internal const string VariantVariable = "HARBOR_LOGO_VARIANT";

    internal static readonly HarborLogoVariant EnvironmentVariant =
        ResolveVariant(Environment.GetEnvironmentVariable(VariantVariable));

    private static HarborLogoVariant? _overrideForTests;

    internal static HarborLogoVariant CurrentVariant => _overrideForTests ?? EnvironmentVariant;

    private static readonly Rune FullBlock = new(0x2588);
    private static readonly Rune UpperHalf = new(0x2580);
    private static readonly Rune LowerHalf = new(0x2584);

    /// <summary>Parses the variant env value; unknown or empty values use Flat.</summary>
    internal static HarborLogoVariant ResolveVariant(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return HarborLogoVariant.Flat;
        }

        ReadOnlySpan<char> value = raw.AsSpan().Trim();
        if (value.Length == 1 && value[0] is >= '0' and <= '3')
        {
            return (HarborLogoVariant)(value[0] - '0');
        }

        return HarborLogoVariant.Flat;
    }

    /// <summary>Pins the variant for deterministic tests; null restores the env value.</summary>
    internal static void SetOverrideForTests(HarborLogoVariant? variant) => _overrideForTests = variant;

    /// <summary>
    /// Paints the wordmark across <paramref name="logo"/> and returns the
    /// exact rect it occupies, or default when the rect is too small.
    /// </summary>
    internal static Rect Paint(ScreenBuffer buffer, Rect logo)
    {
        if (logo.Width < MinimumWidth || logo.Height < MinimumHeight)
        {
            return default;
        }

        if (logo.X < 0
            || logo.Y < 0
            || logo.X + logo.Width > buffer.Cols
            || logo.Y + logo.Height > buffer.Rows)
        {
            return default;
        }

        HarborLogoVariant variant = CurrentVariant;
        int pixelRows = logo.Height * 2;
        int glyphHeight;
        int waveRows = 0;
        if (pixelRows >= 8)
        {
            if (variant == HarborLogoVariant.Beacon)
            {
                glyphHeight = 6;
                waveRows = 2;
            }
            else
            {
                glyphHeight = 7;
            }
        }
        else
        {
            glyphHeight = 5;
            if (variant == HarborLogoVariant.Beacon)
            {
                waveRows = 1;
            }
        }

        int glyphWidth = Math.Clamp(logo.Width / 8, 3, 8);
        while (glyphWidth > 3 && logo.Width - (glyphWidth * 6) < 5)
        {
            glyphWidth--;
        }

        bool reserveShadow = variant == HarborLogoVariant.Extruded
            && logo.Width - ((glyphWidth + 1) * 6) >= 5;
        int slotWidth = reserveShadow ? glyphWidth + 1 : glyphWidth;
        int totalGap = logo.Width - (slotWidth * 6);
        int baseGap = totalGap / 5;
        int gapRemainder = totalGap % 5;
        int blockHeight = glyphHeight + (waveRows > 0 ? waveRows : 1);
        int verticalOffset = Math.Max(0, (pixelRows - blockHeight) / 2);

        var metrics = new WordmarkMetrics(
            logo.Width,
            glyphWidth,
            glyphHeight,
            verticalOffset,
            waveRows,
            variant);

        Span<int> starts = stackalloc int[6];
        int cursor = 0;
        for (int i = 0; i < 6; i++)
        {
            starts[i] = cursor;
            if (i < 5)
            {
                cursor += slotWidth + GapAt(i, baseGap, gapRemainder);
            }
        }

        var colors = new WordmarkColors(
            ChatPalette.Accent,
            ChatPalette.Warning,
            ChatPalette.Text,
            ChatPalette.Muted);

        for (int row = 0; row < logo.Height; row++)
        {
            int topY = row * 2;
            int bottomY = topY + 1;
            for (int column = 0; column < logo.Width; column++)
            {
                bool top = TryGetPixel(column, topY, in metrics, starts, in colors, out PackedColor topTone);
                bool bottom = TryGetPixel(column, bottomY, in metrics, starts, in colors, out PackedColor bottomTone);
                if (!top && !bottom)
                {
                    continue;
                }

                Rune rune;
                PackedColor fg;
                PackedColor bg = default;
                if (top && bottom)
                {
                    if (topTone == bottomTone)
                    {
                        rune = FullBlock;
                        fg = topTone;
                    }
                    else
                    {
                        rune = UpperHalf;
                        fg = topTone;
                        bg = bottomTone;
                    }
                }
                else if (top)
                {
                    rune = UpperHalf;
                    fg = topTone;
                }
                else
                {
                    rune = LowerHalf;
                    fg = bottomTone;
                }

                var style = new CellStyle(fg, bg);
                buffer.SetRune(logo.X + column, logo.Y + row, rune, in style);
            }
        }

        return new Rect(logo.X, logo.Y, logo.Width, logo.Height);
    }

    private static bool TryGetPixel(
        int px,
        int py,
        in WordmarkMetrics metrics,
        ReadOnlySpan<int> starts,
        in WordmarkColors colors,
        out PackedColor color)
    {
        color = default;
        if (metrics.Variant == HarborLogoVariant.Beacon)
        {
            int waveTop = metrics.VerticalOffset + metrics.GlyphHeight;
            if (py >= waveTop)
            {
                int waveRow = py - waveTop;
                return waveRow < metrics.WaveRows
                    && TryGetWavePixel(px, waveRow, in metrics, in colors, out color);
            }

            if (TryGetFace(px, py, in metrics, starts, out int letter, out _, out int localY))
            {
                color = localY == 0 ? colors.Cream : BaseTone(letter, in colors);
                return true;
            }

            return false;
        }

        int baselineY = metrics.VerticalOffset + metrics.GlyphHeight;
        if (TryGetFace(px, py, in metrics, starts, out int faceLetter, out int localX, out int faceY))
        {
            PackedColor baseColor = BaseTone(faceLetter, in colors);
            color = metrics.Variant switch
            {
                HarborLogoVariant.Extruded => faceY == 0 ? colors.Cream : baseColor,
                HarborLogoVariant.Chunky => faceY == 0 || (faceY == 1 && localX == 0)
                    ? colors.Cream
                    : baseColor,
                _ => faceLetter >= 3 && faceY == 0 ? colors.Cream : baseColor,
            };
            return true;
        }

        if (metrics.Variant == HarborLogoVariant.Extruded)
        {
            if (py == baselineY)
            {
                if (TryGetFace(px, py - 1, in metrics, starts, out _, out _, out _)
                    || TryGetFace(px - 1, py - 1, in metrics, starts, out _, out _, out _))
                {
                    color = colors.Muted;
                    return true;
                }

                return false;
            }

            if (TryGetFace(px - 1, py, in metrics, starts, out _, out int sourceX, out _)
                && (metrics.GlyphWidth > 3 || sourceX == metrics.GlyphWidth - 1))
            {
                color = colors.Muted;
                return true;
            }

            return false;
        }

        if (py == baselineY
            && TryGetFace(px, py - 1, in metrics, starts, out _, out _, out _))
        {
            color = colors.Muted;
            return true;
        }

        return false;
    }

    private static bool TryGetWavePixel(
        int px,
        int waveRow,
        in WordmarkMetrics metrics,
        in WordmarkColors colors,
        out PackedColor color)
    {
        color = default;
        PackedColor baseColor = px < (metrics.Width / 2) ? colors.Accent : colors.Warning;
        int phase = px % 8;
        if (metrics.WaveRows >= 2)
        {
            if (waveRow == 0)
            {
                if (phase >= 4)
                {
                    return false;
                }

                color = phase < 2 ? colors.Cream : baseColor;
                return true;
            }

            if (waveRow == 1)
            {
                if (phase < 4)
                {
                    return false;
                }

                color = baseColor;
                return true;
            }

            return false;
        }

        color = phase < 2 ? colors.Cream : baseColor;
        return true;
    }

    private static bool TryGetFace(
        int px,
        int py,
        in WordmarkMetrics metrics,
        ReadOnlySpan<int> starts,
        out int letter,
        out int localX,
        out int localY)
    {
        letter = -1;
        localX = 0;
        localY = py - metrics.VerticalOffset;
        if (localY < 0 || localY >= metrics.GlyphHeight || px < 0)
        {
            return false;
        }

        for (int i = 0; i < 6; i++)
        {
            int start = starts[i];
            if (px < start || px >= start + metrics.GlyphWidth)
            {
                continue;
            }

            localX = px - start;
            if (IsGlyphPixel(
                    i,
                    localX,
                    localY,
                    metrics.GlyphWidth,
                    metrics.GlyphHeight,
                    metrics.Variant == HarborLogoVariant.Chunky))
            {
                letter = i;
                return true;
            }

            return false;
        }

        return false;
    }

    private static bool IsGlyphPixel(int letter, int x, int y, int width, int height, bool bold)
    {
        int thickness = bold && width >= 5 ? 2 : 1;
        int middle = height / 2;
        bool left = x < thickness;
        bool right = x >= width - thickness;

        if (letter == 0)
        {
            return left || right || y == middle;
        }

        if (letter == 1)
        {
            return y == 0
                ? x >= 1 && x <= width - 2
                : y == middle || left || right;
        }

        if (letter is 2 or 5)
        {
            if (y <= middle)
            {
                if (y == 0 || y == middle)
                {
                    return x <= width - 2;
                }

                return left || right;
            }

            int denominator = height - 1 - middle;
            int leg = 1 + (((y - middle) * (width - 2)) + (denominator / 2)) / denominator;
            if (leg > width - 1)
            {
                leg = width - 1;
            }

            return left || x == leg;
        }

        if (letter == 3)
        {
            if (left)
            {
                return true;
            }

            if (y == 0 || y == middle || y == height - 1)
            {
                return x <= width - 2;
            }

            return right;
        }

        if (y == 0 || y == height - 1)
        {
            return x >= 1 && x <= width - 2;
        }

        return left || right;
    }

    private static int GapAt(int index, int baseGap, int remainder)
    {
        if (index is 0 or 4)
        {
            return baseGap;
        }

        if (index is 1 or 3)
        {
            return baseGap + (remainder >= 3 ? 1 : 0);
        }

        int extra = remainder switch
        {
            1 => 1,
            2 => 2,
            3 => 1,
            4 => 2,
            _ => 0,
        };
        return baseGap + extra;
    }

    private static PackedColor BaseTone(int letter, in WordmarkColors colors) =>
        letter < 3 ? colors.Accent : colors.Warning;

    private readonly struct WordmarkMetrics
    {
        public WordmarkMetrics(
            int width,
            int glyphWidth,
            int glyphHeight,
            int verticalOffset,
            int waveRows,
            HarborLogoVariant variant)
        {
            Width = width;
            GlyphWidth = glyphWidth;
            GlyphHeight = glyphHeight;
            VerticalOffset = verticalOffset;
            WaveRows = waveRows;
            Variant = variant;
        }

        public readonly int Width;
        public readonly int GlyphWidth;
        public readonly int GlyphHeight;
        public readonly int VerticalOffset;
        public readonly int WaveRows;
        public readonly HarborLogoVariant Variant;
    }

    private readonly struct WordmarkColors
    {
        public WordmarkColors(PackedColor accent, PackedColor warning, PackedColor cream, PackedColor muted)
        {
            Accent = accent;
            Warning = warning;
            Cream = cream;
            Muted = muted;
        }

        public readonly PackedColor Accent;
        public readonly PackedColor Warning;
        public readonly PackedColor Cream;
        public readonly PackedColor Muted;
    }
}
