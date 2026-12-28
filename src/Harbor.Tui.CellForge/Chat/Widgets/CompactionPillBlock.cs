using System.Globalization;
using Harbor.Tui.CellForge.Layout;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// One-line compaction pill: <c>⟳ compacted X → Y tokens</c>. Replaces the
/// generic system notice on the canonical CellForge timeline when a
/// <c>CompactionCompletedEvent</c> reports both token figures.
/// </summary>
public sealed class CompactionPillBlock : IChatBlock
{
    private readonly CompactionPillComponent _component = new();

    internal int LayoutBuildsForTests => _component.LayoutBuilds;

    /// <summary>Creates a pill from the before/after context occupancy.</summary>
    public CompactionPillBlock(int tokensBefore, int tokensAfter)
    {
        TokensBefore = Math.Max(0, tokensBefore);
        TokensAfter = Math.Max(0, tokensAfter);
        Text = string.Create(
            CultureInfo.InvariantCulture,
            $"⟳ compacted {TokensBefore} → {TokensAfter} tokens");
    }

    /// <summary>Context occupancy before compaction.</summary>
    public int TokensBefore { get; }

    /// <summary>Context occupancy after compaction.</summary>
    public int TokensAfter { get; }

    /// <summary>Exact one-line label.</summary>
    public string Text { get; }

    /// <inheritdoc />
    public string Kind => "compaction";

    /// <inheritdoc />
    public bool IsStreamContinuation => false;

    /// <inheritdoc />
    public int BudgetBytes => 32 + (Text.Length * 2);

    /// <inheritdoc />
    public BlockMeasure Measure(int width) => BlockMeasure.Exact(LayoutFor(width).Height);

    /// <inheritdoc />
    public int CheapEstimate(int width) => LayoutFor(width).Height;

    /// <inheritdoc />
    public void Paint(in BlockPaintContext ctx)
    {
        if (ctx.Rect.Width <= 0 || ctx.Rect.Height <= 0)
        {
            return;
        }

        LayoutFor(ctx.Rect.Width).Paint(ctx.Buffer, ctx.Rect);
    }

    /// <summary>Plain-text mirror of the pill.</summary>
    public string RawText() => Text;

    private CellLayout<CompactionPillAction> LayoutFor(int width) =>
        _component.Layout(new CompactionPillProps(Text), width);
}
