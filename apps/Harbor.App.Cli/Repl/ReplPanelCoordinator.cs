using Harbor.App.Cli.Repl.Commands;
using Harbor.Tui.CellForge.Panels;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.State;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     Owns the CellForge REPL's panel and dock state: panel registry/services
///     construction, the enabled panel set and its seeding signature, per-panel
///     shortcut toggles, panel open/close/focus, shell dock attachment sync, and
///     live settings application for panels and dock placement.
/// </summary>
internal sealed class ReplPanelCoordinator(
    CellForgeReplRunner host,
    CellForgeOptionalServices optional)
{
    private CellForgePanelRegistry? _owner;
    private PanelServices? _panelServices;
    private string _attachedPanelSignature = string.Empty;
    private bool _shellPanelKeyFocus;
    private string? _lastShellPanelId;
    private int _shellPanelDockCols = -1;
    private int _shellPanelDockRows = -1;
    private ShellChromeConfig _shellPanelDockConfig = ShellChromeConfig.None;

    /// <summary>The underlying registration-only registry; builds the owner on first access.</summary>
    internal PanelRegistry Registry => EnsureCreated().Registry;

    /// <summary>Services handed to panel providers; null until the registry is built.</summary>
    internal PanelServices? Services => _panelServices;

    /// <summary>True when the panel arbiter currently has a visible/focused winner.</summary>
    internal bool HasActivePanel => PanelArbiter.ResolveActive(Registry, host._replStore.State) is not null;

    /// <summary>True when the panel id is enabled in persisted preferences.</summary>
    internal bool IsPanelEnabled(string panelId) => host.SettingsFlow.Current.IsPanelEnabled(panelId);

    /// <summary>True when the panel owns keyboard focus and the store agrees.</summary>
    internal bool ShellPanelFocused =>
        _shellPanelKeyFocus
        && _owner is not null
        && host._replStore.State.Ui.FocusedPanelId is { Length: > 0 };

    /// <summary>True while the panel key-focus flag is set, before store agreement.</summary>
    internal bool HasPanelKeyFocus => _shellPanelKeyFocus;

    private static string PanelFocusedHint(string title) =>
        $"Panel focused: {title} · Esc close · Tab back";

    private CellForgePanelRegistry EnsureCreated()
    {
        if (_owner is not null)
        {
            return _owner;
        }

        var owner = CellForgePanelRegistry.CreateDefault(optional.PanelRegistry);
        owner.Register(new CellForgeTerminalPanel(() => host.Screen.FloatingTerminal.Session));
        _owner = owner;
        _panelServices = new PanelServices
        {
            Store = host._replStore,
            PanelRegistry = owner.Registry,
            FileTrees = optional.FileTrees,
            Diagnostics = optional.Diagnostics,
            SessionStore = optional.SessionStore,
            Sessions = optional.PanelSessions
                ?? new ReplPanelSessionGateway(id => host.Sessions.SwitchToSessionAsync(id, CancellationToken.None)),
            Git = optional.GitQuery,
        };
        host._replStore.Changed += OnReplStoreChanged;
        UiSettings settings = host.SettingsFlow.Current;
        _ = owner.EnsureSeeded(host._replStore, BuildEnabledPanelSet(owner, settings));
        host.SettingsFlow.RefreshSettingsPanelContext();
        return owner;
    }

    private static HashSet<string> BuildEnabledPanelSet(CellForgePanelRegistry owner, UiSettings settings)
    {
        IReadOnlyList<IPanelProvider> all = owner.Registry.All;
        var enabled = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < all.Count; i++)
        {
            string id = all[i].Id;
            if (settings.IsPanelEnabled(id))
            {
                enabled.Add(id);
            }
        }

        return enabled;
    }

    /// <summary>
    ///     Re-reads host-registered panel providers, re-seeds the enabled set
    ///     while preserving live panel state, and refreshes the Settings panel
    ///     list and an open palette.
    /// </summary>
    internal void RefreshPanelsFromRegistry()
    {
        if (_owner is null)
        {
            return;
        }

        if (optional.PanelRegistry is { } external)
        {
            IReadOnlyList<IPanelProvider> all = external.All;
            for (int i = 0; i < all.Count; i++)
            {
                _owner.Register(all[i]);
            }
        }

        UiSettings settings = host.SettingsFlow.Current;
        _ = _owner.EnsureSeeded(host._replStore, BuildEnabledPanelSet(_owner, settings));
        host.SettingsFlow.RefreshSettingsPanelContext();

        if (host._palette.Visible)
        {
            bool panelsPicker = string.Equals(host._palette.CurrentBreadcrumb, "panels", StringComparison.Ordinal);
            bool root = host._palette.CurrentBreadcrumb.Length == 0;
            if (panelsPicker)
            {
                host._palette.RefreshItems(PanelsCommand.BuildItems(host));
            }
            else if (root)
            {
                host._palette.RefreshItems(host.Commands.BuildCommandPaletteItems());
            }
        }

        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }

    /// <summary>
    ///     Matches a mapped key against effective per-panel shortcuts of the
    ///     enabled registered panels. Toggles the panel through the same path as
    ///     the Ctrl+Shift+D/rail toggle so single-active rules apply.
    /// </summary>
    internal bool TryTogglePanelShortcut(UiKey key)
    {
        if (_owner is null)
        {
            return false;
        }

        UiSettings settings = host.SettingsFlow.Current;
        IReadOnlyList<IPanelProvider> all = _owner.Registry.All;
        for (int i = 0; i < all.Count; i++)
        {
            string id = all[i].Id;
            string chord = settings.ShortcutForPanel(id);
            if (chord.Length == 0
                || !PanelShortcuts.TryParse(chord, out PanelKeyChord parsed)
                || !parsed.Matches(key))
            {
                continue;
            }

            if (!settings.IsPanelEnabled(id))
            {
                return true;
            }

            OpenShellPanel(id, toggle: true);
            return true;
        }

        // Alt+digit is a panel-slot key even when no enabled panel owns it:
        // swallow it so the legacy registration-order fallback cannot toggle
        // an unrelated panel after a disable or remap.
        return key.Code == UiKeyCode.Char
            && key.Character is >= '0' and <= '9'
            && key.Mods == KeyModifierSet.Alt;
    }

    private static bool SamePanelSet(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        int leftCount = 0;
        for (int i = 0; i < left.Count; i++)
        {
            if (!right.Contains(left[i], StringComparer.Ordinal))
            {
                return false;
            }

            leftCount++;
        }

        int rightCount = 0;
        for (int i = 0; i < right.Count; i++)
        {
            if (!left.Contains(right[i], StringComparer.Ordinal))
            {
                return false;
            }

            rightCount++;
        }

        return leftCount == rightCount;
    }

    internal void SyncPanelsSettings(UiSettings previous, UiSettings next)
    {
        if (_owner is null)
        {
            return;
        }

        if (!SamePanelSet(previous.EffectiveDisabledPanels, next.EffectiveDisabledPanels))
        {
            IPanelProvider? active = PanelArbiter.ResolveActive(_owner.Registry, host._replStore.State);
            string? focusedId = host._replStore.State.Ui.FocusedPanelId;
            string? closingId = active is not null && !next.IsPanelEnabled(active.Id)
                ? active.Id
                : focusedId is not null && !next.IsPanelEnabled(focusedId) ? focusedId : null;
            if (closingId is not null)
            {
                if (host._replStore.State.Ui.PanelStates.TryGetValue(closingId, out TuiPanelState closingState)
                    && closingState != TuiPanelState.Hidden)
                {
                    host._replStore.Dispatch(new AppMsg.TogglePanel(closingId));
                }

                if (host._replStore.State.Ui.FocusedPanelId is not null)
                {
                    host._replStore.Dispatch(new AppMsg.FocusPanel(null));
                }

                _shellPanelKeyFocus = false;
                host._shellHint = $"Panel disabled: {_owner.Registry.Get(closingId)?.Title ?? closingId} · back to chat";
            }

            if (_lastShellPanelId is { } last && !next.IsPanelEnabled(last))
            {
                _lastShellPanelId = null;
            }

            _ = _owner.EnsureSeeded(host._replStore, BuildEnabledPanelSet(_owner, next));
            host.SettingsFlow.RefreshSettingsPanelContext();
        }

        if (host.Screen.Shell.SupportsShell && !string.Equals(
                ShellPlacementSignatureKey(previous),
                ShellPlacementSignatureKey(next),
                StringComparison.Ordinal))
        {
            SyncPanelDock();
        }
    }

    private static string ShellPlacementSignatureKey(UiSettings settings) =>
        UiSettings.ToWire(settings.Panels) + ":" + settings.Sidebar + ":" + settings.SidebarSide + ":"
        + settings.SidebarWidth.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":"
        + settings.ContextSidebarWidth.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":"
        + settings.ContextSidebarCollapsed + ":"
        + UiSettings.ToWire(settings.PanelSide) + ":"
        + settings.PanelWidth.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private void OnReplStoreChanged(object? sender, UiStateChangedEventArgs e) => SyncPanelDock();

    /// <summary>
    /// Re-runs panel docking when the viewport or shell layout changed; the
    /// per-frame path stays allocation-free on steady geometry.
    /// </summary>
    internal void SyncShellPanelDockIfNeeded(int cols, int rows)
    {
        if (!host.Screen.Shell.SupportsShell)
        {
            return;
        }

        ShellChromeConfig config = host.Screen.Shell.Config;
        if (cols == _shellPanelDockCols && rows == _shellPanelDockRows && config == _shellPanelDockConfig)
        {
            return;
        }

        _shellPanelDockCols = cols;
        _shellPanelDockRows = rows;
        _shellPanelDockConfig = config;
        SyncPanelDock();
    }

    /// <summary>
    ///     Keeps the screen dock in sync with the panel arbiter winner: attach
    ///     surgery only when the active panel or its size changes, payload
    ///     refresh in place on every other state change.
    /// </summary>
    internal void SyncPanelDock()
    {
        if (_owner is null)
        {
            return;
        }

        UiState state = host._replStore.State;
        IPanelProvider? active = PanelArbiter.ResolveActive(_owner.Registry, state);
        if (active is not null && host.Screen.Shell.Mode != ChatScreenMode.Workspace && !host.Screen.Shell.SupportsShell)
        {
            // Legacy layouts exit Welcome so the dock ratio is derived from
            // the real timeline band. The W16 shell keeps Welcome alive for
            // dock panels and parks the stage only when a panel page replaces
            // the main area.
            host.Screen.Shell.SetMode(ChatScreenMode.Workspace);
            host.Screen.Shell.SetWelcomeSidebarHidden(false);
        }

        string signature = string.Empty;
        if (active is not null)
        {
            int size = state.Ui.PanelSizes.TryGetValue(active.Id, out int stored) && stored > 0
                ? stored
                : active.DefaultSize;
            signature = host.Screen.Shell.SupportsShell
                ? $"{active.Id}:{size}:{host.Screen.Shell.Config.ResolvePanelsPlacement(host.ScreenSession.CurrentCols)}:{host.ScreenSession.CurrentCols}:{host.Screen.Shell.Config.Width}:{host.Screen.Shell.Config.PanelsSide}"
                : $"{active.Id}:{size}";
        }

        if (!string.Equals(signature, _attachedPanelSignature, StringComparison.Ordinal))
        {
            ChatScreenPanelDock.AttachPanels(
                host.Screen,
                _owner.Registry,
                state,
                _panelServices,
                host.ScreenSession.CurrentCols,
                host.ScreenSession.CurrentRows);
            _attachedPanelSignature = signature;
        }
        else if (active is not null)
        {
            ChatScreenPanelDock.UpdatePanels(host.Screen, _owner.Registry, state, _panelServices);
        }
    }

    /// <summary>Drops panel key focus without closing the panel; used when clicking to the composer.</summary>
    internal void ReturnPanelFocusToComposer()
    {
        _shellPanelKeyFocus = false;
        if (host._replStore.State.Ui.FocusedPanelId is not null)
        {
            host._replStore.Dispatch(new AppMsg.FocusPanel(null));
        }

        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }

    /// <summary>
    /// Moves keyboard focus to the active panel winner. Returns false when no
    /// panel is open.
    /// </summary>
    internal bool TryFocusShellPanel()
    {
        if (_owner is null)
        {
            return false;
        }

        IPanelProvider? active = PanelArbiter.ResolveActive(_owner.Registry, host._replStore.State);
        if (active is null)
        {
            return false;
        }

        if (host._replStore.State.Ui.FocusedPanelId != active.Id)
        {
            host._replStore.Dispatch(new AppMsg.FocusPanel(active.Id));
        }

        host._shellSidebarFocused = false;
        host._shellSearchFocused = false;
        _shellPanelKeyFocus = true;
        _lastShellPanelId = active.Id;
        host._shellActiveIcon = "panels";
        host._shellHint = PanelFocusedHint(active.Title);
        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
        return true;
    }

    /// <summary>Leaves panel focus without closing the panel; composer owns input again.</summary>
    internal void ExitShellPanelFocus()
    {
        _shellPanelKeyFocus = false;
        if (host._replStore.State.Ui.FocusedPanelId is not null)
        {
            host._replStore.Dispatch(new AppMsg.FocusPanel(null));
        }

        host._shellHint = string.Empty;
        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }

    /// <summary>Routes a key to the focused panel provider; false falls through to the host.</summary>
    internal bool RouteFocusedPanelKey(UiKey key)
    {
        if (_owner is null || !ShellPanelFocused)
        {
            return false;
        }

        bool consumed = ChatScreenPanelDock.RoutePanelKey(
            _owner.Registry,
            host._replStore.State,
            key,
            _panelServices,
            host.ScreenSession.CurrentCols,
            host.ScreenSession.CurrentRows,
            host.Screen.Shell.SupportsShell ? host.Screen.Shell.Config : null);
        if (consumed)
        {
            SyncFocusedPanelHint();
        }

        return consumed;
    }

    /// <summary>
    ///     Re-derives the panel hint after a panel or global action changed the
    ///     active winner (F12/? from panel focus, provider-side close).
    /// </summary>
    internal void SyncFocusedPanelHint()
    {
        if (_owner is null)
        {
            return;
        }

        IPanelProvider? active = PanelArbiter.ResolveActive(_owner.Registry, host._replStore.State);
        if (active is null)
        {
            _shellPanelKeyFocus = false;
            host._shellHint = string.Empty;
            return;
        }

        if (ShellPanelFocused)
        {
            host._shellHint = PanelFocusedHint(active.Title);
        }
    }

    internal void OpenShellPanel(string panelId, bool toggle)
    {
        IPanelProvider? provider = Registry.Get(panelId);
        if (provider is null)
        {
            host._shellHint = $"Panel '{panelId}' is not registered";
            host._wake.Writer.TryWrite(null);
            return;
        }

        if (!host.SettingsFlow.Current.IsPanelEnabled(panelId))
        {
            host._shellHint = $"Panel '{panelId}' is disabled · enable it in Settings → Panels";
            host._wake.Writer.TryWrite(null);
            return;
        }

        bool wasHidden = !host._replStore.State.Ui.PanelStates.TryGetValue(panelId, out TuiPanelState panelState)
            || panelState == TuiPanelState.Hidden;
        if (toggle && !wasHidden)
        {
            _shellPanelKeyFocus = false;
            host._replStore.Dispatch(new AppMsg.TogglePanel(panelId));
            host._replStore.Dispatch(new AppMsg.FocusPanel(null));
            host._shellHint = $"Panel closed: {provider.Title} · back to chat";
            host._shellSidebarFocused = false;
            host._shellSearchFocused = false;
        }
        else
        {
            if (wasHidden)
            {
                host._replStore.Dispatch(new AppMsg.TogglePanel(panelId));
            }

            host._replStore.Dispatch(new AppMsg.FocusPanel(panelId));
            _shellPanelKeyFocus = true;
            host._shellSidebarFocused = false;
            host._shellSearchFocused = false;
            _lastShellPanelId = panelId;
            host._shellHint = PanelFocusedHint(provider.Title);
        }

        host._shellActiveIcon = "panels";
        host._shellSelectedIndex = -1;
        host._shellQuery = string.Empty;
        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }

    internal void ToggleShellDockPanel()
    {
        IPanelProvider? active = _owner is null
            ? null
            : PanelArbiter.ResolveActive(_owner.Registry, host._replStore.State);
        if (active is not null)
        {
            host._replStore.Dispatch(new AppMsg.TogglePanel(active.Id));
            host._replStore.Dispatch(new AppMsg.FocusPanel(null));
            _shellPanelKeyFocus = false;
            host._shellHint = $"Panel closed: {active.Title} · back to chat";
            host._shellSidebarFocused = false;
            host._shellSearchFocused = false;
        }
        else
        {
            UiSettings settings = host.SettingsFlow.Current;
            IPanelProvider? target = null;
            if (_lastShellPanelId is { Length: > 0 } last && settings.IsPanelEnabled(last))
            {
                target = Registry.Get(last);
            }

            IPanelProvider? diagnosticsPanel = Registry.Get("diagnostics");
            if (target is null && diagnosticsPanel is not null && settings.IsPanelEnabled(diagnosticsPanel.Id))
            {
                target = diagnosticsPanel;
            }

            if (target is null)
            {
                IReadOnlyList<IPanelProvider> all = Registry.All;
                for (int i = 0; i < all.Count; i++)
                {
                    if (settings.IsPanelEnabled(all[i].Id))
                    {
                        target = all[i];
                        break;
                    }
                }
            }

            if (target is null)
            {
                host._shellHint = "No panels enabled";
                host._wake.Writer.TryWrite(null);
                return;
            }

            OpenShellPanel(target.Id, toggle: false);
        }

        host._shellActiveIcon = "panels";
        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }

    internal bool TryCloseShellPanel()
    {
        if (!host.Screen.Shell.SupportsShell || _owner is null)
        {
            return false;
        }

        IPanelProvider? active = PanelArbiter.ResolveActive(_owner.Registry, host._replStore.State);
        if (active is null)
        {
            return false;
        }

        host._replStore.Dispatch(new AppMsg.TogglePanel(active.Id));
        host._replStore.Dispatch(new AppMsg.FocusPanel(null));
        _shellPanelKeyFocus = false;
        host._shellSidebarFocused = false;
        host._shellSearchFocused = false;
        host._shellHint = $"Panel closed: {active.Title} · back to chat";
        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
        return true;
    }

    /// <summary>
    /// Handles a mouse press inside the dock/page chrome: the close affordance
    /// closes the panel and returns focus to the composer; elsewhere in the
    /// panel focuses it.
    /// </summary>
    internal bool TryHandlePanelChromeClick(int col, int row)
    {
        if (!host.Screen.Shell.SupportsShell)
        {
            return false;
        }

        foreach (var panel in host.Screen.Tree.Panels)
        {
            if (panel is not CellForgeDockPanel dock || !dock.HostsAnyPlacement)
            {
                continue;
            }

            var rect = dock.Rect;
            if (rect.Width <= 0 || rect.Height <= 0 || !rect.Contains(col, row))
            {
                continue;
            }

            if (dock.TryHitClose(col, row))
            {
                _ = TryCloseShellPanel();
                return true;
            }

            if (dock.Providers.Count > 0)
            {
                host._replStore.Dispatch(new AppMsg.FocusPanel(dock.Providers[0].Id));
                host._shellSidebarFocused = false;
                host._shellSearchFocused = false;
                _shellPanelKeyFocus = true;
                _lastShellPanelId = dock.Providers[0].Id;
                host._shellHint = PanelFocusedHint(dock.Providers[0].Title);
                host._replStore.DamageAll();
                host._wake.Writer.TryWrite(null);
            }

            return true;
        }

        return false;
    }
}
