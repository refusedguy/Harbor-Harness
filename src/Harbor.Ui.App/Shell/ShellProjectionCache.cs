using System.Collections.Generic;
using System.Collections.Immutable;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Ui.App.SessionPicker;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.State;

namespace Harbor.Ui.App.Shell;

/// <summary>
///     Single-slot memo for <see cref="ShellRowProjection.Project" /> (ADR-088
///     S9): the projected sidebar/header rows are a pure function of the shell
///     state, the store revision, viewport geometry, shell settings, the clock
///     bucket and the session/tab input snapshots. Reuses the previous
///     <see cref="ShellProjection" /> instance while every key input matches so
///     steady frames do no row/string work and the sidebar paint plan stays
///     keyed by the same snapshot reference. Not thread-safe by design: the
///     render thread owns the cache.
/// </summary>
public sealed class ShellProjectionCache
{
    private bool _has;
    private long _revision;
    private int _cols;
    private int _rows;
    private ShellChromeConfig _config = ShellChromeConfig.None;
    private long _clockBucket;
    private IReadOnlyList<Session>? _listedSessions;
    private int _listedCount;
    private ImmutableArray<SessionInfo> _storeSessions;
    private IReadOnlyList<SessionInfo>? _sidebarSessions;
    private int _sidebarSessionsCount;
    private SessionId? _activeSessionId;
    private string? _sidebarSessionId;
    private string? _sidebarSessionTitle;
    private string? _fallbackSessionId;
    private string? _fallbackSessionTitle;
    private TabStripState? _tabStrip;
    private bool _agentRunning;
    private bool _awaitingApproval;
    private SessionPickerUiState? _sessionPicker;
    private string? _updateVersion;
    private bool _includeFallbackRow;
    private bool _sortPinnedFirst;
    private bool _unreadFromStoredStatus;
    private bool _trimStoredTitles;
    private ShellUiState? _shell;
    private ShellProjection? _projection;

    /// <summary>Projections actually computed (cache misses) since construction.</summary>
    public int MissCount { get; private set; }

    /// <summary>Returns the cached projection when every key input matches.</summary>
    public bool TryGet(
        ShellUiState shell,
        ShellProjectionInputs inputs,
        out ShellProjection projection)
    {
        if (_has
            && Equals(_shell, shell)
            && _revision == inputs.Revision
            && _cols == inputs.Cols
            && _rows == inputs.Rows
            && _config == inputs.Config
            && _clockBucket == inputs.ClockBucket
            && ReferenceEquals(_listedSessions, inputs.ListedSessions)
            && _listedCount == (inputs.ListedSessions?.Count ?? 0)
            && _storeSessions.Equals(inputs.StoreSessions)
            && ReferenceEquals(_sidebarSessions, inputs.SidebarSessions)
            && _sidebarSessionsCount == (inputs.SidebarSessions?.Count ?? 0)
            && SameId(_activeSessionId, inputs.ActiveSessionId)
            && SameText(_sidebarSessionId, inputs.SidebarSessionId)
            && SameText(_sidebarSessionTitle, inputs.SidebarSessionTitle)
            && SameText(_fallbackSessionId, inputs.FallbackSessionId)
            && SameText(_fallbackSessionTitle, inputs.FallbackSessionTitle)
            && ReferenceEquals(_tabStrip, inputs.TabStrip)
            && _agentRunning == inputs.AgentRunning
            && _awaitingApproval == inputs.AwaitingApproval
            && ReferenceEquals(_sessionPicker, inputs.SessionPicker)
            && SameText(_updateVersion, inputs.UpdateVersion)
            && _includeFallbackRow == inputs.IncludeFallbackRow
            && _sortPinnedFirst == inputs.SortPinnedFirst
            && _unreadFromStoredStatus == inputs.UnreadFromStoredStatus
            && _trimStoredTitles == inputs.TrimStoredTitles
            && PinsMatch(_projection!, inputs.SessionPicker))
        {
            projection = _projection!;
            return true;
        }

        projection = EmptyProjection;
        return false;
    }

    /// <summary>Memoizes the computed projection for the given key inputs.</summary>
    public void Store(ShellUiState shell, ShellProjectionInputs inputs, ShellProjection projection)
    {
        _has = true;
        _shell = shell;
        _revision = inputs.Revision;
        _cols = inputs.Cols;
        _rows = inputs.Rows;
        _config = inputs.Config;
        _clockBucket = inputs.ClockBucket;
        _listedSessions = inputs.ListedSessions;
        _listedCount = inputs.ListedSessions?.Count ?? 0;
        _storeSessions = inputs.StoreSessions;
        _sidebarSessions = inputs.SidebarSessions;
        _sidebarSessionsCount = inputs.SidebarSessions?.Count ?? 0;
        _activeSessionId = inputs.ActiveSessionId;
        _sidebarSessionId = inputs.SidebarSessionId;
        _sidebarSessionTitle = inputs.SidebarSessionTitle;
        _fallbackSessionId = inputs.FallbackSessionId;
        _fallbackSessionTitle = inputs.FallbackSessionTitle;
        _tabStrip = inputs.TabStrip;
        _agentRunning = inputs.AgentRunning;
        _awaitingApproval = inputs.AwaitingApproval;
        _sessionPicker = inputs.SessionPicker;
        _updateVersion = inputs.UpdateVersion;
        _includeFallbackRow = inputs.IncludeFallbackRow;
        _sortPinnedFirst = inputs.SortPinnedFirst;
        _unreadFromStoredStatus = inputs.UnreadFromStoredStatus;
        _trimStoredTitles = inputs.TrimStoredTitles;
        _projection = projection;
        MissCount++;
    }

    private static readonly ShellProjection EmptyProjection = new(
        ShellSidebarState.Empty,
        ShellHeaderState.Empty);

    private static bool PinsMatch(ShellProjection projection, SessionPickerUiState? picker)
    {
        if (picker is null)
        {
            return true;
        }

        IReadOnlyList<ShellSessionRow> rows = projection.Sidebar.SessionRows;
        for (int i = 0; i < rows.Count; i++)
        {
            ShellSessionRow row = rows[i];
            if (picker.IsPinned(row.Id) != row.IsPinned)
            {
                return false;
            }
        }

        return true;
    }

    private static bool SameId(SessionId? a, SessionId? b) =>
        ReferenceEquals(a, b)
        || (a is not null && b is not null && string.Equals(a.Value, b.Value, StringComparison.Ordinal));

    private static bool SameText(string? a, string? b) =>
        ReferenceEquals(a, b) || string.Equals(a, b, StringComparison.Ordinal);
}
