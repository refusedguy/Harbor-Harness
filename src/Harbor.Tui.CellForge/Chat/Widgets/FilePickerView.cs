using Harbor.Tui.CellForge.Generic.Widgets;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.App.Overlays;

using CSharpFunctionalExtensions;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Fuzzy file picker overlay (bubbles filepicker pattern): fuzzy-filtered
/// file list with a side preview of the selected entry. State, catalog
/// filtering, selection and preview resolution live in the renderer-neutral
/// <see cref="FilePickerController" /> / <see cref="FilePickerUiState" />
/// (ADR-088 S10); this widget decodes keys, owns paint and keeps the optional
/// external <see cref="GenericNavState" /> highlight/scroll cache.
/// </summary>
public sealed class FilePickerView : IStatefulGenericWidget<GenericNavState>
{
    /// <summary>Max preview body lines kept per item (host may supply more; extras are clipped).</summary>
    public const int MaxPreviewLines = FilePickerUiState.MaxPreviewLines;

    private readonly FilePickerController _controller;
    private int _lastRows = 8;
    private readonly GenericNavState _navState = new();

    public FilePickerView()
        : this(new FilePickerController(filter: FilterWithEngine))
    {
    }

    /// <summary>Adapter over an app-owned picker controller.</summary>
    public FilePickerView(FilePickerController controller)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
    }

    /// <summary>Exact engine fuzzy matcher kept as the CellForge adapter filter.</summary>
    public static IReadOnlyList<FilePickerItem> FilterWithEngine(
        string query,
        IReadOnlyList<FilePickerItem> files) =>
        FuzzyMatcher.Filter(query, files, static f => f.Path + " " + f.Detail);

    /// <summary>App-owned controller painted and forwarded by this widget.</summary>
    public FilePickerController Controller => _controller;

    /// <summary>
    /// External navigation state (selection + scroll), count-synced with
    /// <see cref="Results"/> on every refilter/show/hide.
    /// </summary>
    public GenericNavState State => _navState;

    public bool Visible => _controller.Visible;

    public string Query => _controller.Query;

    /// <summary>Current filtered+ranked result set (all files when the query is empty).</summary>
    public IReadOnlyList<FilePickerItem> Results => _controller.Results;

    /// <summary>Index into <see cref="Results" />.</summary>
    public int SelectedIndex => _controller.SelectedIndex;

    /// <summary>
    ///     Currently selected entry, or <see cref="Maybe{T}.None" /> when the result set is
    ///     empty. An empty set is not a missing value, it is a state the picker is in
    ///     (#592).
    /// </summary>
    public Maybe<FilePickerItem> SelectedItem => _controller.SelectedItem;

    /// <summary>Preview lines for the selected entry (provider fallback, clipped to <see cref="MaxPreviewLines" />).</summary>
    public IReadOnlyList<string> SelectedPreview => _controller.SelectedPreview;

    public void Show(IReadOnlyList<FilePickerItem> files)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(files);
        _controller.Show(files);
        SyncNavState();
    }

    public void Hide()
    {
        _controller.Hide();
        _navState.SetContent(0);
    }

    /// <summary>
    /// Handles a key while visible. Returns true when consumed — hosts must
    /// stop routing the event (notably Enter/Escape) to other handlers.
    /// </summary>
    public bool HandleKey(in KeyEvent key)
    {
        if (!Visible || key.EventType == KeyEventType.Release)
        {
            return false;
        }

        switch (key.Key)
        {
            case KeyCode.Escape:
                Hide();
                return true;

            case KeyCode.Enter:
                _ = _controller.CommitSelected();
                if (!Visible)
                {
                    _navState.SetContent(0);
                }

                return true;

            case KeyCode.Up when Results.Count > 0:
                Move(-1);
                return true;

            case KeyCode.Down when Results.Count > 0:
                Move(1);
                return true;

            case KeyCode.PageUp when Results.Count > 0:
                Move(-FilePickerUiState.PageRows);
                return true;

            case KeyCode.PageDown when Results.Count > 0:
                Move(FilePickerUiState.PageRows);
                return true;

            case KeyCode.Home when Results.Count > 0:
                MoveTo(0);
                return true;

            case KeyCode.End when Results.Count > 0:
                MoveTo(Results.Count - 1);
                return true;

            case KeyCode.Backspace:
                if (Query.Length > 0)
                {
                    _controller.Backspace();
                    SyncNavState();
                }

                return true;

            case KeyCode.Char when key.Modifiers.AcceptsTypedChar():
                _controller.Append(key.Character.ToString());
                SyncNavState();
                return true;

            default:
                return false; // not a picker key — let the host keep routing
        }
    }

    /// <summary>
    /// Paints the picker inside <paramref name="rect" /> (host-computed,
    /// typically a centered box): border, query prompt, file rows, preview
    /// pane when wide enough, and a hint footer. Pure over state — no layout
    /// side effects.
    /// </summary>
    /// <remarks>Legacy path: highlights the app-owned selection, scrolled by its owned offset.</remarks>
    public void Paint(ScreenBuffer buffer, Rect rect) => PaintCore(buffer, rect, null);

    /// <summary>
    /// Paints with an external navigation state (#1158): when <paramref
    /// name="navState"/> is count-compatible (<c>Count == Results.Count</c>)
    /// the highlight and scroll come from it, so one state object can drive
    /// two pickers; otherwise falls back to the app-owned selection.
    /// </summary>
    public void Paint(ScreenBuffer buffer, Rect rect, GenericNavState navState)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(navState);
        PaintCore(buffer, rect, navState);
    }

    private void PaintCore(ScreenBuffer buffer, Rect rect, GenericNavState? navState)
    {
        if (!Visible || rect.Width < 8 || rect.Height < 4 || rect.X >= buffer.Cols || rect.Y >= buffer.Rows)
        {
            return;
        }

        PanelChrome.PaintBorderBox(buffer, rect);
        int innerW = rect.Width - 2;

        var queryStyle = new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
        string queryText = "> " + Query;
        buffer.SetText(rect.X + 1, rect.Y + 1, PanelChrome.FitOverlayText(queryText, innerW), queryStyle);

        int listTop = rect.Y + 2;
        int availableRows = rect.Height - 3 - 1; // query row + hint footer
        int selIdx;
        int visOff;
        if (navState is not null && Results.Count > 0 && navState.Count == Results.Count)
        {
            navState.Sync(Math.Max(1, availableRows));
            selIdx = navState.Selected;
            visOff = navState.Offset;
        }
        else
        {
            _lastRows = Math.Max(1, availableRows);
            _controller.EnsureVisible(_lastRows);
            selIdx = Results.Count > 0 ? Math.Min(SelectedIndex, Results.Count - 1) : -1;
            visOff = Controller.State.ScrollOffset;
        }

        // Wide box → list | preview split; narrow box → list only.
        bool split = innerW >= 40 && availableRows >= 2;
        int listW = innerW;
        int previewX = -1;
        int previewW = 0;
        if (split)
        {
            listW = Math.Max(15, (innerW * 55) / 100);
            previewX = rect.X + 1 + listW + 1;
            previewW = innerW - listW - 1;
        }

        var selectedStyle = PanelChrome.FocusRingStyle;
        var titleStyle = ChatPalette.ToolArgs;
        var detailStyle = ChatPalette.Dim;
        // Item priority (ordinary title → picked) lives in StylePriority.
        var itemCatalog = new StyleCatalog(titleStyle, Selected: selectedStyle);

        int painted = 0;
        for (int i = 0; i < Results.Count && painted < availableRows; i++)
        {
            if (i < visOff)
            {
                continue;
            }

            var item = Results[i];
            int y = listTop + painted;
            bool isPicked = i == selIdx;
            string glyph = item.IsDirectory ? "▸ " : "· ";
            string text = glyph + item.Path;
            string titleText = PanelChrome.FitOverlayText(text, listW);
            int titleCells = UnicodeWidth.Width(titleText);
            bool titleCut = !string.Equals(titleText, text, StringComparison.Ordinal);
            buffer.SetText(rect.X + 1, y, titleText,
                StylePriority.Resolve(itemCatalog, isPicked ? VisualState.Selected : VisualState.None, disabled: false));

            if (!string.IsNullOrEmpty(item.Detail) && !titleCut && titleCells < listW)
            {
                string suffix = PanelChrome.FitOverlayText("  " + item.Detail, listW - titleCells);
                buffer.SetText(rect.X + 1 + titleCells, y, suffix, detailStyle);
            }

            painted++;
        }

        if (Results.Count == 0 && availableRows > 0)
        {
            // Empty filter result: say so instead of a dead blank box.
            const string empty = "(no matches)";
            buffer.SetText(rect.X + 1, listTop, PanelChrome.FitOverlayText(empty, listW), ChatPalette.Dim);
        }
        else if (Results.Count - visOff > availableRows)
        {
            var more = $"… +{Results.Count - visOff - availableRows}";
            buffer.SetText(rect.X + 1, rect.Bottom - 2, PanelChrome.FitOverlayText(more, listW), detailStyle);
        }

        if (split)
        {
            Maybe<FilePickerItem> previewSel = selIdx >= 0 && selIdx < Results.Count
                ? Maybe<FilePickerItem>.From(Results[selIdx])
                : Maybe<FilePickerItem>.None;
            PaintPreview(buffer, previewX, listTop, previewW, availableRows, previewSel);
        }

        const string hints = "↑↓ move · enter pick · esc close";
        int hintCells = UnicodeWidth.Width(hints);
        if (innerW >= hintCells)
        {
            int hintX = (rect.X + 1 + innerW) - hintCells;
            buffer.SetText(hintX, rect.Bottom - 2, hints, ChatPalette.Dim);
        }
    }

    private void Move(int delta)
    {
        _controller.Move(delta, _lastRows);
    }

    private void MoveTo(int index)
    {
        _controller.MoveTo(index, _lastRows);
    }

    private void SyncNavState()
    {
        _navState.SetContent(Results.Count);
        _controller.EnsureVisible(_lastRows);
    }

    private void PaintPreview(ScreenBuffer buffer, int x, int top, int width, int rows, Maybe<FilePickerItem> previewSel)
    {
        if (width < 8 || rows < 2)
        {
            return;
        }

        string header = previewSel.HasNoValue ? "(no preview)" : TruncateMiddle(previewSel.Value.Path, width);
        buffer.SetText(x, top, PanelChrome.FitOverlayText(header, width, ellipsis: false), ChatPalette.Dim);

        if (rows < 3)
        {
            return;
        }

        string rule = new string('─', Math.Min(width, 64));
        buffer.SetText(x, top + 1, rule.AsSpan(0, Math.Min(rule.Length, width)), new CellStyle(ChatPalette.Border));

        var lines = ResolvePreview(previewSel);
        if (lines.Count == 0)
        {
            const string empty = "(no preview)";
            if (rows > 2)
            {
                buffer.SetText(x, top + 2, PanelChrome.FitOverlayText(empty, width), ChatPalette.Dim);
            }

            return;
        }

        int bodyRows = rows - 2;
        for (int i = 0; i < lines.Count && i < bodyRows; i++)
        {
            string line = PanelChrome.FitOverlayText(lines[i] ?? string.Empty, width);
            if (line.Length > 0)
            {
                buffer.SetText(x, top + 2 + i, line, ChatPalette.ToolArgs);
            }
        }
    }

    private IReadOnlyList<string> ResolvePreview(Maybe<FilePickerItem> selected) =>
        _controller.ResolvePreview(selected);

    private static string TruncateMiddle(string path, int max)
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

        // #482: same clamping rationale as PanelRows.ShortenPath — the directory budget
        // can reach 0, driving the from-end slice length to -1, and
        // Index.FromEnd(-1) throws ArgumentOutOfRangeException.
        int budget = max - file.Length - 3;
        if (dir.Length > budget)
        {
            int keep = Math.Max(0, budget - 1);
            dir = keep == 0 ? "…" : "…" + dir[^keep..];
        }

        return dir + file;
    }
}
