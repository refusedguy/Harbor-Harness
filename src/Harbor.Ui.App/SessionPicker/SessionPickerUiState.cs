using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.Framework.Rendering.Input;

namespace Harbor.Ui.App.SessionPicker;

/// <summary>
///     Owns the sessions picker state: visibility, entries, scope, query,
///     grouping, sorting, selection, scroll window, inline rename draft, delete
///     arming, preview requests, loading/searching/error flags, pins and notices.
///     The CellForge overlay routes input and paints from this state; I/O actions
///     cross <see cref="ISessionPickerActions" />.
/// </summary>
public sealed class SessionPickerUiState
{
    /// <summary>Maximum length of the header search query.</summary>
    public const int MaxQueryLength = 200;

    private readonly ISessionPickerActions? _actions;
    private readonly List<SessionPickerEntry> _entries = new();
    private readonly List<SessionPickerEntry> _filtered = new();
    private readonly List<SessionPickerRow> _rows = new();
    private readonly HashSet<string> _previewRequested = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pinnedSessionIds = new(StringComparer.Ordinal);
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
    private bool _agentBusy;
    private bool _awaitingApproval;
    private string _activeSessionId = string.Empty;

    /// <summary>Creates picker state without host actions.</summary>
    public SessionPickerUiState()
        : this(null)
    {
    }

    /// <summary>Creates picker state over the supplied semantic actions.</summary>
    public SessionPickerUiState(ISessionPickerActions? actions)
    {
        _actions = actions;
    }

    /// <summary>Clock used for relative age labels and Today grouping.</summary>
    public Func<DateTimeOffset> Clock { get; set; } = static () => DateTimeOffset.UtcNow;

    /// <summary>True while the picker is open.</summary>
    public bool IsOpen { get; private set; }

    /// <summary>True while the host agent is running.</summary>
    public bool AgentBusy
    {
        get => _agentBusy;
        set => _agentBusy = value;
    }

    /// <summary>True while the active session awaits an approval answer.</summary>
    public bool AwaitingApproval
    {
        get => _awaitingApproval;
        set => _awaitingApproval = value;
    }

    /// <summary>Id of the currently active session used for row projection.</summary>
    public string ActiveSessionId
    {
        get => _activeSessionId;
        set => _activeSessionId = value ?? string.Empty;
    }

    /// <summary>Rows currently supplied (original order).</summary>
    public IReadOnlyList<SessionPickerEntry> Entries => _entries;

    /// <summary>Visible rows in grouped display order.</summary>
    public IReadOnlyList<SessionPickerEntry> VisibleEntries => _filtered;

    /// <summary>Displayed rows including group headers.</summary>
    public IReadOnlyList<SessionPickerRow> Rows => _rows;

    /// <summary>Number of displayed rows including group headers.</summary>
    public int RowCount => _rows.Count;

    /// <summary>Selected row index in the grouped visible list.</summary>
    public int SelectedIndex => _selected;

    /// <summary>Index of the selected entry in <see cref="Rows" />, or -1.</summary>
    public int SelectedRow
    {
        get
        {
            int entryIndex = 0;
            for (int r = 0; r < _rows.Count; r++)
            {
                if (_rows[r].Entry is not null)
                {
                    if (entryIndex == _selected)
                    {
                        return r;
                    }

                    entryIndex++;
                }
            }

            return -1;
        }
    }

    /// <summary>Current first visible row offset.</summary>
    public int ScrollRow => _scrollRow;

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
            if (IsOpen)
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
            if (IsOpen && !_loading && _error.Length == 0)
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

    /// <summary>True while inline rename is active.</summary>
    public bool IsRenaming => _renameDraft is not null;

    /// <summary>Current inline rename draft.</summary>
    public Maybe<string> RenameDraft =>
        _renameDraft is { } draft ? Maybe<string>.From(draft) : Maybe<string>.None;

    /// <summary>Id of the row whose delete confirm is armed.</summary>
    public Maybe<string> DeleteArmedId =>
        _deleteArmedId is { } id ? Maybe<string>.From(id) : Maybe<string>.None;

    /// <summary>Empty-state message for the current query, scope and directory.</summary>
    public string EmptyStateMessage
    {
        get
        {
            if (_query.Trim().Length > 0)
            {
                return $"No sessions matching \"{_query.Trim()}\"";
            }

            return _scope == SessionListScope.Cwd && !string.IsNullOrWhiteSpace(_currentProjectDirectory)
                ? "No sessions in this project"
                : "No sessions available";
        }
    }

    /// <summary>Number of distinct non-empty project directories in the supplied entries.</summary>
    public int ProjectCount
    {
        get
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
    }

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

    /// <summary>Returns true when <paramref name="sessionId" /> is pinned.</summary>
    public bool IsPinned(string sessionId) =>
        !string.IsNullOrEmpty(sessionId) && _pinnedSessionIds.Contains(sessionId);

    /// <summary>Sets the persisted pin flag for a session id.</summary>
    public void SetPinned(string sessionId, bool pinned)
    {
        if (string.IsNullOrEmpty(sessionId))
        {
            return;
        }

        if (pinned)
        {
            _pinnedSessionIds.Add(sessionId);
        }
        else
        {
            _pinnedSessionIds.Remove(sessionId);
        }
    }

    /// <summary>Flips the pin flag for a session id and returns the new state.</summary>
    public bool TogglePinned(string sessionId)
    {
        if (string.IsNullOrEmpty(sessionId))
        {
            return false;
        }

        if (_pinnedSessionIds.Remove(sessionId))
        {
            return false;
        }

        _pinnedSessionIds.Add(sessionId);
        return true;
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
        IsOpen = true;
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
        IsOpen = true;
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
        IsOpen = true;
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

    /// <summary>Clears the transient notice line.</summary>
    public void ClearNotice() => _notice = string.Empty;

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

    /// <summary>Removes the last query character when present.</summary>
    public void RemoveLastQueryChar()
    {
        if (_query.Length > 0)
        {
            SetQuery(_query[..^1]);
        }
    }

    /// <summary>Appends one typed character to the query up to the max length.</summary>
    public void AppendQueryChar(Rune rune)
    {
        if (_query.Length < MaxQueryLength)
        {
            SetQuery(_query + rune.ToString());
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
        IsOpen = false;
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

    /// <summary>Moves selection by delta and clears transient interaction state.</summary>
    public void MoveSelection(int delta)
    {
        if (_filtered.Count == 0)
        {
            return;
        }

        MoveSelectionTo(Math.Clamp(_selected + delta, 0, _filtered.Count - 1));
    }

    /// <summary>Selects a visible index, clears transient interaction state and refreshes preview.</summary>
    public void MoveSelectionTo(int index)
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

    /// <summary>Starts inline rename for the selected entry when allowed.</summary>
    public void TryBeginRename()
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

    /// <summary>Cancels inline rename and clears the notice.</summary>
    public void CancelRename()
    {
        _renameDraft = null;
        _notice = string.Empty;
    }

    /// <summary>Removes the last character from the active rename draft.</summary>
    public void RemoveRenameChar()
    {
        if (!string.IsNullOrEmpty(_renameDraft))
        {
            _renameDraft = _renameDraft[..^1];
        }
    }

    /// <summary>Appends one typed character to the active rename draft up to the max title length.</summary>
    public void AppendRenameChar(Rune rune)
    {
        if (_renameDraft is null || _renameDraft.Length >= SessionListSearchModel.MaxTitleLength)
        {
            return;
        }

        _renameDraft += rune.ToString();
    }

    /// <summary>Validates and commits inline rename; returns the updated entry and title.</summary>
    public bool TryCommitRename(out SessionPickerEntry updated, out string title)
    {
        updated = default!;
        title = string.Empty;
        string trimmed = (_renameDraft ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            _notice = "Title cannot be empty";
            return false;
        }

        if (trimmed.Length > SessionListSearchModel.MaxTitleLength)
        {
            _notice = $"Title is too long (max {SessionListSearchModel.MaxTitleLength})";
            return false;
        }

        if (!TryGetSelected(out SessionPickerEntry entry))
        {
            _renameDraft = null;
            return false;
        }

        updated = entry with { Title = trimmed };
        title = trimmed;
        ReplaceEntry(updated);
        _renameDraft = null;
        _notice = string.Empty;
        RebuildRows(resetSelection: false, updated.SessionId);
        return true;
    }

    /// <summary>Returns true when Ctrl+N may create a new session; otherwise sets the busy notice.</summary>
    public bool TryNew()
    {
        if (_agentBusy)
        {
            _notice = "Agent is busy — wait for the turn to finish";
            return false;
        }

        _notice = string.Empty;
        return true;
    }

    /// <summary>Toggles the pin flag on the selected entry and returns the updated entry.</summary>
    public bool TryTogglePin(out SessionPickerEntry updated)
    {
        updated = default!;
        if (!TryGetSelected(out SessionPickerEntry entry))
        {
            return false;
        }

        updated = entry with { IsPinned = !entry.IsPinned };
        ReplaceEntry(updated);
        RebuildRows(resetSelection: false, updated.SessionId);
        return true;
    }

    /// <summary>
    ///     Runs the two-step delete guard. The first call arms the selected entry;
    ///     the confirming call removes it and returns the deleted entry.
    /// </summary>
    public SessionPickerEntry? TryDeleteSelected()
    {
        if (!TryGetSelected(out SessionPickerEntry entry))
        {
            return null;
        }

        if (entry.IsBusy || (entry.IsActive && entry.IsRunning))
        {
            _deleteArmedId = null;
            _notice = "Session is busy — wait for the turn to finish";
            return null;
        }

        if (entry.IsActive)
        {
            _deleteArmedId = null;
            _notice = "Cannot delete the current session";
            return null;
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

            return entry;
        }

        _deleteArmedId = entry.SessionId;
        _renameDraft = null;
        _notice = string.Empty;
        return null;
    }

    /// <summary>Clears an armed delete confirm; returns false when nothing was armed.</summary>
    public bool ClearDeleteArmed()
    {
        if (_deleteArmedId is null)
        {
            return false;
        }

        _deleteArmedId = null;
        _notice = string.Empty;
        return true;
    }

    /// <summary>Flips preview visibility and requests preview data for the selected entry.</summary>
    public void TogglePreview()
    {
        _previewVisible = !_previewVisible;
        if (_previewVisible)
        {
            RequestSelectedPreview();
        }
    }

    /// <summary>True when delete confirm is armed for the supplied session id.</summary>
    public bool IsDeleteArmed(string sessionId) =>
        string.Equals(_deleteArmedId, sessionId, StringComparison.Ordinal);

    /// <summary>
    ///     Computes and narrows the visible scroll window so the selected row stays
    ///     on screen, pulling in a preceding group header when needed.
    /// </summary>
    public int UpdateScrollWindow(int availableRows)
    {
        int selectedRow = SelectedRow;
        int maxFirst = Math.Max(0, _rows.Count - availableRows);
        int first = Math.Clamp(_scrollRow, 0, maxFirst);
        if (selectedRow >= 0)
        {
            if (selectedRow < first)
            {
                first = selectedRow;
            }
            else if (selectedRow >= first + availableRows)
            {
                first = selectedRow - availableRows + 1;
            }

            if (first > 0 && _rows[first - 1].Group is not null)
            {
                first--;
            }
        }

        _scrollRow = Math.Clamp(first, 0, maxFirst);
        return _scrollRow;
    }

    /// <summary>Footer right-hand status text for the current state and visible rows.</summary>
    public string FooterStatusText(int availableRows)
    {
        if (_loading || IsError || _searching || _filtered.Count == 0)
        {
            return string.Empty;
        }

        string sessions = $"{_entries.Count} {(_entries.Count == 1 ? "session" : "sessions")}";
        if (_rows.Count > availableRows)
        {
            int firstShown = _scrollRow + 1;
            int lastShown = Math.Min(_rows.Count, _scrollRow + availableRows);
            return $"{firstShown}-{lastShown} / {_rows.Count} · {sessions}";
        }

        int projects = ProjectCount;
        return $"{sessions} · {projects} {(projects == 1 ? "project" : "projects")}";
    }

    /// <summary>Routes one key while the picker is open.</summary>
    public bool HandleKey(in KeyEvent key)
    {
        if (!IsOpen || key.EventType == KeyEventType.Release)
        {
            return false;
        }

        if (IsRenaming)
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
                    ClearNotice();
                    _actions?.Retry();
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
                    if (TryNew())
                    {
                        _actions?.New();
                    }

                    return true;
                case 'a':
                    ToggleScope();
                    return true;
                case 'p':
                    if (TryTogglePin(out SessionPickerEntry pinned))
                    {
                        _actions?.Pin(pinned);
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
                if (ClearDeleteArmed())
                {
                    return true;
                }

                Hide();
                return true;

            case KeyCode.Enter:
                if (TryGetSelected(out SessionPickerEntry entry))
                {
                    Hide();
                    _actions?.Open(entry);
                }

                return true;

            case KeyCode.Up:
                MoveSelection(-1);
                return true;

            case KeyCode.Down:
                MoveSelection(1);
                return true;

            case KeyCode.PageUp:
                MoveSelection(-8);
                return true;

            case KeyCode.PageDown:
                MoveSelection(8);
                return true;

            case KeyCode.Home:
                MoveSelectionTo(0);
                return true;

            case KeyCode.End:
                MoveSelectionTo(VisibleEntries.Count - 1);
                return true;

            case KeyCode.Delete:
                if (TryDeleteSelected() is { } deleted)
                {
                    _actions?.Delete(deleted);
                }

                return true;

            case KeyCode.Backspace:
                RemoveLastQueryChar();
                return true;

            case KeyCode.Char when key.Modifiers.AcceptsTypedChar() && key.Character.Value == ' ':
                TogglePreview();
                return true;

            case KeyCode.Char when key.Modifiers.AcceptsTypedChar():
                AppendQueryChar(key.Character);
                return true;

            default:
                return false;
        }
    }

    private bool HandleRenameKey(in KeyEvent key)
    {
        switch (key.Key)
        {
            case KeyCode.Escape:
                CancelRename();
                return true;

            case KeyCode.Enter:
                if (TryCommitRename(out SessionPickerEntry updated, out string title))
                {
                    _actions?.Rename(updated, title);
                }

                return true;

            case KeyCode.Backspace:
                RemoveRenameChar();
                return true;

            case KeyCode.Char when key.Modifiers.AcceptsTypedChar():
                AppendRenameChar(key.Character);
                return true;

            default:
                return true;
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
            _actions?.PreviewRequested(entry);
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
            _rows.Add(new SessionPickerRow(label, null, items.Count));
            for (int i = 0; i < items.Count; i++)
            {
                _rows.Add(new SessionPickerRow(null, items[i]));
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
}
