using CSharpFunctionalExtensions;
using Harbor.Ui.Framework.Overlays;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>Status gutter for a session row.</summary>
public enum SessionPickerStatus : byte
{
    None = 0,
    Running = 1,
    Permission = 2,
    Unread = 3,
}

/// <summary>One session row supplied to <see cref="SessionPickerOverlay"/>.</summary>
/// <param name="SessionId">Stable session identifier.</param>
/// <param name="Title">Human-readable title.</param>
/// <param name="ProjectDirectory">Project root / cwd used for scope and metadata search.</param>
/// <param name="Detail">Optional secondary text (id, branch, short detail).</param>
/// <param name="IsActive">True for the session currently open.</param>
/// <param name="LastActivityAt">Ordering key and relative-time source.</param>
/// <param name="MessageCount">Stored message count shown in the preview.</param>
/// <param name="Model">Provider/model label shown in the preview.</param>
/// <param name="IsPinned">True when the session belongs to the Pinned group.</param>
/// <param name="IsBusy">True when the session cannot be deleted or renamed.</param>
/// <param name="Status">Gutter status (running, permission, unread).</param>
/// <param name="Agent">Agent label shown in the preview.</param>
/// <param name="IsDirty">True when the session working tree has changes.</param>
/// <param name="Branch">Git branch shown in the preview.</param>
/// <param name="RecentPrompt">Recent user prompt shown in the preview.</param>
/// <param name="Tokens">Total token count shown in the preview.</param>
public sealed record SessionPickerEntry(
    string SessionId,
    string Title,
    string ProjectDirectory = "",
    string Detail = "",
    bool IsActive = false,
    DateTimeOffset LastActivityAt = default,
    int MessageCount = 0,
    string Model = "",
    bool IsPinned = false,
    bool IsBusy = false,
    SessionPickerStatus Status = SessionPickerStatus.None,
    string Agent = "",
    bool IsDirty = false,
    string Branch = "",
    string RecentPrompt = "",
    int Tokens = 0)
{
    /// <summary>True while the agent is running in this session.</summary>
    public bool IsRunning => Status == SessionPickerStatus.Running;
}

/// <summary>
///     Large sessions picker: search in the header, project scope toggle,
///     Pinned/Today/Earlier groups, status gutter, relative time, preview on
///     demand, inline rename and two-step in-row delete. The host supplies rows
///     and receives mutations through callbacks; the widget owns navigation,
///     filtering, grouping and paint.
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
    private const int MaxQueryLength = 200;

    private sealed record Row(string? Group, SessionPickerEntry? Entry, int GroupCount = 0);

    private readonly record struct RowHit(Rect Rect, string SessionId);

    private readonly List<SessionPickerEntry> _entries = new();
    private readonly List<SessionPickerEntry> _filtered = new();
    private readonly List<Row> _rows = new();
    private readonly List<RowHit> _rowHits = new();
    private readonly HashSet<string> _previewRequested = new(StringComparer.Ordinal);
    private SessionListScope _scope = SessionListScope.Cwd;
    private string _currentProjectDirectory = string.Empty;
    private string _query = string.Empty;
    private int _selected;
    private int _scrollRow;
    private int _groupCount;
    private string? _renameDraft;
    private string? _deleteArmedId;
    private string _notice = string.Empty;
    private string _error = string.Empty;
    private bool _loading;
    private bool _searching;
    private bool _previewVisible;
    private Rect _currentScopeHit;
    private Rect _allScopeHit;

    /// <summary>True while the picker is visible.</summary>
    public bool Visible { get; private set; }

    /// <summary>Whether the footer keyboard hints are painted.</summary>
    public bool ShowHints { get; set; } = true;

    /// <summary>Clock used for relative age labels and Today grouping.</summary>
    public Func<DateTimeOffset> Clock { get; set; } = static () => DateTimeOffset.UtcNow;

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

    /// <summary>Rows currently supplied (original order).</summary>
    public IReadOnlyList<SessionPickerEntry> Entries => _entries;

    /// <summary>Visible rows in grouped display order.</summary>
    public IReadOnlyList<SessionPickerEntry> VisibleEntries => _filtered;

    /// <summary>Selected row index in the grouped visible list.</summary>
    public int SelectedIndex => _selected;

    /// <summary>Group headers in paint order.</summary>
    public IReadOnlyList<string> Groups => _rows
        .Where(static row => row.Group is not null)
        .Select(static row => row.Group!)
        .ToArray();

    /// <summary>Current search text.</summary>
    public string Query => _query;

    /// <summary>Current project scope (Current project / All projects).</summary>
    public SessionListScope Scope
    {
        get => _scope;
        set
        {
            if (_scope == value)
            {
                return;
            }

            _scope = value;
            if (Visible)
            {
                ResetInteraction();
                RebuildRows(resetSelection: true);
                _scrollRow = 0;
            }
        }
    }

    /// <summary>Directory treated as the current project for scope filtering.</summary>
    public string CurrentProjectDirectory
    {
        get => _currentProjectDirectory;
        set
        {
            string next = value ?? string.Empty;
            if (string.Equals(_currentProjectDirectory, next, StringComparison.Ordinal))
            {
                return;
            }

            _currentProjectDirectory = next;
            if (Visible && !_loading && _error.Length == 0)
            {
                RebuildRows(resetSelection: false, SelectedId());
            }
        }
    }

    /// <summary>True while preview is open.</summary>
    public bool PreviewVisible => _previewVisible;

    /// <summary>True while sessions are loading.</summary>
    public bool IsLoading => _loading;

    /// <summary>True while a server search is pending.</summary>
    public bool IsSearching => _searching;

    /// <summary>True while the error state is shown.</summary>
    public bool IsError => _error.Length > 0;

    /// <summary>Current load error text.</summary>
    public string Error => _error;

    /// <summary>Transient warning or status line (busy guard, failed action).</summary>
    public string Notice => _notice;

    /// <summary>True while the host agent is running.</summary>
    public bool AgentBusy { get; set; }

    /// <summary>True while inline rename is active.</summary>
    public bool IsRenaming => _renameDraft is not null;

    /// <summary>Current inline rename draft.</summary>
    public Maybe<string> RenameDraft =>
        _renameDraft is { } draft ? Maybe<string>.From(draft) : Maybe<string>.None;

    /// <summary>Id of the row whose delete confirm is armed.</summary>
    public Maybe<string> DeleteArmedId =>
        _deleteArmedId is { } id ? Maybe<string>.From(id) : Maybe<string>.None;

    /// <summary>Formats a last-activity timestamp as a compact relative age.</summary>
    public static string FormatAge(DateTimeOffset lastActivityAt, DateTimeOffset now) =>
        SessionRowProjection.FormatAge(lastActivityAt, now);

    /// <summary>Returns the selected entry in grouped display order.</summary>
    public bool TryGetSelected(out SessionPickerEntry entry)
    {
        if (_selected >= 0 && _selected < _filtered.Count)
        {
            entry = _filtered[_selected];
            return true;
        }

        entry = default!;
        return false;
    }

    /// <summary>Opens the picker with the supplied entries.</summary>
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

        _loading = false;
        _searching = false;
        _error = string.Empty;
        _query = string.Empty;
        ResetInteraction();
        _previewVisible = false;
        _previewRequested.Clear();
        RebuildRows(resetSelection: true);
        _selected = 0;
        _scrollRow = 0;
        Visible = true;
    }

    /// <summary>Opens the picker in the Loading state.</summary>
    public void ShowLoading()
    {
        _entries.Clear();
        _filtered.Clear();
        _rows.Clear();
        _loading = true;
        _searching = false;
        _error = string.Empty;
        ResetInteraction();
        _previewVisible = false;
        _previewRequested.Clear();
        _selected = 0;
        _scrollRow = 0;
        _groupCount = 0;
        Visible = true;
    }

    /// <summary>Opens the picker in the Error state with retry hint.</summary>
    public void ShowError(string error)
    {
        _entries.Clear();
        _filtered.Clear();
        _rows.Clear();
        _loading = false;
        _searching = false;
        _error = string.IsNullOrWhiteSpace(error) ? "unknown error" : error.Trim();
        ResetInteraction();
        _previewVisible = false;
        _previewRequested.Clear();
        _selected = 0;
        _scrollRow = 0;
        _groupCount = 0;
        Visible = true;
    }

    /// <summary>Toggles the Searching state while a server query is pending.</summary>
    public void SetSearching(bool searching) => _searching = searching;

    /// <summary>Replaces entries while keeping query, scope and selection when possible.</summary>
    public void UpdateEntries(IReadOnlyList<SessionPickerEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        string? selectedId = SelectedId();
        _entries.Clear();
        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i] is { } entry)
            {
                _entries.Add(entry);
            }
        }

        _loading = false;
        _searching = false;
        _error = string.Empty;
        _deleteArmedId = null;
        RebuildRows(resetSelection: false, selectedId);
    }

    /// <summary>Sets or clears the transient notice line.</summary>
    public void SetNotice(string notice)
    {
        _notice = string.IsNullOrWhiteSpace(notice) ? string.Empty : notice.Trim();
    }

    /// <summary>Updates one entry's preview metadata after lazy loading.</summary>
    public void UpdateEntryPreview(string sessionId, int messageCount, string recentPrompt)
    {
        bool changed = false;
        for (int i = 0; i < _entries.Count; i++)
        {
            if (!string.Equals(_entries[i].SessionId, sessionId, StringComparison.Ordinal))
            {
                continue;
            }

            _entries[i] = _entries[i] with
            {
                MessageCount = messageCount > 0 ? messageCount : _entries[i].MessageCount,
                RecentPrompt = recentPrompt ?? string.Empty,
            };
            changed = true;
        }

        if (changed)
        {
            RebuildRows(resetSelection: false, SelectedId());
        }
    }

    /// <summary>Replaces the search query and resets selection.</summary>
    public void SetQuery(string query)
    {
        string next = (query ?? string.Empty).TrimStart();
        if (next.Length > MaxQueryLength)
        {
            next = next[..MaxQueryLength];
        }

        _query = next;
        _deleteArmedId = null;
        _renameDraft = null;
        _notice = string.Empty;
        RebuildRows(resetSelection: true);
        _scrollRow = 0;
        if (_previewVisible)
        {
            RequestSelectedPreview();
        }
    }

    /// <summary>Flips Current project / All projects.</summary>
    public void ToggleScope()
    {
        _scope = _scope == SessionListScope.Cwd
            ? SessionListScope.AllProjects
            : SessionListScope.Cwd;
        ResetInteraction();
        RebuildRows(resetSelection: true);
        _scrollRow = 0;
        if (_previewVisible)
        {
            RequestSelectedPreview();
        }
    }

    /// <summary>Hides the picker and clears transient rows.</summary>
    public void Hide()
    {
        Visible = false;
        _rows.Clear();
        _filtered.Clear();
        _entries.Clear();
        _selected = 0;
        _scrollRow = 0;
        _groupCount = 0;
        _query = string.Empty;
        ResetInteraction();
        _previewVisible = false;
        _previewRequested.Clear();
        _loading = false;
        _searching = false;
        _error = string.Empty;
    }

    /// <summary>Routes one key while visible.</summary>
    public bool HandleKey(in KeyEvent key)
    {
        if (!Visible || key.EventType == KeyEventType.Release)
        {
            return false;
        }

        if (_renameDraft is not null)
        {
            return HandleRenameKey(in key);
        }

        if (IsError)
        {
            switch (key.Key)
            {
                case KeyCode.Escape:
                    Hide();
                    return true;
                case KeyCode.Enter when key.EventType == KeyEventType.Press:
                    _notice = string.Empty;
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
                    TryBeginRename();
                    return true;
                case 'n':
                    TryNew();
                    return true;
                case 'a':
                    ToggleScope();
                    return true;
                case 'p':
                    TryTogglePin();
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
                if (_deleteArmedId is not null)
                {
                    _deleteArmedId = null;
                    _notice = string.Empty;
                    return true;
                }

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
                MoveSelectionTo(0);
                return true;

            case KeyCode.End:
                MoveSelectionTo(_filtered.Count - 1);
                return true;

            case KeyCode.Delete:
                TryDeleteSelected();
                return true;

            case KeyCode.Backspace:
                if (_query.Length > 0)
                {
                    SetQuery(_query[..^1]);
                }

                return true;

            case KeyCode.Char when key.Modifiers.AcceptsTypedChar() && key.Character.Value == ' ':
                TogglePreview();
                return true;

            case KeyCode.Char when key.Modifiers.AcceptsTypedChar():
                if (_query.Length < MaxQueryLength)
                {
                    SetQuery(_query + key.Character.ToString());
                }

                return true;

            default:
                return false;
        }
    }

    /// <summary>Left-click at screen cell (column, row).</summary>
    public bool TryHandleMouse(int column, int row)
    {
        if (!Visible || IsLoading || IsError)
        {
            return false;
        }

        if (_currentScopeHit.Width > 0 && _currentScopeHit.Contains(column, row))
        {
            if (_scope != SessionListScope.Cwd)
            {
                ToggleScope();
            }

            return true;
        }

        if (_allScopeHit.Width > 0 && _allScopeHit.Contains(column, row))
        {
            if (_scope != SessionListScope.AllProjects)
            {
                ToggleScope();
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
            for (int j = 0; j < _filtered.Count; j++)
            {
                if (string.Equals(_filtered[j].SessionId, hit.SessionId, StringComparison.Ordinal))
                {
                    index = j;
                    break;
                }
            }

            if (index >= 0)
            {
                MoveSelectionTo(index);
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
                _renameDraft = null;
                _notice = string.Empty;
                return true;

            case KeyCode.Enter:
                string trimmed = (_renameDraft ?? string.Empty).Trim();
                if (trimmed.Length == 0)
                {
                    _notice = "Title cannot be empty";
                    return true;
                }

                if (trimmed.Length > SessionListSearchModel.MaxTitleLength)
                {
                    _notice = $"Title is too long (max {SessionListSearchModel.MaxTitleLength})";
                    return true;
                }

                if (!TryGetSelected(out SessionPickerEntry entry))
                {
                    _renameDraft = null;
                    return true;
                }

                SessionPickerEntry updated = entry with { Title = trimmed };
                ReplaceEntry(updated);
                _renameDraft = null;
                _notice = string.Empty;
                RebuildRows(resetSelection: false, updated.SessionId);
                OnRename(updated, trimmed);
                return true;

            case KeyCode.Backspace:
                if (!string.IsNullOrEmpty(_renameDraft))
                {
                    _renameDraft = _renameDraft[..^1];
                }

                return true;

            case KeyCode.Char when key.Modifiers.AcceptsTypedChar():
                if (_renameDraft is null || _renameDraft.Length >= SessionListSearchModel.MaxTitleLength)
                {
                    return true;
                }

                _renameDraft += key.Character.ToString();
                return true;

            default:
                return true;
        }
    }

    private void MoveSelection(int delta)
    {
        if (_filtered.Count == 0)
        {
            return;
        }

        MoveSelectionTo(Math.Clamp(_selected + delta, 0, _filtered.Count - 1));
    }

    private void MoveSelectionTo(int index)
    {
        if (_filtered.Count == 0)
        {
            _selected = 0;
            return;
        }

        _selected = Math.Clamp(index, 0, _filtered.Count - 1);
        _deleteArmedId = null;
        _renameDraft = null;
        _notice = string.Empty;
        if (_previewVisible)
        {
            RequestSelectedPreview();
        }
    }

    private void TryBeginRename()
    {
        if (!TryGetSelected(out SessionPickerEntry entry))
        {
            return;
        }

        if (entry.IsBusy || (entry.IsActive && entry.IsRunning))
        {
            _notice = "Session is busy — wait for the turn to finish";
            _deleteArmedId = null;
            return;
        }

        _deleteArmedId = null;
        _notice = string.Empty;
        _renameDraft = entry.Title;
    }

    private void TryNew()
    {
        if (AgentBusy)
        {
            _notice = "Agent is busy — wait for the turn to finish";
            return;
        }

        _notice = string.Empty;
        OnNew();
    }

    private void TryTogglePin()
    {
        if (!TryGetSelected(out SessionPickerEntry entry))
        {
            return;
        }

        SessionPickerEntry updated = entry with { IsPinned = !entry.IsPinned };
        ReplaceEntry(updated);
        RebuildRows(resetSelection: false, updated.SessionId);
        OnPin(updated);
    }

    private void TryDeleteSelected()
    {
        if (!TryGetSelected(out SessionPickerEntry entry))
        {
            return;
        }

        if (entry.IsBusy || (entry.IsActive && entry.IsRunning))
        {
            _deleteArmedId = null;
            _notice = "Session is busy — wait for the turn to finish";
            return;
        }

        if (entry.IsActive)
        {
            _deleteArmedId = null;
            _notice = "Cannot delete the current session";
            return;
        }

        if (string.Equals(_deleteArmedId, entry.SessionId, StringComparison.Ordinal))
        {
            int oldIndex = _selected;
            _deleteArmedId = null;
            _notice = string.Empty;
            _entries.RemoveAll(candidate => string.Equals(candidate.SessionId, entry.SessionId, StringComparison.Ordinal));
            RebuildRows(resetSelection: true);
            _selected = Math.Clamp(oldIndex, 0, Math.Max(0, _filtered.Count - 1));
            if (_previewVisible)
            {
                RequestSelectedPreview();
            }

            OnDelete(entry);
            return;
        }

        _deleteArmedId = entry.SessionId;
        _renameDraft = null;
        _notice = string.Empty;
    }

    private void TogglePreview()
    {
        _previewVisible = !_previewVisible;
        if (_previewVisible)
        {
            RequestSelectedPreview();
        }
    }

    private void RequestSelectedPreview()
    {
        if (!TryGetSelected(out SessionPickerEntry entry))
        {
            return;
        }

        if (!string.IsNullOrEmpty(entry.RecentPrompt))
        {
            return;
        }

        if (_previewRequested.Add(entry.SessionId))
        {
            OnPreviewRequested(entry);
        }
    }

    private void ReplaceEntry(SessionPickerEntry updated)
    {
        for (int i = 0; i < _entries.Count; i++)
        {
            if (string.Equals(_entries[i].SessionId, updated.SessionId, StringComparison.Ordinal))
            {
                _entries[i] = updated;
                return;
            }
        }
    }

    private void ResetInteraction()
    {
        _renameDraft = null;
        _deleteArmedId = null;
        _notice = string.Empty;
    }

    private string? SelectedId() =>
        TryGetSelected(out SessionPickerEntry entry) ? entry.SessionId : null;

    private void RebuildRows(bool resetSelection, string? selectedId = null)
    {
        _rows.Clear();
        _filtered.Clear();
        _groupCount = 0;

        var scoped = new List<SessionPickerEntry>(_entries.Count);
        for (int i = 0; i < _entries.Count; i++)
        {
            SessionPickerEntry entry = _entries[i];
            if (!InScope(entry))
            {
                continue;
            }

            if (!SessionRowProjection.MatchesQuery(
                    entry.Title,
                    entry.SessionId,
                    entry.ProjectDirectory,
                    entry.Model,
                    entry.Detail,
                    entry.Agent,
                    entry.Branch,
                    _query))
            {
                continue;
            }

            scoped.Add(entry);
        }

        DateTimeOffset now = Clock();
        DateTime today = now.ToLocalTime().Date;
        var pinned = new List<SessionPickerEntry>();
        var todayRows = new List<SessionPickerEntry>();
        var earlier = new List<SessionPickerEntry>();
        for (int i = 0; i < scoped.Count; i++)
        {
            SessionPickerEntry entry = scoped[i];
            if (entry.IsPinned)
            {
                pinned.Add(entry);
            }
            else if (entry.LastActivityAt != default && entry.LastActivityAt.ToLocalTime().Date == today)
            {
                todayRows.Add(entry);
            }
            else
            {
                earlier.Add(entry);
            }
        }

        SortGroup(pinned);
        SortGroup(todayRows);
        SortGroup(earlier);

        AddGroup("Pinned", pinned);
        AddGroup("Today", todayRows);
        AddGroup("Earlier", earlier);

        if (resetSelection)
        {
            _selected = 0;
        }
        else if (!string.IsNullOrEmpty(selectedId))
        {
            int index = -1;
            for (int i = 0; i < _filtered.Count; i++)
            {
                if (string.Equals(_filtered[i].SessionId, selectedId, StringComparison.Ordinal))
                {
                    index = i;
                    break;
                }
            }

            _selected = index >= 0 ? index : 0;
        }
        else
        {
            _selected = 0;
        }

        _selected = Math.Clamp(_selected, 0, Math.Max(0, _filtered.Count - 1));

        void AddGroup(string label, List<SessionPickerEntry> items)
        {
            if (items.Count == 0)
            {
                return;
            }

            _groupCount++;
            _rows.Add(new Row(label, null, items.Count));
            for (int i = 0; i < items.Count; i++)
            {
                _rows.Add(new Row(null, items[i]));
                _filtered.Add(items[i]);
            }
        }
    }

    private bool InScope(SessionPickerEntry entry)
    {
        if (_scope == SessionListScope.AllProjects
            || string.IsNullOrWhiteSpace(_currentProjectDirectory))
        {
            return true;
        }

        string root = _currentProjectDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string dir = (entry.ProjectDirectory ?? string.Empty).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(dir, root, StringComparison.Ordinal);
    }

    private static void SortGroup(List<SessionPickerEntry> items) =>
        items.Sort(static (left, right) =>
        {
            int byTime = right.LastActivityAt.CompareTo(left.LastActivityAt);
            return byTime != 0
                ? byTime
                : string.Compare(left.Title, right.Title, StringComparison.OrdinalIgnoreCase);
        });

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
        int rowCount = Math.Max(_previewVisible ? 21 : 1, _rows.Count + 7);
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

        if (_loading)
        {
            PaintState(buffer, x, listTop, innerW, "Loading sessions…", ChatPalette.Dim);
        }
        else if (IsError)
        {
            PaintState(buffer, x, listTop, innerW, "Could not load sessions: " + _error, new CellStyle(ChatPalette.Error));
            PaintDetail(buffer, x, listTop + 1, innerW, "Press Enter to retry · Esc to close", ChatPalette.Dim);
        }
        else if (_searching)
        {
            PaintState(buffer, x, listTop, innerW, "Searching sessions…", ChatPalette.Dim);
        }
        else if (_entries.Count == 0)
        {
            PaintState(buffer, x, listTop, innerW, "No sessions available", ChatPalette.Dim);
            PaintDetail(buffer, x, listTop + 1, innerW, "Press Ctrl+N to start a new session", ChatPalette.Dim);
        }
        else if (_filtered.Count == 0)
        {
            string empty = _query.Trim().Length > 0
                ? $"No sessions matching \"{_query.Trim()}\""
                : _scope == SessionListScope.Cwd && !string.IsNullOrWhiteSpace(_currentProjectDirectory)
                    ? "No sessions in this project"
                    : "No sessions available";
            PaintState(buffer, x, listTop, innerW, empty, ChatPalette.Dim);
        }
        else
        {
            bool sidePreview = _previewVisible && innerW >= 56;
            if (_previewVisible && !sidePreview)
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
        string current = _scope == SessionListScope.Cwd ? "● Current project" : "○ Current project";
        string all = _scope == SessionListScope.AllProjects ? "● All projects" : "○ All projects";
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
            string queryText = _query.Length > 0 ? _query : "Search sessions";
            string fitted = PanelChrome.FitOverlayText(queryText, queryW);
            buffer.SetText(cursorX, y, fitted, _query.Length > 0 ? new CellStyle(ChatPalette.Text) : dim);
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
        buffer.SetText(scopeX, y, current, _scope == SessionListScope.Cwd ? PanelChrome.FocusRingStyle : dim);
        int allX = scopeX + currentW + 2;
        buffer.SetText(allX, y, all, _scope == SessionListScope.AllProjects ? PanelChrome.FocusRingStyle : dim);
        _currentScopeHit = new Rect(scopeX, y, currentW, 1);
        _allScopeHit = new Rect(allX, y, allW, 1);
    }

    private void PaintList(ScreenBuffer buffer, int x, int listTop, int listW, int available)
    {
        var headerStyle = new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
        int selectedRow = -1;
        int entryIndex = 0;
        for (int r = 0; r < _rows.Count; r++)
        {
            if (_rows[r].Entry is not null)
            {
                if (entryIndex == _selected)
                {
                    selectedRow = r;
                }

                entryIndex++;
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
        for (int r = first, painted = 0; r < _rows.Count && painted < available; r++, painted++)
        {
            int drawY = listTop + painted;
            Row row = _rows[r];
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
        bool armed = IsDeleteArmed(entry.SessionId);
        bool renaming = chosen && _renameDraft is not null;
        string prefix = (chosen ? "▌" : " ")
            + SessionRowProjection.StatusGlyphChar(entry.Status)
            + (entry.IsActive ? "●" : " ")
            + (entry.IsPinned ? "*" : " ")
            + (entry.IsDirty ? "~" : " ")
            + " ";

        string title;
        if (renaming)
        {
            title = (_renameDraft ?? string.Empty) + "▏";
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
                : BuildRowMeta(entry, now);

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
        if (!TryGetSelected(out SessionPickerEntry entry) || width <= 0 || height <= 0)
        {
            return;
        }

        int row = top;
        int bottom = top + height;
        DateTimeOffset now = Clock();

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
        Line("status    " + PreviewStatus(entry), entry.Status == SessionPickerStatus.Permission ? new CellStyle(ChatPalette.Warning) : ChatPalette.Dim);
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
        if (_notice.Length > 0)
        {
            buffer.SetText(
                x,
                footerRuleY,
                PanelChrome.FitOverlayText("! " + _notice, innerW),
                new CellStyle(ChatPalette.Warning, attrs: StyleAttr.Bold));
        }
        else
        {
            string right = string.Empty;
            if (!IsLoading && IsError == false && !_searching && _filtered.Count > 0)
            {
                string sessions = $"{_entries.Count} {(_entries.Count == 1 ? "session" : "sessions")}";
                if (_rows.Count > available)
                {
                    int firstShown = _scrollRow + 1;
                    int lastShown = Math.Min(_rows.Count, _scrollRow + available);
                    right = $"{firstShown}-{lastShown} / {_rows.Count} · {sessions}";
                }
                else
                {
                    int projects = CountProjects();
                    right = $"{sessions} · {projects} {(projects == 1 ? "project" : "projects")}";
                }
            }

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
        if (IsError)
        {
            hints = "Enter retry · Esc close";
        }
        else if (_loading)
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

    private int CountProjects()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int count = 0;
        for (int i = 0; i < _entries.Count; i++)
        {
            string dir = (_entries[i].ProjectDirectory ?? string.Empty).Trim();
            if (dir.Length > 0 && seen.Add(dir))
            {
                count++;
            }
        }

        return count;
    }

    private bool IsDeleteArmed(string sessionId) =>
        string.Equals(_deleteArmedId, sessionId, StringComparison.Ordinal);

    private static string BuildRowMeta(SessionPickerEntry entry, DateTimeOffset now)
    {
        var parts = new List<string>(2);
        if (entry.LastActivityAt != default)
        {
            string age = SessionRowProjection.FormatCompactAge(entry.LastActivityAt, now);
            if (age.Length > 0)
            {
                parts.Add(age);
            }
        }

        string status = SessionRowProjection.StatusLabel(entry.Status);
        if (status.Length > 0)
        {
            parts.Add(status);
        }

        return string.Join(" ", parts);
    }

    private static string PreviewStatus(SessionPickerEntry entry) => entry.Status switch
    {
        SessionPickerStatus.Running => "running",
        SessionPickerStatus.Permission => "awaiting permission",
        SessionPickerStatus.Unread => "unread",
        _ => entry.IsActive ? "active" : "idle",
    };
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
