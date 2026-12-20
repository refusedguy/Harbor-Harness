namespace Harbor.Tui.CellForge.Widgets;

/// <summary>One session row supplied to <see cref="SessionPickerOverlay"/>.</summary>
/// <param name="SessionId">Stable session identifier.</param>
/// <param name="Title">Human-readable title.</param>
/// <param name="ProjectDirectory">Project root / cwd used to group rows.</param>
/// <param name="Detail">Optional secondary text (model, id, age).</param>
/// <param name="IsActive">True for the session currently open.</param>
/// <param name="LastActivityAt">Ordering key within a project group.</param>
public sealed record SessionPickerEntry(
    string SessionId,
    string Title,
    string ProjectDirectory = "",
    string Detail = "",
    bool IsActive = false,
    DateTimeOffset LastActivityAt = default);

/// <summary>
/// Session picker overlay grouped by project directory. The host supplies the
/// rows and receives the chosen entry through <see cref="OnOpen"/>; the widget
/// owns navigation, grouping and paint only.
/// </summary>
public sealed class SessionPickerOverlay
{
    public const int MinWidth = 42;
    public const int MaxWidth = 84;
    public const int MinHeight = 8;
    public const int MaxHeight = 24;
    public const string Shortcut = "Ctrl+T";
    public const string SlashCommand = "/sessions";

    private const int PageRows = 8;
    private const int Padding = 1;

    private sealed record Row(string? Group, SessionPickerEntry? Entry);

    private readonly List<SessionPickerEntry> _entries = new();
    private List<Row> _rows = new();
    private int _selected;

    /// <summary>True while the picker is visible.</summary>
    public bool Visible { get; private set; }

    /// <summary>Invoked with the chosen entry; the picker hides first.</summary>
    public Action<SessionPickerEntry> OnOpen { get; set; } = static _ => { };

    /// <summary>Rows currently supplied (original order).</summary>
    public IReadOnlyList<SessionPickerEntry> Entries => _entries;

    /// <summary>Selected row index in the entry list (0-based, selectable entries only).</summary>
    public int SelectedIndex => _selected;

    /// <summary>Returns the selected entry in the grouped display order.</summary>
    public bool TryGetSelected(out SessionPickerEntry entry)
    {
        int index = 0;
        for (int i = 0; i < _rows.Count; i++)
        {
            if (_rows[i].Entry is not { } candidate)
            {
                continue;
            }

            if (index == _selected)
            {
                entry = candidate;
                return true;
            }

            index++;
        }

        entry = default!;
        return false;
    }

    /// <summary>Opens the picker with the supplied entries, grouped by project directory.</summary>
    public void Show(IReadOnlyList<SessionPickerEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        _entries.Clear();
        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i] is { } entry)
            {
                _entries.Add(entry);
            }
        }

        RebuildRows();
        _selected = 0;
        Visible = true;
    }

    /// <summary>Hides the picker and clears its rows.</summary>
    public void Hide()
    {
        Visible = false;
        _rows = new();
        _entries.Clear();
        _selected = 0;
    }

    private void RebuildRows()
    {
        _rows = new();
        if (_entries.Count == 0)
        {
            return;
        }

        var groups = new Dictionary<string, List<SessionPickerEntry>>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (SessionPickerEntry entry in _entries)
        {
            string project = string.IsNullOrWhiteSpace(entry.ProjectDirectory)
                ? "(no directory)"
                : entry.ProjectDirectory.Trim();
            if (!groups.TryGetValue(project, out var list))
            {
                list = new List<SessionPickerEntry>();
                groups.Add(project, list);
                order.Add(project);
            }

            list.Add(entry);
        }

        order.Sort(StringComparer.OrdinalIgnoreCase);
        foreach (string project in order)
        {
            _rows.Add(new Row(project, null));
            var list = groups[project];
            list.Sort(static (a, b) => b.LastActivityAt.CompareTo(a.LastActivityAt));
            foreach (SessionPickerEntry entry in list)
            {
                _rows.Add(new Row(null, entry));
            }
        }
    }

    /// <summary>Routes one key while visible.</summary>
    public bool HandleKey(in KeyEvent key)
    {
        if (!Visible || key.EventType == KeyEventType.Release)
        {
            return false;
        }

        if (key.Modifiers.IsCommandModifier())
        {
            return false;
        }

        switch (key.Key)
        {
            case KeyCode.Escape:
                Hide();
                return true;

            case KeyCode.Enter:
                if (TryGetSelected(out SessionPickerEntry entry))
                {
                    Hide();
                    OnOpen(entry);
                }

                return true;

            case KeyCode.Up:
                MoveSelection(-1);
                return true;

            case KeyCode.Down:
                MoveSelection(1);
                return true;

            case KeyCode.PageUp:
                MoveSelection(-PageRows);
                return true;

            case KeyCode.PageDown:
                MoveSelection(PageRows);
                return true;

            case KeyCode.Home:
                _selected = 0;
                return true;

            case KeyCode.End:
                _selected = Math.Max(0, _entries.Count - 1);
                return true;

            default:
                return false;
        }
    }

    private void MoveSelection(int delta)
    {
        if (_entries.Count == 0)
        {
            return;
        }

        _selected = Math.Clamp(_selected + delta, 0, _entries.Count - 1);
    }

    /// <summary>Centered box for the viewport; default when too small.</summary>
    public Rect ComputeBox(Rect viewport)
    {
        if (viewport.Width < MinWidth || viewport.Height < MinHeight)
        {
            return default;
        }

        int rowCount = Math.Max(1, _rows.Count);
        int width = Math.Min(MaxWidth, Math.Max(MinWidth, viewport.Width - 4));
        int height = Math.Min(MaxHeight, Math.Max(MinHeight, Math.Min(viewport.Height - 2, rowCount + 5)));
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

        int x = box.X + Padding + 1;
        int y = box.Y + Padding;
        int innerW = Math.Max(0, box.Width - (2 * (Padding + 1)));
        if (innerW <= 0)
        {
            return;
        }

        buffer.SetText(x, y, PanelChrome.FitOverlayText("SESSIONS", innerW), PanelChrome.TitleStyle);
        int listTop = y + 2;
        int bottom = box.Bottom - 2;

        if (_entries.Count == 0)
        {
            buffer.SetText(x, listTop, PanelChrome.FitOverlayText("(no sessions)", innerW), ChatPalette.Dim);
        }
        else
        {
            var headerStyle = new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
            var itemStyle = ChatPalette.ToolArgs;
            var selectedStyle = PanelChrome.FocusRingStyle;
            var activeStyle = new CellStyle(ChatPalette.Success, attrs: StyleAttr.Bold);
            var detailStyle = ChatPalette.Dim;

            int selectedEntryIndex = -1;
            int selectedRow = -1;
            for (int r = 0; r < _rows.Count; r++)
            {
                if (_rows[r].Entry is not null)
                {
                    selectedEntryIndex++;
                    if (selectedEntryIndex == _selected)
                    {
                        selectedRow = r;
                    }
                }
            }

            int available = Math.Max(1, bottom - listTop + 1);
            int first = 0;
            if (selectedRow >= available)
            {
                first = selectedRow - available + 1;
            }

            int painted = 0;
            for (int r = first; r < _rows.Count && painted < available; r++, painted++)
            {
                int drawY = listTop + painted;
                Row row = _rows[r];
                if (row.Group is { } group)
                {
                    string header = PanelChrome.FitOverlayText("● " + group, innerW);
                    buffer.SetText(x, drawY, header, headerStyle);
                    continue;
                }

                SessionPickerEntry entry = row.Entry!;
                bool chosen = r == selectedRow;
                string marker = chosen ? "› " : (entry.IsActive ? "● " : "  ");
                string title = PanelChrome.FitOverlayText(marker + entry.Title, innerW);
                CellStyle style = chosen ? selectedStyle : entry.IsActive ? activeStyle : itemStyle;
                buffer.SetText(x, drawY, title, style);

                int titleCells = UnicodeWidth.Width(title);
                bool cut = titleCells >= innerW || !string.Equals(title, marker + entry.Title, StringComparison.Ordinal);
                if (!cut && !string.IsNullOrEmpty(entry.Detail) && titleCells + 2 < innerW)
                {
                    string detail = PanelChrome.FitOverlayText("  " + entry.Detail, innerW - titleCells);
                    buffer.SetText(x + titleCells, drawY, detail, detailStyle);
                }
            }
        }

        string hints = "↑↓ move · enter open · esc close";
        buffer.SetText(x, box.Bottom - 2, PanelChrome.FitOverlayText(hints, innerW), ChatPalette.Dim);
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
