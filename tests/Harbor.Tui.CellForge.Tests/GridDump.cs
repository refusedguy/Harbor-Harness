using System.Globalization;
using System.Text;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Grid-dump serialization for golden tests: a ScreenBuffer becomes a
/// three-layer text map — cosmetic row art, an exact per-cell
/// <c>col,row: rune style</c> listing of every non-default cell, and the raw
/// escaped ANSI captured by the recording backend. An SVG projection is
/// available for human PR review only (never asserted).
/// </summary>
internal static class GridDump
{
    /// <summary>
    /// Painted grids are Rendering-typed while the differ is engine-typed:
    /// golden flushes cross through this exact field-for-field snapshot so
    /// the pinned bytes don't move (both cell structs share the 16-byte
    /// layout, and row hashes are invalidated so the diff rehashes).
    /// </summary>
    internal static EngineCells.ScreenBuffer ToEngine(ScreenBuffer painted)
    {
        var eng = new EngineCells.ScreenBuffer(painted.Cols, painted.Rows);
        for (int y = 0; y < painted.Rows; y++)
        {
            for (int x = 0; x < painted.Cols; x++)
            {
                var c = painted.Get(x, y);
                eng.At(x, y) = EngineCells.Cell.FromRaw(c.Rune, c.Fg, c.Bg, c.Flags, c.Width);
            }
        }

        eng.InvalidateAll();
        return eng;
    }

    /// <summary>
    /// The reverse crossing, for diagnostics over terminal state (the
    /// engine FRONT mirror): exact field-for-field copy into a Rendering
    /// grid. Never asserted in goldens — message context only.
    /// </summary>
    internal static ScreenBuffer ToUi(EngineCells.ScreenBuffer front)
    {
        var ui = TestRender.Buffer(front.Cols, front.Rows);
        for (int y = 0; y < front.Rows; y++)
        {
            for (int x = 0; x < front.Cols; x++)
            {
                var c = front.Get(x, y);
                ui.At(x, y) = Cell.FromRaw(c.Rune, c.Fg, c.Bg, c.Flags, c.Width);
            }
        }

        ui.InvalidateAll();
        return ui;
    }

    /// <summary>Exact map: one <c>x,y: rune style width</c> line per non-blank cell.</summary>
    public static string Cells(ScreenBuffer buffer)
    {
        var sb = new StringBuilder();
        for (int y = 0; y < buffer.Rows; y++)
        {
            for (int x = 0; x < buffer.Cols; x++)
            {
                var cell = buffer.Get(x, y);
                if (cell.IsBlankSpace)
                {
                    continue;
                }

                sb.Append(CultureInfo.InvariantCulture, $"{x},{y}: {RuneToken(cell.Rune)} {StyleCode(cell)} {WidthToken(cell)}\n");
            }
        }

        return sb.ToString();
    }

    private static string RuneToken(int rune) =>
        rune >= 0x20 && rune != 0x7F && rune <= 0xFFFF && !char.IsSurrogate((char)rune)
            ? $"'{(char)rune}'"
            : $"U+{rune:X4}";

    private static string WidthToken(Cell cell) => cell.Width switch
    {
        Cell.WSkip => "tail",
        Cell.Wide => "w2",
        _ => "w1",
    };

    /// <summary>Deterministic style code: <c>fg/bg/attrs</c>, e.g. <c>i8/d/B</c>.</summary>
    public static string StyleCode(in Cell cell) => StyleCode(cell.Style);

    public static string StyleCode(in CellStyle style)
    {
        string attrs = style.Attrs == StyleAttr.None
            ? "-"
            : AttrLetters(style.Attrs);
        return $"{ColorCode(style.Fg)}/{ColorCode(style.Bg)}/{attrs}";
    }

    private static string AttrLetters(StyleAttr attrs)
    {
        var sb = new StringBuilder();
        foreach (var (flag, letter) in new[]
                 {
                     (StyleAttr.Bold, 'B'), (StyleAttr.Dim, 'D'), (StyleAttr.Italic, 'I'),
                     (StyleAttr.Underline, 'U'), (StyleAttr.Blink, 'L'), (StyleAttr.Reverse, 'R'),
                     (StyleAttr.Hidden, 'H'), (StyleAttr.Strike, 'S'),
                 })
        {
            if ((attrs & flag) != 0)
            {
                sb.Append(letter);
            }
        }

        return sb.ToString();
    }

    private static string ColorCode(PackedColor color) => color.IsDefault
        ? "d"
        : color.IsRgb ? Rgb(color.RgbChannels.R, color.RgbChannels.G, color.RgbChannels.B) : $"i{color.Index}";

    /// <summary>All captured writes as numbered escaped-ANSI blocks.</summary>
    public static string Frames(RecordingBackend backend)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < backend.Writes.Count; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"## frame {i + 1} ({backend.Writes[i].Length} bytes)\n");
            sb.Append(Escape(Encoding.UTF8.GetString(backend.Writes[i])));
            sb.Append('\n');
        }

        return sb.Length == 0 ? "(no frames)\n" : sb.ToString();
    }

    /// <summary>Control characters rendered visible (\e, \r, \n) — golden-safe.</summary>
    public static string Escape(string ansi) => ansi
        .Replace("\u001B", "\\e")
        .Replace("\r", "\\r")
        .Replace("\n", "\\n");

    /// <summary>
    /// Human-viewable projection (PR review aid only — never asserted):
    /// monospace grid with palette-index hues, cell backgrounds, reverse
    /// style, and XML-escaped text.
    /// </summary>
    public static string ToSvg(ScreenBuffer buffer)
    {
        const int cw = 12;
        const int ch = 20;
        const string defaultFg = "#CCCCCC";
        const string defaultBg = "#101018";
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture,
            $"<svg xmlns='http://www.w3.org/2000/svg' width='{buffer.Cols * cw}' height='{buffer.Rows * ch}' font-family='monospace' font-size='{ch - 5}'>\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"<rect width='100%' height='100%' fill='{defaultBg}'/>\n");

        var backgrounds = new StringBuilder();
        var text = new StringBuilder();
        for (int y = 0; y < buffer.Rows; y++)
        {
            for (int x = 0; x < buffer.Cols; x++)
            {
                var cell = buffer.Get(x, y);
                if (cell.Width == Cell.WSkip)
                {
                    continue;
                }

                string fg = SvgColor(cell.Style.Fg, defaultFg);
                string bg = SvgColor(cell.Style.Bg, defaultBg);
                if ((cell.Style.Attrs & StyleAttr.Reverse) != 0)
                {
                    (fg, bg) = (bg, fg);
                }

                int cellWidth = cell.Width == Cell.Wide ? cw * 2 : cw;
                if (!string.Equals(bg, defaultBg, StringComparison.Ordinal))
                {
                    backgrounds.Append(CultureInfo.InvariantCulture,
                        $"<rect x='{x * cw}' y='{y * ch}' width='{cellWidth}' height='{ch}' fill='{bg}'/>\n");
                }

                if (cell.Rune == ' ' || cell.Rune < 0x20)
                {
                    continue;
                }

                string weight = (cell.Style.Attrs & StyleAttr.Bold) != 0 ? " font-weight='bold'" : "";
                string deco = (cell.Style.Attrs & StyleAttr.Underline) != 0 ? " text-decoration='underline'" : "";
                text.Append(CultureInfo.InvariantCulture,
                    $"<text x='{x * cw}' y='{y * ch + ch - 6}' fill='{fg}' xml:space='preserve'{weight}{deco}>{XmlEscape(RuneText(cell.Rune))}</text>\n");
            }
        }

        sb.Append(backgrounds);
        sb.Append(text);
        sb.Append("</svg>\n");
        return sb.ToString();
    }

    private static string RuneText(int rune) =>
        rune >= 0x20 && rune != 0x7F && rune <= 0xFFFF && !char.IsSurrogate((char)rune)
            ? ((char)rune).ToString()
            : $"U+{rune:X4}";

    private static string XmlEscape(string value) => value
        .Replace("&", "&amp;", StringComparison.Ordinal)
        .Replace("<", "&lt;", StringComparison.Ordinal)
        .Replace(">", "&gt;", StringComparison.Ordinal);

    private static string SvgColor(PackedColor color, string defaultColor) => color.IsDefault
        ? defaultColor
        : color.IsRgb
            ? Rgb(color.RgbChannels.R, color.RgbChannels.G, color.RgbChannels.B)
            : $"hsl({color.Index * 47 % 360},70%,70%)";

    private static string Rgb(byte r, byte g, byte b) => $"rgb({r},{g},{b})";
}
