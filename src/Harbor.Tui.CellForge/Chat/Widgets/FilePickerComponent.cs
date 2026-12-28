using System.Collections.Immutable;
using Harbor.Tui.CellForge.Layout;
using Harbor.Ui.App.Overlays;

namespace Harbor.Tui.CellForge.Widgets;

internal enum FilePickerAction : byte
{
    None = 0,
}

internal readonly record struct FilePickerProps(
    string Query,
    ImmutableArray<FilePickerItem> Results,
    int SelectedIndex,
    int VisibleOffset,
    FilePickerItem? PreviewItem,
    IReadOnlyList<string> PreviewLines,
    int InnerRows);

/// <summary>Pure content layout for the file picker overlay body.</summary>
internal sealed class FilePickerComponent : CellComponent<FilePickerProps, FilePickerAction>
{
    public override CellLayout<FilePickerAction> Build(in FilePickerProps props, int width)
    {
        int innerW = Math.Max(1, width);
        int innerRows = Math.Max(1, props.InnerRows);
        int availableRows = innerRows - 2;
        bool split = innerW >= 40 && availableRows >= 2;
        int listW = innerW;
        int previewX = -1;
        int previewW = 0;
        if (split)
        {
            listW = Math.Max(15, (innerW * 55) / 100);
            previewX = listW + 1;
            previewW = innerW - listW - 1;
        }

        var card = new CellCard<FilePickerAction>(innerW);
        var queryStyle = new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
        string queryText = "> " + props.Query;
        card.TextAt(
            PanelChrome.FitOverlayText(queryText, innerW),
            queryStyle,
            0,
            0,
            truncate: false);

        var selectedStyle = PanelChrome.FocusRingStyle;
        CellStyle titleStyle = ChatPalette.ToolArgs;
        CellStyle detailStyle = ChatPalette.Dim;
        var itemCatalog = new StyleCatalog(titleStyle, Selected: selectedStyle);

        ImmutableArray<FilePickerItem> results = props.Results;
        int painted = 0;
        for (int i = 0; i < results.Length && painted < availableRows; i++)
        {
            if (i < props.VisibleOffset)
            {
                continue;
            }

            FilePickerItem item = results[i];
            int y = 1 + painted;
            bool isPicked = i == props.SelectedIndex;
            string glyph = item.IsDirectory ? "▸ " : "· ";
            string text = glyph + item.Path;
            string titleText = PanelChrome.FitOverlayText(text, listW);
            int titleCells = UnicodeWidth.Width(titleText);
            bool titleCut = !string.Equals(titleText, text, StringComparison.Ordinal);
            CellStyle rowStyle = StylePriority.Resolve(
                itemCatalog,
                isPicked ? VisualState.Selected : VisualState.None,
                disabled: false);
            card.TextAt(titleText, rowStyle, 0, y, truncate: false);

            if (!string.IsNullOrEmpty(item.Detail) && !titleCut && titleCells < listW)
            {
                string suffix = PanelChrome.FitOverlayText("  " + item.Detail, listW - titleCells);
                card.TextAt(suffix, detailStyle, titleCells, y, truncate: false);
            }

            painted++;
        }

        if (results.Length == 0 && availableRows > 0)
        {
            string empty = PanelChrome.FitOverlayText("(no matches)", listW);
            card.TextAt(empty, ChatPalette.Dim, 0, 1, truncate: false);
        }
        else if (results.Length - props.VisibleOffset > availableRows)
        {
            string more = $"… +{results.Length - props.VisibleOffset - availableRows}";
            card.TextAt(PanelChrome.FitOverlayText(more, listW), detailStyle, 0, innerRows - 1, truncate: false);
        }

        if (split)
        {
            PaintPreview(card, previewX, previewW, availableRows, props.PreviewItem, props.PreviewLines);
        }

        const string hints = "↑↓ move · enter pick · esc close";
        int hintCells = UnicodeWidth.Width(hints);
        if (innerW >= hintCells)
        {
            card.TextAt(hints, ChatPalette.Dim, innerW - hintCells, innerRows - 1, truncate: false);
        }

        return card.Build(height: innerRows);
    }

    private static void PaintPreview(
        CellCard<FilePickerAction> card,
        int x,
        int width,
        int rows,
        FilePickerItem? item,
        IReadOnlyList<string> lines)
    {
        if (width < 8 || rows < 2)
        {
            return;
        }

        string header = item is null ? "(no preview)" : TruncateMiddle(item.Path, width);
        card.TextAt(
            PanelChrome.FitOverlayText(header, width, ellipsis: false),
            ChatPalette.Dim,
            x,
            1,
            truncate: false);

        if (rows < 3)
        {
            return;
        }

        string rule = new string('─', Math.Min(width, 64));
        card.TextAt(rule, new CellStyle(ChatPalette.Border), x, 2, truncate: false);

        if (lines.Count == 0)
        {
            string empty = PanelChrome.FitOverlayText("(no preview)", width);
            card.TextAt(empty, ChatPalette.Dim, x, 3, truncate: false);
            return;
        }

        int bodyRows = rows - 2;
        for (int i = 0; i < lines.Count && i < bodyRows; i++)
        {
            string line = PanelChrome.FitOverlayText(lines[i] ?? string.Empty, width);
            if (line.Length > 0)
            {
                card.TextAt(line, ChatPalette.ToolArgs, x, 3 + i, truncate: false);
            }
        }
    }

    internal static string TruncateMiddle(string path, int max)
    {
        if (string.IsNullOrEmpty(path) || path.Length <= max)
        {
            return path;
        }

        int slash = path.LastIndexOfAny(['/', '\\']);
        if (slash < 0 || path.Length - slash > max - 3)
        {
            return "…" + path[^(max - 1)..];
        }

        string file = path[slash..];
        string dir = path[..slash];
        int budget = max - file.Length - 3;
        if (dir.Length > budget)
        {
            int keep = Math.Max(0, budget - 1);
            dir = keep == 0 ? "…" : "…" + dir[^keep..];
        }

        return dir + file;
    }
}
