using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Tui.CellForge.Host.Commands;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.SessionPicker;
using Harbor.Ui.App.Shell;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.App.State;
using Harbor.Ui.App.Settings;

namespace Harbor.Tui.CellForge.Host;

/// <summary>
///     Thin CellForge adapter for the shell chrome: dispatches semantic
///     transitions into <see cref="ShellUiState" /> in the shared store,
///     projects cached sidebar/header rows through
///     <see cref="ShellProjectionCache" />, applies resolved geometry to the
///     screen and performs host I/O (settings persistence, session rename/delete
///     and picker/command actions).
/// </summary>
internal sealed class ReplShellCoordinator(CellForgeReplRunner host)
{
    private readonly ShellProjectionCache _projectionCache = new();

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

    private ShellUiState ShellState => host._replStore.State.Shell;

    private void Send(ShellMsg msg) => _ = host._replStore.Dispatch(new HarborAppMsg.Shell(msg));

    internal string Hint
    {
        get => ShellState.Hint;
        set => Send(new ShellMsg.SetHint(value));
    }

    internal string ActiveIcon
    {
        get => ShellState.ActiveIcon;
        set => Send(new ShellMsg.SetActiveIcon(value));
    }

    internal bool SidebarFocused => ShellState.SidebarFocused;

    internal bool SearchFocused => ShellState.SearchFocused;

    internal bool IsSessionRenaming => ShellState.IsSessionRenaming;

    internal bool HasArmedSessionDelete => ShellState.HasArmedSessionDelete;

    internal bool HasSessionSelection => SelectedShellSession(out _) is not null;

    internal void ClearSidebarFocus() => Send(new ShellMsg.ClearSidebarFocus());

    internal void ClearSidebarFilter() => Send(new ShellMsg.ClearSidebarFilter());

    /// <summary>Applies sidebar settings to the shell (or legacy resize policy) after a settings edit.</summary>
    internal void ApplySettings(UiSettings next, bool startup)
    {
        Send(new ShellMsg.ApplySettings(next.ToShellChrome(), startup));
        ShellUiState shell = ShellState;
        if (host.Screen.Shell.SupportsShell)
        {
            host.Screen.Shell.SetConfig(shell.EffectiveConfig);
            host.Screen.Shell.SetCollapsed(shell.Collapsed);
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
            // W16 presets are owned by the shell layout in Sync.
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
            SidebarMode mode = ShellState.Config.Mode;
            if (mode is SidebarMode.Always or SidebarMode.Rail)
            {
                bool collapsed = !ShellState.Collapsed;
                Send(new ShellMsg.SetCollapsed(collapsed));
                Send(new ShellMsg.SetHint(collapsed ? "Sidebar: icon rail" : "Sidebar: expanded"));
            }
            else if (mode == SidebarMode.Hidden)
            {
                UiSettings offSettings = host.SettingsFlow.Controller.Current;
                UiSettings restored = (offSettings with
                {
                    Sidebar = SidebarMode.Always,
                    Sessions = ShellSessionsStyle.List,
                }).NormalizeShell();
                Send(new ShellMsg.SetCollapsed(false));
                if (host.SettingsFlow.Controller.Update(restored))
                {
                    Send(new ShellMsg.SetHint(restored.SidebarSide == SidebarSide.Right
                        ? "Sidebar: right"
                        : "Sidebar: left"));
                }
                else
                {
                    Send(new ShellMsg.SetHint("Sidebar: off"));
                }
            }
            else
            {
                Send(new ShellMsg.SetHint("Sidebar: top strip"));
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

    internal void SetCollapsed(bool collapsed) => Send(new ShellMsg.SetCollapsed(collapsed));

    /// <summary>Double-click border toggle: flips the sidebar between expanded and icon rail.</summary>
    internal void ToggleCollapsed()
    {
        if (host.Screen.Shell.SupportsShell && ShellState.Config.Mode is SidebarMode.Always or SidebarMode.Rail)
        {
            bool collapsed = !ShellState.Collapsed;
            Send(new ShellMsg.SetCollapsed(collapsed));
            Send(new ShellMsg.SetHint(collapsed ? "Sidebar: icon rail" : "Sidebar: expanded"));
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

        bool next = !ShellState.Config.ContextCollapsed;
        SetContextSidebarCollapsed(next);
        Send(new ShellMsg.SetHint(next ? "Context sidebar: rail" : "Context sidebar: expanded"));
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

        Send(new ShellMsg.FocusSidebar());
    }

    internal void BeginSearch()
    {
        if (host.Panels.HasPanelKeyFocus)
        {
            host.Panels.ExitShellPanelFocus();
        }

        Send(new ShellMsg.BeginSearch());
    }

    internal void ExitFocus() => Send(new ShellMsg.ExitFocus());

    private ShellSessionRow? SelectedShellSession(out int sessionIndex)
    {
        sessionIndex = -1;
        int selected = ShellState.SelectedIndex;
        if (selected < 2)
        {
            return null;
        }

        ShellSidebarState state = BuildSidebarState();
        int index = selected - 2;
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
        Send(new ShellMsg.ClearDeleteArm());
        ShellSidebarState after = BuildSidebarState();
        Send(new ShellMsg.SetSelectedIndex(2 + IndexOfShellSession(after, row.Id)));
        Send(new ShellMsg.SetHint(host.Overlays.SessionPicker.IsPinned(row.Id)
            ? $"Pinned: {row.Title}"
            : $"Unpinned: {row.Title}"));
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

        Send(new ShellMsg.BeginRename(row.Id, row.Title));
        RefreshShellSidebar();
    }

    internal void RenameAppend(char c)
    {
        ShellUiState shell = ShellState;
        if (!shell.IsSessionRenaming || shell.RenameDraft.Length >= SessionListSearchModel.MaxTitleLength)
        {
            return;
        }

        Send(new ShellMsg.RenameAppend(c));
        RefreshShellSidebar();
    }

    internal void RenameBackspace()
    {
        ShellUiState shell = ShellState;
        if (!shell.IsSessionRenaming || shell.RenameDraft.Length == 0)
        {
            return;
        }

        Send(new ShellMsg.RenameBackspace());
        RefreshShellSidebar();
    }

    internal void CancelSessionInteraction()
    {
        Send(new ShellMsg.CancelSessionInteraction());
        RefreshShellSidebar();
    }

    internal async Task CommitSessionRenameAsync(CancellationToken ct)
    {
        ShellUiState shell = ShellState;
        if (!shell.IsSessionRenaming)
        {
            return;
        }

        string id = shell.RenameSessionId;
        string draft = shell.RenameDraft.Trim();
        Send(new ShellMsg.EndRename(string.Empty));
        if (draft.Length == 0 || draft.Length > SessionListSearchModel.MaxTitleLength)
        {
            Send(new ShellMsg.SetHint($"Title must be 1–{SessionListSearchModel.MaxTitleLength} characters"));
            RefreshShellSidebar();
            return;
        }

        bool renamed = await host.Sessions.RenameSessionAsync(id, draft, ct).ConfigureAwait(false);
        Send(new ShellMsg.SetHint(renamed ? $"Renamed: {draft}" : "Rename failed"));
        ShellSidebarState after = BuildSidebarState();
        int index = IndexOfShellSession(after, id);
        Send(new ShellMsg.SetSelectedIndex(after.SessionRows.Count > 0 ? 2 + index : 2));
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

        if (!string.Equals(ShellState.DeleteArmedSessionId, row.Id, StringComparison.Ordinal))
        {
            Send(new ShellMsg.ArmDelete(row.Id, $"Delete \"{row.Title}\"? Press d again · Esc cancel"));
            RefreshShellSidebar();
            return;
        }

        Send(new ShellMsg.DisarmDelete(string.Empty));
        bool active = host._replStore.State.Chat.ActiveSessionId?.Value == row.Id
            || string.Equals(row.Id, host.SessionModel.Id, StringComparison.Ordinal);
        if (active)
        {
            Hint = "Cannot delete the current session";
            RefreshShellSidebar();
            return;
        }

        bool running = host.IsAgentRunning;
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
        Send(new ShellMsg.SetSelectedIndex(next));
        RefreshShellSidebar();
    }

    internal void SearchAppend(char c) => Send(new ShellMsg.AppendQuery(c));

    internal void SearchBackspace() => Send(new ShellMsg.BackspaceQuery());

    internal void SetSelection(int navIndex)
    {
        ShellSidebarState state = BuildSidebarState();
        int count = 2 + state.SessionRows.Count + (state.HasUpdate ? 1 : 0);
        Send(new ShellMsg.SetSelection(navIndex, count));
    }

    internal void MoveSelection(int delta)
    {
        ShellSidebarState state = BuildSidebarState();
        int count = 2 + state.SessionRows.Count + (state.HasUpdate ? 1 : 0);
        Send(new ShellMsg.MoveSelection(delta, count));
    }

    internal async Task<bool> ActivateSelectionAsync(CancellationToken ct)
    {
        ShellSidebarState state = BuildSidebarState();
        int index = ShellState.SelectedIndex;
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
                    && ShellState.Config.Mode is SidebarMode.Always or SidebarMode.Rail
                    && !ShellChromeLayout.IsNarrow(host.ScreenSession.CurrentCols))
                {
                    if (ShellState.Collapsed)
                    {
                        Send(new ShellMsg.SetCollapsed(false));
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
        ShellUiState shell = ShellState;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return Project(shell, shell.Cols, shell.Rows, now, ShellClock.BucketOf(now)).Sidebar;
    }

    private ShellProjection Project(
        ShellUiState shell,
        int cols,
        int rows,
        DateTimeOffset now,
        long clockBucket)
    {
        var inputs = new ShellProjectionInputs(
            Revision: host._replStore.Revision,
            Cols: cols,
            Rows: rows,
            Config: shell.EffectiveConfig,
            ClockBucket: clockBucket,
            Now: now,
            ListedSessions: host.Sessions.LastListedSessions,
            StoreSessions: host._replStore.State.Chat.Sessions,
            SidebarSessions: host.Screen.Sidebar?.State.Sessions,
            ActiveSessionId: host._replStore.State.Chat.ActiveSessionId,
            SidebarSessionId: host.Screen.Sidebar?.State.SessionId,
            SidebarSessionTitle: host.Screen.Sidebar?.State.SessionTitle,
            FallbackSessionId: host.SessionModel.Id,
            FallbackSessionTitle: host.SessionModel.Title,
            TabStrip: host._replStore.State.Chat.TabStrip,
            AgentRunning: host.IsAgentRunning,
            AwaitingApproval: host._status.Mode == StatusBarMode.AwaitingApproval,
            SessionPicker: host.Overlays.SessionPicker.Controller.State,
            UpdateVersion: host.Update.Snapshot.IndicatorVersion);

        if (_projectionCache.TryGet(shell, inputs, out ShellProjection cached))
        {
            return cached;
        }

        ShellProjection projection = ShellRowProjection.Project(shell, inputs);
        _projectionCache.Store(shell, inputs, projection);
        return projection;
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
        Send(new ShellMsg.SyncConfig(current.ToShellChrome()));
        Send(new ShellMsg.SetPreviewWidths(
            host.Resize.ShellWidthPreview,
            host.Resize.ContextWidthPreview,
            host.Resize.PanelWidthPreview));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        long clockBucket = ShellClock.BucketOf(now);
        Send(new ShellMsg.SetViewport(cols, rows, clockBucket));

        ShellUiState shell = ShellState;
        ShellChromeConfig config = shell.EffectiveConfig;
        host.Screen.Shell.SetConfig(config);
        host.Screen.Shell.SetCollapsed(shell.Collapsed);

        ShellProjection projection = Project(shell, cols, rows, now, clockBucket);
        if (host.Screen.ShellSidebar is { } sidebar)
        {
            sidebar.ShellState = projection.Sidebar;
            sidebar.HeaderState = projection.Header;
        }

        if (host.Screen.Header is { } header)
        {
            header.ShellState = projection.Sidebar;
            header.HeaderState = projection.Header;
        }

        host.Screen.Status.ShellHint = current.Hints ? shell.Hint : string.Empty;
        host.Screen.Shell.ApplyLayout(cols, rows);
    }
}
