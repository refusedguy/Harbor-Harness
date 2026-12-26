using System.Security.Cryptography;
using System.Text;
using System.Collections.Immutable;
using System.Threading.Channels;
using System.Linq;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Filesystem;
using Harbor.Abstractions.Git;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.App.Cli.Commands;
using Harbor.App.Cli.Configuration;
using Harbor.App.Cli.Repl.Commands;
using Harbor.App.Cli.Update;
using Harbor.Application.Attachments;
using Harbor.Application.Configuration;
using Harbor.Application.Models;
using Harbor.DesignSystem;
using Harbor.Hosting.Rendering;
using Harbor.Hosting.Themes;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Capabilities;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Panels;
using Harbor.Ui.Framework.Overlays;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.Projection;
using Harbor.Ui.Framework.Services;
using Harbor.Ui.Framework.State;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
// #436: both the engine grid namespace and the Rendering vocabulary are
// imported here; the checklist/fx rects feed Rendering-side damage APIs,
// so they are pinned through UIR.
using UIR = Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Input;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Raster.Welcome;
using Microsoft.Extensions.Logging;
using Harbor.Registries.Agents;
using Harbor.Registries.Providers;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     CE-4 интерактивный REPL поверх CellForge-движка: второй путь рендера
///     рядом с legacy AnsiTuiRenderer. Фасад над тремя SRP-коллабораторами
///     (G2 split, issue #174): <see cref="ReplLifecycle"/> владеет жизненным
///     циклом экрана и кадровым циклом, <see cref="ReplInputLoop"/> — вводом
///     и submit-маршрутизацией, <see cref="ReplCommandHost"/> — палитрой,
///     слэш-командами и leader-аккордами. Здесь остаются только ctor,
///     <see cref="IReplHost"/>-поверхность, общее состояние и тонкие
///     делегаты — поведение 1-в-1, публичные контракты не меняются.
/// </summary>
/// <remarks>
///     <para>
///         <b>Кадры:</b> event-driven + ENG7-gate — пробуждение (ввод /
///         событие агента / спиннер-тик 80 мс в Running) лишь запрашивает
///         кадр; рендер идёт через 60 fps тикер при изменившейся модели
///         (store revision + dirty seq + геометрия), идентичные кадры
///         закорачиваются без записи в бэкенд. Порядок кадра — как в
///         golden-тестах: solve → prepare → begin → paint × panels → flush.
///     </para>
///     <para>
///         <b>Ctrl+C:</b> во время хода агента — прерывание через существующий
///         механизм <see cref="IAgentRunner.RequestAbort()"/>; в idle — двукратное
///         нажатие выходит из REPL (первое печатает подсказку).
///     </para>
/// </remarks>
// #49: the coordinator still arrives injected (via screens), not service-located.
// #857: the git query still arrives nullable (via optional) — sessions-only degradation.
internal sealed class CellForgeReplRunner(
    CellForgeCoreServices core,
    CellForgeOptionalServices optional,
    CellForgeScreens screens,
    Session sessionModel,
    ITerminalModeController modeController)
    : IReplHost, IUpdateHost, ISettingsOverlayHost, ISessionPickerHost, IModelPickerHost, IProviderAuthHost
{
    /// <summary>
    /// Interactive enter/leave sequences (issue #36, decision: full grab).
    /// Composed from <see cref="TerminalQueries"/> single-source-of-truth
    /// constants so the byte order can never drift from the PTY contract:
    /// enter = alt-screen + hide-cursor + paste + full mouse grab, leave =
    /// paste-off + show-cursor + alt-screen-off + mouse-off in reverse order,
    /// with the kitty disambiguate flag pushed on entry and popped on leave so
    /// Ctrl+Shift+D / Alt+digit / Ctrl+backtick arrive unambiguously in Ghostty.
    /// Internal for the grab-lifecycle unit tests (InternalsVisibleTo).
    /// </summary>
    internal const string SeqEnterAltScreen = "\x1B[?1049h\x1B[?25l\x1B[?2004h"
        + TerminalQueries.MouseFullEnable + TerminalQueries.KittyDisambiguateEnable;
    internal const string SeqLeaveAltScreen = TerminalQueries.KittyPop
        + "\x1B[?2004l\x1B[?25h\x1B[?1049l" + TerminalQueries.MouseDisable;

    internal readonly Channel<object?> _wake = Channel.CreateUnbounded<object?>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

    /// <summary>Real bus events marshalled onto the frame-loop thread: the
    /// bridge (and thus the whole timeline) is touched from THIS thread only.</summary>
    internal readonly Channel<AgentEvent> _events = Channel.CreateUnbounded<AgentEvent>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

    /// <summary>TEA accumulator (epic C): every agent event is dual-written here
    /// alongside the bridge. Nothing paints from it yet (status does in step 3) —
    /// it only accumulates Lines/Cost/Status so projection has real state later.</summary>
    internal readonly UiStore _replStore = CreateReplStore();

    private static UiStore CreateReplStore()
    {
        var store = new UiStore();
        store.DamageAll(); // cold start paints the whole screen (old flag defaulted true)
        return store;
    }

    /// <summary>
    ///     Pushes the headless core's diagnostic snapshots into
    ///     <see cref="_replStore" /> (#674). Held for its <see cref="IDisposable" />
    ///     lifetime: the aggregator is a process singleton, so an un-unsubscribed
    ///     handler here would keep dispatching into a store the REPL has left.
    ///     Null when the host registered no aggregator — the panel then reads an
    ///     empty snapshot, which is honest rather than stale.
    /// </summary>
    internal DiagnosticsSync? _diagnosticsSync;

    internal readonly StatusViewModel _status = screens.Screen.Status.Vm;
    internal readonly ComposerController _composer = screens.Screen.Composer.Composer;
    internal readonly VirtualizedChatTimeline _timeline = screens.Screen.Timeline.Timeline;
    internal readonly CommandPaletteView _palette = new();
    internal readonly LeaderKeyRouter _leader = new();
    /// <summary>
    /// Dedicated leader router for the attached floating terminal (issue #1491).
    /// A second instance of the same primitive keeps the detach chord from
    /// firing the composer's other leader chords while the pane owns input.
    /// </summary>
    internal readonly LeaderKeyRouter _terminalLeader = new();
    internal readonly ChatKeyMap _keyMap = new();
    internal readonly VimComposerMode _vim = new();
    internal readonly SelectionEngine _selection = new();
    private int _aboutSnapshotRevision = -1;
    private int _updateChangedFlag;

    /// <summary>Release check/install state; inert unless the host wired a real service.</summary>
    internal UpdateService Update => optional.UpdateService ?? UpdateService.Inert;

    private CellForgePanelRegistry? _panels;
    private PanelServices? _panelServices;
    private string _attachedPanelSignature = string.Empty;

    internal CellForgePanelRegistry Panels => _panels ??= CreatePanels();

    /// <summary>True when the panel arbiter currently has a visible/focused winner.</summary>
    internal bool HasActivePanel => PanelArbiter.ResolveActive(Panels.Registry, _replStore.State) is not null;

    /// <summary>Current persisted UI preferences; creates the settings controller lazily.</summary>
    internal UiSettings CurrentUiSettings => SettingsControllerInstance.Current;

    /// <summary>True when the panel id is enabled in persisted preferences.</summary>
    internal bool IsPanelEnabled(string panelId) => CurrentUiSettings.IsPanelEnabled(panelId);

    private CellForgePanelRegistry CreatePanels()
    {
        var owner = CellForgePanelRegistry.CreateDefault(optional.PanelRegistry);
        owner.Register(new CellForgeTerminalPanel(() => screens.Screen.FloatingTerminal.Session));
        _panels = owner;
        _panelServices = new PanelServices
        {
            Store = _replStore,
            PanelRegistry = owner.Registry,
            FileTrees = optional.FileTrees,
            Diagnostics = optional.Diagnostics,
            SessionStore = optional.SessionStore,
            Sessions = optional.PanelSessions
                ?? new ReplPanelSessionGateway(id => Sessions.SwitchToSessionAsync(id, CancellationToken.None)),
            Git = optional.GitQuery,
        };
        _replStore.Changed += OnReplStoreChanged;
        UiSettings settings = CurrentUiSettings;
        _ = owner.EnsureSeeded(_replStore, BuildEnabledPanelSet(owner, settings));
        if (_settingsWindow is not null)
        {
            _settingsWindow.UpdateContext(BuildMascotSettingsContext(LoadMascotCatalog()));
        }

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
        if (_panels is null)
        {
            return;
        }

        if (optional.PanelRegistry is { } external)
        {
            IReadOnlyList<IPanelProvider> all = external.All;
            for (int i = 0; i < all.Count; i++)
            {
                _panels.Register(all[i]);
            }
        }

        UiSettings settings = CurrentUiSettings;
        _ = _panels.EnsureSeeded(_replStore, BuildEnabledPanelSet(_panels, settings));
        if (_settingsWindow is not null)
        {
            _settingsWindow.UpdateContext(BuildMascotSettingsContext(LoadMascotCatalog()));
        }

        if (_palette.Visible)
        {
            bool panelsPicker = string.Equals(_palette.CurrentBreadcrumb, "panels", StringComparison.Ordinal);
            bool root = _palette.CurrentBreadcrumb.Length == 0;
            if (panelsPicker)
            {
                _palette.RefreshItems(PanelsCommand.BuildItems(this));
            }
            else if (root)
            {
                _palette.RefreshItems(Commands.BuildCommandPaletteItems());
            }
        }

        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
    }

    /// <summary>
    ///     Matches a mapped key against effective per-panel shortcuts of the
    ///     enabled registered panels. Toggles the panel through the same path as
    ///     the Ctrl+Shift+D/rail toggle so single-active rules apply.
    /// </summary>
    internal bool TryTogglePanelShortcut(UiKey key)
    {
        if (_panels is null)
        {
            return false;
        }

        UiSettings settings = CurrentUiSettings;
        IReadOnlyList<IPanelProvider> all = _panels.Registry.All;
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

    private void SyncPanelsSettings(UiSettings previous, UiSettings next)
    {
        if (_panels is null)
        {
            return;
        }

        if (!SamePanelSet(previous.EffectiveDisabledPanels, next.EffectiveDisabledPanels))
        {
            IPanelProvider? active = PanelArbiter.ResolveActive(_panels.Registry, _replStore.State);
            string? focusedId = _replStore.State.Ui.FocusedPanelId;
            string? closingId = active is not null && !next.IsPanelEnabled(active.Id)
                ? active.Id
                : focusedId is not null && !next.IsPanelEnabled(focusedId) ? focusedId : null;
            if (closingId is not null)
            {
                if (_replStore.State.Ui.PanelStates.TryGetValue(closingId, out TuiPanelState closingState)
                    && closingState != TuiPanelState.Hidden)
                {
                    _replStore.Dispatch(new AppMsg.TogglePanel(closingId));
                }

                if (_replStore.State.Ui.FocusedPanelId is not null)
                {
                    _replStore.Dispatch(new AppMsg.FocusPanel(null));
                }

                _shellPanelKeyFocus = false;
                _shellHint = $"Panel disabled: {_panels.Registry.Get(closingId)?.Title ?? closingId} · back to chat";
            }

            if (_lastShellPanelId is { } last && !next.IsPanelEnabled(last))
            {
                _lastShellPanelId = null;
            }

            _ = _panels.EnsureSeeded(_replStore, BuildEnabledPanelSet(_panels, next));
            if (_settingsWindow is not null)
            {
                _settingsWindow.UpdateContext(BuildMascotSettingsContext(LoadMascotCatalog()));
            }
        }

        if (Screen.Shell.SupportsShell && !string.Equals(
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

    private int _shellPanelDockCols = -1;
    private int _shellPanelDockRows = -1;
    private ShellChromeConfig _shellPanelDockConfig = ShellChromeConfig.None;

    /// <summary>
    /// Re-runs panel docking when the viewport or shell layout changed; the
    /// per-frame path stays allocation-free on steady geometry.
    /// </summary>
    internal void SyncShellPanelDockIfNeeded(int cols, int rows)
    {
        if (!Screen.Shell.SupportsShell)
        {
            return;
        }

        ShellChromeConfig config = Screen.Shell.Config;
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
        if (_panels is null)
        {
            return;
        }

        UiState state = _replStore.State;
        IPanelProvider? active = PanelArbiter.ResolveActive(_panels.Registry, state);
        if (active is not null && Screen.Shell.Mode != ChatScreenMode.Workspace && !Screen.Shell.SupportsShell)
        {
            // Legacy layouts exit Welcome so the dock ratio is derived from
            // the real timeline band. The W16 shell keeps Welcome alive for
            // dock panels and parks the stage only when a panel page replaces
            // the main area.
            Screen.Shell.SetMode(ChatScreenMode.Workspace);
            Screen.Shell.SetWelcomeSidebarHidden(false);
        }

        string signature = string.Empty;
        if (active is not null)
        {
            int size = state.Ui.PanelSizes.TryGetValue(active.Id, out int stored) && stored > 0
                ? stored
                : active.DefaultSize;
            signature = Screen.Shell.SupportsShell
                ? $"{active.Id}:{size}:{Screen.Shell.Config.ResolvePanelsPlacement(ScreenSession.CurrentCols)}:{ScreenSession.CurrentCols}:{Screen.Shell.Config.Width}:{Screen.Shell.Config.PanelsSide}"
                : $"{active.Id}:{size}";
        }

        if (!string.Equals(signature, _attachedPanelSignature, StringComparison.Ordinal))
        {
            ChatScreenPanelDock.AttachPanels(
                Screen,
                _panels.Registry,
                state,
                _panelServices,
                ScreenSession.CurrentCols,
                ScreenSession.CurrentRows);
            _attachedPanelSignature = signature;
        }
        else if (active is not null)
        {
            ChatScreenPanelDock.UpdatePanels(Screen, _panels.Registry, state, _panelServices);
        }
    }

    /// <summary>
    ///     Runs the tab-strip effects the REPL does not handle inline (#389).
    ///     The REPL executes submit / abort / quit as gestures rather than from
    ///     store effects (see <c>ReplInputLoop</c>), so the generic effect host
    ///     would double-fire them; this narrow runner is scoped to the session
    ///     effects only, which have no gesture equivalent.
    /// </summary>
    private ReplTabEffectRunner? _effectsRunner;
    internal ReplTabEffectRunner Effects => _effectsRunner ??= new ReplTabEffectRunner(
        // Issue #389: the activate effect lands on the very coordinator the
        // sessions palette and the quick-switch chords already use, so a
        // keyboard switch and a palette switch cannot drift apart.
        id => Sessions.SwitchToSessionAsync(id, CancellationToken.None),
        () => Sessions.OpenSessionsPalette(),
        ex => CellForgeReplRunnerLog.TabStripEffectFailed(core.Logger, ex));

    /// <summary>Wire the tab strip's click sink; idempotent per runner.</summary>
    internal void WireScreenActions()
    {
        SessionTabStripPanel? tabs = screens.Screen.Tabs;
        if (tabs is not null)
        {
            tabs.Dispatch = DispatchTabMessage;
        }
    }

    /// <summary>Dispatch a tab/session message and run any session-switch effect it emits.</summary>
    internal void DispatchTabMessage(AppMsg msg)
    {
        int tabsBefore = _replStore.State.Chat.TabStrip.Tabs.Length;
        TuiEffect effect = _replStore.Dispatch(msg);
        RunTabEffect(effect);
        HandleTabStripAfterMutation(tabsBefore);
        _wake.Writer.TryWrite(null);
    }

    /// <summary>Keep a closed last tab from leaving an empty workspace behind.</summary>
    internal void HandleTabStripAfterMutation(int tabsBefore)
    {
        if (tabsBefore > 0 && _replStore.State.Chat.TabStrip.Tabs.Length == 0)
        {
            RecoverFromLastTabClosed();
        }
    }

    private void RecoverFromLastTabClosed()
    {
        if (core.Agent.IsRunning())
        {
            RestoreCurrentSessionTab();
            Bridge.AppendSystemLine("⚠ Cannot close the last session while running");
            _wake.Writer.TryWrite(null);
            return;
        }

        if (optional.SessionStore is null)
        {
            RestoreCurrentSessionTab();
            Bridge.AppendSystemLine("⇄ session storage unavailable — keeping the current session");
            _wake.Writer.TryWrite(null);
            return;
        }

        TaskFireAndForget.Forget(
            RecoverToFreshSessionAsync(),
            ex => CellForgeReplRunnerLog.TabStripEffectFailed(core.Logger, ex));
    }

    private async Task RecoverToFreshSessionAsync()
    {
        await new NewSessionCommand()
            .ExecuteAsync(new ReplCommandContext(this, "new"), CancellationToken.None)
            .ConfigureAwait(false);
        if (_replStore.State.Chat.TabStrip.Tabs.Length == 0)
        {
            RestoreCurrentSessionTab();
            _wake.Writer.TryWrite(null);
        }
    }

    private void RestoreCurrentSessionTab()
    {
        // Ignore OpenTab's ActivateSession effect: this session is already
        // bound, so switching would only announce a no-op.
        _ = _replStore.Dispatch(new ChatAppMsg.OpenTab(
            new SessionTab(
                SessionId.Create(SessionModel.Id),
                SessionTabLabel.Format(SessionModel.Id, SessionModel.Directory),
                WorkingDirectory: SessionModel.Directory)));
    }

    internal void RunTabEffect(TuiEffect effect)
    {
        if (effect is TuiEffect.ActivateSession or TuiEffect.RequestOpenSession)
        {
            Effects.Run(effect);
        }
    }

    /// <summary>Close the focused tab (leader chord / command path).</summary>
    internal void CloseFocusedTab()
    {
        if (_replStore.State.Chat.TabStrip.ActiveTabId is { } active)
        {
            DispatchTabMessage(new ChatAppMsg.CloseTab(active));
        }
    }

    /// <summary>Close every tab except the focused one (leader chord path).</summary>
    internal void CloseOtherTabs()
    {
        if (_replStore.State.Chat.TabStrip.ActiveTabId is { } active)
        {
            DispatchTabMessage(new ChatAppMsg.CloseOtherTabs(active));
        }
    }

    // ── IReplHost (Command pattern seam; transitional, see IReplHost.cs) ──
    IAgent IReplHost.Agent => core.Agent;

    Session IReplHost.SessionModel
    {
        get => sessionModel;
        set => sessionModel = value;
    }

    ChatScreenBridge IReplHost.Bridge => screens.Bridge;
    UiStore IReplHost.Store => _replStore;
    UpdateService IUpdateHost.Update => Update;
    CommandPaletteView IReplHost.Palette => _palette;
    StatusViewModel IReplHost.Status => _status;
    ChatScreen IReplHost.Screen => screens.Screen;
    SelectionEngine IReplHost.Selection => _selection;
    VirtualizedChatTimeline IReplHost.Timeline => _timeline;
    ComposerController IReplHost.Composer => _composer;
    void IReplHost.WakeUp() => _wake.Writer.TryWrite(null);
    void IReplHost.OpenSlashPalette() => Commands.OpenSlashPalette();
    void IReplHost.ToggleVimMode() => Commands.ToggleVimMode();
    void IReplHost.ScrollTimelineToEnd()
    {
        _ = _replStore.Dispatch(VirtualizedChatTimeline.ResetToTailMsg());
        _wake.Writer.TryWrite(null);
    }

    internal async Task CopyToClipboardAsync(string text, CancellationToken ct)
    {
        await Backend.WriteAsync(ReplLifecycle.Utf8(Osc52Clipboard.Encode(text)), ct).ConfigureAwait(false);
        Screen.Toasts.Show($"⧉ скопировано {text.Length} симв.", ToastKind.Success);
        _wake.Writer.TryWrite(null);
    }

    Task IReplHost.CopyToClipboardAsync(string text, CancellationToken ct) =>
        CopyToClipboardAsync(text, ct);
    void IReplHost.RequestQuit(int exitCode)
    {
        _slashExitCode = exitCode;
        _quitRequested = true;
    }
    Task IReplHost.SwitchToSessionAsync(string sessionId, CancellationToken ct) => Sessions.SwitchToSessionAsync(sessionId, ct);
    Task IReplHost.ExecutePaletteItemAsync(CommandItem item, CancellationToken ct) => Commands.ExecutePaletteItemAsync(item, ct);
    Task IReplHost.ExecuteInfoAsync(string text, CancellationToken ct) => Commands.ExecuteInfoCommandAsync(text, ct);
    Task IReplHost.SyncSessionsToStoreAsync(CancellationToken ct) => Sessions.SyncSessionsToStoreAsync(ct);
    Task<int> IReplHost.ResolveContextWindowAsync(string providerId, string modelId, CancellationToken ct)
        => Lifecycle.ResolveContextWindowAsync(providerId, modelId, ct);
    IConfigStore IReplHost.ConfigStore => core.ConfigStore;
    IProviderRegistry IReplHost.ProviderRegistry => core.ProviderRegistry;
    IAgentRegistry IReplHost.AgentRegistry => core.AgentRegistry;
    AuthStore IReplHost.AuthStore => core.AuthStore;
    ISessionStore? IReplHost.SessionStore => optional.SessionStore;
    IRendererPipeline? IReplHost.RendererPipeline => optional.RendererPipeline;
    Harbor.Hosting.PluginReloadService? IReplHost.PluginReload => optional.PluginReload;
    IProviderHealthCheck? IReplHost.HealthCheck => optional.HealthCheck;
    Harbor.Ui.Framework.Panels.IPanelRegistry? IReplHost.PanelRegistry => Panels.Registry;
    IGitQuery? IReplHost.Git => optional.GitQuery;

    /// <summary>Images staged by <c>/attach</c> for the next user turn (#386).</summary>
    internal readonly ImageAttachmentStash _attachments = new();

    internal readonly ReplCommandCatalog _catalog = ReplCommandCatalog.CreateDefault(
        new ImageAttachmentReader(core.ProviderRegistry, core.Logger),
        // #3109: one threshold store for the palette command, the legacy
        // dispatcher and the stats observer in ReplLifecycle.
        core.LegacySlash.Dispatcher.CostAlerts);

    // ── Extracted collaborators (SRP: the runner owns the shared state and
    // the IReplHost surface; sessions/titles/prompts/input/commands/lifecycle
    // live in focused classes that collaborate through it).
    internal LegacySlashRunner LegacySlash => core.LegacySlash;
    private PromptPipeline? _pipeline;
    internal PromptPipeline Pipeline => _pipeline ??= new PromptPipeline(
        this, _catalog, core.Logger, new Lazy<LegacySlashRunner>(() => LegacySlash), Setup,
        optional.TurnChanges);
    internal void DisposePipeline() => _pipeline?.Dispose();
    // In-memory per-session scroll offsets only: rows are terminal-geometry
    // dependent and meaningless across a fresh terminal/reattach, so persistence
    // across process restarts is intentionally out of scope (decision for #37).
    private readonly Dictionary<string, int> _sessionScrollOffsets = new(StringComparer.Ordinal);
    private readonly Lock _connectionLock = new();
    private ReconnectStatus _connectionStatus = ReconnectStatus.Connected;
    private bool _pendingDisconnectNotice;
    private bool _pendingReconnectNotice;
    private SessionSwitchManager? _sessions;
    internal SessionSwitchManager Sessions => _sessions ??= new SessionSwitchManager(
        this,
        () =>
        {
            Pipeline.ClearQueue();
            _composer.Buffer.Clear();
        },
        RecallSessionScroll,
        RememberSessionScroll,
        ApplySessionTitle);
    private SessionTitleService? _titles;
    internal SessionTitleService Titles => _titles ??= new SessionTitleService(this, core.Logger);
    internal ThemeFileWatcher? _themeWatcher;

    /// <summary>Polls <c>~/.harbor/mascots</c> for live mascot pack reload.</summary>
    internal MascotDirectoryWatcher? _mascotWatcher;

    /// <summary>Set by the mascot watcher thread; drained on the frame thread.</summary>
    internal volatile bool _mascotReloadRequested;

    /// <summary>Themes-directory live-reload (#622) — the additive half of the
    /// theme axis: a theme is a file in <c>~/.harbor/themes</c>, so adding one
    /// edits no code. Mutually exclusive with <see cref="_themeWatcher" />, which
    /// watches the single <c>HARBOR_THEME_FILE</c> that takes precedence.</summary>
    internal ThemeDirectoryWatcher? _themeDirectoryWatcher;
    private ReplInputLoop? _input;
    internal ReplInputLoop Input => _input ??= new ReplInputLoop(this);
    private ReplCommandHost? _commands;
    internal ReplCommandHost Commands => _commands ??= new ReplCommandHost(this);
    private ReplLifecycle? _lifecycle;
    internal ReplLifecycle Lifecycle => _lifecycle ??= new ReplLifecycle(this);

    private SetupChecklistController? _setup;
    /// <summary>
    /// Setup-guide checklist (KILLER_FEATURES §2.7 Feature 9, issue #383):
    /// detection → completion snapshot → the modal overlay seated on
    /// <see cref="Screen.SetupChecklist" />, plus first-run gating.
    /// </summary>
    internal SetupChecklistController Setup => _setup ??= new SetupChecklistController(
        this,
        new SetupChecklistDetector(core.ConfigStore, core.AuthStore, optional.HealthCheck));

    private CellForgeOnboardingController? _onboarding;

    /// <summary>
    /// Interactive setup flow (issue #1248, slice 1): the
    /// <c>/setup</c> overlay (provider → key → model → agent) over
    /// <see cref="Screen.Dialog"/>, persisted to the config/auth stores.
    /// </summary>
    internal CellForgeOnboardingController Onboarding => _onboarding ??= new CellForgeOnboardingController(this);

    private CellForgeProviderAuthController? _providerAuth;

    /// <summary>Provider auth modal controller (<c>/providers</c>, <c>/auth set</c>).</summary>
    internal CellForgeProviderAuthController ProviderAuth => _providerAuth ??= new CellForgeProviderAuthController(this);

    internal void DrainProviderAuthUpdates() => _providerAuth?.DrainPendingUpdates();

    internal void LogProviderAuthBackgroundFailure(Exception ex) =>
        CellForgeReplRunnerLog.ProviderAuthBackgroundFailed(core.Logger, ex);

    // ── Internal accessors for the collaborators (G2 split seam): captured
    // ctor parameters are invisible outside this class, so the input loop,
    // command host and lifecycle reach them through these. IReplHost stays
    // frozen — test FakeHost/StubHost implementations keep compiling.
    internal IEventBus EventBus => core.EventBus;
    internal TerminalInputSource InputSource => screens.Input;
    /// <summary>Floating terminal attach/detach controller (issue #1491).</summary>
    internal FloatingTerminalController FloatingTerminal => screens.Screen.FloatingTerminal;
    /// <summary>Edge sheet state (issue #2376), owned by the screen and shared with the input loop.</summary>
    internal SheetOverlay Sheet => screens.Screen.Sheet;
    internal ITerminalModeController ModeController => modeController;
    internal ITerminalBackend Backend => screens.Backend;
    internal ILogger Log => core.Logger;
    internal IApprovalCoordinator Coordinator => screens.Coordinator;
    internal ScreenSession ScreenSession => screens.Session;
    internal ChatScreen Screen => screens.Screen;
    internal ChatScreenBridge Bridge => screens.Bridge;
    internal IAgent Agent => core.Agent;
    internal Session SessionModel => sessionModel;
    internal IConfigStore ConfigStore => core.ConfigStore;
    internal AuthStore AuthStore => core.AuthStore;
    internal IProviderHealthCheck? HealthCheck => optional.HealthCheck;
    internal IProviderRegistry ProviderRegistry => core.ProviderRegistry;
    ImageAttachmentStash? IReplHost.Attachments => _attachments;

    /// <summary>Leader chord hand-off for async slash commands: the chord resolves
    /// into catalog execution on the frame loop (async work can't run inside Bind actions).</summary>
    internal string? _leaderSlash;

    /// <summary>Leader digit hand-off: the quick-switch chord resolves into a
    /// session switch on the frame loop (async work can't run inside Bind actions).</summary>
    internal char? _quickSwitchChord;

    /// <summary>Theme live-reload hand-off: the watcher's poll timer thread
    /// writes the line, the frame loop drains and appends it — the bridge is
    /// touched from the frame thread only.</summary>
    internal volatile string? _themeReloadLine;

    /// <summary>
    /// Setup-checklist damage hand-off (issue #383): a completion detected off
    /// the frame thread stages the checklist box rect behind the pending flag;
    /// the frame loop applies it via <see cref="ScreenSession.Damage" /> — the
    /// diff engine's hint list is render-thread owned and must never be touched
    /// from the probe thread.
    /// </summary>
    internal volatile bool _setupChecklistDamagePending;

    /// <summary>Staged checklist box rect (read only after the pending flag).</summary>
    internal UIR.Rect _setupChecklistDamage;

    /// <summary>Inline-image protocol for this session (osc-sprint §1337):
    /// detected once at startup — kitty → APC, iTerm2/WezTerm/Konsole/mintty
    /// → OSC 1337, everything else keeps the text description card.</summary>
    internal readonly InlineImageKind _inlineImage = InlineImageProbe.Detect();

    /// <summary>Test seam: when false the Welcome-to-workspace swap is immediate.</summary>
    internal bool WelcomeTransitionEnabled { get; set; } = true;

    /// <summary>
    /// Fullscreen image zoom viewer (KILLER_FEATURES §2.7 Feature 12, issue
    /// #387). Seated on the z-stack by <c>Screen.SyncOverlays</c>; the host
    /// only opens it — zoom, dismiss and the input barrier live in the overlay
    /// and its layer, so no key can slip past to the agent while it is up.
    /// </summary>
    internal ImageViewerOverlay Images => Screen.ImageViewer;

    private SettingsWindow? _settingsWindow;
    private SettingsController? _settingsController;
    private SettingsWindowLayer? _settingsLayer;
    private bool _settingsModelsRequested;
    private volatile IReadOnlyList<string> _settingsModelChoices = Array.Empty<string>();
    private MascotPackCatalog? _mascotCatalog;
    private readonly Dictionary<string, MascotPack> _bakedMascotPacks = new(StringComparer.OrdinalIgnoreCase);
    private MascotPack? _activeMascotPack;
    private MascotPack _activePanelPack = MascotPack.BuiltIn;
    private MascotQuips? _mascotQuips;
    private SessionPickerOverlay? _sessionPicker;
    private SessionPickerOverlayLayer? _sessionPickerLayer;
    private readonly HashSet<string> _pinnedSessionIds = new(StringComparer.Ordinal);
    private ModelPickerOverlay? _modelPicker;
    private ModelPickerOverlayLayer? _modelPickerLayer;
    private IReadOnlyList<ModelPickerProviderInfo> _modelPickerProviders = Array.Empty<ModelPickerProviderInfo>();
    private HashSet<string> _modelPickerLocalProviders = new(StringComparer.OrdinalIgnoreCase);
    private int _modelPickerGeneration;

    private FilePickerView? _filePicker;
    private FilePickerOverlayLayer? _filePickerLayer;
    private int _filePickerReplaceStart = -1;
    private int _filePickerReplaceLength;

    /// <summary>@-mention file picker driven by <c>rg --files</c>.</summary>
    internal FilePickerView FilePicker => _filePicker ??= CreateFilePicker();

    internal FilePickerOverlayLayer FilePickerLayer =>
        _filePickerLayer ??= new FilePickerOverlayLayer(FilePicker);

    private FilePickerView CreateFilePicker() => new()
    {
        OnCommit = CommitFilePicker,
        PreviewProvider = ReadFilePreview,
    };

    internal async Task OpenFilePickerAsync(CancellationToken ct)
    {
        if (FilePicker.Visible
            || !_composer.Buffer.TryScanAutocomplete(out AutocompleteTrigger trigger)
            || trigger.Mode != AutocompleteMode.Reference)
        {
            return;
        }

        string directory = string.IsNullOrWhiteSpace(sessionModel.Directory)
            ? Environment.CurrentDirectory
            : sessionModel.Directory;
        Result<string> listed = await GhProcessRunner.RunAsync(
            "rg",
            ["--files", "--hidden", "--glob", "!.git/**", directory],
            TimeSpan.FromSeconds(20),
            ct,
            allowEmptyStdout: true).ConfigureAwait(false);
        IReadOnlyList<FilePickerItem> files = listed.IsSuccess
            ? FilePickerCatalog.ParseRgFiles(listed.Value, directory)
            : Array.Empty<FilePickerItem>();
        _filePickerReplaceStart = trigger.AnchorIndex;
        _filePickerReplaceLength = 1 + trigger.QueryLength;
        FilePicker.Show(files);
        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
    }

    private void CommitFilePicker(FilePickerItem item)
    {
        int length = _composer.Buffer.Length;
        int start = Math.Clamp(_filePickerReplaceStart, 0, length);
        int count = Math.Clamp(_filePickerReplaceLength, 0, length - start);
        _ = _composer.ReplaceBufferRange(start, count, "@" + item.Path + " ");
        _ = _replStore.Dispatch(new AppMsg.InputText(_composer.Buffer.SnapshotText()));
        _filePickerReplaceStart = -1;
        _filePickerReplaceLength = 0;
        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
    }

    private IReadOnlyList<string>? ReadFilePreview(FilePickerItem item)
    {
        try
        {
            string directory = string.IsNullOrWhiteSpace(sessionModel.Directory)
                ? Environment.CurrentDirectory
                : sessionModel.Directory;
            string path = Path.IsPathRooted(item.Path) ? item.Path : Path.Combine(directory, item.Path);
            var lines = new List<string>(16);
            foreach (string line in File.ReadLines(path))
            {
                lines.Add(line);
                if (lines.Count >= FilePickerView.MaxPreviewLines)
                {
                    break;
                }
            }

            return lines;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private ContextBreakdownOverlay? _contextBreakdown;
    private ContextBreakdownLayer? _contextBreakdownLayer;

    private TabContextMenu? _tabContextMenu;
    private TabContextMenuLayer? _tabContextMenuLayer;

    /// <summary>Right-click menu for a session tab (Close / Close others / Close all).</summary>
    internal TabContextMenu TabContextMenu => _tabContextMenu ??= new TabContextMenu();

    /// <summary>Overlay layer that paints the tab context menu.</summary>
    internal TabContextMenuLayer TabContextMenuLayer =>
        _tabContextMenuLayer ??= new TabContextMenuLayer(TabContextMenu);

    /// <summary>
    ///     Opens the session-tab context menu when the pointer is over a tab in
    ///     the top strip, expanded sidebar row, or legacy tab strip.
    /// </summary>
    internal bool TryOpenTabContextMenu(in MouseEvent mouse)
    {
        if (!Screen.Shell.SupportsShell && Screen.Tabs is { } legacyTabs)
        {
            UIR.Rect legacyRect = legacyTabs.Rect;
            if (legacyRect.Width > 0
                && legacyRect.Height > 0
                && legacyRect.Contains(mouse.Column, mouse.Row)
                && legacyTabs.HitTest(mouse.Column - legacyRect.X) is var tabIndex
                && tabIndex >= 0
                && tabIndex < legacyTabs.Strip.Tabs.Length)
            {
                TabContextMenu.Show(
                    legacyTabs.Strip.Tabs[tabIndex].SessionId.Value,
                    mouse.Column,
                    mouse.Row);
                return true;
            }
        }

        if (!Screen.Shell.SupportsShell)
        {
            return false;
        }

        if (Screen.Header is { IsVisible: true } header
            && header.Rect.Width > 0
            && header.Rect.Contains(mouse.Column, mouse.Row))
        {
            ShellSidebarHit hit = ShellSidebarView.HitTestHeader(
                header.Rect, header.HeaderState, mouse.Column, mouse.Row);
            if ((hit.Zone is ShellSidebarZone.Session or ShellSidebarZone.SessionClose)
                && hit.Id.Length > 0)
            {
                TabContextMenu.Show(hit.Id, mouse.Column, mouse.Row);
                return true;
            }
        }

        if (Screen.ShellSidebar is { IsVisible: true } sidebar
            && sidebar.Rect.Width > 0
            && sidebar.Rect.Contains(mouse.Column, mouse.Row))
        {
            ShellSidebarHit hit = ShellSidebarView.HitTest(
                sidebar.Rect,
                sidebar.DisplayMode,
                sidebar.ShellState,
                mouse.Column,
                mouse.Row,
                Screen.Shell.Config.ShowHints,
                Screen.Shell.Config.Side);
            if ((hit.Zone is ShellSidebarZone.Session or ShellSidebarZone.SessionClose)
                && hit.Id.Length > 0
                && IsOpenTab(hit.Id))
            {
                TabContextMenu.Show(hit.Id, mouse.Column, mouse.Row);
                return true;
            }
        }

        return false;
    }

    private bool IsOpenTab(string sessionId)
    {
        ImmutableArray<SessionTab> tabs = _replStore.State.Chat.TabStrip.Tabs;
        for (int i = 0; i < tabs.Length; i++)
        {
            if (string.Equals(tabs[i].SessionId.Value, sessionId, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Runs a chosen tab context-menu action against the tab strip.</summary>
    internal void ExecuteTabContextAction(TabContextAction action)
    {
        string sessionId = TabContextMenu.TargetSessionId;
        TabContextMenu.Hide();
        if (sessionId.Length == 0)
        {
            return;
        }

        switch (action)
        {
            case TabContextAction.Close:
                DispatchTabMessage(new ChatAppMsg.CloseTab(SessionId.Create(sessionId)));
                break;
            case TabContextAction.CloseOthers:
                DispatchTabMessage(new ChatAppMsg.CloseOtherTabs(SessionId.Create(sessionId)));
                break;
            case TabContextAction.CloseAll:
                DispatchTabMessage(new ChatAppMsg.CloseAllTabs());
                break;
        }

        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
    }

    /// <summary>Context-window breakdown modal (/context or click on ctx %).</summary>
    internal ContextBreakdownOverlay ContextBreakdown => _contextBreakdown ??= new ContextBreakdownOverlay();

    internal ContextBreakdownLayer ContextBreakdownLayer =>
        _contextBreakdownLayer ??= new ContextBreakdownLayer(ContextBreakdown);

    internal void OpenContextBreakdown()
    {
        _palette.Hide();
        int used = _status.TryGetContextTokens(out int usedTokens) ? usedTokens : 0;
        int window = _status.ContextWindow > 0
            ? _status.ContextWindow
            : Screen.Sidebar?.State.ContextWindow ?? 0;
        CostSnapshot cost = _replStore.State.Chat.Cost;
        if (used <= 0 && Screen.Sidebar is { } sidebar && sidebar.State.ContextTokens > 0)
        {
            used = (int)Math.Min(sidebar.State.ContextTokens, int.MaxValue);
        }

        if (used <= 0 && cost.ContextTokens > 0)
        {
            used = (int)Math.Min(cost.ContextTokens, int.MaxValue);
        }

        ContextBreakdown.Show(new ContextBreakdownData(
            ContextTokensUsed: used,
            ContextWindow: window,
            TokensIn: cost.TokensIn,
            TokensOut: cost.TokensOut,
            CacheRead: cost.TokensCacheRead,
            CacheWrite: cost.TokensCacheWrite,
            CostUsd: cost.CostUsd,
            MessageCount: _timeline.Count,
            IsCostUnpriced: cost.IsCostUnpriced));

        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
    }

    internal void CloseContextBreakdown()
    {
        if (ContextBreakdown.Visible)
        {
            ContextBreakdown.Hide();
            _replStore.DamageAll();
            _wake.Writer.TryWrite(null);
        }
    }

    private QueuedPromptDock? _queuedDock;

    /// <summary>Queued-prompt dock (Ctrl+X q / /queue).</summary>
    internal QueuedPromptDock QueuedDock => _queuedDock ??= CreateQueuedDock();

    /// <summary>True when the queue dock is open (lazy-safe for input barriers).</summary>
    internal bool IsQueuedDockOpen => _queuedDock is { IsOpen: true };

    private QueuedPromptDock CreateQueuedDock()
    {
        var dock = new QueuedPromptDock(_composer);
        dock.SetInjectHandler(text => Pipeline.InjectQueuedPrompt(text));
        dock.SetChangedHandler(() =>
        {
            Bridge.SetQueuedCount(_composer.QueuedCount);
            _wake.Writer.TryWrite(null);
        });
        return dock;
    }

    internal void OpenQueuedDock()
    {
        _palette.Hide();
        if (_composer.QueuedCount == 0)
        {
            Bridge.AppendSystemLine("queue is empty");
            _wake.Writer.TryWrite(null);
            return;
        }

        QueuedDock.Open();
        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
    }

    /// <summary>Interactive settings window (Ctrl+, / /settings).</summary>
    internal SettingsWindow Settings => _settingsWindow ??= CreateSettingsWindow();

    /// <summary>Overlay layer that paints and hit-tests the settings window.</summary>
    internal SettingsWindowLayer SettingsLayer => _settingsLayer ??= new SettingsWindowLayer(Settings);

    /// <summary>Grouped-by-project session picker overlay.</summary>
    internal SessionPickerOverlay SessionPicker => _sessionPicker ??= CreateSessionPicker();

    /// <summary>Overlay layer that paints the session picker.</summary>
    internal SessionPickerOverlayLayer SessionPickerLayer =>
        _sessionPickerLayer ??= new SessionPickerOverlayLayer(SessionPicker);

    private SettingsController SettingsControllerInstance =>
        _settingsController ??= CreateSettingsController();

    private SettingsController CreateSettingsController()
    {
        var controller = new SettingsController(new ConfigSettingsStore(core.ConfigStore));
        controller.Changed += ApplySettingsChanged;
        return controller;
    }

    private SettingsWindow CreateSettingsWindow()
    {
        MascotPackCatalog catalog = LoadMascotCatalog();
        SettingsContext context = BuildMascotSettingsContext(catalog);
        return new SettingsWindow(SettingsControllerInstance, context);
    }

    private IReadOnlyList<SettingsPanelOption> BuildSettingsPanelOptions()
    {
        IReadOnlyList<IPanelProvider> all = Panels.Registry.All;
        var panels = new List<SettingsPanelOption>(all.Count);
        for (int i = 0; i < all.Count; i++)
        {
            panels.Add(new SettingsPanelOption(all[i].Id, all[i].Title));
        }

        return panels;
    }

    private SettingsContext BuildMascotSettingsContext(MascotPackCatalog catalog)
    {
        var packIds = new List<string>(catalog.Packs.Count);
        var locales = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (MascotPackConfig pack in catalog.Packs)
        {
            packIds.Add(pack.Id);
            foreach (string locale in pack.Quips.Keys)
            {
                _ = locales.Add(locale);
            }
        }

        var providerChoices = new List<string>();
        foreach (ProviderId provider in core.ProviderRegistry.GetRegisteredProviderIds())
        {
            if (!string.IsNullOrWhiteSpace(provider.Value)
                && !providerChoices.Contains(provider.Value, StringComparer.OrdinalIgnoreCase))
            {
                providerChoices.Add(provider.Value);
            }
        }
        providerChoices.Sort(StringComparer.OrdinalIgnoreCase);

        var agentChoices = new List<string>();
        foreach (AgentDefinition definition in core.AgentRegistry.GetAllAgents())
        {
            string name = definition.Name.Value;
            if (!string.IsNullOrWhiteSpace(name) && !agentChoices.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                agentChoices.Add(name);
            }
        }
        agentChoices.Sort(StringComparer.OrdinalIgnoreCase);

        return new SettingsContext(
            sessionModel.Model,
            sessionModel.ProviderId,
            sessionModel.Agent)
        {
            MascotPacks = packIds,
            QuipLocales = new List<string>(locales),
            ProviderChoices = providerChoices,
            ModelChoices = _settingsModelChoices,
            AgentChoices = agentChoices,
            Panels = BuildSettingsPanelOptions(),
            ApplySessionValue = ApplySettingsSessionValue,
            OpenModelPicker = () =>
            {
                TaskFireAndForget.Forget(
                    OpenModelPickerAsync(CancellationToken.None),
                    ex => CellForgeReplRunnerLog.ModelPickerLoadFailed(core.Logger, ex));
                return true;
            },
        };
    }

    private void RequestSettingsModelChoices()
    {
        if (_settingsModelsRequested)
        {
            return;
        }

        _settingsModelsRequested = true;
        TaskFireAndForget.Forget(
            LoadSettingsModelChoicesAsync(),
            ex => CellForgeReplRunnerLog.SettingsModelChoicesFailed(core.Logger, ex));
    }

    private async Task LoadSettingsModelChoicesAsync()
    {
        Result<IReadOnlyList<ModelInfo>> loaded =
            await core.ProviderRegistry.GetAllModelsAsync(CancellationToken.None).ConfigureAwait(false);
        if (loaded.IsFailure)
        {
            _settingsModelsRequested = false;
            return;
        }

        var models = new List<string>();
        foreach (ModelInfo model in loaded.Value)
        {
            if (string.IsNullOrWhiteSpace(model.ProviderId) || string.IsNullOrWhiteSpace(model.Id))
            {
                continue;
            }

            string canonical = model.ProviderId + "/" + model.Id;
            if (!models.Contains(canonical, StringComparer.OrdinalIgnoreCase))
            {
                models.Add(canonical);
            }
        }

        models.Sort(StringComparer.OrdinalIgnoreCase);
        _settingsModelChoices = models;
        if (_settingsWindow is not null)
        {
            _settingsWindow.UpdateModelChoices(models);
            _replStore.DamageAll();
            _wake.Writer.TryWrite(null);
        }
    }

    private sealed record SettingsSessionEdit(
        string Provider,
        string Model,
        string Agent,
        string CanonicalModel,
        Action<HarborConfig> Apply,
        bool SessionConfig,
        AgentDefinition? AgentDefinition);

    private Result<SettingsSessionValues> ApplySettingsSessionValue(string id, string value)
    {
        if (core.Agent.IsRunning())
        {
            return Result.Failure<SettingsSessionValues>(
                "Agent is busy — wait for completion or press Esc / Ctrl+C to abort.");
        }

        string trimmed = value.Trim();
        AgentDefinition? currentAgent =
            core.AgentRegistry.GetAgent(AgentName.Create(sessionModel.Agent)).GetValueOrDefault();

        if (string.Equals(id, "model", StringComparison.Ordinal))
        {
            return ResolveSettingsModel(trimmed)
                .Bind(reference =>
                {
                    string canonical = reference.ToString();
                    return ConfigValueSetter.Decide("model", canonical)
                        .Map(apply => new SettingsSessionEdit(
                            reference.ProviderId.Value,
                            reference.ModelId,
                            sessionModel.Agent,
                            canonical,
                            apply,
                            SessionConfig: true,
                            currentAgent));
                })
                .Bind(ApplySettingsEdit);
        }

        if (string.Equals(id, "provider", StringComparison.Ordinal))
        {
            return ProviderId.TryCreate(trimmed)
                .Bind(provider => ModelRef.Qualify(provider.Value, sessionModel.Model)
                    .Bind(qualified => ConfigValueSetter.Decide("provider", provider.Value)
                        .Map(apply => new SettingsSessionEdit(
                            provider.Value,
                            qualified.ModelId,
                            sessionModel.Agent,
                            qualified.ToString(),
                            apply,
                            SessionConfig: true,
                            currentAgent))))
                .Bind(ApplySettingsEdit);
        }

        if (string.Equals(id, "agent", StringComparison.Ordinal))
        {
            return AgentName.TryCreate(trimmed)
                .Bind(agent => core.AgentRegistry.GetAgent(agent)
                    .Bind(definition => ConfigValueSetter.Decide("agent", definition.Name.Value)
                        .Map(apply => new SettingsSessionEdit(
                            sessionModel.ProviderId,
                            sessionModel.Model,
                            definition.Name.Value,
                            string.Empty,
                            apply,
                            SessionConfig: false,
                            definition))))
                .Bind(ApplySettingsEdit);
        }

        return Result.Failure<SettingsSessionValues>("Unknown setting");
    }

    private Result<SettingsSessionValues> ApplySettingsEdit(SettingsSessionEdit edit)
    {
        Action<HarborConfig> apply = edit.Apply;
        Result updated = core.ConfigStore.UpdateAsync(c =>
        {
            apply(c);
            if (edit.SessionConfig)
            {
                c.Provider = edit.Provider;
                c.Model = edit.CanonicalModel;
            }
            return c;
        }, CancellationToken.None).ConfigureAwait(false).GetAwaiter().GetResult();
        if (updated.IsFailure)
        {
            return updated.ConvertFailure<SettingsSessionValues>();
        }

        if (edit.SessionConfig)
        {
            string canonical = edit.Provider + "/" + edit.Model;
            _status.Model = canonical;
            if (Screen.Sidebar is { } sidebar)
            {
                int window = Lifecycle.ResolveContextWindowAsync(edit.Provider, edit.Model, CancellationToken.None)
                    .ConfigureAwait(false).GetAwaiter().GetResult();
                sidebar.State = sidebar.State with
                {
                    Model = canonical,
                    ContextWindow = window,
                    Agent = edit.Agent,
                };
            }

            _selection.Clear();
            if (edit.AgentDefinition is { } agentDefinition)
            {
                sessionModel = sessionModel with { ProviderId = edit.Provider, Model = edit.Model };
                core.Agent.Initialize(sessionModel, agentDefinition.WithModel(edit.Model, edit.Provider));
                _ = _replStore.Dispatch(new ChatAppMsg.ConfigureRuntime(
                    sessionModel.Model, sessionModel.ProviderId, sessionModel.Agent));
            }
        }
        else if (edit.AgentDefinition is { } agentDefinition)
        {
            sessionModel = sessionModel with { Agent = edit.Agent };
            core.Agent.Initialize(sessionModel, agentDefinition);
            _ = _replStore.Dispatch(new ChatAppMsg.ConfigureRuntime(
                sessionModel.Model, sessionModel.ProviderId, sessionModel.Agent));
            if (Screen.Sidebar is { } sidebar)
            {
                sidebar.State = sidebar.State with { Agent = edit.Agent };
            }

            _selection.Clear();
        }

        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
        return Result.Success(new SettingsSessionValues(
            sessionModel.Model, sessionModel.ProviderId, sessionModel.Agent));
    }

    private Result<ModelRef> ResolveSettingsModel(string trimmed)
    {
        if (ModelRef.TryParse(trimmed) is { IsSuccess: true, Value: var parsed }
            && IsRegisteredProvider(parsed.ProviderId.Value))
        {
            return Result.Success(parsed);
        }

        return ModelRef.Qualify(sessionModel.ProviderId, trimmed);
    }

    private bool IsRegisteredProvider(string providerId)
    {
        foreach (ProviderId registered in core.ProviderRegistry.GetRegisteredProviderIds())
        {
            if (string.Equals(registered.Value, providerId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal MascotPackCatalog LoadMascotCatalog()
    {
        if (_mascotCatalog is not null)
        {
            return _mascotCatalog;
        }

        Result<MascotPackCatalog> loaded = MascotPackLoader.LoadDirectory();
        _mascotCatalog = loaded.IsSuccess ? loaded.Value : MascotPackCatalog.Empty;
        return _mascotCatalog;
    }

    /// <summary>Drops cached catalog and baked packs so the next resolve reads disk again.</summary>
    internal void InvalidateMascotCatalog()
    {
        _mascotCatalog = null;
        _bakedMascotPacks.Clear();
    }

    /// <summary>Re-reads <c>~/.harbor/mascots</c> and re-applies the active mascot in place.</summary>
    internal void ReloadMascotCatalog()
    {
        InvalidateMascotCatalog();
        MascotPackCatalog catalog = LoadMascotCatalog();
        if (_settingsWindow is not null)
        {
            _settingsWindow.UpdateContext(BuildMascotSettingsContext(catalog));
        }

        // A live agent may rewrite config.json (for example to select
        // custom:<slug>) along with the pack file; reload the persisted
        // settings before applying so the new mascot appears without restart.
        _ = Settings.Controller.Reload();
        ApplyMascotSettings(Settings.Controller.Current);
        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
    }

    internal MascotPack ResolveMascotPack(string packId)
    {
        if (string.IsNullOrWhiteSpace(packId)
            || string.Equals(packId, MascotPack.BuiltInId, StringComparison.OrdinalIgnoreCase))
        {
            return MascotPack.BuiltIn;
        }

        if (_bakedMascotPacks.TryGetValue(packId, out var cached))
        {
            return cached;
        }

        MascotPackCatalog catalog = LoadMascotCatalog();
        foreach (MascotPackConfig config in catalog.Packs)
        {
            if (!string.Equals(config.Id, packId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Result<MascotPack> baked = MascotPackAdapter.Bake(config);
            if (baked.IsFailure)
            {
                return MascotPack.BuiltIn;
            }

            _bakedMascotPacks[packId] = baked.Value;
            return baked.Value;
        }

        return MascotPack.BuiltIn;
    }

    /// <summary>Resolves the requested candidate, supporting <c>custom:&lt;id&gt;</c> and legacy <c>mascotPack</c>.</summary>
    internal MascotPack ResolveActiveMascotPack(UiSettings current)
    {
        string candidate = UiSettings.NormalizeMascotCandidate(current.MascotCandidate);
        if (candidate.StartsWith("custom:", StringComparison.OrdinalIgnoreCase))
        {
            return ResolveMascotPack(candidate["custom:".Length..]);
        }

        return MascotPack.ForCandidateName(candidate);
    }

    internal MascotQuips MascotQuipsEngine =>
        _mascotQuips ??= new MascotQuips(MascotQuipMode.Off, "auto", MascotPack.BuiltIn, TimeProvider.System);

    internal void ApplyMascotSettings(UiSettings current)
    {
        string configured = UiSettings.NormalizeMascotCandidate(current.MascotCandidate);
        bool custom = configured.StartsWith("custom:", StringComparison.OrdinalIgnoreCase);
        MascotPack pack = custom ? ResolveActiveMascotPack(current) : MascotPack.ForCandidateName(configured);
        _activeMascotPack = pack;
        MascotQuips engine = MascotQuipsEngine;
        engine.Update(current.Quips, current.QuipLocale, pack);
        MascotMode effectiveMode = current.Mascot == MascotMode.Auto
            ? MascotModeEnv.ResolveAuto()
            : current.Mascot;
        bool threeDMode = effectiveMode is MascotMode.Panel or MascotMode.Kitty;
        bool kittyMode = effectiveMode == MascotMode.Kitty;
        MascotPack panelPack = pack.IsBuiltIn
            ? threeDMode ? pack : MascotPack.BuiltIn
            : pack;
        _activePanelPack = panelPack;
        if (Screen.Mascot is { } mascot)
        {
            mascot.Pack = panelPack;
            mascot.Candidate = panelPack.ThreeDCandidate;
            mascot.Quips = engine;
            mascot.ShowQuipBubble = engine.IsEnabled;
            mascot.Images = ScreenSession.Images;
            mascot.KittyMode = kittyMode;
            mascot.ArtStyle = current.MascotStyle;
        }

        Screen.Status.FooterPack = threeDMode && pack.IsBuiltIn ? panelPack : pack;
        Screen.Status.FooterMascotEnabled = Screen.Mascot is null
            || !threeDMode
            || !Screen.Mascot.IsThreeD
            || Screen.Mascot.Rect.Height <= 0;
        Screen.Timeline.Welcome.Pack = panelPack;
        Screen.Timeline.Welcome.Quips = engine;
        Screen.Timeline.Welcome.Images = ScreenSession.Images;
        Screen.Timeline.Welcome.KittyMode = kittyMode;
        Screen.Timeline.Welcome.ArtStyle = current.MascotStyle;
        Screen.Timeline.Welcome.Backdrop = current.WelcomeBackdrop;
        Bridge.Quips = engine;
        if (Screen.Timeline.Welcome.ModelLine.Length > 0)
        {
            EnableWelcomeSplash(Screen.Timeline.Welcome.ModelLine);
        }
    }

    private void ArmMascotWatcher()
    {
        if (_mascotWatcher is not null)
            return;
        _mascotWatcher = new MascotDirectoryWatcher(
            MascotPackLoader.DefaultDirectory,
            () =>
            {
                _mascotReloadRequested = true;
                _wake.Writer.TryWrite(null);
            },
            Path.Combine(HarborPaths.GetHarborHome(), "config.json"));
    }

    internal void EnableWelcomeSplash(string modelLine)
    {
        WelcomeSplashPanel welcome = Screen.Timeline.Welcome;
        welcome.Enabled = true;
        welcome.Banner = $"Harbor — modular AI coding agent [{Harbor.App.Cli.Hosting.TuiMode.CellForgeId}]";
        welcome.ModelLine = modelLine;
        welcome.Pack = _activePanelPack;
        welcome.Quips = MascotQuipsEngine;
        UiSettings current = Settings.Controller.Current;
        welcome.ArtStyle = current.MascotStyle;
        welcome.Backdrop = current.WelcomeBackdrop;
        WelcomeStagePanel stage = Screen.Timeline.Stage;
        stage.InputCard.ModelLine = modelLine;
        stage.ArtStyle = current.MascotStyle;
        stage.SceneId = ResolvedWelcomeScene;
        ApplyWelcomeStageLayers(current);

        _ = MascotQuipsEngine.OnWelcome();
    }

    internal void NotifyMascotQuip(MascotQuipEvent evt, int count = 0)
    {
        _ = MascotQuipsEngine.Trigger(evt, count);
        _wake.Writer.TryWrite(null);
    }

    internal void Boop()
    {
        if (Screen.Mascot is { } mascot)
        {
            mascot.Boop();
        }
        else
        {
            _ = MascotQuipsEngine.OnBoop();
            _status.SignalMascot(MascotReaction.SuccessBounce);
        }

        _wake.Writer.TryWrite(null);
    }

    /// <summary><c>/boop</c>: boop reaction plus the Deal With It glasses easter egg.</summary>
    internal void BoopCommand()
    {
        long now = Environment.TickCount64;
        if (Screen.Mascot is { } mascot)
        {
            mascot.NowMs = now;
            mascot.BoopCommand();
        }
        _ = MascotQuipsEngine.OnDealWithIt();

        WelcomeSplashPanel welcome = Screen.Timeline.Welcome;
        if (welcome.Visible && welcome.IsThreeD)
        {
            welcome.BoopCommand(now);
        }

        if (Screen.Mascot is null)
        {
            _ = MascotQuipsEngine.OnBoop();
            _status.SignalMascot(MascotReaction.SuccessBounce);
        }

        _wake.Writer.TryWrite(null);
    }

    internal bool TryHandleMascotClick(int column, int row)
    {
        WelcomeSplashPanel welcome = Screen.Timeline.Welcome;
        if (welcome.Visible
            && welcome.MascotRect.Width > 0
            && welcome.MascotRect.Height > 0
            && welcome.MascotRect.Contains(column, row))
        {
            if (welcome.IsThreeD)
            {
                long now = Environment.TickCount64;
                _ = welcome.HandleClick(column, row, now);
                if (Screen.Mascot is { } panel && panel.IsThreeD)
                {
                    panel.NowMs = now;
                    _ = panel.BoopAt(column, row);
                }
                else
                {
                    _ = MascotQuipsEngine.OnBoop();
                    _status.SignalMascot(MascotReaction.SuccessBounce);
                }

                _wake.Writer.TryWrite(null);
            }
            else
            {
                Boop();
            }

            return true;
        }

        if (Screen.Mascot is { } mascot
            && mascot.IsVisible
            && mascot.Rect.Width > 0
            && mascot.Rect.Height > 0
            && mascot.Rect.Contains(column, row))
        {
            if (mascot.IsThreeD)
            {
                mascot.NowMs = Environment.TickCount64;
                _ = mascot.BoopAt(column, row);
                if (mascot.DealWithItActive)
                    _ = MascotQuipsEngine.OnDealWithIt();
                _wake.Writer.TryWrite(null);
            }
            else
            {
                Boop();
            }

            return true;
        }

        UIR.Rect status = Screen.Status.Rect;
        if (status.Width > 0
            && status.Height > 0
            && status.Contains(column, row)
            && column >= status.Right - 16)
        {
            Boop();
            return true;
        }

        return false;
    }

    private SessionPickerOverlay CreateSessionPicker()
    {
        var picker = new SessionPickerOverlay { ShowHints = Settings.Controller.Current.Hints };
        picker.OnOpen = entry => TaskFireAndForget.Forget(
            Sessions.SwitchToSessionAsync(entry.SessionId, CancellationToken.None),
            ex => CellForgeReplRunnerLog.SessionPickerOpenFailed(core.Logger, ex));
        picker.OnRename = (entry, title) => TaskFireAndForget.Forget(
            Sessions.RenameSessionAsync(entry.SessionId, title, CancellationToken.None),
            ex => CellForgeReplRunnerLog.SessionPickerOpenFailed(core.Logger, ex));
        picker.OnDelete = entry => TaskFireAndForget.Forget(
            Sessions.DeleteSessionAsync(entry, CancellationToken.None),
            ex => CellForgeReplRunnerLog.SessionPickerOpenFailed(core.Logger, ex));
        picker.OnNew = () => TaskFireAndForget.Forget(
            Sessions.CreateSessionFromPickerAsync(CancellationToken.None),
            ex => CellForgeReplRunnerLog.SessionPickerOpenFailed(core.Logger, ex));
        picker.OnRetry = () => TaskFireAndForget.Forget(
            Sessions.TryOpenSessionPickerAsync(CancellationToken.None),
            ex => CellForgeReplRunnerLog.SessionPickerOpenFailed(core.Logger, ex));
        picker.OnPreviewRequested = entry => TaskFireAndForget.Forget(
            Sessions.LoadSessionPreviewAsync(entry, CancellationToken.None),
            ex => CellForgeReplRunnerLog.SessionPickerOpenFailed(core.Logger, ex));
        picker.OnPin = entry =>
        {
            ToggleSessionPin(entry.SessionId);
            _replStore.DamageAll();
            _wake.Writer.TryWrite(null);
        };
        return picker;
    }

    internal bool IsAwaitingApproval => _status.Mode == StatusBarMode.AwaitingApproval;

    internal bool IsSessionPinned(string sessionId) => _pinnedSessionIds.Contains(sessionId);

    internal void ToggleSessionPin(string sessionId)
    {
        if (string.IsNullOrEmpty(sessionId))
        {
            return;
        }

        if (!_pinnedSessionIds.Remove(sessionId))
        {
            _pinnedSessionIds.Add(sessionId);
        }
    }

    /// <summary>Unified model picker (/model, Ctrl+M, later Settings Model row).</summary>
    internal ModelPickerOverlay ModelPicker => _modelPicker ??= CreateModelPicker();

    /// <summary>Overlay layer that paints and hit-tests the model picker.</summary>
    internal ModelPickerOverlayLayer ModelPickerLayer =>
        _modelPickerLayer ??= new ModelPickerOverlayLayer(ModelPicker);

    private ModelPickerOverlay CreateModelPicker()
    {
        var picker = new ModelPickerOverlay { ShowHints = Settings.Controller.Current.Hints };
        picker.OnSelect = selected => TaskFireAndForget.Forget(
            ApplyModelPickerSelectionAsync(selected),
            ex => CellForgeReplRunnerLog.ModelPickerSwitchFailed(core.Logger, ex));
        picker.OnRetry = () => TaskFireAndForget.Forget(
            LoadModelPickerAsync(CancellationToken.None),
            ex => CellForgeReplRunnerLog.ModelPickerLoadFailed(core.Logger, ex));
        return picker;
    }

    internal async Task OpenModelPickerAsync(CancellationToken ct)
    {
        if (core.Agent.IsRunning())
        {
            Bridge.AppendSystemLine("⚠ Agent is busy — wait for completion or press Esc / Ctrl+C to abort.");
            _wake.Writer.TryWrite(null);
            return;
        }

        _palette.Hide();
        if (SessionPicker.Visible)
        {
            SessionPicker.Hide();
        }

        _modelPickerProviders = await BuildModelPickerProvidersAsync(ct).ConfigureAwait(false);
        var local = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _modelPickerProviders.Count; i++)
        {
            if (_modelPickerProviders[i].IsLocal)
            {
                local.Add(_modelPickerProviders[i].Id);
            }
        }

        _modelPickerLocalProviders = local;
        _modelPickerGeneration++;
        ModelPicker.ShowLoading(_modelPickerProviders, sessionModel.ProviderId, sessionModel.Model);
        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
        await LoadModelPickerAsync(ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<ModelPickerProviderInfo>> BuildModelPickerProvidersAsync(CancellationToken ct)
    {
        IReadOnlyDictionary<string, bool> keys;
        Result<IReadOnlyDictionary<string, bool>> listed = await core.AuthStore.ListApiKeysAsync(ct).ConfigureAwait(false);
        if (listed.IsSuccess)
        {
            keys = listed.Value;
        }
        else
        {
            Bridge.AppendSystemLine($"! Could not read provider keys: {listed.Error}");
            keys = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        }

        var providers = new List<ModelPickerProviderInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ProviderPresets.Preset preset in ProviderPresets.All)
        {
            if (!seen.Add(preset.Id))
            {
                continue;
            }

            bool local = !preset.RequiresApiKey;
            bool hasKey = local || (keys.TryGetValue(preset.Id, out bool present) && present);
            providers.Add(new ModelPickerProviderInfo(preset.Id, preset.DisplayName, preset.RequiresApiKey, hasKey, local));
        }

        foreach (ProviderId pid in core.ProviderRegistry.GetRegisteredProviderIds())
        {
            if (string.IsNullOrWhiteSpace(pid.Value) || !seen.Add(pid.Value))
            {
                continue;
            }

            providers.Add(new ModelPickerProviderInfo(pid.Value, pid.Value, false, true, false));
        }

        return providers;
    }

    private async Task LoadModelPickerAsync(CancellationToken ct)
    {
        int generation = _modelPickerGeneration;
        ModelPicker.ShowLoading(_modelPickerProviders, sessionModel.ProviderId, sessionModel.Model);
        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);

        Result<IReadOnlyList<ModelInfo>> loaded =
            await core.ProviderRegistry.GetAllModelsAsync(ct).ConfigureAwait(false);
        if (generation != _modelPickerGeneration || !ModelPicker.Visible)
        {
            return;
        }

        if (loaded.IsFailure)
        {
            ModelPicker.ShowError(loaded.Error, _modelPickerProviders, sessionModel.ProviderId, sessionModel.Model);
            _replStore.DamageAll();
            _wake.Writer.TryWrite(null);
            return;
        }

        var models = new List<ModelPickerModel>(loaded.Value.Count);
        foreach (ModelInfo model in loaded.Value)
        {
            bool local = _modelPickerLocalProviders.Contains(model.ProviderId);
            ModelCatalogDisplayRow row = ModelCatalogDisplay.Project(model, local);
            models.Add(new ModelPickerModel(
                row.ModelId,
                row.ProviderId,
                row.DisplayName,
                row.ContextWindow,
                row.PriceText,
                row.IsFree,
                row.IsLocalProvider));
        }

        ModelPicker.Show(models, _modelPickerProviders, sessionModel.ProviderId, sessionModel.Model);
        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
    }

    private async Task ApplyModelPickerSelectionAsync(ModelPickerModel picked)
    {
        string providerId = picked.ProviderId;
        string modelId = picked.ModelId;
        string canonicalModel = picked.CanonicalId;

        Result result = await core.ConfigStore.UpdateAsync(c =>
        {
            c.Provider = providerId;
            c.Model = canonicalModel;
            return c;
        }, CancellationToken.None).ConfigureAwait(false);

        if (result.IsSuccess)
        {
            Bridge.AppendSystemLine($"✓ Model switched to {canonicalModel}");
            _status.Model = canonicalModel;
            if (Screen.Sidebar is { } sb)
            {
                sb.State = sb.State with
                {
                    Model = canonicalModel,
                    ContextWindow = await Lifecycle.ResolveContextWindowAsync(providerId, modelId, CancellationToken.None).ConfigureAwait(false),
                };
            }

            _selection.Clear();
            var agentDef = core.AgentRegistry.GetAgent(AgentName.Create(sessionModel.Agent));
            if (agentDef.IsSuccess)
            {
                sessionModel = sessionModel with { ProviderId = providerId, Model = modelId };
                core.Agent.Initialize(sessionModel, agentDef.Value.WithModel(modelId, providerId));
                _ = _replStore.Dispatch(new ChatAppMsg.ConfigureRuntime(modelId, providerId, sessionModel.Agent));
            }
            else
            {
                Bridge.AppendSystemLine($"! Model saved, but active agent rebind failed: {agentDef.Error}");
            }
        }
        else
        {
            Bridge.AppendSystemLine($"✗ Failed: {result.Error}");
        }

        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
    }

    Task IModelPickerHost.OpenModelPickerAsync(CancellationToken ct) => OpenModelPickerAsync(ct);

    internal void OpenSettings()
    {
        _palette.Hide();
        if (SessionPicker.Visible)
        {
            SessionPicker.Hide();
        }

        _providerAuth?.CloseIfVisible();
        Settings.Open();
        RequestSettingsModelChoices();
        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
    }

    internal void ToggleSettings()
    {
        if (Settings.Visible)
        {
            Settings.Close();
        }
        else
        {
            OpenSettings();
            return;
        }

        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
    }

    void ISettingsOverlayHost.OpenSettings() => OpenSettings();
    void ISettingsOverlayHost.ToggleSettings() => ToggleSettings();

    internal void CycleTheme()
    {
        UiSettings current = Settings.Controller.Current;
        IReadOnlyList<string> choices = UiSettings.ThemeChoices;
        int index = -1;
        for (int i = 0; i < choices.Count; i++)
        {
            if (string.Equals(choices[i], current.Theme, StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                break;
            }
        }

        string next = choices[(index + 1) % choices.Count];
        Bridge.AppendSystemLine(Settings.Controller.Update(current with { Theme = next })
            ? $"theme: {next}"
            : $"! theme: {Settings.Controller.LastError}");
        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
    }

    private bool _shellCollapsed;
    private SidebarMode _shellLastMode = SidebarMode.Auto;
    private bool _shellSidebarFocused;
    private bool _shellSearchFocused;
    private string _shellQuery = string.Empty;
    private int _shellSelectedIndex = -1;
    private string? _shellRenameSessionId;
    private string _shellRenameDraft = string.Empty;
    private string? _shellDeleteArmedSessionId;
    private string _shellHint = string.Empty;
    private string _shellActiveIcon = "sessions";
    private int _shellPreviewWidth;
    private int _contextPreviewWidth;
    private int _panelPreviewWidth;
    private long _lastShellBorderPressMs = long.MinValue;
    private int _lastShellBorderCol = -1;
    private long _lastContextBorderPressMs = long.MinValue;
    private int _lastContextBorderCol = -1;

    internal bool ShellSidebarFocused => _shellSidebarFocused;
    internal bool ShellSearchFocused => _shellSearchFocused;
    internal bool IsShellSessionRenaming => _shellRenameSessionId is not null;
    internal bool HasArmedShellSessionDelete => _shellDeleteArmedSessionId is not null;
    internal bool HasShellSessionSelection => SelectedShellSession(out _) is not null;
    private bool _shellPanelKeyFocus;
    internal bool ShellPanelFocused =>
        _shellPanelKeyFocus
        && _panels is not null
        && _replStore.State.Ui.FocusedPanelId is { Length: > 0 };

    private static string PanelFocusedHint(string title) =>
        $"Panel focused: {title} · Esc close · Tab back";

    private string? _lastShellPanelId;

    /// <summary>Clears keyboard focus from the sidebar and panel back to the composer.</summary>
    internal void ReturnFocusToComposer()
    {
        _shellPanelKeyFocus = false;
        ExitShellSidebarFocus();
        if (_replStore.State.Ui.FocusedPanelId is not null)
        {
            _replStore.Dispatch(new AppMsg.FocusPanel(null));
        }

        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
    }

    /// <summary>
    /// Moves keyboard focus to the active panel winner. Returns false when no
    /// panel is open.
    /// </summary>
    internal bool TryFocusShellPanel()
    {
        if (_panels is null)
        {
            return false;
        }

        IPanelProvider? active = PanelArbiter.ResolveActive(_panels.Registry, _replStore.State);
        if (active is null)
        {
            return false;
        }

        if (_replStore.State.Ui.FocusedPanelId != active.Id)
        {
            _replStore.Dispatch(new AppMsg.FocusPanel(active.Id));
        }

        _shellSidebarFocused = false;
        _shellSearchFocused = false;
        _shellPanelKeyFocus = true;
        _lastShellPanelId = active.Id;
        _shellActiveIcon = "panels";
        _shellHint = PanelFocusedHint(active.Title);
        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
        return true;
    }

    /// <summary>Leaves panel focus without closing the panel; composer owns input again.</summary>
    internal void ExitShellPanelFocus()
    {
        _shellPanelKeyFocus = false;
        if (_replStore.State.Ui.FocusedPanelId is not null)
        {
            _replStore.Dispatch(new AppMsg.FocusPanel(null));
        }

        _shellHint = string.Empty;
        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
    }

    /// <summary>Routes a key to the focused panel provider; false falls through to the host.</summary>
    internal bool RouteFocusedPanelKey(UiKey key)
    {
        if (_panels is null || !ShellPanelFocused)
        {
            return false;
        }

        bool consumed = ChatScreenPanelDock.RoutePanelKey(
            _panels.Registry,
            _replStore.State,
            key,
            _panelServices,
            ScreenSession.CurrentCols,
            ScreenSession.CurrentRows,
            Screen.Shell.SupportsShell ? Screen.Shell.Config : null);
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
        if (_panels is null)
        {
            return;
        }

        IPanelProvider? active = PanelArbiter.ResolveActive(_panels.Registry, _replStore.State);
        if (active is null)
        {
            _shellPanelKeyFocus = false;
            _shellHint = string.Empty;
            return;
        }

        if (ShellPanelFocused)
        {
            _shellHint = PanelFocusedHint(active.Title);
        }
    }

    internal void ToggleSidebar()
    {
        if (Screen.Shell.SupportsShell)
        {
            SidebarMode mode = Screen.Shell.Config.Mode;
            if (mode is SidebarMode.Always or SidebarMode.Rail)
            {
                _shellCollapsed = !_shellCollapsed;
                _shellHint = _shellCollapsed ? "Sidebar: icon rail" : "Sidebar: expanded";
            }
            else if (mode == SidebarMode.Hidden)
            {
                UiSettings offSettings = Settings.Controller.Current;
                UiSettings restored = (offSettings with
                {
                    Sidebar = SidebarMode.Always,
                    Sessions = ShellSessionsStyle.List,
                }).NormalizeShell();
                _shellCollapsed = false;
                if (Settings.Controller.Update(restored))
                {
                    _shellHint = restored.SidebarSide == SidebarSide.Right
                        ? "Sidebar: right"
                        : "Sidebar: left";
                }
                else
                {
                    _shellHint = "Sidebar: off";
                }
            }
            else
            {
                _shellHint = "Sidebar: top strip";
            }

            _replStore.DamageAll();
            _frameDirtySeq++;
            _wake.Writer.TryWrite(null);
            return;
        }

        UiSettings current = Settings.Controller.Current;
        SidebarMode next = current.Sidebar == SidebarMode.Hidden ? SidebarMode.Always : SidebarMode.Hidden;
        UiSettings updated = (current with { Sidebar = next }).NormalizeShell();
        Bridge.AppendSystemLine(Settings.Controller.Update(updated)
            ? $"sidebar: {UiSettings.ToWire(next)}"
            : $"! sidebar: {Settings.Controller.LastError}");
        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
    }

    internal void SetShellCollapsed(bool collapsed) => _shellCollapsed = collapsed;

    internal void SetShellWidthPreview(int width) => _shellPreviewWidth = width;

    internal void ClearShellWidthPreview() => _shellPreviewWidth = 0;

    internal void SetContextWidthPreview(int width) => _contextPreviewWidth = width;

    internal void ClearContextWidthPreview() => _contextPreviewWidth = 0;

    internal void SetPanelWidthPreview(int width) => _panelPreviewWidth = width;

    internal void ClearPanelWidthPreview() => _panelPreviewWidth = 0;

    /// <summary>Toggles the right context sidebar between expanded and compact rail.</summary>
    internal void ToggleContextSidebar()
    {
        if (!Screen.Shell.SupportsShell)
        {
            return;
        }

        bool next = !Screen.Shell.Config.ContextCollapsed;
        SetContextSidebarCollapsed(next);
        _shellHint = next ? "Context sidebar: rail" : "Context sidebar: expanded";
        _replStore.DamageAll();
        _frameDirtySeq++;
        _wake.Writer.TryWrite(null);
    }

    /// <summary>Persists the right context sidebar collapsed state (rail vs expanded).</summary>
    internal void SetContextSidebarCollapsed(bool collapsed)
    {
        UiSettings current = Settings.Controller.Current;
        if (current.ContextSidebarCollapsed != collapsed)
        {
            _ = Settings.Controller.Update(current with { ContextSidebarCollapsed = collapsed });
        }

        _replStore.DamageAll();
        _frameDirtySeq++;
        _wake.Writer.TryWrite(null);
    }

    internal bool ContextBorderDoubleClick(int col)
    {
        long now = Environment.TickCount64;
        bool doubleClick = _lastContextBorderCol >= 0
            && Math.Abs(col - _lastContextBorderCol) <= 1
            && now - _lastContextBorderPressMs <= 400;
        _lastContextBorderCol = col;
        _lastContextBorderPressMs = now;
        if (doubleClick)
        {
            _lastContextBorderCol = -1;
            _lastContextBorderPressMs = long.MinValue;
            ToggleContextSidebar();
            return true;
        }

        return false;
    }

    /// <summary>Wakes the frame loop when the background update state changes.</summary>
    internal void OnUpdateChanged(object? sender, EventArgs e)
    {
        Interlocked.Exchange(ref _updateChangedFlag, 1);
        Interlocked.Increment(ref _frameDirtySeq);
        _wake.Writer.TryWrite(null);
    }

    /// <summary>Refreshes an open About frame on the frame thread after state changes.</summary>
    internal void SyncAboutPalette()
    {
        if (Interlocked.Exchange(ref _updateChangedFlag, 0) != 0)
        {
            _replStore.DamageAll();
        }

        if (!_palette.Visible
            || !string.Equals(_palette.CurrentBreadcrumb, "about", StringComparison.Ordinal))
        {
            _aboutSnapshotRevision = -1;
            return;
        }

        int revision = Update.Snapshot.Revision;
        if (revision == _aboutSnapshotRevision)
        {
            return;
        }

        _aboutSnapshotRevision = revision;
        AboutCommand.Refresh(this);
    }

    internal void FocusShellSidebar()
    {
        if (_shellPanelKeyFocus)
        {
            ExitShellPanelFocus();
        }

        _shellSidebarFocused = true;
        _shellSearchFocused = false;
        _shellHint = "Sidebar: ↑↓ move · Enter open · p pin · r rename · d delete · / search · Esc back";
    }

    internal void BeginShellSearch()
    {
        if (_shellPanelKeyFocus)
        {
            ExitShellPanelFocus();
        }

        _shellSidebarFocused = true;
        _shellSearchFocused = true;
        _shellRenameSessionId = null;
        _shellRenameDraft = string.Empty;
        _shellDeleteArmedSessionId = null;
        _shellActiveIcon = "search";
        _shellHint = "Search sessions: type to filter · Esc clear";
    }

    internal void ExitShellSidebarFocus()
    {
        _shellSidebarFocused = false;
        _shellSearchFocused = false;
        _shellQuery = string.Empty;
        _shellSelectedIndex = -1;
        _shellRenameSessionId = null;
        _shellRenameDraft = string.Empty;
        _shellDeleteArmedSessionId = null;
        _shellHint = string.Empty;
        _shellActiveIcon = "sessions";
    }

    private ShellSessionRow? SelectedShellSession(out int sessionIndex)
    {
        sessionIndex = -1;
        if (_shellSelectedIndex < 2)
        {
            return null;
        }

        ShellSidebarState state = BuildShellSidebarState();
        int index = _shellSelectedIndex - 2;
        if (index < 0 || index >= state.SessionRows.Count)
        {
            return null;
        }

        sessionIndex = index;
        return state.SessionRows[index];
    }

    private void RefreshShellSidebar()
    {
        _replStore.DamageAll();
        _frameDirtySeq++;
        _wake.Writer.TryWrite(null);
    }

    internal void ToggleShellSessionPin()
    {
        ShellSessionRow? row = SelectedShellSession(out _);
        if (row is null)
        {
            _shellHint = "Select a session row to pin";
            RefreshShellSidebar();
            return;
        }

        ToggleSessionPin(row.Id);
        _shellDeleteArmedSessionId = null;
        ShellSidebarState after = BuildShellSidebarState();
        _shellSelectedIndex = 2 + IndexOfShellSession(after, row.Id);
        _shellHint = IsSessionPinned(row.Id) ? $"Pinned: {row.Title}" : $"Unpinned: {row.Title}";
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

    internal void BeginShellSessionRename()
    {
        ShellSessionRow? row = SelectedShellSession(out _);
        if (row is null)
        {
            _shellHint = "Select a session row to rename";
            RefreshShellSidebar();
            return;
        }

        _shellRenameSessionId = row.Id;
        _shellRenameDraft = row.Title;
        _shellDeleteArmedSessionId = null;
        _shellHint = "Rename session: type · Enter save · Esc cancel";
        RefreshShellSidebar();
    }

    internal void ShellRenameAppend(char c)
    {
        if (_shellRenameSessionId is null || _shellRenameDraft.Length >= SessionListSearchModel.MaxTitleLength)
        {
            return;
        }

        _shellRenameDraft += c;
        RefreshShellSidebar();
    }

    internal void ShellRenameBackspace()
    {
        if (_shellRenameSessionId is null || _shellRenameDraft.Length == 0)
        {
            return;
        }

        _shellRenameDraft = _shellRenameDraft[..^1];
        RefreshShellSidebar();
    }

    internal void CancelShellSessionInteraction()
    {
        _shellRenameSessionId = null;
        _shellRenameDraft = string.Empty;
        _shellDeleteArmedSessionId = null;
        _shellHint = "Sidebar: ↑↓ move · Enter open · p pin · r rename · d delete · / search · Esc back";
        RefreshShellSidebar();
    }

    internal async Task CommitShellSessionRenameAsync(CancellationToken ct)
    {
        if (_shellRenameSessionId is not { } id)
        {
            return;
        }

        string draft = _shellRenameDraft.Trim();
        _shellRenameSessionId = null;
        _shellRenameDraft = string.Empty;
        if (draft.Length == 0 || draft.Length > SessionListSearchModel.MaxTitleLength)
        {
            _shellHint = $"Title must be 1–{SessionListSearchModel.MaxTitleLength} characters";
            RefreshShellSidebar();
            return;
        }

        bool renamed = await Sessions.RenameSessionAsync(id, draft, ct).ConfigureAwait(false);
        _shellHint = renamed ? $"Renamed: {draft}" : "Rename failed";
        ShellSidebarState after = BuildShellSidebarState();
        int index = IndexOfShellSession(after, id);
        _shellSelectedIndex = after.SessionRows.Count > 0 ? 2 + index : 2;
        RefreshShellSidebar();
    }

    internal async Task HandleShellSessionDeleteAsync(CancellationToken ct)
    {
        ShellSessionRow? row = SelectedShellSession(out int index);
        if (row is null)
        {
            _shellHint = "Select a session row to delete";
            RefreshShellSidebar();
            return;
        }

        if (!string.Equals(_shellDeleteArmedSessionId, row.Id, StringComparison.Ordinal))
        {
            _shellDeleteArmedSessionId = row.Id;
            _shellRenameSessionId = null;
            _shellRenameDraft = string.Empty;
            _shellHint = $"Delete \"{row.Title}\"? Press d again · Esc cancel";
            RefreshShellSidebar();
            return;
        }

        _shellDeleteArmedSessionId = null;
        bool active = _replStore.State.Chat.ActiveSessionId?.Value == row.Id
            || string.Equals(row.Id, sessionModel.Id, StringComparison.Ordinal);
        if (active)
        {
            _shellHint = "Cannot delete the current session";
            RefreshShellSidebar();
            return;
        }

        bool running = core.Agent.IsRunning();
        var entry = new SessionPickerEntry(
            row.Id,
            row.Title,
            IsActive: false,
            IsBusy: active && running,
            Status: running ? SessionPickerStatus.Running : SessionPickerStatus.None);
        bool deleted = await Sessions.DeleteSessionAsync(entry, ct).ConfigureAwait(false);
        _shellHint = deleted ? "Session deleted" : "Delete failed";
        ShellSidebarState after = BuildShellSidebarState();
        int next = after.SessionRows.Count == 0
            ? 2
            : 2 + Math.Clamp(index, 0, after.SessionRows.Count - 1);
        _shellSelectedIndex = next;
        RefreshShellSidebar();
    }

    internal void ShellSearchAppend(char c)
    {
        if (_shellQuery.Length >= 128)
        {
            return;
        }

        _shellQuery += c;
        _shellSelectedIndex = 2;
    }

    internal void ShellSearchBackspace()
    {
        if (_shellQuery.Length > 0)
        {
            _shellQuery = _shellQuery[..^1];
        }

        _shellSelectedIndex = 0;
    }

    internal void SetShellSidebarSelection(int navIndex)
    {
        ShellSidebarState state = BuildShellSidebarState();
        int count = 2 + state.SessionRows.Count + (state.HasUpdate ? 1 : 0);
        _shellSelectedIndex = navIndex >= 0 && navIndex < count ? navIndex : -1;
    }

    internal void MoveShellSidebarSelection(int delta)
    {
        ShellSidebarState state = BuildShellSidebarState();
        int count = 2 + state.SessionRows.Count + (state.HasUpdate ? 1 : 0);
        if (count <= 0)
        {
            _shellSelectedIndex = -1;
            return;
        }

        int current = _shellSelectedIndex < 0 ? (delta > 0 ? -1 : 0) : _shellSelectedIndex;
        _shellSelectedIndex = ((current + delta) % count + count) % count;
    }

    internal async Task<bool> ActivateShellSidebarSelectionAsync(CancellationToken ct)
    {
        ShellSidebarState state = BuildShellSidebarState();
        int index = _shellSelectedIndex;
        if (index < 0)
        {
            index = 0;
        }

        if (index == 0)
        {
            return await ActivateShellChromeHitAsync(
                new ShellSidebarHit(ShellSidebarZone.NewSession, 0, "new", 0), ct).ConfigureAwait(false);
        }

        if (index == 1)
        {
            return await ActivateShellChromeHitAsync(
                new ShellSidebarHit(ShellSidebarZone.Search, 0, "search", 1), ct).ConfigureAwait(false);
        }

        int sessionIndex = index - 2;
        if (sessionIndex >= 0 && sessionIndex < state.SessionRows.Count)
        {
            return await ActivateShellChromeHitAsync(
                new ShellSidebarHit(ShellSidebarZone.Session, sessionIndex, state.SessionRows[sessionIndex].Id, index), ct)
                .ConfigureAwait(false);
        }

        if (sessionIndex == state.SessionRows.Count && state.HasUpdate)
        {
            return await ActivateShellChromeHitAsync(
                new ShellSidebarHit(ShellSidebarZone.Update, 0, "update", index), ct).ConfigureAwait(false);
        }

        return false;
    }

    internal void OpenShellPanel(string panelId, bool toggle)
    {
        IPanelProvider? provider = Panels.Registry.Get(panelId);
        if (provider is null)
        {
            _shellHint = $"Panel '{panelId}' is not registered";
            _wake.Writer.TryWrite(null);
            return;
        }

        if (!CurrentUiSettings.IsPanelEnabled(panelId))
        {
            _shellHint = $"Panel '{panelId}' is disabled · enable it in Settings → Panels";
            _wake.Writer.TryWrite(null);
            return;
        }

        bool wasHidden = !_replStore.State.Ui.PanelStates.TryGetValue(panelId, out TuiPanelState panelState)
            || panelState == TuiPanelState.Hidden;
        if (toggle && !wasHidden)
        {
            _shellPanelKeyFocus = false;
            _replStore.Dispatch(new AppMsg.TogglePanel(panelId));
            _replStore.Dispatch(new AppMsg.FocusPanel(null));
            _shellHint = $"Panel closed: {provider.Title} · back to chat";
            _shellSidebarFocused = false;
            _shellSearchFocused = false;
        }
        else
        {
            if (wasHidden)
            {
                _replStore.Dispatch(new AppMsg.TogglePanel(panelId));
            }

            _replStore.Dispatch(new AppMsg.FocusPanel(panelId));
            _shellPanelKeyFocus = true;
            _shellSidebarFocused = false;
            _shellSearchFocused = false;
            _lastShellPanelId = panelId;
            _shellHint = PanelFocusedHint(provider.Title);
        }

        _shellActiveIcon = "panels";
        _shellSelectedIndex = -1;
        _shellQuery = string.Empty;
        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
    }

    internal void ToggleShellDockPanel()
    {
        IPanelProvider? active = _panels is null
            ? null
            : PanelArbiter.ResolveActive(_panels.Registry, _replStore.State);
        if (active is not null)
        {
            _replStore.Dispatch(new AppMsg.TogglePanel(active.Id));
            _replStore.Dispatch(new AppMsg.FocusPanel(null));
            _shellPanelKeyFocus = false;
            _shellHint = $"Panel closed: {active.Title} · back to chat";
            _shellSidebarFocused = false;
            _shellSearchFocused = false;
        }
        else
        {
            UiSettings settings = CurrentUiSettings;
            IPanelProvider? target = null;
            if (_lastShellPanelId is { Length: > 0 } last && settings.IsPanelEnabled(last))
            {
                target = Panels.Registry.Get(last);
            }

            IPanelProvider? diagnostics = Panels.Registry.Get("diagnostics");
            if (target is null && diagnostics is not null && settings.IsPanelEnabled(diagnostics.Id))
            {
                target = diagnostics;
            }

            if (target is null)
            {
                IReadOnlyList<IPanelProvider> all = Panels.Registry.All;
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
                _shellHint = "No panels enabled";
                _wake.Writer.TryWrite(null);
                return;
            }

            OpenShellPanel(target.Id, toggle: false);
        }

        _shellActiveIcon = "panels";
        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
    }

    internal bool TryCloseShellPanel()
    {
        if (!Screen.Shell.SupportsShell || _panels is null)
        {
            return false;
        }

        IPanelProvider? active = PanelArbiter.ResolveActive(_panels.Registry, _replStore.State);
        if (active is null)
        {
            return false;
        }

        _replStore.Dispatch(new AppMsg.TogglePanel(active.Id));
        _replStore.Dispatch(new AppMsg.FocusPanel(null));
        _shellPanelKeyFocus = false;
        _shellSidebarFocused = false;
        _shellSearchFocused = false;
        _shellHint = $"Panel closed: {active.Title} · back to chat";
        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
        return true;
    }

    /// <summary>
    /// Handles a mouse press inside the dock/page chrome: the close affordance
    /// closes the panel and returns focus to the composer; elsewhere in the
    /// panel focuses it.
    /// </summary>
    internal bool TryHandlePanelChromeClick(int col, int row)
    {
        if (!Screen.Shell.SupportsShell)
        {
            return false;
        }

        foreach (var panel in Screen.Tree.Panels)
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
                _replStore.Dispatch(new AppMsg.FocusPanel(dock.Providers[0].Id));
                _shellSidebarFocused = false;
                _shellSearchFocused = false;
                _shellPanelKeyFocus = true;
                _lastShellPanelId = dock.Providers[0].Id;
                _shellHint = PanelFocusedHint(dock.Providers[0].Title);
                _replStore.DamageAll();
                _wake.Writer.TryWrite(null);
            }

            return true;
        }

        return false;
    }

    internal async Task<bool> ActivateShellChromeHitAsync(
        ShellSidebarHit hit, CancellationToken ct, bool togglePanel = false)
    {
        switch (hit.Zone)
        {
            case ShellSidebarZone.NewSession:
                _shellHint = "New session";
                _shellActiveIcon = "new";
                await new NewSessionCommand()
                    .ExecuteAsync(new ReplCommandContext(this, "new"), ct).ConfigureAwait(false);
                return true;
            case ShellSidebarZone.Search:
                _shellActiveIcon = "search";
                if (Screen.ShellSidebar is { IsVisible: true } side && side.Rect.Width > 0
                    && Screen.Shell.Config.Mode is SidebarMode.Always or SidebarMode.Rail
                    && !ShellChromeConfig.IsNarrow(ScreenSession.CurrentCols))
                {
                    if (Screen.Shell.Collapsed)
                    {
                        _shellCollapsed = false;
                    }

                    BeginShellSearch();
                }
                else if (!await Sessions.TryOpenSessionPickerAsync(ct).ConfigureAwait(false))
                {
                    _shellHint = "Search sessions";
                    BeginShellSearch();
                }

                _wake.Writer.TryWrite(null);
                return true;
            case ShellSidebarZone.Session:
                _shellHint = "Open session";
                _shellActiveIcon = "sessions";
                await Sessions.SwitchToSessionAsync(hit.Id, ct).ConfigureAwait(false);
                return true;
            case ShellSidebarZone.SessionClose:
                _shellHint = "Session closed";
                _shellActiveIcon = "sessions";
                if (hit.Id.Length > 0)
                {
                    DispatchTabMessage(new ChatAppMsg.CloseTab(SessionId.Create(hit.Id)));
                }

                return true;
            case ShellSidebarZone.Panel:
                _shellActiveIcon = "panels";
                OpenShellPanel(hit.Id, toggle: togglePanel);
                return true;
            case ShellSidebarZone.SessionsPicker:
            case ShellSidebarZone.Overflow:
                _shellActiveIcon = "sessions";
                _shellHint = "Sessions picker";
                if (!await Sessions.TryOpenSessionPickerAsync(ct).ConfigureAwait(false))
                {
                    await SessionsCommand.ShowSwitchListAsync(this, ct).ConfigureAwait(false);
                }

                _wake.Writer.TryWrite(null);
                return true;
            case ShellSidebarZone.Panels:
                ToggleShellDockPanel();
                return true;
            case ShellSidebarZone.Settings:
                _shellActiveIcon = "settings";
                _shellHint = "Settings";
                OpenSettings();
                return true;
            case ShellSidebarZone.Brand:
                _shellActiveIcon = "brand";
                _shellHint = "Harbor";
                _wake.Writer.TryWrite(null);
                return true;
            case ShellSidebarZone.Update:
                _shellActiveIcon = "update";
                _shellHint = "About · update available";
                await new AboutCommand()
                    .ExecuteAsync(new ReplCommandContext(this, "about"), ct).ConfigureAwait(false);
                return true;
            default:
                return false;
        }
    }

    internal ShellSidebarState BuildShellSidebarState()
    {
        SideBarState sidebar = Screen.Sidebar?.State ?? SideBarState.Empty;
        string activeId = _replStore.State.Chat.ActiveSessionId?.Value
            ?? sidebar.SessionId
            ?? sessionModel.Id;
        var sessions = new List<ShellSessionRow>();
        TabStripState strip = _replStore.State.Chat.TabStrip;
        bool running = core.Agent.IsRunning();
        bool awaiting = _status.Mode == StatusBarMode.AwaitingApproval;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        IReadOnlyList<Session> listed = Sessions.LastListedSessions;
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
                if (_shellQuery.Length > 0
                    && !SessionRowProjection.MatchesQuery(
                        session.Title,
                        session.Id,
                        session.Directory,
                        model,
                        string.Empty,
                        session.Agent,
                        session.GitBranch ?? string.Empty,
                        _shellQuery))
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
                sessions.Add(SessionRowProjection.CreateShellRow(
                    session,
                    active,
                    _pinnedSessionIds.Contains(session.Id),
                    status,
                    now,
                    openTab is not null));
            }
        }
        else
        {
            ImmutableArray<SessionInfo> storeSessions = _replStore.State.Chat.Sessions;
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
                    if (_shellQuery.Length > 0
                        && !SessionRowProjection.MatchesQuery(
                            title,
                            session.SessionId.Value,
                            string.Empty,
                            string.Empty,
                            string.Empty,
                            string.Empty,
                            string.Empty,
                            _shellQuery))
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
                        _pinnedSessionIds.Contains(session.SessionId.Value),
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
                string.IsNullOrWhiteSpace(sidebar.SessionTitle) ? sessionModel.Title : sidebar.SessionTitle,
                "now",
                string.Empty,
                IsActive: true,
                StatusKind: activeStatus,
                IsOpenTab: IsOpenTab(activeId)));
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
            Query: _shellQuery,
            Sessions: sessions,
            Panels: Array.Empty<ShellPanelRow>(),
            SelectedIndex: _shellSidebarFocused ? _shellSelectedIndex : -1,
            IsFocused: _shellSidebarFocused,
            SearchFocused: _shellSearchFocused,
            ActiveIcon: _shellActiveIcon,
            Hint: _shellHint,
            UpdateVersion: Update.Snapshot.IndicatorVersion)
        {
            RenamingSessionId = _shellRenameSessionId ?? string.Empty,
            RenameDraft = _shellRenameSessionId is null ? string.Empty : _shellRenameDraft,
            DeleteArmedSessionId = _shellDeleteArmedSessionId ?? string.Empty,
        };
    }

    internal ShellHeaderState BuildShellHeaderState(ShellChromeConfig config, int cols)
    {
        var tabs = new List<ShellSessionRow>();
        TabStripState strip = _replStore.State.Chat.TabStrip;
        string activeTab = strip.ActiveTabId?.Value ?? string.Empty;
        for (int i = 0; i < strip.Tabs.Length; i++)
        {
            SessionTab tab = strip.Tabs[i];
            bool active = string.Equals(tab.SessionId.Value, activeTab, StringComparison.Ordinal);
            tabs.Add(new ShellSessionRow(tab.SessionId.Value, tab.Title, Status: active ? "●" : string.Empty, IsActive: active));
        }

        string title = Screen.Sidebar?.State.SessionTitle ?? sessionModel.Title;
        return new ShellHeaderState(
            Mode: config.Mode,
            Title: title,
            Tabs: tabs,
            IsCompact: ShellChromeConfig.IsNarrow(cols),
            Hint: _shellHint);
    }

    internal void SyncShellChrome(int cols, int rows)
    {
        if (!Screen.Shell.SupportsShell)
        {
            if (Screen.Status.ShellHint.Length > 0)
            {
                Screen.Status.ShellHint = string.Empty;
            }

            return;
        }

        UiSettings current = Settings.Controller.Current;
        ShellChromeConfig config = current.ToShellChrome();
        if (_shellLastMode != config.Mode)
        {
            _shellLastMode = config.Mode;
            _shellCollapsed = config.Mode == SidebarMode.Rail;
        }

        if (_shellPreviewWidth > 0)
        {
            config = config with { Width = ShellChromeConfig.ClampWidth(_shellPreviewWidth) };
        }

        if (_contextPreviewWidth > 0)
        {
            config = config with { ContextWidth = ShellChromeConfig.ClampWidth(_contextPreviewWidth) };
        }

        if (_panelPreviewWidth > 0)
        {
            config = config with { PanelWidth = ShellChromeConfig.ClampPanelWidth(_panelPreviewWidth) };
        }

        Screen.Shell.SetConfig(config);
        Screen.Shell.SetCollapsed(_shellCollapsed);

        ShellSidebarState sidebarState = BuildShellSidebarState();
        ShellHeaderState headerState = BuildShellHeaderState(config, cols);
        if (Screen.ShellSidebar is { } sidebar)
        {
            sidebar.ShellState = sidebarState;
            sidebar.HeaderState = headerState;
        }

        if (Screen.Header is { } header)
        {
            header.ShellState = sidebarState;
            header.HeaderState = headerState;
        }

        Screen.Status.ShellHint = current.Hints ? _shellHint : string.Empty;
        Screen.Shell.ApplyLayout(cols, rows);
    }

    internal bool ShellBorderDoubleClick(int col)
    {
        long now = Environment.TickCount64;
        bool doubleClick = _lastShellBorderCol >= 0
            && Math.Abs(col - _lastShellBorderCol) <= 1
            && now - _lastShellBorderPressMs <= 400;
        _lastShellBorderCol = col;
        _lastShellBorderPressMs = now;
        if (doubleClick)
        {
            _lastShellBorderCol = -1;
            _lastShellBorderPressMs = long.MinValue;
            if (Screen.Shell.SupportsShell && Screen.Shell.Config.Mode is SidebarMode.Always or SidebarMode.Rail)
            {
                _shellCollapsed = !_shellCollapsed;
                _shellHint = _shellCollapsed ? "Sidebar: icon rail" : "Sidebar: expanded";
                _replStore.DamageAll();
                _wake.Writer.TryWrite(null);
            }

            return true;
        }

        return false;
    }

    string ISessionPickerHost.CurrentSessionId => sessionModel.Id;
    Task<bool> ISessionPickerHost.TryOpenSessionPickerAsync(CancellationToken ct) =>
        Sessions.TryOpenSessionPickerAsync(ct);

    internal void ShowSessionPickerLoading()
    {
        _palette.Hide();
        SessionPicker.CurrentProjectDirectory = sessionModel.Directory ?? string.Empty;
        SessionPicker.AgentBusy = core.Agent.IsRunning();
        SessionPicker.ShowLoading();
        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
    }

    internal void ShowSessionPickerError(string error)
    {
        _palette.Hide();
        SessionPicker.CurrentProjectDirectory = sessionModel.Directory ?? string.Empty;
        SessionPicker.AgentBusy = core.Agent.IsRunning();
        SessionPicker.ShowError(error);
        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
    }

    Task IProviderAuthHost.OpenProviderAuthAsync(string? providerId, CancellationToken ct) =>
        ProviderAuth.OpenAsync(providerId, ct);

    internal void ShowSessionPicker(IReadOnlyList<SessionPickerEntry> entries)
    {
        _palette.Hide();
        SessionPicker.CurrentProjectDirectory = sessionModel.Directory ?? string.Empty;
        SessionPicker.AgentBusy = core.Agent.IsRunning();
        if (SessionPicker.Visible && !SessionPicker.IsLoading && !SessionPicker.IsError)
        {
            SessionPicker.UpdateEntries(entries);
        }
        else
        {
            SessionPicker.Show(entries);
        }

        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
    }

    internal void UpdateSessionPickerEntries(IReadOnlyList<SessionPickerEntry> entries)
    {
        SessionPicker.UpdateEntries(entries);
        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
    }

    internal void SetSessionPickerNotice(string notice)
    {
        SessionPicker.SetNotice(notice);
        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
    }

    internal void UpdateSessionPickerPreview(string sessionId, int messageCount, string recentPrompt)
    {
        SessionPicker.UpdateEntryPreview(sessionId, messageCount, recentPrompt);
        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
    }

    internal void HideSessionPicker()
    {
        if (!SessionPicker.Visible)
        {
            return;
        }

        SessionPicker.Hide();
        _replStore.DamageAll();
        _wake.Writer.TryWrite(null);
    }

    /// <summary>Welcome scene resolved for this launch.</summary>
    internal WelcomeSceneId ResolvedWelcomeScene { get; private set; } = WelcomeSceneId.BeaconHeart;

    /// <summary>
    /// Resolves the launch welcome scene and persists it as
    /// <c>lastWelcomeScene</c> so the next launch avoids an immediate repeat.
    /// </summary>
    internal void ResolveAndPersistWelcomeScene(UiSettings current)
    {
        ArgumentNullException.ThrowIfNull(current);
        using RandomNumberGenerator rng = RandomNumberGenerator.Create();
        ResolvedWelcomeScene = WelcomeScenePicker.Resolve(current, explicitMascot: null, rng);
        string wire = UiSettings.ToWire(ResolvedWelcomeScene);
        if (!string.Equals(wire, UiSettings.ParseLastWelcomeScene(current.LastWelcomeScene), StringComparison.Ordinal))
        {
            _ = Settings.Controller.Update(current with { LastWelcomeScene = wire });
        }

        ApplyWelcomeStageLayers(current);
        Screen.Timeline.Stage.SceneId = ResolvedWelcomeScene;
        Screen.Timeline.Stage.InvalidateSceneCache();
    }

    private void ApplyWelcomeStageLayers(UiSettings current)
    {
        WelcomeStagePanel stage = Screen.Timeline.Stage;
        stage.SceneId = ResolvedWelcomeScene;
        stage.Layers.CopyFrom(WelcomeLayerStack.ForEffects(current.WelcomeEffects, Harbor.Tui.CellForge.MotionPreference.ReducedMotion));
    }

    /// <summary>Applies persisted settings once before the first frame paints.</summary>
    internal void ApplyStartupSettings()
    {
        UiSettings current = Settings.Controller.Current;
        _vim.Enabled = current.VimEnabled;
        ApplyHintsSetting(current.Hints);
        UpdateSidebarTokenMode(current.TokenMode);
        _shellLastMode = current.Sidebar;
        _shellCollapsed = current.Sidebar == SidebarMode.Rail;
        if (Screen.Shell.SupportsShell)
        {
            Screen.Shell.SetConfig(current.ToShellChrome());
            Screen.Shell.SetCollapsed(_shellCollapsed);
        }

        ResolveAndPersistWelcomeScene(current);
        ApplyMascotSettings(current);
        ArmMascotWatcher();
        if (!string.Equals(current.Theme, "system", StringComparison.OrdinalIgnoreCase))
        {
            TerminalColorPalette.Apply(HarborTheme.ByName(current.Theme));
            _settingsThemeApplied = true;
        }
    }

    private void ApplyHintsSetting(bool showHints)
    {
        _palette.ShowHints = showHints;
        if (_modelPicker is not null)
        {
            _modelPicker.ShowHints = showHints;
        }

        if (_sessionPicker is not null)
        {
            _sessionPicker.ShowHints = showHints;
        }

        _providerAuth?.SetShowHints(showHints);
    }

    private void ApplySettingsChanged(object? sender, UiSettingsChangedEventArgs e)
    {
        UiSettings next = e.Current;
        ApplyHintsSetting(next.Hints);
        if (!next.VimEnabled && _vim.Enabled)
        {
            _vim.Enabled = false;
            _vim.Reset();
        }
        else
        {
            _vim.Enabled = next.VimEnabled;
        }

        UpdateSidebarTokenMode(next.TokenMode);
        bool sceneAffecting = !string.Equals(e.Previous.WelcomeScene, next.WelcomeScene, StringComparison.OrdinalIgnoreCase)
            || e.Previous.Mascot != next.Mascot
            || !string.Equals(e.Previous.MascotCandidate, next.MascotCandidate, StringComparison.OrdinalIgnoreCase);
        if (sceneAffecting)
        {
            ResolveAndPersistWelcomeScene(next);
        }
        else
        {
            ApplyWelcomeStageLayers(next);
            Screen.Timeline.Stage.InvalidateSceneCache();
        }

        ApplyMascotSettings(next);
        if (Screen.Shell.SupportsShell)
        {
            if (_shellLastMode != next.Sidebar)
            {
                _shellLastMode = next.Sidebar;
                _shellCollapsed = next.Sidebar == SidebarMode.Rail;
            }

            Screen.Shell.SetConfig(next.ToShellChrome());
            Screen.Shell.SetCollapsed(_shellCollapsed);
        }
        else
        {
            Lifecycle.ApplySidebarResizePolicy(ScreenSession.CurrentCols);
        }

        SyncPanelsSettings(e.Previous, next);

        _replStore.DamageAll();
        _frameDirtySeq++;
        _wake.Writer.TryWrite(null);
    }

    internal void UpdateSidebarTokenMode(TokenDetailMode mode)
    {
        if (Screen.Sidebar is { } sidebar && sidebar.State.TokenDetail != mode)
        {
            sidebar.State = sidebar.State with { TokenDetail = mode };
        }
    }

    /// <summary>True when the selected settings theme owns the palette and
    /// the OSC 11 auto-detect must not override it.</summary>
    internal bool _settingsThemeApplied;

    /// <summary>True when a custom theme file exists — it owns the palette and
    /// the OSC 11 auto-detect must not override it (file wins, P3.2 > P3.3).</summary>
    internal bool _themeFileApplied;

    internal int _timelineViewportH;

    /// <summary>Memoized status snapshot (projector fast-path on quiet frames).</summary>
    internal UiState? _lastStatusSnapshot;

    internal void RememberSessionScroll(string sessionId, int offset)
    {
        lock (_sessionScrollOffsets)
        {
            _sessionScrollOffsets[sessionId] = Math.Max(0, offset);
        }
    }

    internal int RecallSessionScroll(string sessionId)
    {
        lock (_sessionScrollOffsets)
        {
            return _sessionScrollOffsets.TryGetValue(sessionId, out int offset) ? offset : 0;
        }
    }

    internal ReconnectStatus ConnectionStatus
    {
        get
        {
            lock (_connectionLock)
            {
                return _connectionStatus;
            }
        }
    }

    internal string? ConnectionBannerText
    {
        get
        {
            ReconnectStatus status = ConnectionStatus;
            if (!status.IsReconnecting)
            {
                return null;
            }

            int seconds = status.SecondsRemaining(Environment.TickCount64);
            return seconds > 0
                ? $"⚠ reconnecting in {seconds}s (attempt {status.Attempt})"
                : $"⚠ reconnecting… (attempt {status.Attempt})";
        }
    }

    internal void ApplyConnectionStatus(ReconnectStatus status)
    {
        bool changed;
        bool lost = false;
        bool restored = false;
        lock (_connectionLock)
        {
            changed = _connectionStatus != status;
            if (changed)
            {
                bool wasReconnecting = _connectionStatus.IsReconnecting;
                _connectionStatus = status;
                if (status.IsReconnecting)
                {
                    if (!wasReconnecting)
                    {
                        _pendingDisconnectNotice = true;
                        lost = true;
                    }
                }
                else if (wasReconnecting)
                {
                    _pendingReconnectNotice = true;
                    restored = true;
                }
            }
        }

        if (changed)
        {
            if (lost)
            {
                NotifyMascotQuip(MascotQuipEvent.Reconnecting);
            }
            else if (restored)
            {
                NotifyMascotQuip(MascotQuipEvent.Restored);
            }

            _wake.Writer.TryWrite(null);
        }
    }

    internal bool TakeConnectionDisconnectNotice()
    {
        lock (_connectionLock)
        {
            if (!_pendingDisconnectNotice)
            {
                return false;
            }

            _pendingDisconnectNotice = false;
            return true;
        }
    }

    internal bool TakeConnectionReconnectNotice()
    {
        lock (_connectionLock)
        {
            if (!_pendingReconnectNotice)
            {
                return false;
            }

            _pendingReconnectNotice = false;
            return true;
        }
    }

    internal void ApplySessionTitle()
    {
        TerminalActivityState state = Bridge.IsStreaming
            || _replStore.State.Chat.IsAgentRunning
            || _status.Mode is StatusBarMode.Running or StatusBarMode.Compacting
                ? TerminalActivityState.Busy
                : TerminalActivityState.Idle;
        ReplLifecycle.SetSessionTitle(ScreenSession, sessionModel, state);
        _lastStoreViewport = -1;
        _lastStoreTotal = -1;
        _frameDirtySeq++;
        _wake.Writer.TryWrite(null);
    }

    internal async Task LoadInitialHistoryAsync(CancellationToken ct)
    {
        if (optional.SessionStore is not { } store)
        {
            return;
        }

        try
        {
            Sessions.ResetPagedHistory();
            IReadOnlyList<AgentMessage> messages;
            if (store is IPagedSessionStore paged)
            {
                var page = await paged
                    .GetMessagesPageAsync(sessionModel.Id, SessionSwitchManager.HistoryPageSize, null, ct)
                    .ConfigureAwait(false);
                if (page.IsFailure)
                {
                    CellForgeReplRunnerLog.HistoryLoadFailed(core.Logger, page.Error);
                    return;
                }

                messages = TranscriptInspector.CloseUnclosedToolCalls(page.Value.Messages);
                Sessions.RecordPagedHistory(sessionModel.Id, page.Value);
            }
            else
            {
                Result<IReadOnlyList<AgentMessage>> loaded = await store.GetMessagesAsync(sessionModel.Id, ct).ConfigureAwait(false);
                if (loaded.IsFailure)
                {
                    CellForgeReplRunnerLog.HistoryLoadFailed(core.Logger, loaded.Error);
                    return;
                }

                messages = loaded.Value;
            }

            if (messages.Count > 0)
            {
                Bridge.ResetMessageTracking();
                Bridge.ReplayHistory(messages);
                var lines = SessionSwitchManager.ToChatLines(messages);
                _ = _replStore.Dispatch(new ChatAppMsg.HydrateSession(
                    sessionModel.Model,
                    sessionModel.ProviderId,
                    sessionModel.Agent,
                    lines,
                    sessionModel.Status));
            }

            SessionMetadata seed = SideBarUsageSync.SeedMetadata(sessionModel, messages);
            CostSnapshot cost = SideBarUsageSync.CostFromMetadata(seed);
            _ = _replStore.Dispatch(new ChatAppMsg.Agent(new SessionStatsEvent(sessionModel.Id, seed)));
            SideBarUsageSync.ApplyToSidebar(Screen.Sidebar, cost, _timeline.Count, sessionModel.Directory);
            SideBarUsageSync.ApplyToStatus(_status, cost);
            _lastStatusSnapshot = null;
            _replStore.DamageAll();
            _frameDirtySeq++;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            CellForgeReplRunnerLog.HistoryLoadFaulted(core.Logger, ex);
        }
    }

    /// <summary>
    /// ENG7 (issue #278) FPS ticker + frame short-circuit: the 60 fps gate
    /// over the wake-driven loop (render on tick, not on event).
    /// <see cref="_frameDirtySeq"/> is bumped once per loop iteration that
    /// mutated paint state outside the TEA store; the pair
    /// (store revision, dirty seq) plus geometry is the frame's model
    /// version — a wake with an unchanged version renders nothing, so idle
    /// produces zero backend writes. Animation/resize force through the
    /// version check but still pace through the ticker.
    /// </summary>
    internal readonly FrameTicker _frameTicker = new();
    internal long _frameDirtySeq;
    internal long _lastFrameStoreRevision = -1;
    internal long _lastFrameDirtySeq = -1;
    internal int _lastFrameCols = -1;
    internal int _lastFrameRows = -1;

    /// <summary>Last viewport geometry pushed to the TEA store (changed-only).</summary>
    internal int _lastStoreViewport = -1;

    /// <summary>Last total-lines count pushed to the TEA store (changed-only).</summary>
    internal int _lastStoreTotal = -1;

    /// <summary>Addressable subgraph damage (issue #2354). Broad/untrackable
    /// changes are marked on the store's damage ledger; precise ones name a
    /// view id or rect. The frame loop resolves them through this DirtyRect
    /// tracker into narrow hints, replacing the old broad-only flag.</summary>
    internal readonly Harbor.Tui.CellForge.Rendering.ViewDamageTracker DamageTracker = new();
    internal readonly List<string> _damageIdScratch = [];
    internal readonly List<UIR.Rect> _damageRectScratch = [];
    internal readonly UIR.Rect[] _fxDamageScratch = new UIR.Rect[VirtualizedChatTimeline.MaxFxDamage];

    /// <summary>Post-render glow slots (renderer-moat T3): preallocated effect
    /// instances + the frame's glow-region scratch — the pipeline itself lives
    /// on the <see cref="ScreenSession"/> and is refreshed per frame.</summary>
    internal readonly GlowEffect[] _glowEffects = new GlowEffect[VirtualizedChatTimeline.MaxFxDamage];
    internal readonly GlowRegion[] _glowScratch = new GlowRegion[VirtualizedChatTimeline.MaxFxDamage];

    /// <summary>Width the sidebar spring policy was last applied for (P1.6
    /// spring resize): 0 until the first frame so cold start snaps instead
    /// of replaying the static geometry as motion.</summary>
    internal int _sidebarPolicyCols;
    internal SidebarMode _sidebarPolicyMode = SidebarMode.Auto;
    internal int _sidebarPolicyWidth = SideBarLayout.DefaultWidth;
    internal SidebarSide _sidebarPolicySide = SidebarSide.Right;

    /// <summary>False until the first policy application — cold start snaps
    /// (static solve already matches the targets), only real width changes
    /// afterwards are animated.</summary>
    internal bool _sidebarPolicyWasApplied;

    // -1, NOT long.MinValue: TickCount64 is non-negative uptime ms, so
    // `now − long.MinValue` overflows to a NEGATIVE value and the first idle
    // Ctrl+C would satisfy the quit-window check immediately (CE-5 PTY-suite
    // finding: paste scenario exited on the FIRST press with no hint).
    internal long _lastIdleAbortMs = -1;
    internal bool _quitRequested;
    internal int? _slashExitCode;

    /// <summary>
    ///     Terminal focus state from CSI ?1004h reports (issue #2218). Starts
    ///     focused so the normal heartbeat is unchanged until the terminal says
    ///     otherwise; a focus loss parks the animation clock and the frame
    ///     heartbeat, so spinners and glow stop consuming frames in background.
    /// </summary>
    internal volatile bool _windowFocused = true;

    /// <summary>
    ///     Runs the REPL until quit. Returns the exit code
    ///     (slash <c>/exit</c> wins over the loop's own, mirroring legacy).
    /// </summary>
    public Task<int> RunAsync(CancellationToken ct = default)
    {
        WireScreenActions();
        _ = Panels;
        _timeline.NearTopReached = () => TaskFireAndForget.Forget(
            Sessions.LoadEarlierHistoryAsync(CancellationToken.None),
            ex => CellForgeReplRunnerLog.EarlierHistoryLoadFailed(core.Logger, ex));
        // Seeded here rather than in a field initializer: a field initializer may
        // not read another instance field, and DiagnosticsSync needs the store
        // that this class owns. RunAsync is the first point where the object is
        // fully constructed, and it runs before the first frame, so the panel
        // never shows a gap it will not immediately fill.
        _diagnosticsSync ??= optional.DiagnosticsAggregator is null
            ? null
            : new DiagnosticsSync(_replStore, optional.DiagnosticsAggregator, core.Logger);

        return Lifecycle.RunAsync(ct);
    }

    /// <summary>
    ///     #2495: hand the terminal to the external editor named by
    ///     <c>$VISUAL</c> / <c>$EDITOR</c>. Ctrl+E in <see cref="ReplInputLoop"/>
    ///     is the only entry point. The scope owns the raw-mode restore and
    ///     full repaint in its own finally; this method only reports the case
    ///     where the hand-over could not happen at all.
    /// </summary>
    internal async Task OpenExternalEditorAsync(CancellationToken ct)
    {
        var scope = new ExternalEditorScope(
            ModeController,
            leaveScreen: token => Backend.WriteAsync(ReplLifecycle.Utf8(SeqLeaveAltScreen), token),
            enterScreenAndRepaint: ResumeAfterExternalEditorAsync,
            stdinRedirected: null,
            getEnv: null,
            launch: null);

        int? exitCode = await scope.RunAsync(ct).ConfigureAwait(false);
        if (exitCode is null)
        {
            // No editor value in the message: a path can carry a secret.
            Bridge.AppendSystemLine("external editor: unavailable (redirected stdin or could not start)");
            _replStore.DamageAll();
            _wake.Writer.TryWrite(null);
        }
    }

    /// <summary>Opens <paramref name="path" /> at <paramref name="line" /> in $VISUAL/$EDITOR.</summary>
    internal async Task OpenFileInEditorAsync(string path, int line, CancellationToken ct)
    {
        string argument = line > 0 ? $"{path}:{line}" : path;
        var scope = new ExternalEditorScope(
            ModeController,
            leaveScreen: token => Backend.WriteAsync(ReplLifecycle.Utf8(SeqLeaveAltScreen), token),
            enterScreenAndRepaint: ResumeAfterExternalEditorAsync,
            stdinRedirected: null,
            getEnv: null,
            launch: null,
            fileArgument: argument);

        int? exitCode = await scope.RunAsync(ct).ConfigureAwait(false);
        if (exitCode is null)
        {
            Bridge.AppendSystemLine("external editor: unavailable (redirected stdin or could not start)");
            _replStore.DamageAll();
            _wake.Writer.TryWrite(null);
        }
    }

    /// <summary>
    ///     Re-entry half of the suspend scope (#2495): re-arm the alternate
    ///     screen, then force the next frame to repaint every cell. The child
    ///     wrote to the terminal while we were gone, so FRONT must not be
    ///     trusted. Blank it and clear the damage hints, or the diff would
    ///     compare the new paint against a stale mirror and emit nothing into
    ///     the fresh (empty) alternate-screen buffer.
    /// </summary>
    private async ValueTask ResumeAfterExternalEditorAsync(CancellationToken ct)
    {
        await Backend.WriteAsync(ReplLifecycle.Utf8(SeqEnterAltScreen), ct).ConfigureAwait(false);
        ScreenSession.Front.BlankAll();
        ScreenSession.DamageAll();
        _replStore.DamageAll();
        _frameDirtySeq++;
        _wake.Writer.TryWrite(null);
    }

    /// <summary>
    /// Heartbeat condition (#170): the Running/Compacting spinner plus any
    /// mascot reaction/latch still playing out in Idle — the error/success face
    /// revives by itself once the latch expires instead of freezing mid-sequence
    /// forever. Internal for the heartbeat unit tests (InternalsVisibleTo).
    /// </summary>
    internal static bool ShouldKeepHeartbeat(StatusBarMode mode, bool mascotAnimating, bool windowFocused = true, bool animationDebt = false) =>
        ReplLifecycle.ShouldKeepHeartbeat(mode, mascotAnimating, windowFocused, animationDebt);
}

/// <summary>
///     SG9: BCL <c>[LoggerMessage]</c> delegates for <see cref="CellForgeReplRunner" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class CellForgeReplRunnerLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Tab-strip effect failed")]
    public static partial void TabStripEffectFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Could not load session history on start: {Error}")]
    public static partial void HistoryLoadFailed(ILogger logger, string error);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Session history load faulted on start")]
    public static partial void HistoryLoadFaulted(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 4, Level = LogLevel.Error, Message = "Session picker open failed")]
    public static partial void SessionPickerOpenFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "Loading an earlier history page failed")]
    public static partial void EarlierHistoryLoadFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "Loading settings model choices failed")]
    public static partial void SettingsModelChoicesFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 7, Level = LogLevel.Error, Message = "Model picker selection failed")]
    public static partial void ModelPickerSwitchFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 8, Level = LogLevel.Warning, Message = "Model picker catalogue load failed")]
    public static partial void ModelPickerLoadFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 9, Level = LogLevel.Warning, Message = "Provider auth background task failed")]
    public static partial void ProviderAuthBackgroundFailed(ILogger logger, Exception ex);
}
