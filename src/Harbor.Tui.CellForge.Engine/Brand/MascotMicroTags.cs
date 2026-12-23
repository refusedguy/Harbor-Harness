using System;

namespace Harbor.Tui.CellForge.Brand;

/// <summary>
/// Bitmap micro-tags (92%, checkmark, lightning) drawn as pixel/braille shapes
/// from the particle ring buffer without string formatting or allocations.
/// </summary>
internal static class MascotMicroTags
{
    // 3x5 glyphs for 0-9 and %, one byte per row (3 LSBs).
    private static readonly byte[] Digits =
    [
        7, 5, 5, 5, 7, // 0
        2, 6, 2, 2, 7, // 1
        7, 1, 7, 4, 7, // 2
        7, 1, 7, 1, 7, // 3
        5, 5, 7, 1, 1, // 4
        7, 4, 7, 1, 7, // 5
        7, 4, 7, 5, 7, // 6
        7, 1, 2, 2, 2, // 7
        7, 5, 7, 5, 7, // 8
        7, 5, 7, 1, 7, // 9
        5, 1, 2, 4, 5, // %
    ];

    // 5x5 checkmark, one byte per row (5 LSBs, bit 4 = leftmost).
    private static readonly byte[] CheckRows = [0x01, 0x02, 0x04, 0x14, 0x08];

    // 5x7 lightning bolt.
    private static readonly byte[] LightningRows = [0x06, 0x0C, 0x1F, 0x06, 0x0C, 0x18, 0x10];

    public static byte CachePercent(float ratio)
    {
        float clamped = ratio <= 0f ? 0.92f : Math.Clamp(ratio, 0f, 1f);
        int value = (int)MathF.Round(clamped * 100f);
        return (byte)Math.Clamp(value, 0, 99);
    }

    public static uint BaseColor(MascotParticleKind kind) => kind switch
    {
        MascotParticleKind.MicroTagCheck => 0x10B981u,
        MascotParticleKind.MicroTagLightning => 0xFF8A1Eu,
        _ => 0xFFC45Au,
    };

    public static void GetTagSize(MascotParticleKind kind, out int width, out int height)
    {
        switch (kind)
        {
            case MascotParticleKind.MicroTagCheck:
                width = 5;
                height = 5;
                break;
            case MascotParticleKind.MicroTagLightning:
                width = 5;
                height = 7;
                break;
            default:
                width = 11;
                height = 5;
                break;
        }
    }

    /// <summary>Writes lit bitmap coordinates (x,y pairs) relative to the tag's top-left corner.</summary>
    public static int BuildDotCoords(MascotParticleKind kind, byte value, Span<int> coords)
    {
        int count = 0;
        switch (kind)
        {
            case MascotParticleKind.MicroTagCheck:
                AppendRows(CheckRows, 5, 0, 0, coords, ref count);
                break;
            case MascotParticleKind.MicroTagLightning:
                AppendRows(LightningRows, 5, 0, 0, coords, ref count);
                break;
            case MascotParticleKind.MicroTagPercent:
            {
                int clamped = value > 99 ? 99 : value;
                int tens = clamped / 10;
                int ones = clamped % 10;
                AppendGlyph(tens, 0, 0, coords, ref count);
                AppendGlyph(ones, 4, 0, coords, ref count);
                AppendGlyph(10, 8, 0, coords, ref count);
                break;
            }
        }

        return count;
    }

    public static void DrawPlaced(
        Span<uint> pixels,
        int width,
        int height,
        int stride,
        int figureRight,
        int figureTop,
        int figureBottom,
        MascotParticleKind kind,
        byte value,
        uint rgb,
        float alpha)
    {
        if (width <= 0 || height <= 0 || stride <= 0)
        {
            return;
        }

        GetTagSize(kind, out int tagWidth, out int tagHeight);
        int maxScale = width >= 96 ? 2 : 1;
        int gap = Math.Max(1, maxScale);
        if (!TryPlaceRight(
                width,
                height,
                maxScale,
                tagWidth,
                tagHeight,
                figureRight,
                figureTop,
                figureBottom,
                gap,
                out int originX,
                out int originY,
                out int pad,
                out int scale))
        {
            if (!TryPlaceAbove(
                    width,
                    height,
                    maxScale,
                    tagWidth,
                    tagHeight,
                    figureTop,
                    out originX,
                    out originY,
                    out pad,
                    out scale))
            {
                return;
            }
        }

        int glyphW = tagWidth * scale;
        int glyphH = tagHeight * scale;
        const uint padRgb = 0x0A1018u;
        int padX0 = originX;
        int padY0 = originY;
        int padX1 = originX + glyphW + (pad * 2);
        int padY1 = originY + glyphH + (pad * 2);
        uint padArgb = 0xFF00_0000u | padRgb;
        for (int y = Math.Max(0, padY0); y < Math.Min(height, padY1); y++)
        {
            int row = y * stride;
            for (int x = Math.Max(0, padX0); x < Math.Min(width, padX1); x++)
            {
                pixels[row + x] = padArgb;
            }
        }

        int glyphX = originX + pad;
        int glyphY = originY + pad;
        Span<int> coords = stackalloc int[128];
        int dots = BuildDotCoords(kind, value, coords);
        for (int i = 0; i < dots; i++)
        {
            int px = glyphX + (coords[i * 2] * scale);
            int py = glyphY + (coords[(i * 2) + 1] * scale);
            for (int sy = 0; sy < scale; sy++)
            {
                int y = py + sy;
                if ((uint)y >= (uint)height)
                {
                    continue;
                }

                int row = y * stride;
                for (int sx = 0; sx < scale; sx++)
                {
                    int x = px + sx;
                    if ((uint)x >= (uint)width)
                    {
                        continue;
                    }

                    int index = row + x;
                    pixels[index] = MascotColorMath.BlendRgb(pixels[index], rgb, alpha);
                }
            }
        }
    }

    private static bool TryPlaceRight(
        int width,
        int height,
        int maxScale,
        int tagWidth,
        int tagHeight,
        int figureRight,
        int figureTop,
        int figureBottom,
        int gap,
        out int originX,
        out int originY,
        out int pad,
        out int scale)
    {
        for (scale = maxScale; scale >= 1; scale--)
        {
            pad = scale >= 2 ? 2 : 1;
            int boxW = (tagWidth * scale) + (pad * 2);
            int boxH = (tagHeight * scale) + (pad * 2);
            originX = Math.Max(1, figureRight) + gap;
            if (originX + boxW + 1 > width)
            {
                pad = 1;
                boxW = (tagWidth * scale) + 2;
                if (originX + boxW + 1 > width)
                {
                    continue;
                }
            }

            if (boxH + 2 > height)
            {
                continue;
            }

            int anchor = figureTop > 0 ? figureTop : Math.Min(figureBottom, height - boxH - 2);
            originY = Math.Clamp(anchor, 1, height - 1 - boxH);
            return true;
        }

        originX = 1;
        originY = 1;
        pad = 1;
        scale = 1;
        return false;
    }

    private static bool TryPlaceAbove(
        int width,
        int height,
        int maxScale,
        int tagWidth,
        int tagHeight,
        int figureTop,
        out int originX,
        out int originY,
        out int pad,
        out int scale)
    {
        for (scale = maxScale; scale >= 1; scale--)
        {
            pad = 1;
            int boxW = (tagWidth * scale) + (pad * 2);
            int boxH = (tagHeight * scale) + (pad * 2);
            originX = Math.Max(1, width - 1 - boxW);
            originY = figureTop - 2 - boxH;
            if (originX >= 1 && originY >= 1 && boxH + 2 <= height)
            {
                return true;
            }
        }

        originX = 1;
        originY = 1;
        pad = 1;
        scale = 1;
        return false;
    }

    private static void AppendGlyph(int glyph, int offsetX, int offsetY, Span<int> coords, ref int count)
    {
        int baseIndex = glyph * 5;
        for (int row = 0; row < 5; row++)
        {
            byte bits = Digits[baseIndex + row];
            for (int col = 0; col < 3; col++)
            {
                if ((bits & (1 << (2 - col))) != 0)
                {
                    AppendPoint(offsetX + col, offsetY + row, coords, ref count);
                }
            }
        }
    }

    private static void AppendRows(
        ReadOnlySpan<byte> rows,
        int columns,
        int offsetX,
        int offsetY,
        Span<int> coords,
        ref int count)
    {
        for (int row = 0; row < rows.Length; row++)
        {
            byte bits = rows[row];
            for (int col = 0; col < columns; col++)
            {
                if ((bits & (1 << (columns - 1 - col))) != 0)
                {
                    AppendPoint(offsetX + col, offsetY + row, coords, ref count);
                }
            }
        }
    }

    private static void AppendPoint(int x, int y, Span<int> coords, ref int count)
    {
        if (((count * 2) + 1) >= coords.Length)
        {
            return;
        }

        coords[count * 2] = x;
        coords[(count * 2) + 1] = y;
        count++;
    }
}
