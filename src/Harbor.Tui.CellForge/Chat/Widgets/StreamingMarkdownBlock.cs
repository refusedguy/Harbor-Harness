using System.Text;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.Framework.Rendering.Markdown;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Live streaming assistant block (codex stream-cell): wraps a
/// <see cref="StreamingMarkdownRenderer"/>, re-renders its tail on every
/// layout pass and paints styled markdown lines into the grid. Committed by
/// swapping this slot for an <see cref="AssistantMarkdownBlock"/>.
/// </summary>
public sealed class StreamingMarkdownBlock : IChatBlock
{
    private readonly StreamingMarkdownRenderer _renderer = new();
    private int _lastRenderWidth;

    public StreamingMarkdownBlock() { }

    /// <summary>Test seam: start from pre-accumulated text.</summary>
    public StreamingMarkdownBlock(StreamingMarkdownRenderer renderer) =>
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));

    private int EffectiveWidth(int requested)
    {
        if (requested > 0)
        {
            return requested;
        }

        return _lastRenderWidth > 0 ? _lastRenderWidth : 80;
    }

    private void EnsureRendered(int width)
    {
        _lastRenderWidth = EffectiveWidth(width);
        _ = _renderer.RenderTail(_lastRenderWidth);
    }

    public string Kind => "stream";

    public bool IsStreamContinuation => true;

    public int BudgetBytes => 96 + (_renderer.Checkpoint.SourceChars * 2);

    public bool IsLive => !_renderer.IsComplete;

    public void Push(ReadOnlySpan<char> chunk) => _renderer.Push(chunk);

    public void Complete() => _renderer.Complete();

    public override string ToString() => $"stream({_renderer.LineCount} lines)";

    public BlockMeasure Measure(int width)
    {
        EnsureRendered(width);
        return BlockMeasure.Exact(_renderer.LineCount);
    }

    public int CheapEstimate(int width) => Math.Max(1, _renderer.LineCount);

    public void Paint(in BlockPaintContext ctx)
    {
        EnsureRendered(ctx.Rect.Width);
        int rows = ctx.Rect.Height;
        int skip = ctx.SkipRows;
        // ENG12 #284: the streaming tail can re-render on the event thread
        // mid-draw (Push → RenderTail shifts the frozen/tail split) — re-check
        // the bound per row and hold each MdLine ref (immutable once built).
        int total = _renderer.LineCount;
        bool inFence = false;
        if (skip > 0)
        {
            int prefix = Math.Min(skip, total);
            for (int j = 0; j < prefix; j++)
            {
                if (j >= _renderer.LineCount)
                {
                    break;
                }

                if (IsFenceMarker(_renderer.LineAt(j)))
                {
                    inFence = !inFence;
                }
            }
        }

        for (int i = 0; i < rows && (skip + i) < total; i++)
        {
            int idx = skip + i;
            if (idx >= _renderer.LineCount)
            {
                break;
            }

            var line = _renderer.LineAt(idx);
            int paintY = ctx.Rect.Y + i;
            ctx.Buffer.Fill(new Rect(ctx.Rect.X, paintY, ctx.Rect.Width, 1), Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg)));
            bool marker = IsFenceMarker(line);
            bool opening = marker && !inFence;
            bool closing = marker && inFence;
            if (marker)
            {
                inFence = !inFence;
            }

            bool fenceRow = marker || inFence;
            if (fenceRow)
            {
                var cell = Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Surface));
                ctx.Buffer.Fill(new Rect(ctx.Rect.X, paintY, ctx.Rect.Width, 1), in cell);
            }

            PackedColor? fenceBg = fenceRow ? (PackedColor?)ChatPalette.Surface : null;
            if (closing)
            {
                continue; // fence markers are chrome, not code: the closing row stays padding
            }

            if (opening)
            {
                AssistantMarkdownBlock.PaintFenceOpen(ctx.Buffer, ctx.Rect.X, paintY, line, ctx.Rect.Width, fenceBg);
            }
            else if (fenceRow)
            {
                AssistantMarkdownBlock.PaintFenceBody(ctx.Buffer, ctx.Rect.X, paintY, line, ctx.Rect.Width, fenceBg);
            }
            else
            {
                AssistantMarkdownBlock.PaintLine(ctx.Buffer, ctx.Rect.X, paintY, line, ctx.Rect.Width, fenceBg);
            }
        }
    }

    private static bool IsFenceMarker(MdLine line) =>
        line.Spans.Count > 0 && line.Spans[0].Style == MdStyle.Fence;

    public string RawText()
    {
        EnsureRendered(_lastRenderWidth);
        var sb = new System.Text.StringBuilder();
        int count = _renderer.LineCount;
        for (int i = 0; i < count; i++)
        {
            if (i >= _renderer.LineCount)
            {
                break;
            }
            var line = _renderer.LineAt(i);
            foreach (var s in line.Spans)
            {
                sb.Append(s.Text);
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }
}
