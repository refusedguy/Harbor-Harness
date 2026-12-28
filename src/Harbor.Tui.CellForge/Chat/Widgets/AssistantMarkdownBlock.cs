using System.Buffers;
using System.Text;
using Harbor.Terminal.Abstractions.Rendering;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.Framework.Rendering.Markdown;
using Harbor.Ui.Framework.Rendering.PerformanceContracts;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Finalized assistant message block: renders its immutable markdown source
/// through the same styled-line pipeline as the streaming tail (one-shot
/// render, width-keyed cache). Measure/Paint stay allocation-free in steady
/// state.
/// Collapse protocol lives on <c>ICollapsibleChatBlock</c> (PRIM1a #291,
/// parent #286): answers over <see cref="MaxBodyLines"/> (universal 10,
/// [UX2] #262) start collapsed with a <c>…</c> overflow marker; shorter
/// answers paint fully, so the default-collapsed state stays byte-identical
/// to the pre-collapse layout. Hosts expand via <see cref="SetExpanded"/>
/// (feed Enter/click/space path via <see cref="ToggleExpanded"/>).
/// </summary>
public sealed class AssistantMarkdownBlock : ICollapsibleChatBlock
{
    private readonly string _source;
    private readonly string? _header;
    private List<MdLine> _lines = [];
    private readonly List<TablePlacement> _tables = new();
    private readonly List<CopyHit> _copyHits = new();
    private Dictionary<int, List<CodeSpan>>? _code;
    private Dictionary<int, string>? _fenceSnippets;
    private bool[]? _fenceMask;
    private byte[]? _fenceMarker;
    private int _width = -1;
    private int _lastHitX;
    private int _lastHitWidth;
    private int _lastHeaderHitY = -1;
    private int _lastHintHitY = -1;

    private readonly record struct TablePlacement(int BodyStart, int RowCount, TableBlock Block);

    private readonly record struct CopyHit(int X, int Y, int Width, int LineIndex);

    public AssistantMarkdownBlock(string source, string? header = null)
    {
        _source = source ?? string.Empty;
        _header = string.IsNullOrWhiteSpace(header) ? null : header;
        MaxBodyLines = ICollapsibleChatBlock.DefaultUniversalBodyLines;
        IsExpanded = false;
    }

    public string Kind => "assistant";

    /// <summary>First embedded GFM table, for the headless debug projection.</summary>
    internal TableBlock? DebugTable => _tables.Count > 0 ? _tables[0].Block : null;

    public bool IsStreamContinuation => false;

    public int BudgetBytes => 64 + (_source.Length * 2);

    /// <summary>
    /// Collapsed-body line budget ([UX2] #262: universal 10-line policy).
    /// Collapse protocol lives on <c>ICollapsibleChatBlock</c> (PRIM1a #291);
    /// this property satisfies the mixin contract.
    /// </summary>
    public int MaxBodyLines { get; set; }

    /// <summary>
    /// Whether the block is expanded. Satisfies the
    /// <c>ICollapsibleChatBlock</c> mixin contract; defaults to
    /// <c>false</c> so answers over the budget collapse structurally — no
    /// ingestion changes needed. Collapsed paint shows the header plus the
    /// first <see cref="MaxBodyLines"/> styled body rows with a <c>…</c>
    /// overflow marker; shorter answers paint fully either way.
    /// </summary>
    public bool IsExpanded { get; private set; }

    /// <summary>Flips <see cref="IsExpanded"/> (feed Enter/click/space path).</summary>
    public void ToggleExpanded() => IsExpanded = !IsExpanded;

    /// <summary>Sets <see cref="IsExpanded"/> explicitly (host-driven focus path).</summary>
    public void SetExpanded(bool expanded) => IsExpanded = expanded;

    /// <summary>True when rendered answer rows exceed the collapsed budget.</summary>
    public bool HasCollapsibleContent(int width)
    {
        EnsureRendered(Math.Max(1, width));
        return _source.Length > 0 && _lines.Count > Math.Max(0, MaxBodyLines);
    }

    /// <summary>
    /// Click hit-test for the visible header/first row or the collapsed
    /// overflow hint row (unified expand gesture, [UX2] #262). Tracks the
    /// screen rows painted by the last pass, so a clipped or scrolled block
    /// still maps its visible rows correctly and the full feed row is clickable.
    /// </summary>
    public bool TryHitHeader(int col, int row)
    {
        if (_lastHitWidth <= 0 || (row != _lastHeaderHitY && row != _lastHintHitY))
        {
            return false;
        }

        return col >= _lastHitX && col < _lastHitX + _lastHitWidth;
    }

    /// <summary>
    /// Hit-test for a code block's <c>[copy]</c> button painted in the last
    /// frame; returns the fenced snippet on a hit.
    /// </summary>
    public bool TryHitCodeCopy(int col, int row, out string snippet)
    {
        for (int i = _copyHits.Count - 1; i >= 0; i--)
        {
            CopyHit hit = _copyHits[i];
            if (row == hit.Y && col >= hit.X && col < hit.X + hit.Width
                && _fenceSnippets is not null && _fenceSnippets.TryGetValue(hit.LineIndex, out string? found))
            {
                snippet = found;
                return true;
            }
        }

        snippet = string.Empty;
        return false;
    }

    public BlockMeasure Measure(int width)
    {
        EnsureRendered(width);
        int headerRows = _header is null ? 0 : 1;
        int bodyRows = IsExpanded ? _lines.Count : CollapsedBodyLineCount();
        return BlockMeasure.Exact(headerRows + bodyRows + 1);
    }

    public int CheapEstimate(int width)
    {
        int body = BlockMath.EstimateLines(_source, Math.Max(1, width));
        if (!IsExpanded)
        {
            // Mirror Measure: collapsed body is capped at MaxBodyLines plus
            // one overflow-marker row ([UX5] #265: zero budget = no body row).
            body = MaxBodyLines <= 0 ? 0 : Math.Min(body, MaxBodyLines + 1);
        }

        return (_header is null ? 0 : 1) + 1 + body;
    }

    public void Paint(in BlockPaintContext ctx)
    {
        EnsureRendered(ctx.Rect.Width);
        var buffer = ctx.Buffer;
        int rows = ctx.Rect.Height;
        int skip = ctx.SkipRows;
        int headerRows = _header is null ? 0 : 1;
        int bodyRows = IsExpanded ? _lines.Count : CollapsedBodyLineCount();
        int totalRows = bodyRows + headerRows + 1;
        _copyHits.Clear();

        // Collapsed overflow marker row (mixin geometry, styled paint stays
        // local): when the collapse budget cuts styled body rows, the row
        // right after the last shown one carries the hint/affordance.
        int budget = Math.Max(0, MaxBodyLines);
        bool collapsedOverflow = !IsExpanded && MaxBodyLines > 0 && _lines.Count > budget;
        int markerLineIdx = headerRows + budget;

        _lastHeaderHitY = -1;
        _lastHintHitY = -1;
        _lastHitX = ctx.SeparatorWidth > 0 ? ctx.SeparatorX : ctx.Rect.X;
        _lastHitWidth = ctx.SeparatorWidth > 0 ? ctx.SeparatorWidth : ctx.Rect.Width;
        if (rows > 0 && ctx.Rect.Width > 0)
        {
            if (skip == 0)
            {
                _lastHeaderHitY = ctx.Rect.Y;
            }

            if (collapsedOverflow)
            {
                int markerVisible = markerLineIdx - skip;
                if (markerVisible >= 0 && markerVisible < rows && markerLineIdx < totalRows)
                {
                    _lastHintHitY = ctx.Rect.Y + markerVisible;
                }
            }
        }

        for (int i = 0; i < rows && (skip + i) < totalRows; i++)
        {
            int lineIdx = skip + i;
            int paintY = ctx.Rect.Y + i;
            buffer.Fill(new Rect(ctx.Rect.X, paintY, ctx.Rect.Width, 1), CanvasCell());
            if (headerRows == 1 && lineIdx == 0)
            {
                _ = PaintTextClamped(buffer, ctx.Rect.X, paintY, _header!.AsSpan(), ctx.Rect.Width, ChatPalette.Dim, out _);
                continue;
            }

            int bodyIdx = lineIdx - headerRows;
            if (bodyIdx >= bodyRows)
            {
                // Panel chrome: with separators enabled the trailing gap row
                // becomes a thin dim divider between answers (off by default —
                // direct block paints stay byte-identical, goldens unaffected).
                if (ctx.ShowSeparators)
                {
                    PanelChrome.PaintMessageSeparator(buffer, ctx.SeparatorX, paintY, ctx.SeparatorWidth);
                }

                continue; // trailing gap row: breathing room between bubbles
            }

            if (collapsedOverflow && lineIdx == markerLineIdx)
            {
                string hint = $"… ещё {_lines.Count - budget} строк · клик/Enter";
                _ = PaintTextClamped(buffer, ctx.Rect.X, paintY, hint.AsSpan(), ctx.Rect.Width, ChatPalette.Dim, out _);
                continue;
            }

            if (FindTable(bodyIdx) is { } placement)
            {
                int limitRow = collapsedOverflow ? budget : bodyRows;
                int sliceRows = Math.Min(placement.BodyStart + placement.RowCount, Math.Min(limitRow, bodyIdx + (rows - i))) - bodyIdx;
                if (sliceRows > 0)
                {
                    buffer.Fill(new Rect(ctx.Rect.X, paintY, ctx.Rect.Width, sliceRows), CanvasCell());
                    var tableCtx = new BlockPaintContext(
                        buffer,
                        new Rect(ctx.Rect.X, paintY, ctx.Rect.Width, sliceRows),
                        ctx.Tick,
                        skipRows: bodyIdx - placement.BodyStart,
                        showSeparators: false,
                        inlineImages: ctx.InlineImages,
                        nowMs: ctx.NowMs);
                    placement.Block.Paint(tableCtx);
                    i += sliceRows - 1;
                }

                continue;
            }

            int contentIdx = bodyIdx;
            bool fenceRow = _fenceMask is { } mask && contentIdx < mask.Length && mask[contentIdx];
            if (fenceRow)
            {
                var cell = Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Surface));
                buffer.Fill(new Rect(ctx.Rect.X, paintY, ctx.Rect.Width, 1), in cell);
            }

            byte markerKind = _fenceMarker is { } markers && contentIdx < markers.Length ? markers[contentIdx] : (byte)0;
            PackedColor? fenceBg = fenceRow ? (PackedColor?)ChatPalette.Surface : null;
            if (markerKind == FenceClose)
            {
                continue; // fence markers are chrome, not code: the closing row stays padding
            }

            if (markerKind == FenceOpen)
            {
                Rect copyRect = PaintFenceOpen(buffer, ctx.Rect.X, paintY, _lines[contentIdx], ctx.Rect.Width, fenceBg);
                if (copyRect.Width > 0)
                {
                    _copyHits.Add(new CopyHit(copyRect.X, copyRect.Y, copyRect.Width, contentIdx));
                }
            }
            else if (_code is not null && _code.TryGetValue(contentIdx, out var codeSpans))
            {
                int indent = fenceRow ? FenceIndent : 0;
                PaintCodeSpans(
                    buffer,
                    ctx.Rect.X + indent,
                    paintY,
                    codeSpans,
                    Math.Max(0, ctx.Rect.Width - indent),
                    fenceBg);
            }
            else
            {
                int indent = fenceRow ? FenceIndent : 0;
                PaintLine(
                    buffer,
                    ctx.Rect.X + indent,
                    paintY,
                    _lines[contentIdx],
                    Math.Max(0, ctx.Rect.Width - indent),
                    fenceBg);
            }
        }
    }

    private const byte FenceNone = 0;
    private const byte FenceOpen = 1;
    private const byte FenceClose = 2;
    private const int FenceIndent = 2;

    private static Cell CanvasCell() =>
        Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg));

    internal static Rect PaintFenceOpen(
        ScreenBuffer buffer,
        int x,
        int y,
        MdLine line,
        int width,
        PackedColor? background = null)
    {
        if (width <= 0 || line.Spans.Count == 0 || y < 0 || y >= buffer.Rows)
        {
            return default;
        }

        string text = line.Spans[0].Text;
        int langStart = 0;
        if (text.Length > 0 && text[0] == '`')
        {
            while (langStart < text.Length && text[langStart] == '`')
            {
                langStart++;
            }

            while (langStart < text.Length && char.IsWhiteSpace(text[langStart]))
            {
                langStart++;
            }
        }

        int langEnd = text.Length;
        while (langEnd > langStart && char.IsWhiteSpace(text[langEnd - 1]))
        {
            langEnd--;
        }

        ReadOnlySpan<char> lang = langEnd > langStart
            ? text.AsSpan(langStart, langEnd - langStart)
            : "code";

        int startX = x + FenceIndent;
        int remaining = width - FenceIndent;
        if (remaining <= 0)
        {
            return default;
        }

        Rect copyRect = default;
        const string copyLabel = "[copy]";
        const int copyWidth = 6;
        if (remaining >= copyWidth + 4)
        {
            int copyX = startX + remaining - copyWidth;
            buffer.SetText(copyX, y, copyLabel.AsSpan(), WithBackground(new CellStyle(ChatPalette.Accent), background));
            copyRect = new Rect(copyX, y, copyWidth, 1);
        }

        int pillBudget = copyRect.Width > 0 ? remaining - copyWidth - 1 : remaining;
        int pillWidth = Math.Min(pillBudget, UnicodeWidth.Width(lang) + 2);
        if (pillWidth <= 0)
        {
            return copyRect;
        }

        var pillCell = Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Surface2));
        buffer.Fill(new Rect(startX, y, pillWidth, 1), in pillCell);
        if (pillWidth >= 2)
        {
            var pillStyle = new CellStyle(ChatPalette.Accent, ChatPalette.Surface2, StyleAttr.Bold);
            int textBudget = Math.Max(0, pillWidth - 2);
            _ = PaintTextClamped(buffer, startX + 1, y, lang, textBudget, pillStyle, out _);
        }

        return copyRect;
    }

    internal static void PaintFenceBody(
        ScreenBuffer buffer,
        int x,
        int y,
        MdLine line,
        int width,
        PackedColor? background = null)
    {
        if (width <= FenceIndent)
        {
            return;
        }

        PaintLine(buffer, x + FenceIndent, y, line, width - FenceIndent, background);
    }

    /// <summary>Paints one styled line, adding quiet blockquote rails and table pipe styling.</summary>
    internal static void PaintLine(ScreenBuffer buffer, int x, int y, MdLine line, int width, PackedColor? background = null)
    {
        if (width <= 0 || line.Spans.Count == 0)
        {
            return;
        }

        string first = line.Spans[0].Text;
        if (first.StartsWith('>'))
        {
            PaintQuoteLine(buffer, x, y, line, width, background);
            return;
        }

        if (first.StartsWith('|'))
        {
            PaintTableLine(buffer, x, y, line, width, background);
            return;
        }

        PaintSpans(buffer, x, y, line, width, background, 0, 0);
    }

    private static void PaintQuoteLine(ScreenBuffer buffer, int x, int y, MdLine line, int width, PackedColor? background)
    {
        var railStyle = WithBackground(new CellStyle(ChatPalette.Accent), background);
        buffer.SetRune(x, y, new Rune('▎'), in railStyle);
        string first = line.Spans[0].Text;
        int skip = first.StartsWith("> ", StringComparison.Ordinal) ? 2 : 1;
        var rest = line.Spans;
        int cursor = x + 1;
        int remaining = width - 1;
        for (int s = 0; s < rest.Count && remaining > 0; s++)
        {
            string text = rest[s].Text;
            int start = s == 0 ? Math.Min(skip, text.Length) : 0;
            if (start >= text.Length)
            {
                continue;
            }

            MdStyle styleTag = rest[s].Style == MdStyle.Normal ? MdStyle.Italic : rest[s].Style;
            var style = WithBackground(StyleFor(styleTag), background);
            int used = PaintTextClamped(buffer, cursor, y, text.AsSpan(start), remaining, style, out bool complete);
            cursor += used;
            remaining -= used;
            if (!complete)
            {
                break;
            }
        }
    }

    private static void PaintTableLine(ScreenBuffer buffer, int x, int y, MdLine line, int width, PackedColor? background)
    {
        bool separator = true;
        for (int s = 0; s < line.Spans.Count; s++)
        {
            string spanText = line.Spans[s].Text;
            for (int i = 0; i < spanText.Length; i++)
            {
                char c = spanText[i];
                if (!char.IsWhiteSpace(c) && c is not ('|' or '-' or ':'))
                {
                    separator = false;
                    break;
                }
            }

            if (!separator)
            {
                break;
            }
        }

        var pipeStyle = WithBackground(new CellStyle(ChatPalette.Border), background);
        var contentOverride = separator ? MdStyle.Fence : (MdStyle?)null;
        int cursor = x;
        int remaining = width;
        for (int s = 0; s < line.Spans.Count && remaining > 0; s++)
        {
            string text = line.Spans[s].Text;
            int runStart = 0;
            MdStyle spanStyle = contentOverride ?? line.Spans[s].Style;
            var style = WithBackground(StyleFor(spanStyle), background);
            for (int i = 0; i <= text.Length && remaining > 0; i++)
            {
                bool boundary = i == text.Length || text[i] == '|';
                if (!boundary)
                {
                    continue;
                }

                if (i > runStart)
                {
                    int used = PaintTextClamped(buffer, cursor, y, text.AsSpan(runStart, i - runStart), remaining, style, out bool complete);
                    cursor += used;
                    remaining -= used;
                    if (!complete)
                    {
                        return;
                    }
                }

                if (i < text.Length && remaining > 0)
                {
                    int used = PaintTextClamped(buffer, cursor, y, text.AsSpan(i, 1), remaining, pipeStyle, out bool complete);
                    cursor += used;
                    remaining -= used;
                    if (!complete)
                    {
                        return;
                    }
                }

                runStart = i + 1;
            }
        }
    }

    private static void PaintSpans(
        ScreenBuffer buffer,
        int x,
        int y,
        MdLine line,
        int width,
        PackedColor? background,
        int firstSpan,
        int firstStart)
    {
        int cursor = x;
        int remaining = Math.Max(0, width);
        for (int s = firstSpan; s < line.Spans.Count && remaining > 0; s++)
        {
            var span = line.Spans[s];
            int start = s == firstSpan ? firstStart : 0;
            if (start >= span.Text.Length)
            {
                continue;
            }

            var style = WithBackground(StyleFor(span.Style), background);
            int used = PaintTextClamped(buffer, cursor, y, span.Text.AsSpan(start), remaining, style, out bool complete);
            cursor += used;
            remaining -= used;
            if (!complete)
            {
                break;
            }
        }
    }

    public string RawText() => _source;

    internal static void PaintCodeSpans(ScreenBuffer buffer, int x, int y, List<CodeSpan> spans, int width, PackedColor? background = null)
    {
        int cursor = x;
        int remaining = Math.Max(0, width);
        for (int s = 0; s < spans.Count && remaining > 0; s++)
        {
            var span = spans[s];
            var spanStyle = span.Style.IsPlain ? ChatPalette.BodyText : span.Style;
            var style = WithBackground(spanStyle, background);
            int used = PaintTextClamped(buffer, cursor, y, span.Text.AsSpan(), remaining, style, out bool complete);
            cursor += used;
            remaining -= used;
            if (!complete)
            {
                break;
            }
        }
    }

    /// <summary>
    /// Paints the prefix of <paramref name="text"/> that fits in
    /// <paramref name="maxCells"/> without splitting a wide rune, and reports
    /// whether the whole span was drawn. Never writes past the content width.
    /// </summary>
    internal static int PaintTextClamped(
        ScreenBuffer buffer,
        int x,
        int y,
        ReadOnlySpan<char> text,
        int maxCells,
        in CellStyle style,
        out bool complete)
    {
        complete = true;
        if (maxCells <= 0 || text.IsEmpty)
        {
            return 0;
        }

        int used = 0;
        int consumed = 0;
        var rest = text;
        while (!rest.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(rest, out var rune, out int size) != OperationStatus.Done)
            {
                rune = Rune.ReplacementChar;
                size = 1;
            }

            int w = UnicodeWidth.Width(rune);
            if (used + w > maxCells)
            {
                complete = false;
                break;
            }

            used += w;
            consumed += size;
            rest = rest[size..];
        }

        if (consumed > 0)
        {
            buffer.SetText(x, y, text[..consumed], style);
        }

        return used;
    }

    private static CellStyle WithBackground(CellStyle style, PackedColor? background) =>
        background is { } bg ? new CellStyle(style.Fg, bg, style.Attrs) : style;

    internal static CellStyle StyleFor(MdStyle style) => style switch
    {
        MdStyle.Bold => new CellStyle(ChatPalette.BodyText.Fg, attrs: StyleAttr.Bold),
        MdStyle.Italic => new CellStyle(ChatPalette.BodyText.Fg, attrs: StyleAttr.Italic),
        MdStyle.BoldItalic => new CellStyle(ChatPalette.BodyText.Fg, attrs: StyleAttr.Bold | StyleAttr.Italic),
        MdStyle.Heading => new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold | StyleAttr.Underline),
        MdStyle.Heading2 => new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold),
        MdStyle.Heading3 => new CellStyle(ChatPalette.Text, attrs: StyleAttr.Bold),
        MdStyle.Code => new CellStyle(ChatPalette.Tool, ChatPalette.Surface2),
        MdStyle.Fence => ChatPalette.Dim,
        MdStyle.Bullet => new CellStyle(ChatPalette.Accent),
        _ => ChatPalette.BodyText,
    };

    /// <summary>
    /// Visible styled body rows under <see cref="MaxBodyLines"/>: capped rows
    /// plus one continuation-marker row on overflow. Geometry mirrors
    /// <c>ICollapsibleChatBlock.ClampedBodyLineCount</c> (PRIM1a #291) over
    /// rendered rows — styled paint can't delegate to the plain-text
    /// <c>PaintBodyLines</c>, so the cap lives here with identical overflow
    /// semantics (incl. the [UX5] #265 zero-budget law: no body, no marker).
    /// </summary>
    private int CollapsedBodyLineCount()
    {
        if (MaxBodyLines <= 0 || _lines.Count == 0)
        {
            return 0;
        }

        return Math.Min(_lines.Count, MaxBodyLines) + (_lines.Count > MaxBodyLines ? 1 : 0);
    }

    private void EnsureRendered(int width)
    {
        if (_width != width || _lines.Count == 0 && _source.Length > 0)
        {
            _width = width;
            // #409: counted here, INSIDE the memo, not at method entry. Measure
            // and Paint both call this every frame; counting at entry would
            // report the pair twice and inflate the stage that layout drives.
            UiStageCounters.CountMaterialization();
            RenderWithTables(Math.Max(1, width));
            _code = CodeTokenizer.HighlightFenceBodies(_lines);
            _fenceMask = BuildFenceMask(_lines, out byte[] markers);
            _fenceMarker = markers;
            _fenceSnippets = BuildFenceSnippets(_lines, markers);
        }
    }

    private TablePlacement? FindTable(int bodyRow)
    {
        for (int i = 0; i < _tables.Count; i++)
        {
            var placement = _tables[i];
            if (bodyRow >= placement.BodyStart && bodyRow < placement.BodyStart + placement.RowCount)
            {
                return placement;
            }
        }

        return null;
    }

    private void RenderWithTables(int width)
    {
        _lines = new List<MdLine>();
        _tables.Clear();
        if (_source.Length == 0)
        {
            return;
        }

        var lines = new List<string>();
        var starts = new List<int>();
        int pos = 0;
        while (pos <= _source.Length)
        {
            int nl = _source.IndexOf('\n', pos);
            int end = nl < 0 ? _source.Length : nl;
            string line = _source[pos..end];
            if (line.Length > 0 && line[^1] == '\r')
            {
                line = line[..^1];
            }

            lines.Add(line);
            starts.Add(pos);
            if (nl < 0)
            {
                break;
            }

            pos = nl + 1;
        }

        string[] lineTexts = lines.ToArray();
        int lineCount = lineTexts.Length;
        int chunkStart = 0;
        bool inFence = false;
        int i = 0;
        while (i < lineCount)
        {
            string trimmed = lineTexts[i].TrimStart(' ');
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                inFence = !inFence;
                i++;
                continue;
            }

            if (!inFence && GfmTableParser.IsTableStart(lineTexts, i)
                && GfmTableParser.TryParse(lineTexts, i, out GfmTable table, out int next))
            {
                if (starts[i] > chunkStart)
                {
                    AddMarkdownRange(chunkStart, starts[i], width);
                }

                var block = new TableBlock(table);
                block.SetExpanded(true);
                int rows = block.Measure(width).MinLines;
                int bodyStart = _lines.Count;
                for (int r = 0; r < rows; r++)
                {
                    _lines.Add(MdLine.Empty);
                }

                _tables.Add(new TablePlacement(bodyStart, rows, block));
                i = next;
                chunkStart = i < lineCount ? starts[i] : _source.Length;
                continue;
            }

            i++;
        }

        if (chunkStart < _source.Length)
        {
            AddMarkdownRange(chunkStart, _source.Length, width);
        }
    }

    private void AddMarkdownRange(int start, int end, int width)
    {
        if (end <= start)
        {
            return;
        }

        _lines.AddRange(StreamingMarkdownRenderer.RenderRange(_source, start, end, width));
    }

    private static Dictionary<int, string> BuildFenceSnippets(List<MdLine> lines, byte[] markers)
    {
        var snippets = new Dictionary<int, string>();
        int i = 0;
        while (i < lines.Count)
        {
            if (markers[i] != FenceOpen)
            {
                i++;
                continue;
            }

            int opener = i;
            i++;
            var sb = new StringBuilder();
            bool first = true;
            while (i < lines.Count && markers[i] != FenceClose)
            {
                if (!first)
                {
                    sb.Append('\n');
                }

                first = false;
                var spans = lines[i].Spans;
                for (int s = 0; s < spans.Count; s++)
                {
                    sb.Append(spans[s].Text);
                }

                i++;
            }

            snippets[opener] = sb.ToString();
            i++;
        }

        return snippets;
    }

    private static bool[] BuildFenceMask(List<MdLine> lines, out byte[] markers)
    {
        var mask = new bool[lines.Count];
        markers = new byte[lines.Count];
        bool inFence = false;
        for (int i = 0; i < lines.Count; i++)
        {
            var spans = lines[i].Spans;
            bool marker = spans.Count > 0 && spans[0].Style == MdStyle.Fence;
            if (marker)
            {
                inFence = !inFence;
                mask[i] = true;
                markers[i] = inFence ? FenceOpen : FenceClose;
            }
            else
            {
                mask[i] = inFence;
            }
        }

        return mask;
    }
}
