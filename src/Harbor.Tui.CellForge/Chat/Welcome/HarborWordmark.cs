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

    /// <summary>Chunky hard-outline wordmark with cream highlights.</summary>
    Chunky = 2,

    /// <summary>Two-tone wordmark over a tide wave underline.</summary>
    Beacon = 3,
}

/// <summary>
/// Four-row half-block HARBOR wordmark. Eight pixel rows are folded into four
/// terminal rows of <c>█</c>, <c>▀</c> and <c>▄</c> cells; empty pixels stay
/// transparent so the welcome scene shows through. The 42-column grid matches
/// the reference input card width.
/// </summary>
internal static class HarborWordmark
{
    internal const int Width = 42;
    internal const int Height = 4;
    internal const string VariantVariable = "HARBOR_LOGO_VARIANT";

    internal static readonly HarborLogoVariant EnvironmentVariant =
        ResolveVariant(Environment.GetEnvironmentVariable(VariantVariable));

    private static HarborLogoVariant? _overrideForTests;

    internal static HarborLogoVariant CurrentVariant => _overrideForTests ?? EnvironmentVariant;

    private static readonly Rune FullBlock = new(0x2588);
    private static readonly Rune UpperHalf = new(0x2580);
    private static readonly Rune LowerHalf = new(0x2584);

    // Pixel rows, '.' = transparent; A accent, B warning, C cream, M muted.
    private static readonly string[] FlatRows =
    [
        "A...A...AAA...AAAA.....CCCC....CCC...CCCC.",
        "A...A..A...A..A...A....B...B..B...B..B...B",
        "A...A..A...A..A...A....B...B..B...B..B...B",
        "AAAAA..AAAAA..AAAA.....BBBB...B...B..BBBB.",
        "A...A..A...A..A.A......B...B..B...B..B.B..",
        "A...A..A...A..A..A.....B...B..B...B..B..B.",
        "A...A..A...A..A...A....BBBB....BBB...B...B",
        "M...M..M...M..M...M....MMMM....MMM...M...M",
    ];

    private static readonly string[] ExtrudedRows =
    [
        "CM..CM..CCCM..CCCCM...CCCCM...CCCM..CCCCM.",
        "AM..AM.AM..AM.AM..AM..BM..BM.BM..BM.BM..BM",
        "AM..AM.AM..AM.AM..AM..BM..BM.BM..BM.BM..BM",
        "AAAAAM.AAAAAM.AAAAM...BBBBM..BM..BM.BBBBM.",
        "AM..AM.AM..AM.AMAM....BM..BM.BM..BM.BMBM..",
        "AM..AM.AM..AM.AM.AM...BM..BM.BM..BM.BM.BM.",
        "AM..AM.AM..AM.AM..AM..BBBBM...BBBM..BM..BM",
        "MM..MM.MM..MM.MM..MM..MMMMM...MMMM..MM..MM",
    ];

    private static readonly string[] ChunkyRows =
    [
        "CC.CC...CCC...CCCC.....CCCC....CCC...CCCC.",
        "CM.CM..CM.CC..CM.CC....CM.CC..CM.CC..CM.CC",
        "AM.AM..AM.AM..AM.AM....BM.BM..BM.BM..BM.BM",
        "AACAM..AACAM..AACM.....BBCM...BM.BM..BBCM.",
        "AAMAM..AM.AM..AM.M.....BM.BC..BM.BM..BM.M.",
        "AM.AM..AM.AM..AM..C....BM.BM..MM.BM..BM..C",
        "MM.MM..MM.MM..MM..M....MMCM....MCM...MM..M",
        "MM.MM..MM.MM..MM..M....MMMM....MMM...MM..M",
    ];

    private static readonly string[] BeaconRows =
    [
        "C...C...CCC...CCCC.....CCCC....CCC...CCCC.",
        "A...A..A...A..A...A....B...B..B...B..B...B",
        "A...A..A...A..A...A....B...B..B...B..B...B",
        "AAAAA..AAAAA..AAAA.....BBBB...B...B..BBBB.",
        "A...A..A...A..A.A......B...B..B...B..B.B..",
        "A...A..A...A..A..A.....B...B..B...B..B..B.",
        "A...A..A...A..A...A....BBBB....BBB...B...B",
        "CA..AA..CA..AA..CA..AB..CB..BB..CB..BB..CB",
    ];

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
    /// Paints the wordmark centered inside <paramref name="logo"/> and returns
    /// the exact cells it occupies, or default when the rect is too small.
    /// </summary>
    internal static Rect Paint(ScreenBuffer buffer, Rect logo)
    {
        if (logo.Width < Width || logo.Height < Height)
        {
            return default;
        }

        int startX = logo.X + Math.Max(0, (logo.Width - Width + 1) / 2);
        int startY = logo.Y + Math.Max(0, (logo.Height - Height) / 2);
        if (startX < 0 || startX + Width > buffer.Cols || startY < 0 || startY + Height > buffer.Rows)
        {
            return default;
        }

        PackedColor accent = ChatPalette.Accent;
        PackedColor warning = ChatPalette.Warning;
        PackedColor cream = ChatPalette.Text;
        PackedColor muted = ChatPalette.Muted;
        string[] rows = RowsFor(CurrentVariant);

        for (int row = 0; row < Height; row++)
        {
            string topMask = rows[row * 2];
            string bottomMask = rows[(row * 2) + 1];
            for (int column = 0; column < Width; column++)
            {
                char topCode = topMask[column];
                char bottomCode = bottomMask[column];
                bool top = topCode != '.';
                bool bottom = bottomCode != '.';
                if (!top && !bottom)
                {
                    continue;
                }

                PackedColor topTone = top ? Tone(topCode, accent, warning, cream, muted) : default;
                PackedColor bottomTone = bottom ? Tone(bottomCode, accent, warning, cream, muted) : default;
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
                buffer.SetRune(startX + column, startY + row, rune, in style);
            }
        }

        return new Rect(startX, startY, Width, Height);
    }

    private static string[] RowsFor(HarborLogoVariant variant) => variant switch
    {
        HarborLogoVariant.Extruded => ExtrudedRows,
        HarborLogoVariant.Chunky => ChunkyRows,
        HarborLogoVariant.Beacon => BeaconRows,
        _ => FlatRows,
    };

    private static PackedColor Tone(
        char code,
        PackedColor accent,
        PackedColor warning,
        PackedColor cream,
        PackedColor muted) => code switch
        {
            'A' => accent,
            'B' => warning,
            'C' => cream,
            'M' => muted,
            _ => default,
        };
}
