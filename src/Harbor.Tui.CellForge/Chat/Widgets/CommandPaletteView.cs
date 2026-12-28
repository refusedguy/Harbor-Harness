using Harbor.Tui.CellForge.Generic.Widgets;
using Harbor.Tui.CellForge.Layout;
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
    private const int CompactMinHeight = 6;
    private const int CompactMaxHeight = 9;

    private readonly record struct CommandPaletteWindow(
        bool UseExternal,
        int SelectedVisualRow,
        int FirstVisibleRow);

    private readonly CommandPaletteComponent _component = new();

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

    internal int LayoutBuildsForTests => _component.LayoutBuilds;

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
            int titleColumn = CommandPaletteComponent.TitleColumnWidth(state);
            int rowWidth = 0;
            int shortcutWidth = 0;
            bool compact = state.IsCompact;
            int markerWidth = compact ? CommandPaletteComponent.CompactMarkerWidth : 0;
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

            string queryText = CommandPaletteComponent.BuildQueryText(state, out _);
            int queryWidth = UnicodeWidth.Width(queryText);
            int footerWidth = state.Rows.Length == 0
                ? UnicodeWidth.Width("(no matches)")
                : UnicodeWidth.Width(CommandPaletteComponent.BuildHints(state, ShowHints));
            int withShortcut = shortcutWidth > 0
                ? rowWidth + CommandPaletteComponent.ShortcutGap + shortcutWidth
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
        int innerH = rect.Height - 2;
        int availableRows = rect.Height - 4; // query row + hint footer
        CommandPaletteWindow window = ResolveWindow(state, availableRows, navState);
        state = State;

        var props = new CommandPaletteProps(
            state,
            innerH,
            window.SelectedVisualRow,
            window.FirstVisibleRow,
            ShowHints);
        CellLayout<PaletteLayoutAction> layout = _component.Layout(in props, innerW);
        layout.Paint(buffer, new Rect(rect.X + 1, rect.Y + 1, innerW, innerH));

        if (availableRows > 0)
        {
            if (window.UseExternal)
            {
                _ = Scrollbar.TryPaint(
                    buffer,
                    new Rect(rect.Right - 1, rect.Y + 2, 1, availableRows),
                    state.Rows.Length,
                    window.FirstVisibleRow,
                    availableRows);
            }
            else
            {
                _ = Scrollbar.TryPaint(
                    buffer,
                    new Rect(rect.Right - 1, rect.Y + 2, 1, availableRows),
                    state.Rows.Length,
                    state.ScrollOffset,
                    Math.Max(0, availableRows));
            }
        }
    }
}
