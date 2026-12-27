using Harbor.Ui.Framework.State;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Minimal unified-diff blitter used by tool-card bodies before the dedicated
/// <c>DiffBlock</c> lands (W2.3): sign + colored line, no gutter numbers, no
/// syntax overlay. Pure functions over the diff text.
/// CF-E-011: inline preview budget mirrors <c>HdsDiffCompact.MaxLines</c>
/// (Avalonia) — at most <see cref="DiffPreview.MaxPreviewLines"/> content
/// rows, then a single <c>"… diff truncated"</c> overflow row, so an unbounded
/// foreign <c>DiffText</c> can no longer blow the card's line budget.
/// <para>
///     The budget and the marker text are read from <c>Harbor.Ui.Framework.State.DiffPreview</c>,
///     which builds the very block this class renders and is the one producer of it. They used to
///     come from a second <c>Harbor.Tui.CellForge.Rendering.DiffPreview</c> — a third copy of the
///     same index-alignment walk, in this assembly, with no product caller and identical values
///     (#570). CellForge did not compute a preview here at all: the card's diff text arrives
///     already built, so the copy was reachable only through these two constants. Constants are
///     compile-time inlined, which is why nothing noticed it was never called.
/// </para>
/// </summary>
internal static class DiffRenderer
{
    internal const int MaxPreviewLines = DiffPreview.MaxPreviewLines;

    internal const string TruncatedMarker = DiffPreview.DiffTruncatedSentinel;

    public static int CountLines(string diffText, int maxLines = MaxPreviewLines)
    {
        int count = 0;
        var rest = diffText.AsSpan();
        while (!rest.IsEmpty)
        {
            int nl = rest.IndexOf('\n');
            count++;
            rest = nl < 0 ? default : rest[(nl + 1)..];
        }

        int limit = Math.Max(0, maxLines);
        return count > limit ? limit + 1 : count;
    }

    public static void RenderPlain(
        string diffText,
        ScreenBuffer buffer,
        int x,
        int y,
        int maxRows,
        int width,
        PackedColor background,
        int maxLines = MaxPreviewLines)
    {
        var rest = diffText.AsSpan();
        int row = 0;
        int shown = 0;
        int limit = Math.Max(0, maxLines);
        int avail = Math.Max(0, Math.Min(width, buffer.Cols - x));
        while (!rest.IsEmpty && row < maxRows && shown < limit)
        {
            int nl = rest.IndexOf('\n');
            var line = nl < 0 ? rest : rest[..nl];
            rest = nl < 0 ? default : rest[(nl + 1)..];

            char sign = line.IsEmpty ? ' ' : line[0];
            var style = sign switch
            {
                '+' => ToolCallCardPainter.WithBackground(ChatPalette.ToolOk, background),
                '-' => ToolCallCardPainter.WithBackground(ChatPalette.ToolError, background),
                '@' => ToolCallCardPainter.WithBackground(new CellStyle(ChatPalette.SystemToken, attrs: StyleAttr.Bold), background),
                _ => ToolCallCardPainter.WithBackground(ChatPalette.ToolBody, background),
            };

            ToolCallCardPainter.PaintClippedText(buffer, x, y + row, line, avail, style);
            row++;
            shown++;
        }

        // Overflow marker when the preview budget (not the viewport) cut
        // content — the same trailing row HdsDiffCompact appends past MaxLines.
        if (!rest.IsEmpty && row < maxRows)
        {
            buffer.SetText(x, y + row, TruncatedMarker, ToolCallCardPainter.WithBackground(ChatPalette.Dim, background));
        }
    }
}
