using System.Collections.Immutable;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.App.Cli.Repl.Commands;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.SessionPicker;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.App.State;
using Harbor.Ui.App.Settings;
namespace Harbor.App.Cli.Repl;

/// <summary>
///     Owns the CellForge REPL's shell chrome state: sidebar/context collapse
///     and last-mode tracking, the legacy sidebar spring resize policy, sidebar focus/search/selection/rename/delete
///     interaction state, the hint and active rail icon, shell sidebar/header
///     snapshots, and shell-chrome config sync onto the screen.
/// </summary>
internal sealed class ReplShellCoordinator(CellForgeReplRunner host)
{
    private bool _collapsed;
    private SidebarMode _lastMode = SidebarMode.Auto;
    private bool _sidebarFocused;
    private bool _searchFocused;
    private string _query = string.Empty;
    private int _selectedIndex = -1;
    private string? _renameSessionId;
    private string _renameDraft = string.Empty;
    private string? _deleteArmedSessionId;

    /// <summary>Width the sidebar spring policy was last applied for (P1.6
    /// spring resize): 0 until the first frame so cold start snaps instead
    /// of replaying the static geometry as motion.</summary>
    private int _sidebarPolicyCols;
    private SidebarMode _sidebarPolicyMode = SidebarMode.Auto;
    private int _sidebarPolicyWidth = SideBarLayout.DefaultWidth;
    private SidebarSide _sidebarPolicySide = SidebarSide.Right;

    /// <summary>False until the first policy application — cold start snaps
    /// (static solve already matches the targets), only real width changes
    /// afterwards are animated.</summary>
    private bool _sidebarPolicyWasApplied;

    internal string Hint { get; set; } = string.Empty;

    internal string ActiveIcon { get; set; } = "sessions";

    internal bool SidebarFocused => _sidebarFocused;

    internal bool SearchFocused => _searchFocused;

    internal bool IsSessionRenaming => _renameSessionId is not null;

    internal bool HasArmedSessionDelete => _deleteArmedSessionId is not null;

    internal bool HasSessionSelection => SelectedShellSession(out _) is not null;

    internal void ClearSidebarFocus()
    {
        _sidebarFocused = false;
        _searchFocused = false;
    }

    internal void ClearSidebarFilter()
    {
        _selectedIndex = -1;
        _query = string.Empty;
    }

    /// <summary>Applies sidebar settings to the shell (or legacy resize policy) after a settings edit.</summary>
    internal void ApplySettings(UiSettings next, bool startup)
    {
        if (startup)
        {
            _lastMode = next.Sidebar;
            _collapsed = next.Sidebar == SidebarMode.Rail;
        }

        if (host.Screen.Shell.SupportsShell)
        {
            if (!startup && _lastMode != next.Sidebar)
            {
                _lastMode = next.Sidebar;
                _collapsed = next.Sidebar == SidebarMode.Rail;
            }

            host.Screen.Shell.SetConfig(next.ToShellChrome());
            host.Screen.Shell.SetCollapsed(_collapsed);
        }
        else if (!startup)
        {
            ApplySidebarResizePolicy(host.ScreenSession.CurrentCols);
        }
    }

    /// <summary>
    /// Spring-driven sidebar resize policy (P1.6, Bubble Tea harmonica):
    /// re-pins the 42-column sidebar with spring physics on every width
    /// change, and on a crossing of the auto-show threshold glides the
    /// show/hide transition over frames — min-width spring to/from 0 plus
    /// the timeline/sidebar ratio — instead of the solver's binary collapse.
    /// Idempotent per width: settled springs make repeat calls no-ops.
    /// </summary>
    internal void ApplySidebarResizePolicy(int cols)
    {
        if (host.Screen.Sidebar is null || host.Screen.Shell.SupportsShell)
        {
            return;
        }

        UiSettings current = host.SettingsFlow.Current;
        SidebarMode mode = current.Sidebar;
        int width = SideBarLayout.ClampWidth(current.SidebarWidth);
        SidebarSide side = current.SidebarSide;
        if (mode == SidebarMode.Rail || mode == SidebarMode.Top)
        {
            // W16 presets are owned by the shell layout in ReplShellCoordinator.Sync.
            return;
        }
        if (cols == _sidebarPolicyCols && mode == _sidebarPolicyMode
            && width == _sidebarPolicyWidth && side == _sidebarPolicySide)
        {
            return;
        }

        _sidebarPolicyCols = cols;
        _sidebarPolicyMode = mode;
        _sidebarPolicyWidth = width;
        _sidebarPolicySide = side;
        host.Screen.Shell.SetSidebarSide(side);
        if (_sidebarPolicyWasApplied || mode != SidebarMode.Auto)
        {
            AnimateSidebarPolicy(cols, mode, width);
        }

        _sidebarPolicyWasApplied = true;
    }

    /// <summary>Drives the springs toward the policy targets for
    /// <paramref name="cols" />. Cold start skips this unless an explicit
    /// sidebar setting overrides the auto rule: the static solve already
    /// produces the auto geometry (collapse below the threshold, clamp-pinned
    /// 42 columns above), so springs would only replay it.</summary>
    private void AnimateSidebarPolicy(int cols, SidebarMode mode, int width)
    {
        bool shown = mode switch
        {
            SidebarMode.Always => true,
            SidebarMode.Hidden => false,
            _ => cols >= SideBarLayout.AutoShowMinWidth,
        };
        if (shown)
        {
            host.Screen.Sidebar?.SetWidthFloor(width);
            host.Screen.Tree.SetFixedSize(SideBarPanel.DefaultId, width, Harbor.Tui.CellForge.Rendering.SplitDir.Horizontal);
            host.Screen.Tree.AnimateMinWidth(SideBarPanel.DefaultId, width);
        }
        else
        {
            host.Screen.Tree.SetFixedSize(SideBarPanel.DefaultId, 0, Harbor.Tui.CellForge.Rendering.SplitDir.Horizontal);
            host.Screen.Tree.AnimateMinWidth(SideBarPanel.DefaultId, 0);
        }
    }

    /// <summary>Clears keyboard focus from the sidebar and panel back to the composer.</summary>
    internal void ReturnFocusToComposer()
    {
        ExitFocus();
        host.Panels.ReturnPanelFocusToComposer();
    }

    internal void ToggleSidebar()
    {
        if (host.Screen.Shell.SupportsShell)
        {
            SidebarMode mode = host.Screen.Shell.Config.Mode;
            if (mode is SidebarMode.Always or SidebarMode.Rail)
            {
                _collapsed = !_collapsed;
                Hint = _collapsed ? "Sidebar: icon rail" : "Sidebar: expanded";
            }
            else if (mode == SidebarMode.Hidden)
            {
                UiSettings offSettings = host.SettingsFlow.Controller.Current;
                UiSettings restored = (offSettings with
                {
                    Sidebar = SidebarMode.Always,
                    Sessions = ShellSessionsStyle.List,
                }).NormalizeShell();
                _collapsed = false;
                if (host.SettingsFlow.Controller.Update(restored))
                {
                    Hint = restored.SidebarSide == SidebarSide.Right
                        ? "Sidebar: right"
                        : "Sidebar: left";
                }
                else
                {
                    Hint = "Sidebar: off";
                }
            }
            else
            {
                Hint = "Sidebar: top strip";
            }

            host._replStore.DamageAll();
            host._frameDirtySeq++;
            host._wake.Writer.TryWrite(null);
            return;
        }

        UiSettings current = host.SettingsFlow.Controller.Current;
        SidebarMode next = current.Sidebar == SidebarMode.Hidden ? SidebarMode.Always : SidebarMode.Hidden;
        UiSettings updated = (current with { Sidebar = next }).NormalizeShell();
        host.Bridge.AppendSystemLine(host.SettingsFlow.Controller.Update(updated)
            ? $"sidebar: {UiSettings.ToWire(next)}"
            : $"! sidebar: {host.SettingsFlow.Controller.LastError}");
        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }

    internal void SetCollapsed(bool collapsed) => _collapsed = collapsed;

    /// <summary>Double-click border toggle: flips the sidebar between expanded and icon rail.</summary>
    internal void ToggleCollapsed()
    {
        if (host.Screen.Shell.SupportsShell && host.Screen.Shell.Config.Mode is SidebarMode.Always or SidebarMode.Rail)
        {
            _collapsed = !_collapsed;
            Hint = _collapsed ? "Sidebar: icon rail" : "Sidebar: expanded";
            host._replStore.DamageAll();
            host._wake.Writer.TryWrite(null);
        }
    }

    /// <summary>Toggles the right context sidebar between expanded and compact rail.</summary>
    internal void ToggleContextSidebar()
    {
        if (!host.Screen.Shell.SupportsShell)
        {
            return;
        }

        bool next = !host.Screen.Shell.Config.ContextCollapsed;
        SetContextSidebarCollapsed(next);
        Hint = next ? "Context sidebar: rail" : "Context sidebar: expanded";
        host._replStore.DamageAll();
        host._frameDirtySeq++;
        host._wake.Writer.TryWrite(null);
    }

    /// <summary>Persists the right context sidebar collapsed state (rail vs expanded).</summary>
    internal void SetContextSidebarCollapsed(bool collapsed)
    {
        UiSettings current = host.SettingsFlow.Controller.Current;
        if (current.ContextSidebarCollapsed != collapsed)
        {
            _ = host.SettingsFlow.Controller.Update(current with { ContextSidebarCollapsed = collapsed });
        }

        host._replStore.DamageAll();
        host._frameDirtySeq++;
        host._wake.Writer.TryWrite(null);
    }

    internal void FocusSidebar()
    {
        if (host.Panels.HasPanelKeyFocus)
        {
            host.Panels.ExitShellPanelFocus();
        }

        _sidebarFocused = true;
        _searchFocused = false;
        Hint = "Sidebar: ↑↓ move · Enter open · p pin · r rename · d delete · / search · Esc back";
    }

    internal void BeginSearch()
    {
        if (host.Panels.HasPanelKeyFocus)
        {
            host.Panels.ExitShellPanelFocus();
        }

        _sidebarFocused = true;
        _searchFocused = true;
        _renameSessionId = null;
        _renameDraft = string.Empty;
        _deleteArmedSessionId = null;
        ActiveIcon = "search";
        Hint = "Search sessions: type to filter · Esc clear";
    }

    internal void ExitFocus()
    {
        _sidebarFocused = false;
        _searchFocused = false;
        _query = string.Empty;
        _selectedIndex = -1;
        _renameSessionId = null;
        _renameDraft = string.Empty;
        _deleteArmedSessionId = null;
        Hint = string.Empty;
        ActiveIcon = "sessions";
    }

    private ShellSessionRow? SelectedShellSession(out int sessionIndex)
    {
        sessionIndex = -1;
        if (_selectedIndex < 2)
        {
            return null;
        }

        ShellSidebarState state = BuildSidebarState();
        int index = _selectedIndex - 2;
        if (index < 0 || index >= state.SessionRows.Count)
        {
            return null;
        }

        sessionIndex = index;
        return state.SessionRows[index];
    }

    private void RefreshShellSidebar()
    {
        host._replStore.DamageAll();
        host._frameDirtySeq++;
        host._wake.Writer.TryWrite(null);
    }

    internal void ToggleSessionPin()
    {
        ShellSessionRow? row = SelectedShellSession(out _);
        if (row is null)
        {
            Hint = "Select a session row to pin";
            RefreshShellSidebar();
            return;
        }

        host.Overlays.SessionPicker.TogglePin(row.Id);
        _deleteArmedSessionId = null;
        ShellSidebarState after = BuildSidebarState();
        _selectedIndex = 2 + IndexOfShellSession(after, row.Id);
        Hint = host.Overlays.SessionPicker.IsPinned(row.Id) ? $"Pinned: {row.Title}" : $"Unpinned: {row.Title}";
        RefreshShellSidebar();
    }

    private static int IndexOfShellSession(ShellSidebarState state, string id)
    {
        for (int i = 0; i < state.SessionRows.Count; i++)
        {
            if (string.Equals(state.SessionRows[i].Id, id, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return 0;
    }

    internal void BeginSessionRename()
    {
        ShellSessionRow? row = SelectedShellSession(out _);
        if (row is null)
        {
            Hint = "Select a session row to rename";
            RefreshShellSidebar();
            return;
        }

        _renameSessionId = row.Id;
        _renameDraft = row.Title;
        _deleteArmedSessionId = null;
        Hint = "Rename session: type · Enter save · Esc cancel";
        RefreshShellSidebar();
    }

    internal void RenameAppend(char c)
    {
        if (_renameSessionId is null || _renameDraft.Length >= SessionListSearchModel.MaxTitleLength)
        {
            return;
        }

        _renameDraft += c;
        RefreshShellSidebar();
    }

    internal void RenameBackspace()
    {
        if (_renameSessionId is null || _renameDraft.Length == 0)
        {
            return;
        }

        _renameDraft = _renameDraft[..^1];
        RefreshShellSidebar();
    }

    internal void CancelSessionInteraction()
    {
        _renameSessionId = null;
        _renameDraft = string.Empty;
        _deleteArmedSessionId = null;
        Hint = "Sidebar: ↑↓ move · Enter open · p pin · r rename · d delete · / search · Esc back";
        RefreshShellSidebar();
    }

    internal async Task CommitSessionRenameAsync(CancellationToken ct)
    {
        if (_renameSessionId is not { } id)
        {
            return;
        }

        string draft = _renameDraft.Trim();
        _renameSessionId = null;
        _renameDraft = string.Empty;
        if (draft.Length == 0 || draft.Length > SessionListSearchModel.MaxTitleLength)
        {
            Hint = $"Title must be 1–{SessionListSearchModel.MaxTitleLength} characters";
            RefreshShellSidebar();
            return;
        }

        bool renamed = await host.Sessions.RenameSessionAsync(id, draft, ct).ConfigureAwait(false);
        Hint = renamed ? $"Renamed: {draft}" : "Rename failed";
        ShellSidebarState after = BuildSidebarState();
        int index = IndexOfShellSession(after, id);
        _selectedIndex = after.SessionRows.Count > 0 ? 2 + index : 2;
        RefreshShellSidebar();
    }

    internal async Task HandleSessionDeleteAsync(CancellationToken ct)
    {
        ShellSessionRow? row = SelectedShellSession(out int index);
        if (row is null)
        {
            Hint = "Select a session row to delete";
            RefreshShellSidebar();
            return;
        }

        if (!string.Equals(_deleteArmedSessionId, row.Id, StringComparison.Ordinal))
        {
            _deleteArmedSessionId = row.Id;
            _renameSessionId = null;
            _renameDraft = string.Empty;
            Hint = $"Delete \"{row.Title}\"? Press d again · Esc cancel";
            RefreshShellSidebar();
            return;
        }

        _deleteArmedSessionId = null;
        bool active = host._replStore.State.Chat.ActiveSessionId?.Value == row.Id
            || string.Equals(row.Id, host.SessionModel.Id, StringComparison.Ordinal);
        if (active)
        {
            Hint = "Cannot delete the current session";
            RefreshShellSidebar();
            return;
        }

        bool running = host.Agent.IsRunning();
        var entry = new SessionPickerEntry(
            row.Id,
            row.Title,
            IsActive: false,
            IsBusy: active && running,
            Status: running ? SessionPickerStatus.Running : SessionPickerStatus.None);
        bool deleted = await host.Sessions.DeleteSessionAsync(entry, ct).ConfigureAwait(false);
        Hint = deleted ? "Session deleted" : "Delete failed";
        ShellSidebarState after = BuildSidebarState();
        int next = after.SessionRows.Count == 0
            ? 2
            : 2 + Math.Clamp(index, 0, after.SessionRows.Count - 1);
        _selectedIndex = next;
        RefreshShellSidebar();
    }

    internal void SearchAppend(char c)
    {
        if (_query.Length >= 128)
        {
            return;
        }

        _query += c;
        _selectedIndex = 2;
    }

    internal void SearchBackspace()
    {
        if (_query.Length > 0)
        {
            _query = _query[..^1];
        }

        _selectedIndex = 0;
    }

    internal void SetSelection(int navIndex)
    {
        ShellSidebarState state = BuildSidebarState();
        int count = 2 + state.SessionRows.Count + (state.HasUpdate ? 1 : 0);
        _selectedIndex = navIndex >= 0 && navIndex < count ? navIndex : -1;
    }

    internal void MoveSelection(int delta)
    {
        ShellSidebarState state = BuildSidebarState();
        int count = 2 + state.SessionRows.Count + (state.HasUpdate ? 1 : 0);
        if (count <= 0)
        {
            _selectedIndex = -1;
            return;
        }

        int current = _selectedIndex < 0 ? (delta > 0 ? -1 : 0) : _selectedIndex;
        _selectedIndex = ((current + delta) % count + count) % count;
    }

    internal async Task<bool> ActivateSelectionAsync(CancellationToken ct)
    {
        ShellSidebarState state = BuildSidebarState();
        int index = _selectedIndex;
        if (index < 0)
        {
            index = 0;
        }

        if (index == 0)
        {
            return await ActivateChromeHitAsync(
                new ShellSidebarHit(ShellSidebarZone.NewSession, 0, "new", 0), ct).ConfigureAwait(false);
        }

        if (index == 1)
        {
            return await ActivateChromeHitAsync(
                new ShellSidebarHit(ShellSidebarZone.Search, 0, "search", 1), ct).ConfigureAwait(false);
        }

        int sessionIndex = index - 2;
        if (sessionIndex >= 0 && sessionIndex < state.SessionRows.Count)
        {
            return await ActivateChromeHitAsync(
                new ShellSidebarHit(ShellSidebarZone.Session, sessionIndex, state.SessionRows[sessionIndex].Id, index), ct)
                .ConfigureAwait(false);
        }

        if (sessionIndex == state.SessionRows.Count && state.HasUpdate)
        {
            return await ActivateChromeHitAsync(
                new ShellSidebarHit(ShellSidebarZone.Update, 0, "update", index), ct).ConfigureAwait(false);
        }

        return false;
    }

    internal async Task<bool> ActivateChromeHitAsync(
        ShellSidebarHit hit, CancellationToken ct, bool togglePanel = false)
    {
        switch (hit.Zone)
        {
            case ShellSidebarZone.NewSession:
                Hint = "New session";
                ActiveIcon = "new";
                await new NewSessionCommand()
                    .ExecuteAsync(new TuiCommandContext(host, "new"), ct).ConfigureAwait(false);
                return true;
            case ShellSidebarZone.Search:
                ActiveIcon = "search";
                if (host.Screen.ShellSidebar is { IsVisible: true } side && side.Rect.Width > 0
                    && host.Screen.Shell.Config.Mode is SidebarMode.Always or SidebarMode.Rail
                    && !ShellChromeLayout.IsNarrow(host.ScreenSession.CurrentCols))
                {
                    if (host.Screen.Shell.Collapsed)
                    {
                        _collapsed = false;
                    }

                    BeginSearch();
                }
                else if (!await host.Sessions.TryOpenSessionPickerAsync(ct).ConfigureAwait(false))
                {
                    Hint = "Search sessions";
                    BeginSearch();
                }

                host._wake.Writer.TryWrite(null);
                return true;
            case ShellSidebarZone.Session:
                Hint = "Open session";
                ActiveIcon = "sessions";
                await host.Sessions.SwitchToSessionAsync(hit.Id, ct).ConfigureAwait(false);
                return true;
            case ShellSidebarZone.SessionClose:
                Hint = "Session closed";
                ActiveIcon = "sessions";
                if (hit.Id.Length > 0)
                {
                    host.Tabs.Dispatch(new HarborAppMsg.CloseTab(SessionId.Create(hit.Id)));
                }

                return true;
            case ShellSidebarZone.Panel:
                ActiveIcon = "panels";
                host.Panels.OpenShellPanel(hit.Id, toggle: togglePanel);
                return true;
            case ShellSidebarZone.SessionsPicker:
            case ShellSidebarZone.Overflow:
                ActiveIcon = "sessions";
                Hint = "Sessions picker";
                if (!await host.Sessions.TryOpenSessionPickerAsync(ct).ConfigureAwait(false))
                {
                    await ReplSessionSwitch.ShowSwitchListAsync(host, ct).ConfigureAwait(false);
                }

                host._wake.Writer.TryWrite(null);
                return true;
            case ShellSidebarZone.Panels:
                host.Panels.ToggleShellDockPanel();
                return true;
            case ShellSidebarZone.Settings:
                ActiveIcon = "settings";
                Hint = "Settings";
                host.SettingsFlow.OpenSettings();
                return true;
            case ShellSidebarZone.Brand:
                ActiveIcon = "brand";
                Hint = "Harbor";
                host._wake.Writer.TryWrite(null);
                return true;
            case ShellSidebarZone.Update:
                ActiveIcon = "update";
                Hint = "About · update available";
                await new AboutCommand()
                    .ExecuteAsync(new TuiCommandContext(host, "about"), ct).ConfigureAwait(false);
                return true;
            default:
                return false;
        }
    }

    internal ShellSidebarState BuildSidebarState()
    {
        SideBarState sidebar = host.Screen.Sidebar?.State ?? SideBarState.Empty;
        string activeId = host._replStore.State.Chat.ActiveSessionId?.Value
            ?? sidebar.SessionId
            ?? host.SessionModel.Id;
        var sessions = new List<ShellSessionRow>();
        TabStripState strip = host._replStore.State.Chat.TabStrip;
        bool running = host.Agent.IsRunning();
        bool awaiting = host._status.Mode == StatusBarMode.AwaitingApproval;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        IReadOnlyList<Session> listed = host.Sessions.LastListedSessions;
        if (listed.Count > 0)
        {
            for (int i = 0; i < listed.Count; i++)
            {
                Session session = listed[i];
                if (session.IsSubagent())
                {
                    continue;
                }

                bool active = string.Equals(session.Id, activeId, StringComparison.Ordinal);
                string model = $"{session.ProviderId}/{session.Model}";
                if (_query.Length > 0
                    && !SessionRowProjection.MatchesQuery(
                        session.Title,
                        session.Id,
                        session.Directory,
                        model,
                        string.Empty,
                        session.Agent,
                        session.GitBranch ?? string.Empty,
                        _query))
                {
                    continue;
                }

                SessionTab? openTab = strip.Find(SessionId.Create(session.Id));
                bool unread = openTab?.HasUnread == true;
                SessionPickerStatus status = SessionRowProjection.ResolveStatus(
                    session.Status,
                    active,
                    running,
                    awaiting,
                    unread);
                sessions.Add(ShellSidebarProjection.CreateShellRow(
                    session,
                    active,
                    host.Overlays.SessionPicker.IsPinned(session.Id),
                    status,
                    now,
                    openTab is not null));
            }
        }
        else
        {
            ImmutableArray<SessionInfo> storeSessions = host._replStore.State.Chat.Sessions;
            IReadOnlyList<SessionInfo>? source = storeSessions.Length > 0
                ? (IReadOnlyList<SessionInfo>)storeSessions
                : sidebar.Sessions;
            if (source is { Count: > 0 })
            {
                for (int i = 0; i < source.Count; i++)
                {
                    SessionInfo session = source[i];
                    if (session.IsSubagent)
                    {
                        continue;
                    }

                    string title = string.IsNullOrWhiteSpace(session.Title) ? "(untitled)" : session.Title;
                    if (_query.Length > 0
                        && !SessionRowProjection.MatchesQuery(
                            title,
                            session.SessionId.Value,
                            string.Empty,
                            string.Empty,
                            string.Empty,
                            string.Empty,
                            string.Empty,
                            _query))
                    {
                        continue;
                    }

                    bool active = string.Equals(session.SessionId.Value, activeId, StringComparison.Ordinal);
                    SessionTab? openTab = strip.Find(session.SessionId);
                    bool unread = openTab?.HasUnread == true;
                    SessionPickerStatus status = active && awaiting
                        ? SessionPickerStatus.Permission
                        : active && running
                            ? SessionPickerStatus.Running
                            : unread
                                ? SessionPickerStatus.Unread
                                : SessionPickerStatus.None;
                    sessions.Add(new ShellSessionRow(
                        session.SessionId.Value,
                        title,
                        SessionRowProjection.FormatCompactAge(session.LastActivityAt, now),
                        string.Empty,
                        active,
                        host.Overlays.SessionPicker.IsPinned(session.SessionId.Value),
                        false,
                        status,
                        openTab is not null));
                }
            }
        }

        if (sessions.Count == 0 && !string.IsNullOrEmpty(activeId))
        {
            SessionPickerStatus activeStatus = awaiting
                ? SessionPickerStatus.Permission
                : running
                    ? SessionPickerStatus.Running
                    : SessionPickerStatus.None;
            sessions.Add(new ShellSessionRow(
                activeId,
                string.IsNullOrWhiteSpace(sidebar.SessionTitle) ? host.SessionModel.Title : sidebar.SessionTitle,
                "now",
                string.Empty,
                IsActive: true,
                StatusKind: activeStatus,
                IsOpenTab: host.Tabs.IsOpenTab(activeId)));
        }

        if (sessions.Count > 1)
        {
            var ordered = new List<ShellSessionRow>(sessions.Count);
            for (int i = 0; i < sessions.Count; i++)
            {
                if (sessions[i].IsPinned)
                {
                    ordered.Add(sessions[i]);
                }
            }

            for (int i = 0; i < sessions.Count; i++)
            {
                if (!sessions[i].IsPinned)
                {
                    ordered.Add(sessions[i]);
                }
            }

            sessions = ordered;
        }

        return new ShellSidebarState(
            Query: _query,
            Sessions: sessions,
            Panels: Array.Empty<ShellPanelRow>(),
            SelectedIndex: _sidebarFocused ? _selectedIndex : -1,
            IsFocused: _sidebarFocused,
            SearchFocused: _searchFocused,
            ActiveIcon: ActiveIcon,
            Hint: Hint,
            UpdateVersion: host.Update.Snapshot.IndicatorVersion)
        {
            RenamingSessionId = _renameSessionId ?? string.Empty,
            RenameDraft = _renameSessionId is null ? string.Empty : _renameDraft,
            DeleteArmedSessionId = _deleteArmedSessionId ?? string.Empty,
        };
    }

    private ShellHeaderState BuildHeaderState(ShellChromeConfig config, int cols)
    {
        var tabs = new List<ShellSessionRow>();
        TabStripState strip = host._replStore.State.Chat.TabStrip;
        string activeTab = strip.ActiveTabId?.Value ?? string.Empty;
        for (int i = 0; i < strip.Tabs.Length; i++)
        {
            SessionTab tab = strip.Tabs[i];
            bool active = string.Equals(tab.SessionId.Value, activeTab, StringComparison.Ordinal);
            tabs.Add(new ShellSessionRow(tab.SessionId.Value, tab.Title, Status: active ? "●" : string.Empty, IsActive: active));
        }

        string title = host.Screen.Sidebar?.State.SessionTitle ?? host.SessionModel.Title;
        return new ShellHeaderState(
            Mode: config.Mode,
            Title: title,
            Tabs: tabs,
            IsCompact: ShellChromeLayout.IsNarrow(cols),
            Hint: Hint);
    }

    internal void Sync(int cols, int rows)
    {
        if (!host.Screen.Shell.SupportsShell)
        {
            if (host.Screen.Status.ShellHint.Length > 0)
            {
                host.Screen.Status.ShellHint = string.Empty;
            }

            return;
        }

        UiSettings current = host.SettingsFlow.Controller.Current;
        ShellChromeConfig config = current.ToShellChrome();
        if (_lastMode != config.Mode)
        {
            _lastMode = config.Mode;
            _collapsed = config.Mode == SidebarMode.Rail;
        }

        if (host.Resize.ShellWidthPreview > 0)
        {
            config = config with { Width = ShellChromeLayout.ClampWidth(host.Resize.ShellWidthPreview) };
        }

        if (host.Resize.ContextWidthPreview > 0)
        {
            config = config with { ContextWidth = ShellChromeLayout.ClampWidth(host.Resize.ContextWidthPreview) };
        }

        if (host.Resize.PanelWidthPreview > 0)
        {
            config = config with { PanelWidth = ShellChromeLayout.ClampPanelWidth(host.Resize.PanelWidthPreview) };
        }

        host.Screen.Shell.SetConfig(config);
        host.Screen.Shell.SetCollapsed(_collapsed);

        ShellSidebarState sidebarState = BuildSidebarState();
        ShellHeaderState headerState = BuildHeaderState(config, cols);
        if (host.Screen.ShellSidebar is { } sidebar)
        {
            sidebar.ShellState = sidebarState;
            sidebar.HeaderState = headerState;
        }

        if (host.Screen.Header is { } header)
        {
            header.ShellState = sidebarState;
            header.HeaderState = headerState;
        }

        host.Screen.Status.ShellHint = current.Hints ? Hint : string.Empty;
        host.Screen.Shell.ApplyLayout(cols, rows);
    }
}
