using Harbor.Ui.Framework.Overlays;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
///     Large sessions picker: search in the header, project scope toggle,
///     Pinned/Today/Earlier groups, status gutter, relative time, preview on
///     demand, inline rename and two-step in-row delete. The host supplies rows
///     and receives mutations through callbacks; <see cref="SessionPickerListState" />
///     owns navigation, filtering, grouping and rename/delete/preview state while
///     the overlay routes input, owns row hits and paints from that state.
/// </summary>
public sealed class SessionPickerOverlay
{
    public const int MinWidth = 42;
    public const int MaxWidth = 98;
    public const int MinHeight = 8;
    public const int MaxHeight = 24;
    public const string Shortcut = "Ctrl+T";
    public const string SlashCommand = "/sessions";

    private const int PageRows = 8;
    private const int Padding = 1;

    private readonly record struct RowHit(Rect Rect, string SessionId);

    private readonly SessionPickerListState _state;
    private readonly List<RowHit> _rowHits = new();
    private Rect _currentScopeHit;
    private Rect _allScopeHit;

    /// <summary>Creates the sessions picker overlay.</summary>
    public SessionPickerOverlay()
    {
        _state = new SessionPickerListState(() => Visible, entry => OnPreviewRequested(entry));
    }

    internal SessionPickerListState State => _state;

    /// <summary>True while the picker is visible.</summary>
    public bool Visible { get; private set; }

    /// <summary>Whether the footer keyboard hints are painted.</summary>
    public bool ShowHints { get; set; } = true;

    /// <summary>Invoked with the chosen entry; the picker hides first.</summary>
    public Action<SessionPickerEntry> OnOpen { get; set; } = static _ => { };

    /// <summary>Invoked when inline rename commits a non-empty title.</summary>
    public Action<SessionPickerEntry, string> OnRename { get; set; } = static (_, _) => { };

    /// <summary>Invoked when the two-step delete confirm commits.</summary>
    public Action<SessionPickerEntry> OnDelete { get; set; } = static _ => { };

    /// <summary>Invoked on Ctrl+N.</summary>
    public Action OnNew { get; set; } = static () => { };

    /// <summary>Invoked on Enter/retry while the error state is shown.</summary>
    public Action OnRetry { get; set; } = static () => { };

    /// <summary>Invoked when a row is pinned or unpinned.</summary>
    public Action<SessionPickerEntry> OnPin { get; set; } = static _ => { };

    /// <summary>Invoked the first time preview needs data for an entry.</summary>
    public Action<SessionPickerEntry> OnPreviewRequested { get; set; } = static _ => { };

    /// <summary>Opens the picker with the supplied entries.</summary>
    public void Show(IReadOnlyList<SessionPickerEntry> entries)
    {
        _state.Show(entries);
        Visible = true;
    }

    /// <summary>Opens the picker in the Loading state.</summary>
    public void ShowLoading()
    {
        _state.ShowLoading();
        Visible = true;
    }

    /// <summary>Opens the picker in the Error state with retry hint.</summary>
    public void ShowError(string error)
    {
        _state.ShowError(error);
        Visible = true;
    }

    /// <summary>Hides the picker and clears transient rows.</summary>
    public void Hide()
    {
        Visible = false;
        _state.Hide();
    }

    /// <summary>Routes one key while visible.</summary>
    public bool HandleKey(in KeyEvent key)
    {
        if (!Visible || key.EventType == KeyEventType.Release)
        {
            return false;
        }

        if (_state.IsRenaming)
        {
            return HandleRenameKey(in key);
        }

        if (_state.IsError)
        {
            switch (key.Key)
            {
                case KeyCode.Escape:
                    Hide();
                    return true;
                case KeyCode.Enter when key.EventType == KeyEventType.Press:
                    _state.ClearNotice();
                    OnRetry();
                    return true;
                default:
                    return true;
            }
        }

        if (key.Key == KeyCode.Char && (key.Modifiers & KeyModifiers.Ctrl) != 0)
        {
            char command = char.ToLowerInvariant((char)key.Character.Value);
            switch (command)
            {
                case 'r':
                    _state.TryBeginRename();
                    return true;
                case 'n':
                    if (_state.TryNew())
                    {
                        OnNew();
                    }

                    return true;
                case 'a':
                    _state.ToggleScope();
                    return true;
                case 'p':
                    if (_state.TryTogglePin(out SessionPickerEntry pinned))
                    {
                        OnPin(pinned);
                    }

                    return true;
                default:
                    return true;
            }
        }

        if (key.Modifiers.IsCommandModifier())
        {
            return false;
        }

        switch (key.Key)
        {
            case KeyCode.Escape:
                if (_state.ClearDeleteArmed())
                {
                    return true;
                }

                Hide();
                return true;

            case KeyCode.Enter:
                if (_state.TryGetSelected(out SessionPickerEntry entry))
                {
                    Hide();
                    OnOpen(entry);
                }

                return true;

            case KeyCode.Up:
                _state.MoveSelection(-1);
                return true;

            case KeyCode.Down:
                _state.MoveSelection(1);
                return true;

            case KeyCode.PageUp:
                _state.MoveSelection(-PageRows);
                return true;

            case KeyCode.PageDown:
                _state.MoveSelection(PageRows);
                return true;

            case KeyCode.Home:
                _state.MoveSelectionTo(0);
                return true;

            case KeyCode.End:
                _state.MoveSelectionTo(_state.VisibleEntries.Count - 1);
                return true;

            case KeyCode.Delete:
                if (_state.TryDeleteSelected() is { } deleted)
                {
                    OnDelete(deleted);
                }

                return true;

            case KeyCode.Backspace:
                _state.RemoveLastQueryChar();
                return true;

            case KeyCode.Char when key.Modifiers.AcceptsTypedChar() && key.Character.Value == ' ':
                _state.TogglePreview();
                return true;

            case KeyCode.Char when key.Modifiers.AcceptsTypedChar():
                _state.AppendQueryChar(key.Character);
                return true;

            default:
                return false;
        }
    }

    /// <summary>Left-click at screen cell (column, row).</summary>
    public bool TryHandleMouse(int column, int row)
    {
        if (!Visible || _state.IsLoading || _state.IsError)
        {
            return false;
        }

        if (_currentScopeHit.Width > 0 && _currentScopeHit.Contains(column, row))
        {
            if (_state.Scope != SessionListScope.Cwd)
            {
                _state.ToggleScope();
            }

            return true;
        }

        if (_allScopeHit.Width > 0 && _allScopeHit.Contains(column, row))
        {
            if (_state.Scope != SessionListScope.AllProjects)
            {
                _state.ToggleScope();
            }

            return true;
        }

        for (int i = 0; i < _rowHits.Count; i++)
        {
            RowHit hit = _rowHits[i];
            if (!hit.Rect.Contains(column, row))
            {
                continue;
            }

            int index = -1;
            for (int j = 0; j < _state.VisibleEntries.Count; j++)
            {
                if (string.Equals(_state.VisibleEntries[j].SessionId, hit.SessionId, StringComparison.Ordinal))
                {
                    index = j;
                    break;
                }
            }

            if (index >= 0)
            {
                _state.MoveSelectionTo(index);
            }

            return true;
        }

        return false;
    }

    private bool HandleRenameKey(in KeyEvent key)
    {
        switch (key.Key)
        {
            case KeyCode.Escape:
                _state.CancelRename();
                return true;

            case KeyCode.Enter:
                if (_state.TryCommitRename(out SessionPickerEntry updated, out string title))
                {
                    OnRename(updated, title);
                }

                return true;

            case KeyCode.Backspace:
                _state.RemoveRenameChar();
                return true;

            case KeyCode.Char when key.Modifiers.AcceptsTypedChar():
                _state.AppendRenameChar(key.Character);
                return true;

            default:
                return true;
        }
    }

    /// <summary>Centered box for the viewport; promoted to a full page below 100 columns.</summary>
    public Rect ComputeBox(Rect viewport)
    {
        if (viewport.Width < MinWidth || viewport.Height < MinHeight)
        {
            return default;
        }

        if (viewport.Width < 100)
        {
            return viewport;
        }

        int width = Math.Min(MaxWidth, Math.Max(MinWidth, viewport.Width - 4));
        int rowCount = Math.Max(_state.PreviewVisible ? 21 : 1, _state.RowCount + 7);
        int height = Math.Min(MaxHeight, Math.Max(MinHeight, Math.Min(viewport.Height - 2, rowCount)));
        int x = viewport.X + Math.Max(0, (viewport.Width - width) / 2);
        int y = viewport.Y + Math.Max(0, (viewport.Height - height) / 2);
        return new Rect(x, y, width, height);
    }

    /// <summary>Paints the picker centered in <paramref name="viewport"/>.</summary>
    public void Paint(ScreenBuffer buffer, Rect viewport)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (!Visible)
        {
            return;
        }

        Rect box = ComputeBox(viewport);
        if (box.Width <= 0 || box.Height <= 0 || box.X >= buffer.Cols || box.Y >= buffer.Rows)
        {
            return;
        }

        OverlayBackdrop.DimOutside(buffer, viewport, box);
        PanelChrome.PaintBorderBox(buffer, box);
        _rowHits.Clear();
        _currentScopeHit = default;
        _allScopeHit = default;

        int x = box.X + Padding + 1;
        int y = box.Y + Padding;
        int innerW = Math.Max(0, box.Width - (2 * (Padding + 1)));
        if (innerW <= 0)
        {
            return;
        }

        PaintHeader(buffer, x, y, innerW);
        buffer.SetText(x, y + 1, new string('─', innerW), PanelChrome.BorderStyle);

        int listTop = y + 2;
        int footerRuleY = box.Bottom - 3;
        int hintsY = box.Bottom - 2;
        int available = Math.Max(1, footerRuleY - listTop);

        if (_state.IsLoading)
        {
            PaintState(buffer, x, listTop, innerW, "Loading sessions…", ChatPalette.Dim);
        }
        else if (_state.IsError)
        {
            PaintState(buffer, x, listTop, innerW, "Could not load sessions: " + _state.Error, new CellStyle(ChatPalette.Error));
            PaintDetail(buffer, x, listTop + 1, innerW, "Press Enter to retry · Esc to close", ChatPalette.Dim);
        }
        else if (_state.IsSearching)
        {
            PaintState(buffer, x, listTop, innerW, "Searching sessions…", ChatPalette.Dim);
        }
        else if (_state.Entries.Count == 0)
        {
            PaintState(buffer, x, listTop, innerW, "No sessions available", ChatPalette.Dim);
            PaintDetail(buffer, x, listTop + 1, innerW, "Press Ctrl+N to start a new session", ChatPalette.Dim);
        }
        else if (_state.VisibleEntries.Count == 0)
        {
            PaintState(buffer, x, listTop, innerW, _state.EmptyStateMessage, ChatPalette.Dim);
        }
        else
        {
            bool sidePreview = _state.PreviewVisible && innerW >= 56;
            if (_state.PreviewVisible && !sidePreview)
            {
                PaintPreview(buffer, x, listTop, innerW, available);
            }
            else
            {
                int listW = innerW;
                if (sidePreview)
                {
                    int previewW = Math.Min(38, Math.Max(24, innerW / 3));
                    listW = innerW - previewW - 2;
                    int separatorX = x + listW + 1;
                    for (int row = listTop; row < footerRuleY; row++)
                    {
                        buffer.SetText(separatorX, row, "│", PanelChrome.BorderStyle);
                    }

                    PaintList(buffer, x, listTop, listW, available);
                    PaintPreview(buffer, separatorX + 2, listTop, previewW, available);
                }
                else
                {
                    PaintList(buffer, x, listTop, listW, available);
                }
            }
        }

        PaintFooter(buffer, x, footerRuleY, hintsY, innerW, available);
    }

    private void PaintHeader(ScreenBuffer buffer, int x, int y, int innerW)
    {
        string current = _state.Scope == SessionListScope.Cwd ? "● Current project" : "○ Current project";
        string all = _state.Scope == SessionListScope.AllProjects ? "● All projects" : "○ All projects";
        int currentW = UnicodeWidth.Width(current);
        int allW = UnicodeWidth.Width(all);
        int scopeW = currentW + 2 + allW;
        bool showScope = innerW >= 34;
        int leftW = showScope ? Math.Max(1, innerW - scopeW - 2) : innerW;

        var titleStyle = PanelChrome.TitleStyle;
        var dim = ChatPalette.Dim;
        var accent = new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
        int cursorX = x;
        buffer.SetText(cursorX, y, PanelChrome.FitOverlayText("SESSIONS", Math.Max(0, leftW)), titleStyle);
        cursorX += UnicodeWidth.Width("SESSIONS");
        if (cursorX + 3 > x + leftW)
        {
            return;
        }

        buffer.SetText(cursorX, y, "  ❯ ", accent);
        cursorX += 4;
        int queryW = Math.Max(0, (x + leftW) - cursorX);
        if (queryW > 0)
        {
            string queryText = _state.Query.Length > 0 ? _state.Query : "Search sessions";
            string fitted = PanelChrome.FitOverlayText(queryText, queryW);
            buffer.SetText(cursorX, y, fitted, _state.Query.Length > 0 ? new CellStyle(ChatPalette.Text) : dim);
            int used = UnicodeWidth.Width(fitted);
            if (used < queryW)
            {
                buffer.SetText(cursorX + used, y, "▏", accent);
            }
        }

        if (!showScope)
        {
            return;
        }

        int scopeX = x + innerW - scopeW;
        buffer.SetText(scopeX, y, current, _state.Scope == SessionListScope.Cwd ? PanelChrome.FocusRingStyle : dim);
        int allX = scopeX + currentW + 2;
        buffer.SetText(allX, y, all, _state.Scope == SessionListScope.AllProjects ? PanelChrome.FocusRingStyle : dim);
        _currentScopeHit = new Rect(scopeX, y, currentW, 1);
        _allScopeHit = new Rect(allX, y, allW, 1);
    }

    private void PaintList(ScreenBuffer buffer, int x, int listTop, int listW, int available)
    {
        var headerStyle = new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
        int selectedRow = _state.SelectedRow;
        int first = _state.UpdateScrollWindow(available);

        DateTimeOffset now = _state.Clock();
        IReadOnlyList<SessionPickerRow> rows = _state.Rows;
        for (int r = first, painted = 0; r < rows.Count && painted < available; r++, painted++)
        {
            int drawY = listTop + painted;
            SessionPickerRow row = rows[r];
            if (row.Group is { } group)
            {
                string suffix = $"  {row.GroupCount}";
                string header = PanelChrome.FitOverlayText(" " + group + suffix, listW);
                buffer.SetText(x, drawY, header, headerStyle);
                continue;
            }

            SessionPickerEntry entry = row.Entry!;
            bool chosen = r == selectedRow;
            PaintRow(buffer, x, drawY, listW, entry, chosen, now);
            _rowHits.Add(new RowHit(new Rect(x, drawY, listW, 1), entry.SessionId));
        }
    }

    private void PaintRow(
        ScreenBuffer buffer,
        int x,
        int y,
        int width,
        SessionPickerEntry entry,
        bool chosen,
        DateTimeOffset now)
    {
        bool armed = _state.IsDeleteArmed(entry.SessionId);
        bool renaming = chosen && _state.IsRenaming;
        string prefix = (chosen ? "▌" : " ")
            + SessionRowProjection.StatusGlyphChar(entry.Status)
            + (entry.IsActive ? "●" : " ")
            + (entry.IsPinned ? "*" : " ")
            + (entry.IsDirty ? "~" : " ")
            + " ";

        string title;
        if (renaming)
        {
            title = _state.RenameDraft.Value + "▏";
        }
        else if (armed)
        {
            title = "Press Del again to delete \"" + entry.Title + "\"";
        }
        else
        {
            title = entry.Title;
        }

        string meta = renaming
            ? "Enter save · Esc cancel"
            : armed
                ? "Del again"
                : SessionPickerFormat.RowMeta(entry, now);

        int metaWidth = 0;
        if (meta.Length > 0 && width >= 24)
        {
            metaWidth = Math.Min(UnicodeWidth.Width(meta), Math.Max(8, width / 2));
        }

        int textW = Math.Max(1, width - (metaWidth > 0 ? metaWidth + 2 : 0));
        CellStyle style = armed
            ? new CellStyle(ChatPalette.Error, attrs: StyleAttr.Bold)
            : chosen
                ? PanelChrome.FocusRingStyle
                : entry.IsActive
                    ? new CellStyle(ChatPalette.Success, attrs: StyleAttr.Bold)
                    : ChatPalette.ToolArgs;
        buffer.SetText(x, y, PanelChrome.FitOverlayText(prefix + title, textW), style);

        if (metaWidth > 0)
        {
            int metaX = x + width - metaWidth;
            CellStyle metaStyle = armed ? new CellStyle(ChatPalette.Error) : ChatPalette.Dim;
            buffer.SetText(metaX, y, PanelChrome.FitOverlayText(meta, metaWidth), metaStyle);
        }
    }

    private void PaintPreview(ScreenBuffer buffer, int x, int top, int width, int height)
    {
        if (!_state.TryGetSelected(out SessionPickerEntry entry) || width <= 0 || height <= 0)
        {
            return;
        }

        int row = top;
        int bottom = top + height;
        DateTimeOffset now = _state.Clock();

        void Line(string text, CellStyle style)
        {
            if (row >= bottom)
            {
                return;
            }

            buffer.SetText(x, row++, PanelChrome.FitOverlayText(text, width), style);
        }

        Line(entry.Title, PanelChrome.TitleStyle);
        Line(new string('─', width), PanelChrome.BorderStyle);
        Line("updated   " + SessionRowProjection.FormatAge(entry.LastActivityAt, now), ChatPalette.Dim);
        if (!string.IsNullOrWhiteSpace(entry.Model))
        {
            Line("model     " + entry.Model.Trim(), ChatPalette.ToolArgs);
        }

        if (!string.IsNullOrWhiteSpace(entry.Agent))
        {
            Line("agent     " + entry.Agent.Trim(), ChatPalette.ToolArgs);
        }

        if (!string.IsNullOrWhiteSpace(entry.Branch) || entry.IsDirty)
        {
            string branch = string.IsNullOrWhiteSpace(entry.Branch) ? "(detached)" : entry.Branch.Trim();
            Line("branch    " + branch + (entry.IsDirty ? " (dirty)" : string.Empty), ChatPalette.ToolArgs);
        }

        if (!string.IsNullOrWhiteSpace(entry.ProjectDirectory))
        {
            Line("directory " + entry.ProjectDirectory.Trim(), ChatPalette.Dim);
        }

        Line($"messages  {entry.MessageCount} · {entry.Tokens} tokens", ChatPalette.Dim);
        Line("status    " + SessionPickerFormat.PreviewStatus(entry), entry.Status == SessionPickerStatus.Permission ? new CellStyle(ChatPalette.Warning) : ChatPalette.Dim);
        Line(string.Empty, ChatPalette.Dim);
        Line("recent prompt", ChatPalette.Dim);
        string prompt = string.IsNullOrWhiteSpace(entry.RecentPrompt) ? "(no messages yet)" : entry.RecentPrompt.Trim();
        string[] wrapped = PanelChrome.WrapOverlayText(prompt, Math.Max(1, width - 1));
        int promptLines = Math.Min(wrapped.Length, 4);
        for (int i = 0; i < promptLines; i++)
        {
            Line("  " + wrapped[i], new CellStyle(ChatPalette.Text));
        }

        Line(string.Empty, ChatPalette.Dim);
        Line("actions", ChatPalette.Dim);
        Line("  Ctrl+R rename", ChatPalette.Dim);
        Line("  Del delete · press twice", ChatPalette.Dim);
        Line("  Ctrl+N new session", ChatPalette.Dim);
        Line("  Ctrl+A scope", ChatPalette.Dim);
        Line("  Ctrl+P pin", ChatPalette.Dim);
    }

    private void PaintState(ScreenBuffer buffer, int x, int y, int width, string text, CellStyle style) =>
        buffer.SetText(x, y, PanelChrome.FitOverlayText(text, width), style);

    private void PaintDetail(ScreenBuffer buffer, int x, int y, int width, string text, CellStyle style) =>
        buffer.SetText(x, y, PanelChrome.FitOverlayText(text, width), style);

    private void PaintFooter(ScreenBuffer buffer, int x, int footerRuleY, int hintsY, int innerW, int available)
    {
        if (_state.Notice.Length > 0)
        {
            buffer.SetText(
                x,
                footerRuleY,
                PanelChrome.FitOverlayText("! " + _state.Notice, innerW),
                new CellStyle(ChatPalette.Warning, attrs: StyleAttr.Bold));
        }
        else
        {
            string right = _state.FooterStatusText(available);
            if (right.Length > 0 && UnicodeWidth.Width(right) + 2 < innerW)
            {
                int rightW = UnicodeWidth.Width(right);
                buffer.SetText(x + innerW - rightW, footerRuleY, right, ChatPalette.Dim);
                buffer.SetText(x, footerRuleY, new string('─', Math.Max(0, innerW - rightW - 1)), PanelChrome.BorderStyle);
            }
            else
            {
                buffer.SetText(x, footerRuleY, new string('─', innerW), PanelChrome.BorderStyle);
            }
        }

        if (!ShowHints)
        {
            return;
        }

        const string previewHint = "Space preview";
        int previewHintW = UnicodeWidth.Width(previewHint);
        string hints;
        bool showPreviewHint = false;
        if (_state.IsError)
        {
            hints = "Enter retry · Esc close";
        }
        else if (_state.IsLoading)
        {
            hints = "Loading sessions… · Esc close";
        }
        else
        {
            const string longHints = "↑↓ PgUp · Enter open · Ctrl+R rename · Del ×2 delete · Ctrl+N new · Esc close";
            const string shortHints = "↑↓ Enter · Ctrl+R rename · Del×2 · Ctrl+N · Esc close";
            int longW = UnicodeWidth.Width(longHints);
            int shortW = UnicodeWidth.Width(shortHints);
            if (longW + 1 + previewHintW <= innerW)
            {
                hints = longHints;
                showPreviewHint = true;
            }
            else if (shortW + 1 + previewHintW <= innerW)
            {
                hints = shortHints;
                showPreviewHint = true;
            }
            else
            {
                hints = longW <= innerW ? longHints : shortHints;
            }
        }

        if (showPreviewHint)
        {
            int hintsW = Math.Max(1, innerW - previewHintW - 1);
            buffer.SetText(x, hintsY, PanelChrome.FitOverlayText(hints, hintsW), ChatPalette.Dim);
            buffer.SetText(x + innerW - previewHintW, hintsY, previewHint, ChatPalette.Dim);
        }
        else
        {
            buffer.SetText(x, hintsY, PanelChrome.FitOverlayText(hints, innerW), ChatPalette.Dim);
        }
    }
}

/// <summary>Seats <see cref="SessionPickerOverlay"/> on the overlay stack as a modal.</summary>
public sealed class SessionPickerOverlayLayer : OverlayLayerBase<SessionPickerOverlay>
{
    /// <summary>Stable layer id.</summary>
    public const string LayerId = "sessions";

    /// <summary>Wraps a session picker.</summary>
    public SessionPickerOverlayLayer(SessionPickerOverlay overlay)
        : base(overlay, LayerId, opaque: true, hitTransparent: false, isModal: true)
    {
    }

    /// <inheritdoc />
    public override bool OnKey(in KeyEvent key) => Overlay.HandleKey(key);

    /// <inheritdoc />
    protected override Rect ComputeBoundsCore(Rect viewport) => Overlay.ComputeBox(viewport);

    /// <inheritdoc />
    protected override bool IsShownCore => Overlay.Visible;

    /// <inheritdoc />
    protected override void PaintCore(ScreenBuffer buffer, Rect box) => Overlay.Paint(buffer, Viewport);
}
