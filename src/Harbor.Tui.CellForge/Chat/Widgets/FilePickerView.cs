using Harbor.Tui.CellForge.Generic.Widgets;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Rendering;

using CSharpFunctionalExtensions;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// One file entry of the file picker: display path plus optional detail,
/// directory flag, and inline preview lines supplied by the host.
/// </summary>
public sealed record FilePickerItem(
    string Path,
    string Detail = "",
    bool IsDirectory = false,
    IReadOnlyList<string>? PreviewLines = null);

/// <summary>
/// Fuzzy file picker overlay (bubbles filepicker pattern): fuzzy-filtered
/// file list with a side preview of the selected entry. Needed by
/// @-mentions/pickers. The view is UI-only — the host supplies
/// <see cref="FilePickerItem" />s (including preview lines) and subscribes
/// via <see cref="OnCommit" />; file-system access stays out of the widget.
/// Paint draws a bordered box; the host decides overlay placement by passing
/// a <see cref="Rect" />. When the box is wide enough the right pane shows
/// the selected entry preview, otherwise the list takes the full width.
///
/// Selection + scroll live outside the widget (#1158, ratatui
/// <c>StatefulWidget</c> analog, same recipe as <c>GenericTable</c> #1371):
/// <see cref="State"/> survives frames and owns the result-list axis, while
/// this type owns content (files, query, filter) and geometry.
/// <see cref="Paint(ScreenBuffer, Rect, GenericNavState)"/> renders with any
/// count-compatible state, so two pickers can share one. The legacy
/// selection API + <see cref="Paint(ScreenBuffer, Rect)"/> path is unchanged.
/// </summary>
public sealed class FilePickerView : IStatefulGenericWidget<GenericNavState>
{
    private const int PageRows = 5;

    /// <summary>Max preview body lines kept per item (host may supply more; extras are clipped).</summary>
    public const int MaxPreviewLines = 32;

    private IReadOnlyList<FilePickerItem> _files = [];
    private List<FilePickerItem> _results = [];
    private string _query = string.Empty;
    private int _selected;
    private int _offset;

    /// <summary>Rows the last Paint actually showed — drives list scrolling on move.</summary>
    private int _lastRows = 8;
    private readonly GenericNavState _navState = new();

    /// <summary>
    /// External navigation state (selection + scroll), count-synced with
    /// <see cref="Results"/> on every <see cref="Refilter"/>/<see cref="Show"/>/<see cref="Hide"/>.
    /// Mutating it directly (e.g. <see cref="GenericNavState.SelectNext"/>) drives
    /// the <see cref="Paint(ScreenBuffer, Rect, GenericNavState)"/> overload.
    /// </summary>
    public GenericNavState State => _navState;

    /// <summary>Invoked with the chosen file on Enter; the picker hides itself first.</summary>
    public Action<FilePickerItem>? OnCommit { get; set; }

    /// <summary>Lazy preview fallback when the selected item carries no inline lines.</summary>
    public Func<FilePickerItem, IReadOnlyList<string>?>? PreviewProvider { get; set; }

    public bool Visible { get; private set; }

    public string Query => _query;

    /// <summary>Current filtered+ranked result set (all files when the query is empty).</summary>
    public IReadOnlyList<FilePickerItem> Results => _results;

    /// <summary>Index into <see cref="Results" />.</summary>
    public int SelectedIndex => _selected;

    /// <summary>
    ///     Currently selected entry, or <see cref="Maybe{T}.None" /> when the result set is
    ///     empty. An empty set is not a missing value, it is a state the picker is in
    ///     (#592).
    /// </summary>
    public Maybe<FilePickerItem> SelectedItem =>
        _results.Count == 0
            ? Maybe<FilePickerItem>.None
            : Maybe.From(_results[Math.Min(_selected, _results.Count - 1)]);

    /// <summary>Preview lines for the selected entry (provider fallback, clipped to <see cref="MaxPreviewLines" />).</summary>
    public IReadOnlyList<string> SelectedPreview => ResolvePreview(SelectedItem);

    public void Show(IReadOnlyList<FilePickerItem> files)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(files);
        _files = files;
        _query = string.Empty;
        _selected = 0;
        _offset = 0;
        Visible = true;
        Refilter();
    }

    public void Hide()
    {
        Visible = false;
        _results = [];
        _query = string.Empty;
        _selected = 0;
        _offset = 0;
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
                if (_results.Count > 0)
                {
                    var chosen = _results[Math.Min(_selected, _results.Count - 1)];
                    Hide();
                    OnCommit?.Invoke(chosen);
                }

                return true;

            case KeyCode.Up when _results.Count > 0:
                Move(-1);
                return true;

            case KeyCode.Down when _results.Count > 0:
                Move(1);
                return true;

            case KeyCode.PageUp when _results.Count > 0:
                Move(-PageRows);
                return true;

            case KeyCode.PageDown when _results.Count > 0:
                Move(PageRows);
                return true;

            case KeyCode.Home when _results.Count > 0:
                MoveTo(0);
                return true;

            case KeyCode.End when _results.Count > 0:
                MoveTo(_results.Count - 1);
                return true;

            case KeyCode.Backspace:
                if (_query.Length > 0)
                {
                    _query = _query[..^1];
                    Refilter();
                }

                return true;

            case KeyCode.Char when key.Modifiers.AcceptsTypedChar():
                _query += key.Character.ToString();
                Refilter();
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
    /// <remarks>Legacy path: highlights the widget-local selection, scrolled by the widget-local offset.</remarks>
    public void Paint(ScreenBuffer buffer, Rect rect) => PaintCore(buffer, rect, null);

    /// <summary>
    /// Paints with an external navigation state (#1158): when <paramref
    /// name="navState"/> is count-compatible (<c>Count == Results.Count</c>)
    /// the highlight and scroll come from it, so one state object can drive
    /// two pickers; otherwise falls back to the widget-local selection. The
    /// query/filter axis stays widget-local.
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
        string queryText = "> " + _query;
        buffer.SetText(rect.X + 1, rect.Y + 1, PanelChrome.FitOverlayText(queryText, innerW), queryStyle);

        int listTop = rect.Y + 2;
        int availableRows = rect.Height - 3 - 1; // query row + hint footer
        int selIdx;
        int visOff;
        if (navState is not null && _results.Count > 0 && navState.Count == _results.Count)
        {
            navState.Sync(Math.Max(1, availableRows));
            selIdx = navState.Selected;
            visOff = navState.Offset;
        }
        else
        {
            _lastRows = Math.Max(1, availableRows);
            EnsureVisible();
            selIdx = _results.Count > 0 ? Math.Min(_selected, _results.Count - 1) : -1;
            visOff = _offset;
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
        for (int i = 0; i < _results.Count && painted < availableRows; i++)
        {
            if (i < visOff)
            {
                continue;
            }

            var item = _results[i];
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

        if (_results.Count == 0 && availableRows > 0)
        {
            // Empty filter result: say so instead of a dead blank box.
            const string empty = "(no matches)";
            buffer.SetText(rect.X + 1, listTop, PanelChrome.FitOverlayText(empty, listW), ChatPalette.Dim);
        }
        else if (_results.Count - visOff > availableRows)
        {
            var more = $"… +{_results.Count - visOff - availableRows}";
            buffer.SetText(rect.X + 1, rect.Bottom - 2, PanelChrome.FitOverlayText(more, listW), detailStyle);
        }

        if (split)
        {
            Maybe<FilePickerItem> previewSel = selIdx >= 0 && selIdx < _results.Count
                ? Maybe<FilePickerItem>.From(_results[selIdx])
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
        _selected = Math.Clamp(_selected + delta, 0, _results.Count - 1);
        EnsureVisible();
    }

    private void MoveTo(int index)
    {
        _selected = Math.Clamp(index, 0, _results.Count - 1);
        EnsureVisible();
    }

    private void Refilter()
    {
        // Filter's result is a thread-local buffer reused by the next filter;
        // keep a stable copy for this picker's selection and preview state.
        _results = new List<FilePickerItem>(FuzzyMatcher.Filter(_query, _files, static f => f.Path + " " + f.Detail));
        _selected = 0;
        _offset = 0;
        _navState.SetContent(_results.Count);
        EnsureVisible();
    }

    private void EnsureVisible()
    {
        if (_results.Count == 0)
        {
            return;
        }

        if (_selected < 0)
        {
            _selected = 0;
        }
        else if (_selected >= _results.Count)
        {
            _selected = _results.Count - 1;
        }

        if (_selected < _offset)
        {
            _offset = _selected;
        }
        else if (_selected >= _offset + _lastRows)
        {
            _offset = _selected - _lastRows + 1;
        }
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

    private IReadOnlyList<string> ResolvePreview(Maybe<FilePickerItem> selected)
    {
        if (selected.HasNoValue)
        {
            return [];
        }

        FilePickerItem item = selected.Value;

        IReadOnlyList<string>? lines = item.PreviewLines ?? PreviewProvider?.Invoke(item);
        if (lines is null || lines.Count == 0)
        {
            return item.IsDirectory ? ["(directory)"] : [];
        }

        if (lines.Count <= MaxPreviewLines)
        {
            return lines;
        }

        var clipped = new List<string>(MaxPreviewLines);
        for (int i = 0; i < MaxPreviewLines; i++)
        {
            clipped.Add(lines[i] ?? string.Empty);
        }

        return clipped;
    }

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
