using Harbor.Tui.CellForge.Generic.Widgets;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.App.Palette;
using Harbor.Ui.App.State;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
///     Command palette overlay (ctrl+p pattern): paints the app-owned
///     <see cref="CommandPaletteUiState" />, measures its fitted box, syncs the
///     viewport and forwards keys to <see cref="CommandPaletteController" />.
///     State, filtering, ranking, navigation and commit/input effects live in
///     <c>Harbor.Ui.App.Palette</c>; the view owns no callbacks and no palette
///     state of its own.
/// </summary>
public sealed class CommandPaletteView : IStatefulGenericWidget<GenericNavState>
{
    private const int MinimumWidth = 24;
    private const int ShortcutGap = 2;
    private const int MinimumContentBeforeShortcut = 8;
    private const int MaxTitleColumn = 28;
    private const int CompactMinHeight = 6;
    private const int CompactMaxHeight = 9;
    private const int CompactMarkerWidth = 2;

    private readonly record struct CommandPaletteWindow(
        bool UseExternal,
        int SelectedVisualRow,
        int FirstVisibleRow);

    /// <summary>Wrap a renderer-neutral command palette controller.</summary>
    public CommandPaletteView(CommandPaletteController controller)
    {
        Controller = controller ?? throw new ArgumentNullException(nameof(controller));
    }

    /// <summary>Create a view over a fresh store/controller (tests and previews).</summary>
    public CommandPaletteView()
        : this(new CommandPaletteController(HarborAppReducer.CreateStore()))
    {
    }

    /// <summary>Renderer-neutral controller/store owner of the palette state.</summary>
    public CommandPaletteController Controller { get; }

    /// <summary>Current palette state snapshot from the controller/store.</summary>
    public CommandPaletteUiState State => Controller.State;

    /// <summary>True while the palette is shown.</summary>
    public bool Visible => State.Visible;

    /// <summary>Whether the footer keyboard hints are painted.</summary>
    public bool ShowHints { get; set; } = true;

    /// <summary>
    ///     Content-fitted outer width in cells, borders included. Covers the query
    ///     row, every group header and item row (detail plus the reserved shortcut
    ///     column), the empty-result note and the hint footer so hosts can size the
    ///     modal from its content instead of a fixed 56-column box.
    /// </summary>
    public int PreferredWidth
    {
        get
        {
            CommandPaletteUiState state = State;
            int titleColumn = TitleColumnWidth(state);
            int rowWidth = 0;
            int shortcutWidth = 0;
            bool compact = state.IsCompact;
            int markerWidth = compact ? CompactMarkerWidth : 0;
            foreach (CommandPaletteRow row in state.Rows)
            {
                if (row.IsHeader)
                {
                    rowWidth = Math.Max(rowWidth, UnicodeWidth.Width(row.Text));
                    continue;
                }

                int lineWidth = compact
                    ? UnicodeWidth.Width(row.Text)
                    : titleColumn;
                if (!string.IsNullOrEmpty(row.Detail))
                {
                    lineWidth += 2 + UnicodeWidth.Width(row.Detail);
                }

                int shortcut = compact || string.IsNullOrEmpty(row.Shortcut)
                    ? 0
                    : UnicodeWidth.Width(row.Shortcut);
                shortcutWidth = Math.Max(shortcutWidth, shortcut);
                rowWidth = Math.Max(rowWidth, markerWidth + lineWidth);
            }

            string queryText = BuildQueryText(state, out _);
            int queryWidth = UnicodeWidth.Width(queryText);
            int footerWidth = state.Rows.Length == 0
                ? UnicodeWidth.Width("(no matches)")
                : UnicodeWidth.Width(BuildHints(state));
            int withShortcut = shortcutWidth > 0
                ? rowWidth + ShortcutGap + shortcutWidth
                : rowWidth;
            int contentWidth = Math.Max(withShortcut, Math.Max(queryWidth, footerWidth));
            return Math.Max(MinimumWidth, contentWidth + 2);
        }
    }

    /// <summary>
    /// Compact outer height that shows every row without scrolling. The
    /// anchored picker bounds this to 6-9 total rows so it never becomes a
    /// centered modal; the modal presentation keeps the full list height.
    /// </summary>
    public int PreferredHeight
    {
        get
        {
            CommandPaletteUiState state = State;
            return state.IsCompact
                ? Math.Clamp(state.Rows.Length + 4, CompactMinHeight, CompactMaxHeight)
                : state.Rows.Length + 5;
        }
    }

    /// <summary>
    /// Returns the content-fitted width capped by the host's available columns.
    /// Never exceeds <paramref name="availableWidth" /> when it is positive.
    /// </summary>
    public int FitWidth(int availableWidth)
    {
        if (availableWidth <= 0)
        {
            return 0;
        }

        return Math.Min(PreferredWidth, availableWidth);
    }

    /// <summary>
    /// Handles a key while visible. Returns true when consumed — hosts must
    /// stop routing the event (notably Enter/Escape) to other handlers.
    /// </summary>
    public bool HandleKey(in KeyEvent key) => Controller.HandleKey(key);

    private static int TitleColumnWidth(CommandPaletteUiState state)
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

    /// <summary>
    /// Paints the palette inside <paramref name="rect" /> (host-computed,
    /// typically a centered box for the modal surface or an anchored box for
    /// a compact frame): border, query prompt, the rows that fit,
    /// a scrollbar overlay when the list overflows, and a hint footer.
    /// </summary>
    public void Paint(ScreenBuffer buffer, Rect rect) => PaintCore(buffer, rect, null);

    /// <summary>
    /// Paints with an external navigation state (#1158): when <paramref
    /// name="navState" /> is count-compatible (<c>Count == selectable count</c>)
    /// the highlight and scroll come from it, so one state object can drive
    /// two palettes; otherwise falls back to the palette selection.
    /// </summary>
    public void Paint(ScreenBuffer buffer, Rect rect, GenericNavState navState)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(navState);
        PaintCore(buffer, rect, navState);
    }

    private static string BuildQueryText(CommandPaletteUiState state, out CellStyle queryStyle)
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

    private string BuildHints(CommandPaletteUiState state)
    {
        if (!ShowHints)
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

    private CommandPaletteWindow ResolveWindow(
        CommandPaletteUiState state,
        int availableRows,
        GenericNavState? navState)
    {
        if (navState is not null && state.SelectableCount > 0 && navState.Count == state.SelectableCount)
        {
            navState.Sync(Math.Max(1, availableRows));
            int selIdx = navState.Selected;
            int pickedVis = state.VisualRowForSelectable(selIdx);
            int offset = Math.Clamp(navState.Offset, 0, state.SelectableCount - 1);
            int firstVis = state.VisualRowForSelectable(offset);
            if (firstVis > 0 && state.Rows[firstVis - 1].IsHeader)
            {
                firstVis--;
            }

            return new CommandPaletteWindow(true, pickedVis, firstVis);
        }

        Controller.SyncViewport(availableRows);
        state = State;
        int selected = state.SelectableCount > 0 ? Math.Min(state.SelectedIndex, state.SelectableCount - 1) : -1;
        int picked = selected >= 0 ? state.VisualRowForSelectable(selected) : -1;
        return new CommandPaletteWindow(false, picked, state.ScrollOffset);
    }

    private void PaintCore(ScreenBuffer buffer, Rect rect, GenericNavState? navState)
    {
        CommandPaletteUiState state = State;
        if (!state.Visible || rect.Width < 8 || rect.Height < 4 || rect.X >= buffer.Cols || rect.Y >= buffer.Rows)
        {
            return;
        }

        PanelChrome.PaintBorderBox(buffer, rect);
        int innerW = rect.Width - 2;

        string queryText = BuildQueryText(state, out CellStyle queryStyle);
        buffer.SetText(rect.X + 1, rect.Y + 1, PanelChrome.FitOverlayText(queryText, innerW), queryStyle);

        int listTop = rect.Y + 2;
        int availableRows = rect.Height - 3 - 1; // query row + hint footer
        CommandPaletteWindow window = ResolveWindow(state, availableRows, navState);
        state = State;
        int pickedVis = window.SelectedVisualRow;
        int firstVis = window.FirstVisibleRow;
        bool useExternal = window.UseExternal;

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

        int shortcutColumn = maxShortcutCells > 0 && innerW >= maxShortcutCells + ShortcutGap + MinimumContentBeforeShortcut
            ? maxShortcutCells + ShortcutGap
            : 0;
        int markerColumn = compact ? CompactMarkerWidth : 0;
        int contentW = Math.Max(0, innerW - shortcutColumn - markerColumn);
        int contentX = rect.X + 1 + markerColumn;
        int titleColumn = compact ? 0 : Math.Min(TitleColumnWidth(state), contentW);
        int detailWidth = contentW - titleColumn - 2;

        var selectedStyle = PanelChrome.FocusRingStyle;
        var titleStyle = ChatPalette.ToolArgs;
        var detailStyle = ChatPalette.Dim;
        var headerStyle = new CellStyle(ChatPalette.Muted, attrs: StyleAttr.Bold);
        var itemCatalog = new StyleCatalog(titleStyle, Selected: selectedStyle);
        int painted = 0;
        var rows = state.Rows;
        for (int i = firstVis; i < rows.Length && painted < availableRows; i++)
        {
            CommandPaletteRow row = rows[i];
            int y = listTop + painted;
            if (row.IsHeader)
            {
                int headerW = compact ? innerW : contentW;
                buffer.SetText(rect.X + 1, y, PanelChrome.FitOverlayText(row.Text, headerW), headerStyle);
            }
            else
            {
                bool isPicked = i == pickedVis;
                if (compact && isPicked)
                {
                    buffer.SetText(rect.X + 1, y, "› ", selectedStyle);
                }

                string titleText = compact
                    ? PanelChrome.FitOverlayText(row.Text, contentW)
                    : PanelChrome.FitOverlayText(row.Text, titleColumn);
                bool titleCut = !string.Equals(titleText, row.Text, StringComparison.Ordinal);
                buffer.SetText(contentX, y, titleText,
                    StylePriority.Resolve(itemCatalog, isPicked ? VisualState.Selected : VisualState.None, disabled: false));

                if (!string.IsNullOrEmpty(row.Detail) && !titleCut)
                {
                    if (compact)
                    {
                        int titleCells = UnicodeWidth.Width(titleText);
                        if (contentW > titleCells)
                        {
                            string suffix = PanelChrome.FitOverlayText("  " + row.Detail, contentW - titleCells);
                            buffer.SetText(contentX + titleCells, y, suffix, detailStyle);
                        }
                    }
                    else if (detailWidth > 0)
                    {
                        string suffix = PanelChrome.FitOverlayText(row.Detail, detailWidth);
                        buffer.SetText(contentX + titleColumn + 2, y, suffix, detailStyle);
                    }
                }

                if (!compact && !string.IsNullOrEmpty(row.Shortcut) && shortcutColumn > 0)
                {
                    int shortcutCells = UnicodeWidth.Width(row.Shortcut);
                    if (shortcutCells > 0 && shortcutCells <= maxShortcutCells)
                    {
                        int shortcutX = (rect.X + 1 + innerW) - shortcutCells;
                        buffer.SetText(shortcutX, y, PanelChrome.FitOverlayText(row.Shortcut, shortcutCells),
                            detailStyle);
                    }
                }
            }

            painted++;
        }

        if (availableRows > 0)
        {
            if (useExternal)
            {
                _ = Scrollbar.TryPaint(
                    buffer, new Rect(rect.Right - 1, listTop, 1, availableRows),
                    rows.Length, firstVis, availableRows);
            }
            else
            {
                _ = Scrollbar.TryPaint(
                    buffer,
                    new Rect(rect.Right - 1, listTop, 1, availableRows),
                    rows.Length,
                    state.ScrollOffset,
                    Math.Max(0, availableRows));
            }
        }

        if (rows.Length == 0 && availableRows > 0)
        {
            const string empty = "(no matches)";
            buffer.SetText(rect.X + 1, listTop, PanelChrome.FitOverlayText(empty, innerW), ChatPalette.Dim);
        }
        else if (state.SelectableCount > availableRows)
        {
            var more = $"… +{state.SelectableCount - availableRows}";
            buffer.SetText(rect.X + 1, rect.Bottom - 2, PanelChrome.FitOverlayText(more, innerW), detailStyle);
        }

        string hints = BuildHints(state);
        int hintCells = UnicodeWidth.Width(hints);
        if (hintCells > 0 && innerW >= hintCells)
        {
            int hintX = (rect.X + 1 + innerW) - hintCells;
            buffer.SetText(hintX, rect.Bottom - 2, hints, ChatPalette.Dim);
        }
    }
}
