using Harbor.Tui.CellForge.Layout;
using Harbor.Ui.App.Palette;

namespace Harbor.Tui.CellForge.Widgets;

internal enum PaletteLayoutAction : byte
{
    None = 0,
}

internal readonly record struct CommandPaletteProps(
    CommandPaletteUiState State,
    int LayoutHeight,
    int SelectedVisualRow,
    int FirstVisibleRow,
    bool ShowHints);

/// <summary>Pure query/list/footer layout for the command palette modal.</summary>
internal sealed class CommandPaletteComponent : CellComponent<CommandPaletteProps, PaletteLayoutAction>
{
    internal const int ShortcutGap = 2;
    internal const int MinimumContentBeforeShortcut = 8;
    internal const int MaxTitleColumn = 28;
    internal const int CompactMarkerWidth = 2;

    public override CellLayout<PaletteLayoutAction> Build(in CommandPaletteProps props, int width)
    {
        int innerW = Math.Max(1, width);
        int innerH = Math.Max(1, props.LayoutHeight);
        CommandPaletteUiState state = props.State;
        var card = new CellCard<PaletteLayoutAction>(innerW);

        string queryText = BuildQueryText(state, out CellStyle queryStyle);
        card.TextAt(
            PanelChrome.FitOverlayText(queryText, innerW),
            queryStyle,
            0,
            0,
            truncate: false);

        int listTop = 1;
        int availableRows = Math.Max(0, innerH - 2);
        bool compact = state.IsCompact;
        int maxShortcutCells = 0;
        if (!compact)
        {
            foreach (CommandPaletteRow row in state.Rows)
            {
                if (!row.IsHeader && !string.IsNullOrEmpty(row.Shortcut))
                {
                    maxShortcutCells = Math.Max(maxShortcutCells, UnicodeWidth.Width(row.Shortcut));
                }
            }
        }

        int shortcutColumn = maxShortcutCells > 0
            && innerW >= maxShortcutCells + ShortcutGap + MinimumContentBeforeShortcut
            ? maxShortcutCells + ShortcutGap
            : 0;
        int markerColumn = compact ? CompactMarkerWidth : 0;
        int contentW = Math.Max(0, innerW - shortcutColumn - markerColumn);
        int contentX = markerColumn;
        int titleColumn = compact ? 0 : Math.Min(TitleColumnWidth(state), contentW);
        int detailWidth = contentW - titleColumn - 2;

        var selectedStyle = PanelChrome.FocusRingStyle;
        var titleStyle = ChatPalette.ToolArgs;
        var detailStyle = ChatPalette.Dim;
        var headerStyle = new CellStyle(ChatPalette.Muted, attrs: StyleAttr.Bold);
        var itemCatalog = new StyleCatalog(titleStyle, Selected: selectedStyle);
        int painted = 0;
        var rows = state.Rows;
        for (int i = props.FirstVisibleRow; i < rows.Length && painted < availableRows; i++)
        {
            CommandPaletteRow row = rows[i];
            int y = listTop + painted;
            if (row.IsHeader)
            {
                int headerW = compact ? innerW : contentW;
                card.TextAt(
                    PanelChrome.FitOverlayText(row.Text, headerW),
                    headerStyle,
                    0,
                    y,
                    truncate: false);
            }
            else
            {
                bool isPicked = i == props.SelectedVisualRow;
                if (compact && isPicked)
                {
                    card.TextAt("› ", selectedStyle, 0, y, truncate: false);
                }

                string titleText = compact
                    ? PanelChrome.FitOverlayText(row.Text, contentW)
                    : PanelChrome.FitOverlayText(row.Text, titleColumn);
                bool titleCut = !string.Equals(titleText, row.Text, StringComparison.Ordinal);
                card.TextAt(
                    titleText,
                    StylePriority.Resolve(
                        itemCatalog,
                        isPicked ? VisualState.Selected : VisualState.None,
                        disabled: false),
                    contentX,
                    y,
                    truncate: false);

                if (!string.IsNullOrEmpty(row.Detail) && !titleCut)
                {
                    if (compact)
                    {
                        int titleCells = UnicodeWidth.Width(titleText);
                        if (contentW > titleCells)
                        {
                            string suffix = PanelChrome.FitOverlayText(
                                "  " + row.Detail,
                                contentW - titleCells);
                            card.TextAt(suffix, detailStyle, contentX + titleCells, y, truncate: false);
                        }
                    }
                    else if (detailWidth > 0)
                    {
                        string suffix = PanelChrome.FitOverlayText(row.Detail, detailWidth);
                        card.TextAt(suffix, detailStyle, contentX + titleColumn + 2, y, truncate: false);
                    }
                }

                if (!compact && !string.IsNullOrEmpty(row.Shortcut) && shortcutColumn > 0)
                {
                    int shortcutCells = UnicodeWidth.Width(row.Shortcut);
                    if (shortcutCells > 0 && shortcutCells <= maxShortcutCells)
                    {
                        int shortcutX = innerW - shortcutCells;
                        card.TextAt(
                            PanelChrome.FitOverlayText(row.Shortcut, shortcutCells),
                            detailStyle,
                            shortcutX,
                            y,
                            truncate: false);
                    }
                }
            }

            painted++;
        }

        if (rows.Length == 0 && availableRows > 0)
        {
            const string empty = "(no matches)";
            card.TextAt(
                PanelChrome.FitOverlayText(empty, innerW),
                ChatPalette.Dim,
                0,
                listTop,
                truncate: false);
        }
        else if (state.SelectableCount > availableRows)
        {
            string more = $"… +{state.SelectableCount - availableRows}";
            card.TextAt(
                PanelChrome.FitOverlayText(more, innerW),
                detailStyle,
                0,
                innerH - 1,
                truncate: false);
        }

        string hints = BuildHints(state, props.ShowHints);
        int hintCells = UnicodeWidth.Width(hints);
        if (hintCells > 0 && innerW >= hintCells)
        {
            card.TextAt(hints, ChatPalette.Dim, innerW - hintCells, innerH - 1, truncate: false);
        }

        return card.Build(height: innerH);
    }

    internal static int TitleColumnWidth(CommandPaletteUiState state)
    {
        int max = 0;
        foreach (CommandPaletteRow row in state.Rows)
        {
            if (!row.IsHeader)
            {
                max = Math.Max(max, UnicodeWidth.Width(row.Text));
            }
        }

        return Math.Min(max, MaxTitleColumn);
    }

    internal static string BuildQueryText(CommandPaletteUiState state, out CellStyle queryStyle)
    {
        queryStyle = new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
        if (state.IsInputFrame)
        {
            if (state.Query.Length > 0)
            {
                return "> " + state.Query;
            }

            if (!string.IsNullOrEmpty(state.InputPlaceholder))
            {
                queryStyle = ChatPalette.Dim;
                return "> " + state.InputPlaceholder;
            }

            return "> ";
        }

        if (state.IsCompact && state.CurrentBreadcrumb == "slash")
        {
            return "> /" + state.Query;
        }

        if (!string.IsNullOrEmpty(state.CurrentBreadcrumb))
        {
            return "> [" + state.CurrentBreadcrumb + "] " + state.Query;
        }

        return "> " + state.Query;
    }

    internal static string BuildHints(CommandPaletteUiState state, bool showHints)
    {
        if (!showHints)
        {
            return string.Empty;
        }

        if (state.IsInputFrame)
        {
            return "enter submit · esc back";
        }

        if (state.IsCompact)
        {
            return state.FrameDepth > 1
                ? "↑↓ move · Enter run · Esc back"
                : "↑↓ move · Enter run · Esc close";
        }

        return state.FrameDepth > 1
            ? "↑↓ move · enter run · esc back · ⌫ back"
            : "↑↓ move · enter run · esc close";
    }
}
