using System.Globalization;
using Harbor.Ui.Framework.Rendering;

namespace Harbor.Ui.Framework.Rendering.Widgets;

/// <summary>Kind of one unified-diff line.</summary>
public enum DiffLineKind : byte
{
    Context,
    Add,
    Delete,
    HunkHeader,
    FileHeader,
}

/// <summary>Parsed diff row: kind, resolved line numbers (0 when n/a) and raw text.</summary>
public readonly record struct DiffLine(DiffLineKind Kind, int OldNo, int NewNo, string Text);

/// <summary>
/// Strict unified-diff reader (CE-3 scope): file headers, hunk headers,
/// ±/context rows. Anything that does not look like a unified diff yields an
/// empty list — callers skip instead of guessing (widgets §3.10, no
/// «Contains("Wrote ")» heuristics).
/// </summary>
public static class UnifiedDiffParser
{
    /// <summary>Cheap gate before parsing.</summary>
    public static bool LooksLikeDiff(ReadOnlySpan<char> text)
    {
        var t = text.TrimStart();
        return t.StartsWith("diff --git", StringComparison.Ordinal)
            || t.StartsWith("--- ", StringComparison.Ordinal)
            || t.StartsWith("@@ -", StringComparison.Ordinal);
    }

    public static IReadOnlyList<DiffLine> Parse(string diffText)
    {
        if (!LooksLikeDiff(diffText))
        {
            return [];
        }

        var lines = new List<DiffLine>(16);
        int oldNo = 0;
        int newNo = 0;

        var rest = diffText.AsSpan();
        while (!rest.IsEmpty)
        {
            int nl = rest.IndexOf('\n');
            var line = nl >= 0 ? rest[..nl] : rest;
            rest = nl >= 0 ? rest[(nl + 1)..] : default;
            if (line.EndsWith('\r'))
            {
                line = line[..^1];
            }

            if (line.StartsWith("@@ -", StringComparison.Ordinal))
            {
                var (o, n, ok) = ParseHunk(line);
                if (!ok)
                {
                    continue;
                }

                oldNo = o;
                newNo = n;
                lines.Add(new DiffLine(DiffLineKind.HunkHeader, 0, 0, line.ToString()));
                continue;
            }

            if (line.StartsWith("--- ", StringComparison.Ordinal) || line.StartsWith("+++ ", StringComparison.Ordinal)
                || line.StartsWith("diff --git", StringComparison.Ordinal) || line.StartsWith("index ", StringComparison.Ordinal))
            {
                lines.Add(new DiffLine(DiffLineKind.FileHeader, 0, 0, line.ToString()));
                continue;
            }

            if (line.StartsWith('\\') || line.IsEmpty)
            {
                continue; // "\ No newline at end of file"
            }

            char sign = line[0];
            switch (sign)
            {
                case '+':
                    newNo = NextNo(newNo);
                    lines.Add(new DiffLine(DiffLineKind.Add, 0, newNo, line[1..].ToString()));
                    break;
                case '-':
                    oldNo = NextNo(oldNo);
                    lines.Add(new DiffLine(DiffLineKind.Delete, oldNo, 0, line[1..].ToString()));
                    break;
                case ' ':
                    oldNo = NextNo(oldNo);
                    newNo = NextNo(newNo);
                    lines.Add(new DiffLine(DiffLineKind.Context, oldNo, newNo, line[1..].ToString()));
                    break;
            }
        }

        return lines;
    }

    /// <summary>
    ///     The file path a unified diff is about, taken from its own
    ///     <c>--- </c>/<c>+++ </c> file headers, or null when the text is not a
    ///     unified diff or names no file.
    /// </summary>
    /// <remarks>
    ///     The <c>a/</c> and <c>+++ b/</c> prefixes are the diff's, not the
    ///     file's, and are stripped so the result is a path. The <c>+++ </c>
    ///     header wins over the <c>--- </c> one because it names the result, and
    ///     a diff with only <c>--- </c> still answers with that header rather
    ///     than nothing. Read structurally, from parsed rows: a path is a field
    ///     of the format, not a guess about which character is a slash.
    /// </remarks>
    public static string? TryReadFilePath(string? diffText)
    {
        if (diffText is null || !LooksLikeDiff(diffText))
        {
            return null;
        }

        IReadOnlyList<DiffLine> lines = Parse(diffText);
        string? oldPath = null;

        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].Kind != DiffLineKind.FileHeader)
            {
                continue;
            }

            ReadOnlySpan<char> header = lines[i].Text;
            if (header.StartsWith("+++ ", StringComparison.Ordinal))
            {
                return StripDiffPrefix(header[4..].Trim()).ToString();
            }

            if (oldPath is null && header.StartsWith("--- ", StringComparison.Ordinal))
            {
                oldPath = StripDiffPrefix(header[4..].Trim()).ToString();
            }
        }

        return oldPath;
    }

    private static ReadOnlySpan<char> StripDiffPrefix(ReadOnlySpan<char> path) =>
        path.StartsWith("b/", StringComparison.Ordinal) || path.StartsWith("a/", StringComparison.Ordinal)
            ? path[2..]
            : path;

    private static (int OldStart, int NewStart, bool Ok) ParseHunk(ReadOnlySpan<char> header)
    {
        // Format: @@ -a[,b] +c[,d] @@ …
        //
        // The header is checked as a format, not skimmed for something that
        // happens to parse (#740). The text arrives from tool output — an MCP
        // server's resource body, a command's stdout, a `.patch` file — so a
        // header that does not spell the format out is not a hunk, and
        // guessing a number for it is what put a negative in the gutter.
        int i = 0;
        if (!ExpectToken(header, ref i, "@@ -")
            || !TryReadNumber(header, ref i, out int oldStart)
            || !TryReadOptionalCount(header, ref i)
            || !ExpectToken(header, ref i, " +")
            || !TryReadNumber(header, ref i, out int newStart)
            || !TryReadOptionalCount(header, ref i))
        {
            return (0, 0, false);
        }

        return (oldStart, newStart, true);
    }

    /// <summary>
    /// The next row number after <paramref name="current"/>, holding at
    /// <see cref="int.MaxValue"/> instead of wrapping past it (#850).
    /// </summary>
    /// <remarks>
    /// The header parse above is where the ceiling comes from: it accepts a
    /// line number up to and including <see cref="int.MaxValue"/>, and a test
    /// asserts the boundary is a hunk. This is the step <em>past</em> that
    /// ceiling — it runs once per body row, on a counter the header seeded.
    /// C# arithmetic is unchecked by default, so a plain <c>++</c> one past
    /// the bound is <see cref="int.MinValue"/>: no exception, no diagnostic,
    /// a row numbered below zero under a header that had just been accepted.
    /// It takes ~40 bytes of tool output to get there, not a two-billion-line
    /// file, because the header alone can carry the bound.
    /// <para>
    /// Holding is the honest answer: past the bound there is no further line
    /// number to hand out, and <c>DiffBlock.NumberField</c> — which draws
    /// anything <c>&lt;= 0</c> as a blank field — cannot render a number the
    /// parser does not have. Wrapping instead would state a smaller number
    /// than the header it came from, which is not a line in any file. This is
    /// the increment that is guarded rather than the header, so it also holds
    /// the sequential case, where any valid header crosses the bound after
    /// ~2^31 rows.
    /// </para>
    /// <para>
    /// It replaces the <c>++</c>, not the assignment. A helper that only
    /// <em>returned</em> the next number would leave the counter standing on
    /// the header's value, and every row below <c>@@ -10,7 @@</c> would be
    /// numbered 11 — a diff whose line numbers never advance, which is a
    /// worse bug than the wrap and passes every at-the-bound case in
    /// DiffLineNumberWrapTests, because <see cref="int.MaxValue"/> has
    /// nowhere to advance to.
    /// </para>
    /// </remarks>
    private static int NextNo(int current) => current == int.MaxValue ? int.MaxValue : current + 1;

    /// <summary>
    /// One line number: unsigned decimal digits, and a value an
    /// <see cref="int"/> holds. <c>NumberStyles.Integer</c> — which is what
    /// this used to parse with — also admits a leading sign and surrounding
    /// blanks, so <c>@@ - -5,1 +1,1 @@</c> read as the line -5. A sign is not
    /// diff syntax and a blank is not a digit, so neither is accepted here.
    /// A run of digits too long to be a number is rejected rather than
    /// truncated or wrapped: it is malformed input, and there is no correct
    /// shorter number to substitute for it.
    /// </summary>
    private static bool TryReadNumber(ReadOnlySpan<char> header, ref int i, out int value)
    {
        value = 0;
        int start = i;

        while (i < header.Length && header[i] is >= '0' and <= '9')
        {
            int digit = header[i] - '0';

            // Tested before the multiply, so this cannot overflow. The
            // previous parser let a 20-digit number reach int.TryParse and
            // trust its `false`; this rejects it at the digit that broke it.
            if (value > (int.MaxValue - digit) / 10)
            {
                return false;
            }

            value = (value * 10) + digit;
            i++;
        }

        return i > start; // at least one digit
    }

    /// <summary>
    /// The optional <c>,b</c> length that follows a line number. Absent is
    /// fine — <c>@@ -1 +1 @@</c> is a valid single-line hunk. Present but not
    /// a number is not: <c>@@ -1, +2 @@</c> is malformed, not a length of 1.
    /// The old parser validated only the text <em>before</em> the comma, so
    /// the length on this side, and this whole side, went unchecked (#740).
    /// </summary>
    private static bool TryReadOptionalCount(ReadOnlySpan<char> header, ref int i)
    {
        if (i >= header.Length || header[i] != ',')
        {
            return true;
        }

        i++;
        return TryReadNumber(header, ref i, out _);
    }

    private static bool ExpectToken(ReadOnlySpan<char> header, ref int i, string token)
    {
        if (!header.Slice(i).StartsWith(token, StringComparison.Ordinal))
        {
            return false;
        }

        i += token.Length;
        return true;
    }
}

/// <summary>
/// Diff chat block (widgets §3.10): right-aligned gutter numbers + sign +
/// per-kind color, hard-truncated at rect width. Delete→add row pairs
/// additionally get word-level emphasis: context tokens render dim, changed
/// tokens take the full add/delete accent (git --word-diff view). Pairing
/// covers whole N:M rewrite runs — a run of deletes is matched against the
/// run of adds after it by line similarity, so a 3-lines-into-5 rewrite
/// still gets word emphasis; rows too dissimilar to anchor on and any
/// leftovers stay plain line-level rows.
/// Collapsible per the <c>ICollapsibleChatBlock</c> mixin ([UX2] #262):
/// diffs over <see cref="MaxBodyLines"/> (universal 10) render collapsed
/// with a <c>"... (N hidden)"</c> tail; shorter diffs paint fully, so the
/// default-collapsed state stays byte-identical to the pre-collapse layout.
/// Feed Enter/click/space toggles via <see cref="ToggleExpanded"/>.
/// </summary>
public sealed class DiffBlock : ICollapsibleChatBlock
{
    private readonly string _diffText;
    private IReadOnlyList<DiffLine> _lines = [];
    private bool _parsed;

    /// <summary>Pair start row index → intraline segments; built once at parse.</summary>
    private readonly Dictionary<int, WordDiffSides> _pairSegs = [];

    public DiffBlock(string diffText, string? path = null)
    {
        _diffText = diffText ?? string.Empty;
        Path = path;
    }

    public string Kind => "diff";

    public bool IsStreamContinuation => false;

    public int BudgetBytes => 96 + (_diffText.Length * 2);

    public string? Path { get; }

    /// <summary>
    /// Collapsed-body line budget ([UX2] #262: universal 10-line policy).
    /// Collapse protocol lives on <c>ICollapsibleChatBlock</c> (PRIM1a #291);
    /// this property satisfies the mixin contract.
    /// </summary>
    public int MaxBodyLines { get; set; } = ICollapsibleChatBlock.DefaultUniversalBodyLines;

    /// <summary>
    /// Whether the block is expanded (feed Enter/click/space toggles via
    /// <see cref="ToggleExpanded"/>). Defaults to <c>false</c> so diffs over
    /// the budget collapse structurally — no ingestion changes needed; short
    /// diffs paint fully either way, keeping existing goldens byte-identical.
    /// </summary>
    public bool IsExpanded { get; private set; }

    /// <summary>Flips <see cref="IsExpanded"/> (feed Enter/click/space path).</summary>
    public void ToggleExpanded() => IsExpanded = !IsExpanded;

    /// <summary>Sets <see cref="IsExpanded"/> explicitly (host-driven focus path).</summary>
    public void SetExpanded(bool expanded) => IsExpanded = expanded;

    /// <summary>True when parsed diff rows exceed the collapsed budget.</summary>
    public bool HasCollapsibleContent(int width)
    {
        EnsureParsed();
        return _lines.Count > Math.Max(0, MaxBodyLines);
    }

    private Rect? _lastPaintRect;
    private int _lastSkipRows;

    /// <summary>
    /// Click hit-test for the first row (unified expand gesture, [UX2] #262;
    /// mirrors <c>ToolCallBlock.TryHitHeader</c> — diffs have no header, so
    /// the first body row claims the click).
    /// </summary>
    public bool TryHitHeader(int col, int row)
    {
        if (_lastPaintRect is not { } rect || _lastSkipRows != 0)
        {
            return false;
        }

        return row == rect.Y && col >= rect.X && col < rect.X + rect.Width;
    }

    public IReadOnlyList<DiffLine> Lines
    {
        get
        {
            EnsureParsed();
            return _lines;
        }
    }

    public BlockMeasure Measure(int width)
    {
        EnsureParsed();
        if (!IsExpanded && _lines.Count > MaxBodyLines)
        {
            // Collapsed overflow: first MaxBodyLines rows + one
            // overflow-marker row ([UX5] #265: zero budget = no rows at all).
            return BlockMeasure.Exact(Math.Max(0, MaxBodyLines) + (MaxBodyLines > 0 ? 1 : 0));
        }

        return BlockMeasure.Exact(_lines.Count);
    }

    public int CheapEstimate(int width)
    {
        int est = BlockMath.EstimateLines(_diffText, Math.Max(8, width));
        if (!IsExpanded && est > MaxBodyLines)
        {
            est = Math.Max(0, MaxBodyLines) + (MaxBodyLines > 0 ? 1 : 0);
        }

        return est;
    }

    public void Paint(in BlockPaintContext ctx)
    {
        EnsureParsed();
        _lastPaintRect = ctx.Rect;
        _lastSkipRows = ctx.SkipRows;

        var buffer = ctx.Buffer;
        bool overflow = !IsExpanded && MaxBodyLines > 0 && _lines.Count > MaxBodyLines;
        int hidden = overflow ? _lines.Count - MaxBodyLines : 0;
        int total = overflow ? MaxBodyLines + 1 : _lines.Count;
        int rows = Math.Min(ctx.Rect.Height, total);
        int skip = ctx.SkipRows;

        for (int i = 0; i < rows && (skip + i) < total; i++)
        {
            int lineIdx = skip + i;
            int y = ctx.Rect.Y + i;

            if (overflow && lineIdx == MaxBodyLines)
            {
                // Collapsed overflow tail ([UX2] #262): dim "... (N hidden)"
                // on the row after the last shown diff line.
                string tail = ICollapsibleChatBlock.OverflowTail(hidden);
                buffer.SetText(ctx.Rect.X, y, new string(' ', GutterWidth), ChatPalette.Dim);
                int tailX = ctx.Rect.X + GutterWidth;
                int tailAvail = Math.Max(0, ctx.Rect.Right - tailX);
                buffer.SetText(tailX, y, tail.AsSpan(0, Math.Min(tailAvail, tail.Length)), ChatPalette.Dim);
                continue;
            }

            var dl = _lines[lineIdx];

            buffer.SetText(ctx.Rect.X, y, Gutter(dl), ChatPalette.Dim);

            int x = ctx.Rect.X + GutterWidth;
            int avail = Math.Max(0, ctx.Rect.Right - x);
            if (avail == 0)
            {
                continue;
            }

            if (dl.Kind is DiffLineKind.HunkHeader or DiffLineKind.FileHeader)
            {
                // Headers carry their own markers — no sign column.
                buffer.SetText(x, y, dl.Text.AsSpan(0, Math.Min(avail, dl.Text.Length)), BodyStyle(dl.Kind));
                continue;
            }

            char sign = dl.Kind switch
            {
                DiffLineKind.Add => '+',
                DiffLineKind.Delete => '-',
                _ => ' ',
            };

            buffer.SetText(x, y, [sign], BodyStyle(dl.Kind));
            if (avail <= 1)
            {
                continue;
            }

            if (_pairSegs.TryGetValue(lineIdx, out var sides))
            {
                bool addSide = dl.Kind == DiffLineKind.Add;
                IReadOnlyList<WordSeg> segs = addSide ? sides.Inserted : sides.Removed;
                PaintSegmented(buffer, x + 1, y, avail - 1, addSide, segs);
                continue;
            }

            var body = dl.Text.AsSpan(0, Math.Min(avail - 1, dl.Text.Length));
            buffer.SetText(x + 1, y, body, BodyStyle(dl.Kind));
        }
    }

    /// <summary>
    /// Word-level paint of one side of a paired change: context dim, the
    /// changed tokens in the row's full accent color.
    /// </summary>
    private static void PaintSegmented(ScreenBuffer buffer, int x, int y, int width, bool addSide, IReadOnlyList<WordSeg> segs)
    {
        var plainStyle = ChatPalette.ToolBody;
        var markStyle = addSide ? ChatPalette.ToolOk : ChatPalette.ToolError;

        int cursor = x;
        for (int s = 0; s < segs.Count; s++)
        {
            var seg = segs[s];
            bool changed = seg.Kind != WordSegKind.Equal;
            int take = Math.Min(seg.Text.Length, Math.Max(0, x + width - cursor));
            if (take <= 0)
            {
                return;
            }

            string view = seg.Text.Length > take ? seg.Text[..take] : seg.Text;
            buffer.SetText(cursor, y, view, changed ? markStyle : plainStyle);
            cursor += view.Length + 1; // single-space visual separator between runs
            if (cursor >= x + width)
            {
                return;
            }
        }
    }

    private static CellStyle BodyStyle(DiffLineKind kind) => kind switch
    {
        DiffLineKind.Add => ChatPalette.ToolOk,
        DiffLineKind.Delete => ChatPalette.ToolError,
        DiffLineKind.HunkHeader => new CellStyle(ChatPalette.SystemToken, attrs: StyleAttr.Bold),
        DiffLineKind.FileHeader => new CellStyle(attrs: StyleAttr.Bold),
        _ => CellStyle.Plain,
    };

    /// <summary>
    /// Gutter width in cells: two <see cref="NumberFieldCells"/>-wide number
    /// fields, a <see cref="GutterGapCells"/>-cell gap, a
    /// <see cref="GutterTailCells"/>-cell tail — <c>"1234 5678  "</c>. This
    /// is the only place the width is written down (#737). <c>Paint</c>
    /// positions the body from it, so the gutter has to be exactly this wide
    /// for every row: the fields are derived from it, and a number that does
    /// not fit gives up characters rather than taking them from the layout.
    /// </summary>
    public const int GutterWidth = 11;

    /// <summary>Blank cells between the two number fields.</summary>
    private const int GutterGapCells = 1;

    /// <summary>Blank cells that end the gutter, before the sign column.</summary>
    private const int GutterTailCells = 2;

    /// <summary>Cells one line number occupies in the gutter.</summary>
    internal const int NumberFieldCells = (GutterWidth - GutterGapCells - GutterTailCells) / 2;

    private static readonly string GutterGap = new(' ', GutterGapCells);
    private static readonly string GutterTail = new(' ', GutterTailCells);
    private static readonly string BlankField = new(' ', NumberFieldCells);
    private static readonly string BlankGutter = new(' ', GutterWidth);

    internal static string Gutter(DiffLine dl) => dl.Kind switch
    {
        DiffLineKind.Add => BlankField + GutterGap + dl.NewNumberString() + GutterTail,
        DiffLineKind.Delete => dl.OldNumberString() + GutterGap + BlankField + GutterTail,
        DiffLineKind.Context => dl.OldNumberString() + GutterGap + dl.NewNumberString() + GutterTail,
        _ => BlankGutter,
    };

    /// <summary>
    /// One line number inside its <see cref="NumberFieldCells"/>-cell field:
    /// right-aligned, and never wider. <c>PadLeft</c> on its own was the #737
    /// bug — it left every number below 10 000 alone and let a 5-digit one
    /// grow past the field, at which point the body, painted at a fixed
    /// <see cref="GutterWidth"/>, landed on the numbers' trailing gap and the
    /// block lost its own internal alignment. A number too wide for the field
    /// keeps its low digits: those are the ones that locate the row, and the
    /// alignment is worth more here than a file's digit count.
    /// </summary>
    internal static string NumberField(int no)
    {
        if (no <= 0)
        {
            return BlankField;
        }

        var digits = no.ToString(CultureInfo.InvariantCulture);
        return digits.Length <= NumberFieldCells
            ? digits.PadLeft(NumberFieldCells)
            : digits[^NumberFieldCells..].ToString();
    }

    public string RawText() => _diffText;

    private void EnsureParsed()
    {
        if (!_parsed)
        {
            _lines = UnifiedDiffParser.Parse(_diffText);
            BuildPairSegments();
            _parsed = true;
        }
    }

    /// <summary>
    /// One intraline segment set per delete→add row pair, computed at parse
    /// time — Paint stays allocation-free across frames. Pairs come from
    /// <see cref="WordDiff.PairRun"/>, which matches each run of consecutive
    /// delete rows with the run of add rows that follows it (N:M, not just
    /// adjacent singles) and skips pairs too dissimilar to anchor on.
    /// </summary>
    private void BuildPairSegments()
    {
        _pairSegs.Clear();
        int idx = 0;
        while (idx < _lines.Count)
        {
            if (_lines[idx].Kind != DiffLineKind.Delete)
            {
                idx++;
                continue;
            }

            foreach (var pair in WordDiff.PairRun(_lines, idx))
            {
                _pairSegs[pair.DeleteIndex] = pair.Sides;
                _pairSegs[pair.AddIndex] = pair.Sides;
            }

            // Resume after the whole delete+add region: pairing is by
            // similarity, not position, so a later add row in the same run
            // may already be claimed and must not be paired a second time.
            int next = idx;
            while (next < _lines.Count && (_lines[next].Kind is DiffLineKind.Delete or DiffLineKind.Add))
            {
                next++;
            }

            idx = next;
        }
    }
}

internal static class DiffNumberExtensions
{
    public static string OldNumberString(this DiffLine dl) => DiffBlock.NumberField(dl.OldNo);

    public static string NewNumberString(this DiffLine dl) => DiffBlock.NumberField(dl.NewNo);
}
