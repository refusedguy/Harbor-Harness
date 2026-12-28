using System.Text;
using Harbor.Tui.CellForge.Layout;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.App.State;

namespace Harbor.Tui.CellForge.Widgets;

internal enum MarkupOverlayAction : byte
{
    None = 0,
}

internal readonly record struct MarkupOverlayProps(MarkupOverlayState Snapshot, int Height);

/// <summary>Pure layout and wireframe paint for the screenshot-markup modal.</summary>
internal sealed class MarkupOverlayComponent : CellComponent<MarkupOverlayProps, MarkupOverlayAction>
{
    internal const int ChromeRows = 5;
    private const string Hints = "1/2/3|space|arrows|S+arrs|u undo|^R redo|del|^S save|^Enter send|esc close";

    public override CellLayout<MarkupOverlayAction> Build(in MarkupOverlayProps props, int width)
    {
        int w = Math.Max(1, width);
        int h = Math.Max(1, props.Height);
        MarkupOverlayState markup = props.Snapshot;
        int innerW = Math.Max(0, w - 2);
        var card = new CellCard<MarkupOverlayAction>(w);

        string dims = markup.SourceWidth > 0 ? $"{markup.SourceWidth}×{markup.SourceHeight}" : "no dims";
        string header = $"{markup.SourceName}  {dims}  [{ToolName(markup.ActiveTool)}] {markup.Model.Items.Length} ann";
        card.TextAt(
            UnicodeTruncation.Truncate(header, innerW, UnicodeTruncation.Ellipsis),
            PanelChrome.TitleStyle,
            1,
            1,
            truncate: false);

        Rect image = ComputeLocalImageRect(markup.SourceWidth, markup.SourceHeight, w, h);
        if (image.Width > 0 && image.Height > 0)
        {
            card.Custom(canvas => PaintImage(canvas, image, markup), rows: 0);
        }

        int footerY = h - 2;
        if (!string.IsNullOrEmpty(markup.Error))
        {
            card.TextAt(
                UnicodeTruncation.Truncate("! " + markup.Error, innerW, string.Empty),
                ChatPalette.ToolError,
                1,
                footerY - 2,
                truncate: false);
        }
        else if (!string.IsNullOrEmpty(markup.SavedPath))
        {
            card.TextAt(
                UnicodeTruncation.Truncate("saved: " + SavedName(markup.SavedPath), innerW, string.Empty),
                ChatPalette.ToolOk,
                1,
                footerY - 2,
                truncate: false);
        }

        if (markup.ActiveTool == MarkupKind.Text)
        {
            card.TextAt(
                UnicodeTruncation.Truncate("Text: " + markup.PendingText + "|", innerW, string.Empty),
                ChatPalette.ToolArgs,
                1,
                footerY - 1,
                truncate: false);
        }

        card.TextAt(
            UnicodeTruncation.Truncate(Hints, innerW, string.Empty),
            ChatPalette.Dim,
            1,
            footerY,
            truncate: false);
        return card.Build(height: h);
    }

    internal static Rect ComputeLocalImageRect(int sourceWidth, int sourceHeight, int width, int height)
    {
        int availW = width - 2;
        int bodyH = Math.Max(0, height - ChromeRows);
        if (availW <= 0 || bodyH <= 0)
        {
            return default;
        }

        int cols = availW;
        int rows = bodyH;
        if (sourceWidth > 0 && sourceHeight > 0)
        {
            double want = cols * ((double)sourceHeight / sourceWidth) / ImageBlock.CellAspect;
            rows = (int)Math.Round(want, MidpointRounding.AwayFromZero);
            if (rows > bodyH)
            {
                rows = bodyH;
                cols = Math.Max(1, (int)Math.Round(rows * ((double)sourceWidth / sourceHeight) * ImageBlock.CellAspect, MidpointRounding.AwayFromZero));
                cols = Math.Min(cols, availW);
            }

            rows = Math.Clamp(rows, 1, bodyH);
            cols = Math.Clamp(cols, 1, availW);
        }

        int x = 1 + ((availW - cols) / 2);
        int y = 2 + ((bodyH - rows) / 2);
        return new Rect(x, y, cols, rows);
    }

    private static void PaintImage(CellCanvas canvas, Rect image, MarkupOverlayState markup)
    {
        PaintImageFrame(canvas, image);
        PaintCursor(canvas, image, markup.Cursor);
        foreach (MarkupAnnotation item in markup.Model.Items)
        {
            PaintAnnotation(canvas, image, item, selected: item.Id == markup.Model.SelectedId);
        }

        if (markup.Draft is { } draft)
        {
            PaintDraft(canvas, image, markup.ActiveTool, draft);
        }
    }

    private static string ToolName(MarkupKind tool) => tool switch
    {
        MarkupKind.Arrow => "arrow",
        MarkupKind.Rectangle => "rect",
        _ => "text",
    };

    private static string SavedName(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return "?";
        }

        int slash = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
        return slash < 0 ? path : path[(slash + 1)..];
    }

    private static void PaintImageFrame(CellCanvas canvas, Rect image)
    {
        for (int x = image.X; x < image.Right; x++)
        {
            Plot(canvas, image, x, image.Y, '-', PanelChrome.BorderStyle);
            Plot(canvas, image, x, image.Bottom - 1, '-', PanelChrome.BorderStyle);
        }

        for (int y = image.Y; y < image.Bottom; y++)
        {
            Plot(canvas, image, image.X, y, '|', PanelChrome.BorderStyle);
            Plot(canvas, image, image.Right - 1, y, '|', PanelChrome.BorderStyle);
        }

        Plot(canvas, image, image.X, image.Y, '+', PanelChrome.BorderStyle);
        Plot(canvas, image, image.Right - 1, image.Y, '+', PanelChrome.BorderStyle);
        Plot(canvas, image, image.X, image.Bottom - 1, '+', PanelChrome.BorderStyle);
        Plot(canvas, image, image.Right - 1, image.Bottom - 1, '+', PanelChrome.BorderStyle);
    }

    private static void PaintAnnotation(CellCanvas canvas, Rect image, MarkupAnnotation item, bool selected)
    {
        var painter = MarkupPainters.For(item.Kind);
        var catalog = new StyleCatalog(
            painter.UnselectedStyle,
            Selected: new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold));
        var style = StylePriority.Resolve(catalog, selected ? VisualState.Selected : VisualState.None, disabled: false);
        painter.PaintOverlay(canvas, image, item.From, item.To, item.Text, style);
    }

    private static void PaintDraft(CellCanvas canvas, Rect image, MarkupKind tool, MarkupDraft draft)
    {
        MarkupPainters.For(tool).PaintOverlay(canvas, image, draft.Anchor, draft.Current, string.Empty, ChatPalette.Dim);
    }

    internal static void PaintRect(CellCanvas canvas, Rect image, NormalizedPoint a, NormalizedPoint b, CellStyle style)
    {
        var (x0, y0) = MarkupAnnotationModel.ProjectToCells(a, image.X, image.Y, image.Width, image.Height);
        var (x1, y1) = MarkupAnnotationModel.ProjectToCells(b, image.X, image.Y, image.Width, image.Height);
        int left = Math.Min(x0, x1);
        int right = Math.Max(x0, x1);
        int top = Math.Min(y0, y1);
        int bottom = Math.Max(y0, y1);

        for (int x = left; x <= right; x++)
        {
            Plot(canvas, image, x, top, '─', style);
            Plot(canvas, image, x, bottom, '─', style);
        }

        for (int y = top; y <= bottom; y++)
        {
            Plot(canvas, image, left, y, '│', style);
            Plot(canvas, image, right, y, '│', style);
        }

        ReadOnlySpan<char> corners = PanelChrome.CornersFor(BoxStyle.SquareFrame);
        Plot(canvas, image, left, top, corners[0], style);
        Plot(canvas, image, right, top, corners[1], style);
        Plot(canvas, image, left, bottom, corners[2], style);
        Plot(canvas, image, right, bottom, corners[3], style);
    }

    internal static void PaintArrow(CellCanvas canvas, Rect image, NormalizedPoint a, NormalizedPoint b, CellStyle style)
    {
        var (x0, y0) = MarkupAnnotationModel.ProjectToCells(a, image.X, image.Y, image.Width, image.Height);
        var (x1, y1) = MarkupAnnotationModel.ProjectToCells(b, image.X, image.Y, image.Width, image.Height);
        if (x0 == x1 && y0 == y1)
        {
            Plot(canvas, image, x0, y0, 'o', style);
            return;
        }

        int dx = x1 - x0;
        int dy = y1 - y0;
        int steps = Math.Max(Math.Abs(dx), Math.Abs(dy));
        for (int i = 0; i <= steps; i++)
        {
            int x = x0 + ((dx * i) / steps);
            int y = y0 + ((dy * i) / steps);
            if (x == x1 && y == y1)
            {
                continue;
            }

            Plot(canvas, image, x, y, ShaftFor(dx, dy), style);
        }

        Plot(canvas, image, x1, y1, HeadFor(dx, dy), style);
    }

    private static char ShaftFor(int dx, int dy)
    {
        int ax = Math.Abs(dx);
        int ay = Math.Abs(dy);
        if (ax > ay * 2)
        {
            return '─';
        }

        if (ay > ax * 2)
        {
            return '│';
        }

        return (dx < 0) == (dy < 0) ? '╲' : '╱';
    }

    private static char HeadFor(int dx, int dy)
    {
        int ax = Math.Abs(dx);
        int ay = Math.Abs(dy);
        if (ax > ay * 2)
        {
            return dx > 0 ? '▶' : '◀';
        }

        if (ay > ax * 2)
        {
            return dy > 0 ? '▼' : '▲';
        }

        if (dx > 0)
        {
            return dy > 0 ? '↘' : '↗';
        }

        return dy > 0 ? '↙' : '↖';
    }

    internal static void PaintText(CellCanvas canvas, Rect image, NormalizedPoint anchor, string text, CellStyle style)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var (x, y) = MarkupAnnotationModel.ProjectToCells(anchor, image.X, image.Y, image.Width, image.Height);
        int max = Math.Min(text.Length, image.Right - x);
        for (int i = 0; i < max; i++)
        {
            Plot(canvas, image, x + i, y, text[i], style);
        }
    }

    private static void PaintCursor(CellCanvas canvas, Rect image, NormalizedPoint cursor)
    {
        var (x, y) = MarkupAnnotationModel.ProjectToCells(cursor, image.X, image.Y, image.Width, image.Height);
        Plot(canvas, image, x, y, '+', new CellStyle(ChatPalette.Warning, attrs: StyleAttr.Bold));
    }

    private static void Plot(CellCanvas canvas, Rect image, int x, int y, char glyph, CellStyle style)
    {
        if (!image.Contains(x, y))
        {
            return;
        }

        canvas.SetRune(x, y, new Rune(glyph), in style);
    }
}
