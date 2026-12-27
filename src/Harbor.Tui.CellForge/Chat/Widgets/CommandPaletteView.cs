using Harbor.Tui.CellForge.Generic.Widgets;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Rendering;
// The global KeyEvent/KeyCode/KeyModifiers aliases point at the legacy Rendering
// input vocabulary, while KeyContext/KeyGesture live in the engine vocabulary.
// Name the engine namespace so the two never get mixed up at a call site (#3628).
using EngineInput = Harbor.Tui.CellForge.Input;
using KeyContext = Harbor.Tui.CellForge.Input.KeyContext;
using KeyGesture = Harbor.Tui.CellForge.Input.KeyGesture;
namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Command palette overlay (ctrl+p pattern): fuzzy-filtered command list
/// with keyboard navigation and suggested defaults. The view is UI-only —
/// hosts subscribe via <see cref="CommandPaletteModel.OnCommit" /> and keep
/// command semantics out of the widget. Paint draws a bordered box; the host
/// decides overlay placement by passing a <see cref="Rect" />.
/// </summary>
/// <remarks>
///     Items sharing a non-empty <see cref="CommandItem.Group" /> are
///     rendered under a non-selectable section header in the empty-query
///     overview and in filtered results; the category is never repeated in a
///     row's detail. Group headers do not participate in keyboard selection —
///     <see cref="CommandPaletteModel.SelectedIndex" /> and key navigation
///     skip them. List scrolling is owned by <see cref="ScrollableViewport" />
///     with a <see cref="Scrollbar" /> overlay painted over the list rows'
///     border column.
///
///     <see cref="CommandPaletteModel" /> owns content and navigation state
///     (frames, query, filter/ranking policies, aliases, selection, scroll and
///     pending continuations); this view paints from that state snapshot and
///     routes key input into its transitions. Selection + scroll live outside
///     the widget (#1158, ratatui <c>StatefulWidget</c> analog, same recipe as
///     <c>FilePickerView</c> #1391): <see cref="CommandPaletteModel.NavState" />
///     survives frames and owns the selectable axis.
///     <see cref="Paint(ScreenBuffer, Rect, GenericNavState)" /> renders with
///     any count-compatible state, so two palettes can share one. The
///     <see cref="Paint(ScreenBuffer, Rect)" /> path is unchanged.
/// </remarks>
public sealed class CommandPaletteView : IStatefulGenericWidget<GenericNavState>
{
    private const int MinimumWidth = 24;
    private const int ShortcutGap = 2;
    private const int MinimumContentBeforeShortcut = 8;
    private const int MaxTitleColumn = 28;
    private const int CompactMinHeight = 6;
    private const int CompactMaxHeight = 9;
    private const int CompactMarkerWidth = 2;

    // #3628: the palette is a MODAL key context. Gestures resolve to opaque
    // action ids owned here, never to ChatKeyMap's global vocabulary. PageUp
    // and PageDown share one action; direction comes from the key. Arbitrary
    // runes are the one gesture a KeyGesture cannot express (it matches one
    // exact rune), so they resolve to TypeAction by fallback in HandleKey.
    private const string PageAction = "page";
    private const string TypeAction = "type";

    private static readonly EngineInput.KeyContext PaletteContext = CreatePaletteContext();

    private static EngineInput.KeyContext CreatePaletteContext()
    {
        var context = new EngineInput.KeyContext("palette");
        context.Bind(EngineInput.KeyGesture.ForKey(EngineInput.KeyCode.Escape), "back");
        context.Bind(EngineInput.KeyGesture.ForKey(EngineInput.KeyCode.Enter), "commit");
        context.Bind(EngineInput.KeyGesture.ForKey(EngineInput.KeyCode.Up), "move-up");
        context.Bind(EngineInput.KeyGesture.ForKey(EngineInput.KeyCode.Down), "move-down");
        context.Bind(EngineInput.KeyGesture.ForKey(EngineInput.KeyCode.PageUp), PageAction);
        context.Bind(EngineInput.KeyGesture.ForKey(EngineInput.KeyCode.PageDown), PageAction);
        context.Bind(EngineInput.KeyGesture.ForKey(EngineInput.KeyCode.Backspace), "backspace");
        return context;
    }

    // The widget's public key type is the legacy Rendering KeyEvent; KeyContext
    // matches the engine's verbatim-identical port. Map by ordinal so the two
    // vocabularies stay decoupled (no cast between unrelated types at call sites).
    private static EngineInput.KeyEvent ToEngineKey(in KeyEvent key) => new(
        (EngineInput.KeyCode)(int)key.Key,
        key.Character,
        (EngineInput.KeyModifiers)(int)key.Modifiers,
        (EngineInput.KeyEventType)(int)key.EventType,
        key.IsKittyEncoded,
        key.Codepoint);

    // Local translation of the opaque action ids to a closed set. The gate on
    // string-dispatched switch STATEMENTS (#1575) keeps those ladders out of
    // src/; an enum dispatch keeps this one out while the KeyContext stays the
    // single owner of the gesture -> action vocabulary.
    private enum PaletteAction : byte
    {
        None,
        Back,
        Commit,
        MoveUp,
        MoveDown,
        Page,
        Backspace,
        Type,
    }

    private static PaletteAction ResolveAction(string? action) => action switch
    {
        "back" => PaletteAction.Back,
        "commit" => PaletteAction.Commit,
        "move-up" => PaletteAction.MoveUp,
        "move-down" => PaletteAction.MoveDown,
        PageAction => PaletteAction.Page,
        "backspace" => PaletteAction.Backspace,
        TypeAction => PaletteAction.Type,
        _ => PaletteAction.None,
    };

    /// <summary>Content and navigation state painted and driven by this view.</summary>
    public CommandPaletteModel Model { get; } = new();

    /// <summary>Whether the footer keyboard hints are painted.</summary>
    public bool ShowHints { get; set; } = true;

    /// <summary>
    /// Content-fitted outer width in cells, borders included. Covers the query
    /// row, every group header and item row (detail plus the reserved shortcut
    /// column), the empty-result note and the hint footer so hosts can size the
    /// modal from its content instead of a fixed 56-column box.
    /// </summary>
    public int PreferredWidth
    {
        get
        {
            int titleColumn = TitleColumnWidth();
            int rowWidth = 0;
            int shortcutWidth = 0;
            bool compact = Model.IsCompact;
            int markerWidth = compact ? CompactMarkerWidth : 0;
            foreach (var row in Model.Rows)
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

            string queryText = BuildQueryText(out _);
            int queryWidth = UnicodeWidth.Width(queryText);
            int footerWidth = Model.Rows.Count == 0
                ? UnicodeWidth.Width("(no matches)")
                : UnicodeWidth.Width(BuildHints());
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
    public int PreferredHeight => Model.IsCompact
        ? Math.Clamp(Model.Rows.Count + 4, CompactMinHeight, CompactMaxHeight)
        : Model.Rows.Count + 5;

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
    public bool HandleKey(in KeyEvent key)
    {
        if (!Model.Visible || key.EventType == KeyEventType.Release)
        {
            return false;
        }

        string? action = PaletteContext.TryMatch(ToEngineKey(key), out EngineInput.ContextBinding hit)
            ? hit.ActionId
            : key.Key == KeyCode.Char && key.Modifiers.AcceptsTypedChar() ? TypeAction : null;

        switch (ResolveAction(action))
        {
            case PaletteAction.Back:
                Model.Back();
                return true;

            case PaletteAction.Commit:
                Model.Commit();
                return true;

            case PaletteAction.MoveUp:
                return Model.MoveSelection(up: true);

            case PaletteAction.MoveDown:
                return Model.MoveSelection(up: false);

            case PaletteAction.Page:
                return Model.MovePage(key.Key == KeyCode.PageUp);

            case PaletteAction.Backspace:
                Model.Backspace();
                return true;

            case PaletteAction.Type:
                Model.AppendTyped(key.Character);
                return true;

            case PaletteAction.None:
            default:
                return false; // not a palette key — let the host keep routing
        }
    }

    private int TitleColumnWidth()
    {
        int max = 0;
        foreach (var row in Model.Rows)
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
    /// Syncs <see cref="CommandPaletteModel.Viewport" /> to the list geometry
    /// first, so the selection is always in view.
    /// </summary>
    /// <remarks>Legacy path: highlights the widget-local selection, scrolled by the model viewport.</remarks>
    public void Paint(ScreenBuffer buffer, Rect rect) => PaintCore(buffer, rect, null);

    /// <summary>
    /// Paints with an external navigation state (#1158): when <paramref
    /// name="navState"/> is count-compatible (<c>Count == selectable count</c>)
    /// the highlight and scroll come from it, so one state object can drive
    /// two palettes; otherwise falls back to the model-local selection. The
    /// frame/query/filter axis stays in <see cref="CommandPaletteModel" />. Group
    /// headers never take the selection — the state counts selectable entries only.
    /// </summary>
    public void Paint(ScreenBuffer buffer, Rect rect, GenericNavState navState)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(navState);
        PaintCore(buffer, rect, navState);
    }

    private string BuildQueryText(out CellStyle queryStyle)
    {
        queryStyle = new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
        if (Model.IsInputFrame)
        {
            if (Model.Query.Length > 0)
            {
                return "> " + Model.Query;
            }

            if (!string.IsNullOrEmpty(Model.InputPlaceholder))
            {
                queryStyle = ChatPalette.Dim;
                return "> " + Model.InputPlaceholder;
            }

            return "> ";
        }

        if (Model.IsCompact && Model.CurrentBreadcrumb == "slash")
        {
            return "> /" + Model.Query;
        }

        if (!string.IsNullOrEmpty(Model.CurrentBreadcrumb))
        {
            return "> [" + Model.CurrentBreadcrumb + "] " + Model.Query;
        }

        return "> " + Model.Query;
    }

    private string BuildHints()
    {
        if (!ShowHints)
        {
            return string.Empty;
        }

        if (Model.IsInputFrame)
        {
            return "enter submit · esc back";
        }

        if (Model.IsCompact)
        {
            return Model.FrameDepth > 1
                ? "↑↓ move · Enter run · Esc back"
                : "↑↓ move · Enter run · Esc close";
        }

        return Model.FrameDepth > 1
            ? "↑↓ move · enter run · esc back · ⌫ back"
            : "↑↓ move · enter run · esc close";
    }

    private void PaintCore(ScreenBuffer buffer, Rect rect, GenericNavState? navState)
    {
        if (!Model.Visible || rect.Width < 8 || rect.Height < 4 || rect.X >= buffer.Cols || rect.Y >= buffer.Rows)
        {
            return;
        }

        PanelChrome.PaintBorderBox(buffer, rect);
        int innerW = rect.Width - 2;

        string queryText = BuildQueryText(out CellStyle queryStyle);
        buffer.SetText(rect.X + 1, rect.Y + 1, PanelChrome.FitOverlayText(queryText, innerW), queryStyle);

        int listTop = rect.Y + 2;
        int availableRows = rect.Height - 3 - 1; // query row + hint footer
        CommandPaletteWindow window = Model.ResolveWindow(availableRows, navState);
        int pickedVis = window.SelectedVisualRow;
        int firstVis = window.FirstVisibleRow;
        bool useExternal = window.UseExternal;

        bool compact = Model.IsCompact;
        int maxShortcutCells = 0;
        if (!compact)
        {
            foreach (var row in Model.Rows)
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
        int titleColumn = compact ? 0 : Math.Min(TitleColumnWidth(), contentW);
        int detailWidth = contentW - titleColumn - 2;

        var selectedStyle = PanelChrome.FocusRingStyle;
        var titleStyle = ChatPalette.ToolArgs;
        var detailStyle = ChatPalette.Dim;
        var headerStyle = new CellStyle(ChatPalette.Muted, attrs: StyleAttr.Bold);
        // Item priority (ordinary title → picked) lives in StylePriority.
        var itemCatalog = new StyleCatalog(titleStyle, Selected: selectedStyle);
        int painted = 0;
        var rows = Model.Rows;
        for (int i = firstVis; i < rows.Count && painted < availableRows; i++)
        {
            var (isHeader, text, detail, shortcut) = rows[i];
            int y = listTop + painted;
            if (isHeader)
            {
                int headerW = compact ? innerW : contentW;
                buffer.SetText(rect.X + 1, y, PanelChrome.FitOverlayText(text, headerW), headerStyle);
            }
            else
            {
                bool isPicked = i == pickedVis;
                if (compact && isPicked)
                {
                    buffer.SetText(rect.X + 1, y, "› ", selectedStyle);
                }

                string titleText = compact
                    ? PanelChrome.FitOverlayText(text, contentW)
                    : PanelChrome.FitOverlayText(text, titleColumn);
                bool titleCut = !string.Equals(titleText, text, StringComparison.Ordinal);
                buffer.SetText(contentX, y, titleText,
                    StylePriority.Resolve(itemCatalog, isPicked ? VisualState.Selected : VisualState.None, disabled: false));

                // Second plan: the item detail (short id, status, …) dimmed
                // after the title. Compact pickers keep the inline gap; modal
                // palettes align details in their own column. Both clip to the
                // content column so they never paint over the shortcut column.
                if (!string.IsNullOrEmpty(detail) && !titleCut)
                {
                    if (compact)
                    {
                        int titleCells = UnicodeWidth.Width(titleText);
                        if (contentW > titleCells)
                        {
                            string suffix = PanelChrome.FitOverlayText("  " + detail, contentW - titleCells);
                            buffer.SetText(contentX + titleCells, y, suffix, detailStyle);
                        }
                    }
                    else if (detailWidth > 0)
                    {
                        string suffix = PanelChrome.FitOverlayText(detail, detailWidth);
                        buffer.SetText(contentX + titleColumn + 2, y, suffix, detailStyle);
                    }
                }

                if (!compact && !string.IsNullOrEmpty(shortcut) && shortcutColumn > 0)
                {
                    int shortcutCells = UnicodeWidth.Width(shortcut);
                    if (shortcutCells > 0 && shortcutCells <= maxShortcutCells)
                    {
                        int shortcutX = (rect.X + 1 + innerW) - shortcutCells;
                        buffer.SetText(shortcutX, y, PanelChrome.FitOverlayText(shortcut, shortcutCells),
                            detailStyle);
                    }
                }
            }

            painted++;
        }

        if (availableRows > 0)
        {
            // Scrollbar overlay on the border column of the list rows only —
            // hidden (buffer untouched) when the content fits, so small
            // palettes paint byte-identical to before. The stateful path
            // reports the same visual triple without touching Viewport, so a
            // stateful paint leaves the legacy scroll alone.
            if (useExternal)
            {
                _ = Scrollbar.TryPaint(
                    buffer, new Rect(rect.Right - 1, listTop, 1, availableRows),
                    rows.Count, firstVis, availableRows);
            }
            else
            {
                _ = Scrollbar.TryPaint(buffer, new Rect(rect.Right - 1, listTop, 1, availableRows), Model.Viewport);
            }
        }

        int selectableCount = Model.SelectableCount;
        if (rows.Count == 0 && availableRows > 0)
        {
            // Empty filter result: say so instead of a dead blank box.
            const string empty = "(no matches)";
            buffer.SetText(rect.X + 1, listTop, PanelChrome.FitOverlayText(empty, innerW), ChatPalette.Dim);
        }
        else if (selectableCount > availableRows)
        {
            var more = $"… +{selectableCount - availableRows}";
            buffer.SetText(rect.X + 1, rect.Bottom - 2, PanelChrome.FitOverlayText(more, innerW), detailStyle);
        }

        string hints = BuildHints();
        int hintCells = UnicodeWidth.Width(hints);
        if (hintCells > 0 && innerW >= hintCells)
        {
            int hintX = (rect.X + 1 + innerW) - hintCells;
            buffer.SetText(hintX, rect.Bottom - 2, hints, ChatPalette.Dim);
        }
    }
}
