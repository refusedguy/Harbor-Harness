using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Raster.Drawing;

namespace Harbor.Tui.CellForge.UiDebug;

/// <summary>One tile placed on a deterministic PNG contact sheet.</summary>
public sealed record UiDebugContactSheetTile(string Label, UiDebugSnapshot Snapshot);

/// <summary>
///     Deterministic text, ANSI and PNG renderers for <see cref="UiDebugSnapshot" />.
///     All output is generated from the painted cell grid, never from a live terminal.
/// </summary>
public static class UiDebugArtifacts
{
    private const int DefaultCellWidth = 6;
    private const int DefaultCellHeight = 9;
    private const int SheetCellWidth = 5;
    private const int SheetCellHeight = 8;
    private const uint DefaultFg = 0xFFD7DEE9u;
    private const uint DefaultBg = 0xFF0B0F14u;
    private const uint SheetBackground = 0xFF070B12u;
    private const uint SheetLabel = 0xFFE2E8F0u;

    private static readonly uint[] IndexedPalette =
    [
        0xFF000000u, 0xFFAA3145u, 0xFF3DAA52u, 0xFFB58900u, 0xFF2D7DD2u, 0xFFA855F7u, 0xFF1FB8A6u, 0xFFD7DEE9u,
        0xFF5C6773u, 0xFFFF6B81u, 0xFF7EE787u, 0xFFFFD866u, 0xFF79C0FFu, 0xFFD2A8FFu, 0xFF56D4DDu, 0xFFFFFFFFu,
    ];

    /// <summary>Renders the snapshot as plain text rows (one line per terminal row).</summary>
    public static string RenderText(UiDebugSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Grid is { Count: > 0 } grid)
        {
            return string.Join("\n", grid);
        }

        if (snapshot.CellGrid is { Count: > 0 } cells)
        {
            return JoinCellGrid(cells, snapshot.Cols, snapshot.Rows);
        }

        return string.Empty;
    }

    /// <summary>Renders the snapshot as ANSI truecolor/256-color text.</summary>
    public static string RenderAnsi(UiDebugSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.CellGrid is not { Count: > 0 } cells)
        {
            return RenderText(snapshot);
        }

        var builder = new StringBuilder(cells.Count * 4);
        var row = new StringBuilder(Math.Max(16, snapshot.Cols));
        int lastY = -1;
        string lastStyle = string.Empty;
        for (int i = 0; i < cells.Count; i++)
        {
            UiDebugCell cell = cells[i];
            if (cell.Y != lastY)
            {
                if (lastY >= 0)
                {
                    builder.Append(row);
                    builder.Append("\x1b[0m\n");
                    row.Clear();
                }

                lastY = cell.Y;
                lastStyle = string.Empty;
            }

            if (cell.Rune.Length == 0)
            {
                continue;
            }

            string style = AnsiStyle(cell);
            if (!string.Equals(style, lastStyle, StringComparison.Ordinal))
            {
                row.Append("\x1b[0m");
                row.Append(style);
                lastStyle = style;
            }

            row.Append(cell.Rune);
        }

        if (lastY >= 0)
        {
            builder.Append(row);
            builder.Append("\x1b[0m");
        }

        return builder.ToString();
    }

    /// <summary>Renders one snapshot to a deterministic ARGB PNG.</summary>
    public static byte[] RenderPng(UiDebugSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        int cellW = snapshot.Cols >= 180 ? 5 : DefaultCellWidth;
        int cellH = snapshot.Cols >= 180 ? 8 : DefaultCellHeight;
        int width = Math.Max(1, snapshot.Cols * cellW);
        int height = Math.Max(1, snapshot.Rows * cellH);
        uint[] pixels = new uint[width * height];
        Array.Fill(pixels, DefaultBg);
        RenderCells(snapshot, pixels, width, 0, 0, cellW, cellH, drawBackground: true);
        RenderKittyImages(snapshot, pixels, width, 0, 0, cellW, cellH);
        return PngOutput.EncodeArgb(pixels, width, height);
    }

    /// <summary>Renders a deterministic contact sheet PNG from one or more snapshot tiles.</summary>
    public static byte[] RenderContactSheet(IReadOnlyList<UiDebugContactSheetTile> tiles, int columns = 2)
    {
        ArgumentNullException.ThrowIfNull(tiles);
        if (tiles.Count == 0)
        {
            uint[] empty = new uint[120 * 40];
            Array.Fill(empty, SheetBackground);
            return PngOutput.EncodeArgb(empty, 120, 40);
        }

        int maxCols = 1;
        int maxRows = 1;
        foreach (UiDebugContactSheetTile tile in tiles)
        {
            maxCols = Math.Max(maxCols, tile.Snapshot.Cols);
            maxRows = Math.Max(maxRows, tile.Snapshot.Rows);
        }

        int tileWidth = maxCols * SheetCellWidth;
        int tileHeight = maxRows * SheetCellHeight;
        const int labelHeight = 12;
        const int padding = 4;
        int tileOuterHeight = labelHeight + tileHeight + padding;
        int cols = Math.Max(1, Math.Min(columns, tiles.Count));
        int rows = (tiles.Count + cols - 1) / cols;
        int sheetWidth = padding + cols * (tileWidth + padding);
        int sheetHeight = padding + rows * (tileOuterHeight + padding);
        uint[] sheet = new uint[sheetWidth * sheetHeight];
        Array.Fill(sheet, SheetBackground);

        for (int i = 0; i < tiles.Count; i++)
        {
            int col = i % cols;
            int row = i / cols;
            int x = padding + col * (tileWidth + padding);
            int y = padding + row * (tileOuterHeight + padding);
            UiDebugContactSheetTile tile = tiles[i];
            string label = TruncateLabel(tile.Label, Math.Max(4, (tileWidth - 2) / 5));
            DrawText(sheet, sheetWidth, x + padding, y + 2, label, SheetLabel);
            uint[] tilePixels = new uint[tileWidth * tileHeight];
            Array.Fill(tilePixels, DefaultBg);
            RenderCellsInto(tile.Snapshot, tilePixels, tileWidth, 0, 0, SheetCellWidth, SheetCellHeight);
            RenderKittyImages(tile.Snapshot, tilePixels, tileWidth, 0, 0, SheetCellWidth, SheetCellHeight);
            Blit(sheet, sheetWidth, sheetHeight, tilePixels, tileWidth, tileHeight, x, y + labelHeight);
        }

        return PngOutput.EncodeArgb(sheet, sheetWidth, sheetHeight);
    }

    /// <summary>Stable SHA-256 fingerprint of the snapshot cell grid/text.</summary>
    public static string Fingerprint(UiDebugSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        byte[] bytes = Encoding.UTF8.GetBytes(RenderText(snapshot));
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private static string JoinCellGrid(IReadOnlyList<UiDebugCell> cells, int cols, int rows)
    {
        var builder = new StringBuilder(cols * rows);
        int lastY = -1;
        for (int i = 0; i < cells.Count; i++)
        {
            UiDebugCell cell = cells[i];
            if (cell.Y != lastY)
            {
                if (lastY >= 0)
                {
                    builder.Append('\n');
                }

                lastY = cell.Y;
            }

            if (cell.Rune.Length > 0)
            {
                builder.Append(cell.Rune);
            }
        }

        return builder.ToString().TrimEnd();
    }

    private static string AnsiStyle(UiDebugCell cell)
    {
        var builder = new StringBuilder(32);
        bool reverse = cell.Attrs.Contains("reverse", StringComparison.Ordinal);
        AppendAnsiColor(builder, cell.Fg, foreground: !reverse, background: reverse);
        AppendAnsiColor(builder, cell.Bg, foreground: reverse, background: !reverse);
        if (cell.Attrs.Contains("bold", StringComparison.Ordinal))
        {
            builder.Append("\x1b[1m");
        }

        if (cell.Attrs.Contains("dim", StringComparison.Ordinal))
        {
            builder.Append("\x1b[2m");
        }

        if (cell.Attrs.Contains("italic", StringComparison.Ordinal))
        {
            builder.Append("\x1b[3m");
        }

        if (cell.Attrs.Contains("underline", StringComparison.Ordinal))
        {
            builder.Append("\x1b[4m");
        }

        if (reverse)
        {
            builder.Append("\x1b[7m");
        }

        if (cell.Attrs.Contains("strike", StringComparison.Ordinal))
        {
            builder.Append("\x1b[9m");
        }

        return builder.ToString();
    }

    private static void AppendAnsiColor(StringBuilder builder, string color, bool foreground, bool background)
    {
        string prefix = foreground ? "38" : "48";
        if (string.Equals(color, "default", StringComparison.Ordinal))
        {
            builder.Append(foreground ? "\x1b[39m" : "\x1b[49m");
            return;
        }

        if (color.StartsWith('#'))
        {
            if (TryParseRgb(color, out byte r, out byte g, out byte b))
            {
                builder.Append('\x1b');
                builder.Append('[');
                builder.Append(prefix);
                builder.Append(";2;");
                builder.Append(r.ToString(CultureInfo.InvariantCulture));
                builder.Append(';');
                builder.Append(g.ToString(CultureInfo.InvariantCulture));
                builder.Append(';');
                builder.Append(b.ToString(CultureInfo.InvariantCulture));
                builder.Append('m');
            }

            return;
        }

        if (color.StartsWith("idx", StringComparison.Ordinal)
            && int.TryParse(color.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out int index))
        {
            builder.Append('\x1b');
            builder.Append('[');
            builder.Append(prefix);
            builder.Append(";5;");
            builder.Append(index.ToString(CultureInfo.InvariantCulture));
            builder.Append('m');
        }
        else
        {
            builder.Append(background ? "\x1b[49m" : "\x1b[39m");
        }
    }

    private static void RenderCells(
        UiDebugSnapshot snapshot,
        uint[] pixels,
        int targetWidth,
        int destX,
        int destY,
        int cellW,
        int cellH,
        bool drawBackground)
    {
        _ = drawBackground;
        RenderCellsInto(snapshot, pixels, targetWidth, destX, destY, cellW, cellH);
    }

    private static void RenderCellsInto(
        UiDebugSnapshot snapshot,
        uint[] pixels,
        int targetWidth,
        int destX,
        int destY,
        int cellW,
        int cellH)
    {
        if (snapshot.CellGrid is { Count: > 0 } cells)
        {
            for (int i = 0; i < cells.Count; i++)
            {
                UiDebugCell cell = cells[i];
                DrawCell(pixels, targetWidth, destX + (cell.X * cellW), destY + (cell.Y * cellH), cell, cellW, cellH);
            }

            return;
        }

        if (snapshot.Grid is { Count: > 0 } grid)
        {
            for (int y = 0; y < grid.Count; y++)
            {
                string row = grid[y];
                int col = 0;
                foreach (Rune rune in row.EnumerateRunes())
                {
                    DrawRune(pixels, targetWidth, destX + (col * cellW), destY + (y * cellH), rune, DefaultFg, cellW, cellH);
                    col += rune.Utf16SequenceLength > 1 && cellW > 5 ? 2 : 1;
                }
            }
        }
    }

    private static void RenderKittyImages(
        UiDebugSnapshot snapshot,
        uint[] pixels,
        int targetWidth,
        int destX,
        int destY,
        int cellW,
        int cellH)
    {
        if (snapshot.Images is not { Count: > 0 } images || targetWidth <= 0 || pixels.Length == 0)
        {
            return;
        }

        int targetHeight = pixels.Length / targetWidth;
        for (int n = 0; n < images.Count; n++)
        {
            UiDebugKittyImage image = images[n];
            byte[] png;
            try
            {
                png = Convert.FromBase64String(image.PngBase64);
            }
            catch (FormatException)
            {
                continue;
            }

            uint[]? source = Harbor.Tui.CellForge.Rendering.Graphics.PngToArgb(
                png,
                out int sourceWidth,
                out int sourceHeight);
            if (source is null || sourceWidth <= 0 || sourceHeight <= 0)
            {
                continue;
            }

            int targetX = destX + (image.X * cellW);
            int targetY = destY + (image.Y * cellH);
            int boxWidth = Math.Max(1, image.Cols * cellW);
            int boxHeight = Math.Max(1, image.Rows * cellH);
            for (int py = 0; py < boxHeight; py++)
            {
                int y = targetY + py;
                if ((uint)y >= (uint)targetHeight)
                {
                    continue;
                }

                int sy = Math.Min(sourceHeight - 1, (py * sourceHeight) / boxHeight);
                int rowBase = y * targetWidth;
                for (int px = 0; px < boxWidth; px++)
                {
                    int x = targetX + px;
                    if ((uint)x >= (uint)targetWidth)
                    {
                        continue;
                    }

                    int sx = Math.Min(sourceWidth - 1, (px * sourceWidth) / boxWidth);
                    BlendPixel(pixels, rowBase + x, source[(sy * sourceWidth) + sx]);
                }
            }
        }
    }

    private static void BlendPixel(uint[] pixels, int index, uint source)
    {
        uint alpha = source >> 24;
        if (alpha == 0)
        {
            return;
        }

        if (alpha == 255)
        {
            pixels[index] = source;
            return;
        }

        uint destination = pixels[index];
        uint destinationAlpha = destination >> 24;
        uint outAlpha = alpha + (((destinationAlpha * (255 - alpha)) + 127) / 255);
        uint r = BlendChannel((source >> 16) & 0xFFu, (destination >> 16) & 0xFFu, alpha);
        uint g = BlendChannel((source >> 8) & 0xFFu, (destination >> 8) & 0xFFu, alpha);
        uint b = BlendChannel(source & 0xFFu, destination & 0xFFu, alpha);
        pixels[index] = (outAlpha << 24) | (r << 16) | (g << 8) | b;
    }

    private static uint BlendChannel(uint source, uint destination, uint alpha) =>
        ((source * alpha) + (destination * (255 - alpha)) + 127) / 255;

    private static void DrawCell(
        uint[] pixels,
        int targetWidth,
        int x,
        int y,
        UiDebugCell cell,
        int cellW,
        int cellH)
    {
        uint fg = ResolveColor(cell.Fg, DefaultFg);
        uint bg = ResolveColor(cell.Bg, DefaultBg);
        if (cell.Attrs.Contains("reverse", StringComparison.Ordinal))
        {
            (fg, bg) = (bg, fg);
        }

        if (cell.Attrs.Contains("dim", StringComparison.Ordinal))
        {
            fg = Dim(fg, 0.65f);
        }

        FillRect(pixels, targetWidth, x, y, cellW, cellH, bg);
        if (cell.Rune.Length == 0)
        {
            return;
        }

        Rune rune = cell.Rune.EnumerateRunes().First();
        if (TryDrawBlock(pixels, targetWidth, x, y, cellW, cellH, rune, fg))
        {
            return;
        }

        DrawRune(pixels, targetWidth, x, y, rune, fg, cellW, cellH);
    }

    private static void DrawRune(
        uint[] pixels,
        int targetWidth,
        int x,
        int y,
        Rune rune,
        uint color,
        int cellW,
        int cellH)
    {
        char mapped = MapGlyph(rune);
        if (mapped == ' ')
        {
            return;
        }

        string rows = TextVectorGlyphs.RowString(mapped);
        int ox = Math.Max(0, (cellW - 5) / 2);
        int oy = Math.Max(0, (cellH - 7) / 2);
        for (int row = 0; row < 7; row++)
        {
            int rowStart = row * 6;
            for (int col = 0; col < 5; col++)
            {
                if (rows[rowStart + col] != '1')
                {
                    continue;
                }

                int px = x + ox + col;
                int py = y + oy + row;
                if ((uint)px < (uint)targetWidth)
                {
                    pixels[py * targetWidth + px] = color;
                }
            }
        }
    }

    private static bool TryDrawBlock(
        uint[] pixels,
        int targetWidth,
        int x,
        int y,
        int cellW,
        int cellH,
        Rune rune,
        uint color)
    {
        int code = rune.Value;
        if (code >= 0x2580 && code <= 0x259F)
        {
            switch (code)
            {
                case 0x2588:
                    FillRect(pixels, targetWidth, x, y, cellW, cellH, color);
                    return true;
                case 0x2580:
                    FillRect(pixels, targetWidth, x, y, cellW, cellH / 2, color);
                    return true;
                case 0x2584:
                    FillRect(pixels, targetWidth, x, y + (cellH / 2), cellW, cellH - (cellH / 2), color);
                    return true;
                case 0x258C:
                    FillRect(pixels, targetWidth, x, y, cellW / 2, cellH, color);
                    return true;
                case 0x2590:
                    FillRect(pixels, targetWidth, x + (cellW / 2), y, cellW - (cellW / 2), cellH, color);
                    return true;
                case 0x2591:
                case 0x2592:
                case 0x2593:
                    return false;
            }
        }

        return false;
    }

    private static char MapGlyph(Rune rune)
    {
        int code = rune.Value;
        if (code <= 0x7F)
        {
            char ascii = (char)code;
            return ascii is >= 'a' and <= 'z' ? char.ToUpperInvariant(ascii) : ascii;
        }

        return code switch
        {
            0x00B7 or 0x2022 or 0x2026 => '.',
            0x2014 or 0x2013 or 0x2500 => '-',
            0x2502 or 0x2503 or 0x258F or 0x258E or 0x258D or 0x258C => '|',
            0x250C or 0x2510 or 0x2514 or 0x2518 or 0x251C or 0x2524 or 0x252C or 0x2534 or 0x253C => '+',
            0x25CF or 0x25CB or 0x25C9 => 'o',
            0x2713 or 0x2714 => 'v',
            0x2717 or 0x2718 or 0x00D7 => 'x',
            0x2191 or 0x25B2 => '^',
            0x2193 or 0x25BC or 0x25BE => 'v',
            0x2190 or 0x25C0 or 0x2039 => '<',
            0x2192 or 0x25B6 or 0x25B8 or 0x203A => '>',
            0x26A0 => '!',
            0x2261 or 0x2263 => '=',
            0x2302 => 'h',
            0x229E => '+',
            0x2699 => '*',
            0x2315 => '?',
            0x29C9 or 0x29C8 => 'c',
            _ => '?',
        };
    }

    private static void DrawText(uint[] pixels, int width, int x, int y, string text, uint color)
    {
        int cursor = x;
        foreach (char c in text)
        {
            DrawRune(pixels, width, cursor, y - 1, new Rune(char.ToUpperInvariant(c)), color, 6, 9);
            cursor += 6;
            if (cursor >= width)
            {
                break;
            }
        }
    }

    private static string TruncateLabel(string label, int maxChars)
    {
        if (label.Length <= maxChars)
        {
            return label;
        }

        return maxChars <= 1 ? label[..1] : label[..(maxChars - 1)] + "…";
    }

    private static uint ResolveColor(string color, uint fallback)
    {
        if (string.Equals(color, "default", StringComparison.Ordinal))
        {
            return fallback;
        }

        if (color.StartsWith('#') && TryParseRgb(color, out byte r, out byte g, out byte b))
        {
            return 0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | b;
        }

        if (color.StartsWith("idx", StringComparison.Ordinal)
            && int.TryParse(color.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out int index)
            && index >= 0
            && index < IndexedPalette.Length)
        {
            return IndexedPalette[index];
        }

        return fallback;
    }

    private static bool TryParseRgb(string color, out byte r, out byte g, out byte b)
    {
        r = 0;
        g = 0;
        b = 0;
        if (color.Length != 7 || color[0] != '#')
        {
            return false;
        }

        return byte.TryParse(color.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r)
            && byte.TryParse(color.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g)
            && byte.TryParse(color.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b);
    }

    private static uint Dim(uint argb, float factor)
    {
        uint a = argb & 0xFF000000u;
        uint r = (uint)(((argb >> 16) & 0xFF) * factor);
        uint g = (uint)(((argb >> 8) & 0xFF) * factor);
        uint b = (uint)((argb & 0xFF) * factor);
        return a | (r << 16) | (g << 8) | b;
    }

    private static void FillRect(uint[] pixels, int targetWidth, int x, int y, int width, int height, uint color)
    {
        int targetHeight = pixels.Length / Math.Max(1, targetWidth);
        for (int dy = 0; dy < height; dy++)
        {
            int py = y + dy;
            if ((uint)py >= (uint)targetHeight)
            {
                continue;
            }

            int row = py * targetWidth;
            for (int dx = 0; dx < width; dx++)
            {
                int px = x + dx;
                if ((uint)px < (uint)targetWidth)
                {
                    pixels[row + px] = color;
                }
            }
        }
    }

    private static void Blit(
        uint[] dest,
        int destWidth,
        int destHeight,
        uint[] source,
        int sourceWidth,
        int sourceHeight,
        int destX,
        int destY)
    {
        for (int y = 0; y < sourceHeight; y++)
        {
            int py = destY + y;
            if ((uint)py >= (uint)destHeight)
            {
                continue;
            }

            int destRow = py * destWidth;
            int sourceRow = y * sourceWidth;
            for (int x = 0; x < sourceWidth; x++)
            {
                int px = destX + x;
                if ((uint)px < (uint)destWidth)
                {
                    dest[destRow + px] = source[sourceRow + x];
                }
            }
        }
    }
}
