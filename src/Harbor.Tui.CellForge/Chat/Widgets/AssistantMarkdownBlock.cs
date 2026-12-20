using System.Buffers;
using System.Text;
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
    private Dictionary<int, List<CodeSpan>>? _code;
    private bool[]? _fenceMask;
    private int _width = -1;
    private int _lastHitX;
    private int _lastHitWidth;
    private int _lastHeaderHitY = -1;
    private int _lastHintHitY = -1;

    public AssistantMarkdownBlock(string source, string? header = null)
    {
        _source = source ?? string.Empty;
        _header = string.IsNullOrWhiteSpace(header) ? null : header;
        MaxBodyLines = ICollapsibleChatBlock.DefaultUniversalBodyLines;
        IsExpanded = false;
    }

    public string Kind => "assistant";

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
            buffer.Fill(new Rect(ctx.Rect.X, paintY, ctx.Rect.Width, 1), Cell.Blank);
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

            int contentIdx = bodyIdx;
            bool fenceRow = _fenceMask is { } mask && contentIdx < mask.Length && mask[contentIdx];
            if (fenceRow)
            {
                var cell = Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Surface));
                buffer.Fill(new Rect(ctx.Rect.X, paintY, ctx.Rect.Width, 1), in cell);
            }

            if (_code is not null && _code.TryGetValue(contentIdx, out var codeSpans))
            {
                PaintCodeSpans(buffer, ctx.Rect.X, paintY, codeSpans, ctx.Rect.Width, fenceRow ? (PackedColor?)ChatPalette.Surface : null);
            }
            else
            {
                PaintLine(buffer, ctx.Rect.X, paintY, _lines[contentIdx], ctx.Rect.Width, fenceRow ? (PackedColor?)ChatPalette.Surface : null);
            }
        }
    }

    public string RawText() => _source;

    internal static void PaintLine(ScreenBuffer buffer, int x, int y, MdLine line, int width, PackedColor? background = null)
    {
        int cursor = x;
        int remaining = Math.Max(0, width);
        for (int s = 0; s < line.Spans.Count && remaining > 0; s++)
        {
            var span = line.Spans[s];
            var style = WithBackground(StyleFor(span.Style), background);
            int used = PaintTextClamped(buffer, cursor, y, span.Text.AsSpan(), remaining, style, out bool complete);
            cursor += used;
            remaining -= used;
            if (!complete)
            {
                break;
            }
        }
    }

    internal static void PaintCodeSpans(ScreenBuffer buffer, int x, int y, List<CodeSpan> spans, int width, PackedColor? background = null)
    {
        int cursor = x;
        int remaining = Math.Max(0, width);
        for (int s = 0; s < spans.Count && remaining > 0; s++)
        {
            var span = spans[s];
            var style = WithBackground(span.Style, background);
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
        MdStyle.Bold => new CellStyle(attrs: StyleAttr.Bold),
        MdStyle.Italic => new CellStyle(attrs: StyleAttr.Italic),
        MdStyle.BoldItalic => new CellStyle(attrs: StyleAttr.Bold | StyleAttr.Italic),
        MdStyle.Heading => new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold | StyleAttr.Underline),
        MdStyle.Heading2 => new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold),
        MdStyle.Heading3 => new CellStyle(ChatPalette.Text, attrs: StyleAttr.Bold),
        MdStyle.Code => new CellStyle(ChatPalette.Tool, ChatPalette.Surface2),
        MdStyle.Fence => ChatPalette.Dim,
        MdStyle.Bullet => new CellStyle(ChatPalette.Accent),
        _ => CellStyle.Plain,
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
            _lines = StreamingMarkdownRenderer.RenderRange(_source, 0, _source.Length, Math.Max(1, width));
            _code = CodeTokenizer.HighlightFenceBodies(_lines);
            _fenceMask = BuildFenceMask(_lines);
        }
    }

    private static bool[] BuildFenceMask(List<MdLine> lines)
    {
        var mask = new bool[lines.Count];
        bool inFence = false;
        for (int i = 0; i < lines.Count; i++)
        {
            var spans = lines[i].Spans;
            bool marker = spans.Count > 0 && spans[0].Style == MdStyle.Fence;
            if (marker)
            {
                inFence = !inFence;
                mask[i] = true;
            }
            else
            {
                mask[i] = inFence;
            }
        }

        return mask;
    }
}
