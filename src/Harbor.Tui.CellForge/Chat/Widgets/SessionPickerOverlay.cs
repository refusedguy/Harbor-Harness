using System.Globalization;
using Harbor.Ui.Framework.Projection;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>One session row supplied to <see cref="SessionPickerOverlay"/>.</summary>
/// <param name="SessionId">Stable session identifier.</param>
/// <param name="Title">Human-readable title.</param>
/// <param name="ProjectDirectory">Project root / cwd used to group rows.</param>
/// <param name="Detail">Optional secondary text (id, branch, short detail).</param>
/// <param name="IsActive">True for the session currently open.</param>
/// <param name="LastActivityAt">Ordering key within a project group.</param>
/// <param name="MessageCount">Stored message count shown in the row metadata.</param>
/// <param name="Model">Provider/model label shown first in the row metadata.</param>
public sealed record SessionPickerEntry(
    string SessionId,
    string Title,
    string ProjectDirectory = "",
    string Detail = "",
    bool IsActive = false,
    DateTimeOffset LastActivityAt = default,
    int MessageCount = 0,
    string Model = "");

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
    private const string FooterHints = "↑↓ PgUp PgDn · Enter open · Esc close";

    private sealed record Row(string? Group, SessionPickerEntry? Entry, int GroupCount = 0);

    private readonly List<SessionPickerEntry> _entries = new();
    private List<Row> _rows = new();
    private int _selected;
    private int _scrollRow;
    private int _groupCount;

    /// <summary>True while the picker is visible.</summary>
    public bool Visible { get; private set; }

    /// <summary>Clock used for relative age labels in the painted rows.</summary>
    public Func<DateTimeOffset> Clock { get; set; } = static () => DateTimeOffset.UtcNow;

    /// <summary>Invoked with the chosen entry; the picker hides first.</summary>
    public Action<SessionPickerEntry> OnOpen { get; set; } = static _ => { };

    /// <summary>Rows currently supplied (original order).</summary>
    public IReadOnlyList<SessionPickerEntry> Entries => _entries;

    /// <summary>Selected row index in the entry list (0-based, selectable entries only).</summary>
    public int SelectedIndex => _selected;

    /// <summary>Project groups in paint order.</summary>
    public IReadOnlyList<string> Groups => _rows
        .Where(static row => row.Group is not null)
        .Select(static row => row.Group!)
        .ToArray();

    /// <summary>Formats a last-activity timestamp as a compact relative age.</summary>
    public static string FormatAge(DateTimeOffset lastActivityAt, DateTimeOffset now)
    {
        TimeSpan delta = now - lastActivityAt;
        if (delta < TimeSpan.Zero)
        {
            delta = TimeSpan.Zero;
        }

        if (delta.TotalMinutes < 1)
        {
            return "just now";
        }

        if (delta.TotalHours < 1)
        {
            return $"{(int)delta.TotalMinutes}m ago";
        }

        if (delta.TotalDays < 1)
        {
            return $"{(int)delta.TotalHours}h ago";
        }

        if (delta.TotalDays < 30)
        {
            return $"{(int)delta.TotalDays}d ago";
        }

        return lastActivityAt.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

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
        _scrollRow = 0;
        Visible = true;
    }

    /// <summary>Hides the picker and clears its rows.</summary>
    public void Hide()
    {
        Visible = false;
        _rows = new();
        _entries.Clear();
        _selected = 0;
        _scrollRow = 0;
        _groupCount = 0;
    }

    private void RebuildRows()
    {
        _rows = new();
        _groupCount = 0;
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

        order.Sort((left, right) =>
        {
            bool leftActive = groups[left].Exists(static entry => entry.IsActive);
            bool rightActive = groups[right].Exists(static entry => entry.IsActive);
            int activeOrder = rightActive.CompareTo(leftActive);
            if (activeOrder != 0)
            {
                return activeOrder;
            }

            DateTimeOffset leftLatest = Latest(groups[left]);
            DateTimeOffset rightLatest = Latest(groups[right]);
            int recentOrder = rightLatest.CompareTo(leftLatest);
            return recentOrder != 0 ? recentOrder : string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
        });

        foreach (string project in order)
        {
            _groupCount++;
            var list = groups[project];
            list.Sort(static (a, b) => b.LastActivityAt.CompareTo(a.LastActivityAt));
            _rows.Add(new Row(project, null, list.Count));
            foreach (SessionPickerEntry entry in list)
            {
                _rows.Add(new Row(null, entry));
            }
        }

        static DateTimeOffset Latest(List<SessionPickerEntry> entries)
        {
            DateTimeOffset latest = default;
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].LastActivityAt > latest)
                {
                    latest = entries[i].LastActivityAt;
                }
            }

            return latest;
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

        int titleY = y;
        string titleSummary = _entries.Count == 0
            ? "0 sessions"
            : $"{_entries.Count} {(_entries.Count == 1 ? "session" : "sessions")} · {_groupCount} {(_groupCount == 1 ? "project" : "projects")}";
        buffer.SetText(x, titleY, PanelChrome.FitOverlayText("SESSIONS", innerW), PanelChrome.TitleStyle);
        int summaryWidth = UnicodeWidth.Width(titleSummary);
        int titleCells = UnicodeWidth.Width("SESSIONS");
        if (titleCells + 3 + summaryWidth <= innerW)
        {
            buffer.SetText(x + innerW - summaryWidth, titleY, titleSummary, ChatPalette.Dim);
        }

        int listTop = y + 1;
        int footerRuleY = box.Bottom - 3;
        int hintsY = box.Bottom - 2;
        int available = Math.Max(1, footerRuleY - listTop);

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

            int maxFirst = Math.Max(0, _rows.Count - available);
            int first = Math.Clamp(_scrollRow, 0, maxFirst);
            if (selectedRow >= 0)
            {
                if (selectedRow < first)
                {
                    first = selectedRow;
                }
                else if (selectedRow >= first + available)
                {
                    first = selectedRow - available + 1;
                }

                if (first > 0 && _rows[first - 1].Group is not null)
                {
                    first--;
                }
            }

            _scrollRow = Math.Clamp(first, 0, maxFirst);
            first = _scrollRow;

            DateTimeOffset now = Clock();
            int painted = 0;
            for (int r = first; r < _rows.Count && painted < available; r++, painted++)
            {
                int drawY = listTop + painted;
                Row row = _rows[r];
                if (row.Group is { } group)
                {
                    string suffix = $"  ({row.GroupCount})";
                    int groupBudget = Math.Max(8, innerW - UnicodeWidth.Width(suffix));
                    string label = SideBarDirectory.TailTruncate(group, groupBudget) ?? group;
                    string header = PanelChrome.FitOverlayText("▾ " + label + suffix, innerW);
                    buffer.SetText(x, drawY, header, headerStyle);
                    continue;
                }

                SessionPickerEntry entry = row.Entry!;
                bool chosen = r == selectedRow;
                string marker = chosen
                    ? (entry.IsActive ? "›● " : "›  ")
                    : (entry.IsActive ? "●  " : "   ");
                string titleText = marker + entry.Title;
                if (entry.IsActive)
                {
                    titleText += "  (current)";
                }

                string meta = BuildMeta(entry, now);
                int metaCells = string.IsNullOrEmpty(meta) ? 0 : UnicodeWidth.Width(meta);
                int metaWidth = metaCells > 0 && innerW >= MinWidth - 6
                    ? Math.Min(metaCells, Math.Max(12, innerW / 2))
                    : 0;
                int titleWidth = metaWidth > 0 ? Math.Max(0, innerW - metaWidth - 2) : innerW;

                CellStyle style = chosen ? selectedStyle : entry.IsActive ? activeStyle : itemStyle;
                if (titleWidth > 0)
                {
                    buffer.SetText(x, drawY, PanelChrome.FitOverlayText(titleText, titleWidth), style);
                }

                if (metaWidth > 0)
                {
                    int metaX = x + innerW - metaWidth;
                    buffer.SetText(metaX, drawY, PanelChrome.FitOverlayText(meta, metaWidth), detailStyle);
                }
            }

            if (_rows.Count > available)
            {
                int firstShown = first + 1;
                int lastShown = Math.Min(_rows.Count, first + available);
                string position = $"{firstShown}-{lastShown} / {_rows.Count}";
                int posWidth = UnicodeWidth.Width(position);
                if (posWidth + 2 < innerW)
                {
                    buffer.SetText(x + innerW - posWidth, footerRuleY, position, detailStyle);
                    buffer.SetText(x, footerRuleY, new string('─', Math.Max(0, innerW - posWidth - 1)), PanelChrome.BorderStyle);
                }
                else
                {
                    buffer.SetText(x, footerRuleY, new string('─', innerW), PanelChrome.BorderStyle);
                }
            }
            else
            {
                buffer.SetText(x, footerRuleY, new string('─', innerW), PanelChrome.BorderStyle);
            }
        }

        if (_entries.Count == 0)
        {
            buffer.SetText(x, footerRuleY, new string('─', innerW), PanelChrome.BorderStyle);
        }

        buffer.SetText(x, hintsY, PanelChrome.FitOverlayText(FooterHints, innerW), ChatPalette.Dim);
    }

    private static string BuildMeta(SessionPickerEntry entry, DateTimeOffset now)
    {
        var parts = new List<string>(4);
        if (!string.IsNullOrWhiteSpace(entry.Model))
        {
            parts.Add(entry.Model.Trim());
        }

        if (entry.MessageCount > 0 || !string.IsNullOrWhiteSpace(entry.Model))
        {
            parts.Add($"{entry.MessageCount} {(entry.MessageCount == 1 ? "msg" : "msgs")}");
        }

        if (entry.LastActivityAt != default)
        {
            parts.Add(FormatAge(entry.LastActivityAt, now));
        }

        if (!string.IsNullOrWhiteSpace(entry.Detail))
        {
            parts.Add(entry.Detail.Trim());
        }

        return string.Join(" · ", parts);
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
