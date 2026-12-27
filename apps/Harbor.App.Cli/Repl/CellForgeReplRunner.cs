using System.Security.Cryptography;
using System.Text;
using System.Collections.Concurrent;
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
using Harbor.Ipc;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Capabilities;
using Harbor.Tui.CellForge.Input;
using Harbor.Ui.App.Panels;
using Harbor.Ui.Framework.Projection;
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

using Harbor.Ui.App.State;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Welcome;
namespace Harbor.App.Cli.Repl;

/// <summary>
///     CE-4 интерактивный REPL поверх CellForge-движка: второй путь рендера
///     рядом с legacy AnsiTuiRenderer. Фасад над тремя SRP-коллабораторами
///     (G2 split, issue #174): <see cref="ReplLifecycle"/> владеет жизненным
///     циклом экрана и кадровым циклом, <see cref="ReplInputLoop"/> — вводом
///     и submit-маршрутизацией, <see cref="ReplCommandHost"/> — палитрой,
///     слэш-командами и leader-аккордами. Здесь остаются только ctor,
///     <see cref="ITuiCommandSurface"/>-поверхность, общее состояние и тонкие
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
    ITerminalModeController modeController,
    HarborUiStore? store = null)
    : ITuiCommandSurface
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

    private readonly ConcurrentQueue<Func<CancellationToken, Task>> _frameActions = new();

    /// <summary>
    ///     Queue work that must touch screen/timeline state on the frame-loop
    ///     thread (attach handshake/session replay runs on a background task).
    /// </summary>
    internal Task PostFrameActionAsync(Func<CancellationToken, Task> action, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(action);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _frameActions.Enqueue(async token =>
        {
            try
            {
                await action(token).ConfigureAwait(false);
                completion.TrySetResult();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                completion.TrySetCanceled(token);
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        });
        _wake.Writer.TryWrite(null);
        return completion.Task.WaitAsync(ct);
    }

    internal async Task DrainFrameActionsAsync(CancellationToken ct)
    {
        while (_frameActions.TryDequeue(out Func<CancellationToken, Task>? frameAction))
        {
            if (frameAction is not null)
            {
                await frameAction(ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>TEA accumulator (epic C): every agent event is dual-written here
    /// alongside the bridge. Nothing paints from it yet (status does in step 3) —
    /// it only accumulates Lines/Cost/Status so projection has real state later.</summary>
    internal readonly HarborUiStore _replStore = ReplStore.For(store, screens.Bridge);

    private static class ReplStore
    {
        internal static HarborUiStore For(HarborUiStore? hostStore, ChatScreenBridge bridge)
        {
            HarborUiStore result = hostStore ?? HarborAppReducer.CreateStore();
            bridge.StreamingStore = result;
            result.DamageAll(); // cold start paints the whole screen (old flag defaulted true)
            return result;
        }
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
    private Harbor.Ui.App.Palette.CommandPaletteController? _paletteController;
    private CommandPaletteView? _paletteView;
    internal Harbor.Ui.App.Palette.CommandPaletteController PaletteController =>
        _paletteController ??= new Harbor.Ui.App.Palette.CommandPaletteController(
            _replStore,
            new Harbor.App.Cli.Repl.Commands.TuiPaletteActionPort(this));
    internal CommandPaletteView _palette => _paletteView ??= new CommandPaletteView(PaletteController);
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

    internal ReplSettingsFlow? _settingsFlow;

    /// <summary>Owns settings window/controller, model choices, edit application and mascot catalog/reload.</summary>
    internal ReplSettingsFlow SettingsFlow => _settingsFlow ??= new ReplSettingsFlow(this);

    private ReplPanelCoordinator? _panels;

    /// <summary>Owns panel registry/services, enablement, shortcuts and shell dock sync.</summary>
    internal ReplPanelCoordinator Panels => _panels ??= new ReplPanelCoordinator(this, optional);

    private ReplOverlayHost? _overlays;

    /// <summary>Owns host-side overlay controllers, visibility wiring and overlay-stack sync.</summary>
    internal ReplOverlayHost Overlays => _overlays ??= new ReplOverlayHost(this);

    private ReplFrameModel? _frameModel;

    /// <summary>Owns the ENG7 gate baseline, memoized status snapshot and geometry sync.</summary>
    internal ReplFrameModel FrameModel => _frameModel ??= new ReplFrameModel(this);

    private ReplWelcomePresenter? _welcome;

    /// <summary>Owns welcome stage activation, transition, tiles and painted state.</summary>
    internal ReplWelcomePresenter Welcome => _welcome ??= new ReplWelcomePresenter(this);

    private WelcomeController? _welcomeController;

    /// <summary>Renderer-neutral welcome controller over the shared UI store (ADR-088 S12).</summary>
    internal WelcomeController WelcomeController => _welcomeController ??= new WelcomeController(_replStore);

    private ReplFrameRenderer? _renderer;

    /// <summary>Owns frame rendering, damage hints, gate-glow slots and frame heartbeat cadence.</summary>
    internal ReplFrameRenderer Renderer => _renderer ??= new ReplFrameRenderer(this);

    /// <summary>Attach client host when the runner is driven through <c>HarborClientHost</c>.</summary>
    internal Harbor.Ui.App.Client.HarborClientHost? ClientHost => optional.ClientHost;

    /// <summary>Catalog role client for renderer-neutral UI controllers (model picker).</summary>
    internal IHarborCatalogClient? CatalogClient =>
        (IHarborCatalogClient?)optional.ClientHost?.Client ?? optional.CatalogClient;

    private ReplThemeController? _theme;

    /// <summary>Owns custom theme watchers and OSC 11 auto-theme application.</summary>
    internal ReplThemeController Theme => _theme ??= new ReplThemeController(this);

    // ── ITuiCommandSurface (Command pattern seam; transitional, see ITuiCommandSurface.cs) ──
    IAgent ITuiCommandSurface.Agent => core.Agent;

    Session ITuiCommandSurface.SessionModel
    {
        get => sessionModel;
        set => sessionModel = value;
    }

    ChatScreenBridge ITuiCommandSurface.Bridge => screens.Bridge;
    HarborUiStore ITuiCommandSurface.Store => _replStore;
    UpdateService ITuiCommandSurface.Update => Update;
    bool ITuiCommandSurface.HasProviderAuthModal => true;
    bool ITuiCommandSurface.HasSettingsOverlay => true;
    bool ITuiCommandSurface.HasModelPicker => true;
    Harbor.Ui.App.Palette.CommandPaletteController ITuiCommandSurface.Palette => PaletteController;
    StatusViewModel ITuiCommandSurface.Status => _status;
    ChatScreen ITuiCommandSurface.Screen => screens.Screen;
    SelectionEngine ITuiCommandSurface.Selection => _selection;
    VirtualizedChatTimeline ITuiCommandSurface.Timeline => _timeline;
    ComposerController ITuiCommandSurface.Composer => _composer;
    void ITuiCommandSurface.WakeUp() => _wake.Writer.TryWrite(null);
    void ITuiCommandSurface.OpenSlashPalette() => Commands.OpenSlashPalette();
    void ITuiCommandSurface.ToggleVimMode() => Commands.ToggleVimMode();
    void ITuiCommandSurface.ScrollTimelineToEnd()
    {
        _ = _replStore.Dispatch(VirtualizedChatTimeline.ResetToTailMsg());
        _wake.Writer.TryWrite(null);
    }

    Task ITuiCommandSurface.CopyToClipboardAsync(string text, CancellationToken ct) =>
        Annotate.CopyToClipboardAsync(text, ct);
    void ITuiCommandSurface.RequestQuit(int exitCode)
    {
        RequestQuitForCommands(exitCode);
    }

    internal void RequestQuitForCommands(int exitCode)
    {
        _slashExitCode = exitCode;
        _quitRequested = true;
    }
    Task ITuiCommandSurface.SwitchToSessionAsync(string sessionId, CancellationToken ct) => Sessions.SwitchToSessionAsync(sessionId, ct);
    Task ITuiCommandSurface.ExecutePaletteItemAsync(Harbor.Ui.App.Palette.CommandItem item, CancellationToken ct) => Commands.ExecutePaletteItemAsync(item, ct);
    Task ITuiCommandSurface.ExecuteInfoAsync(string text, CancellationToken ct) => Commands.ExecuteInfoCommandAsync(text, ct);
    Task ITuiCommandSurface.SyncSessionsToStoreAsync(CancellationToken ct) => Sessions.SyncSessionsToStoreAsync(ct);
    Task<int> ITuiCommandSurface.ResolveContextWindowAsync(string providerId, string modelId, CancellationToken ct)
        => ResolveContextWindowAsync(providerId, modelId, ct);

    /// <summary>
    ///     Resolve the model's context window from the cached provider catalog
    ///     (no network — cache only). Unknown model/provider yields 0.
    /// </summary>
    internal async Task<int> ResolveContextWindowAsync(string providerId, string modelId, CancellationToken ct)
    {
        // Best-effort: hosts without a provider registry (smoke tests) get 0.
        if (ProviderRegistry is not { } registry)
        {
            return 0;
        }

        var pid = ProviderId.TryCreate(providerId);
        if (pid.IsFailure)
        {
            return 0;
        }

        var models = await registry.GetModelsCachedAsync(pid.Value, ct).ConfigureAwait(false);
        if (models.IsFailure)
        {
            return 0;
        }

        foreach (var m in models.Value)
        {
            if (string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase))
            {
                return Math.Max(0, m.ContextWindow);
            }
        }

        return 0;
    }
    IConfigStore ITuiCommandSurface.ConfigStore => core.ConfigStore;
    IProviderRegistry ITuiCommandSurface.ProviderRegistry => core.ProviderRegistry;
    IAgentRegistry ITuiCommandSurface.AgentRegistry => core.AgentRegistry;
    AuthStore ITuiCommandSurface.AuthStore => core.AuthStore;
    ISessionStore? ITuiCommandSurface.SessionStore => optional.SessionStore;
    IRendererPipeline? ITuiCommandSurface.RendererPipeline => optional.RendererPipeline;
    Harbor.Hosting.PluginReloadService? ITuiCommandSurface.PluginReload => optional.PluginReload;
    IProviderHealthCheck? ITuiCommandSurface.HealthCheck => optional.HealthCheck;
    Harbor.Ui.App.Panels.IPanelRegistry? ITuiCommandSurface.PanelRegistry => Panels.Registry;
    IHarborPanelDataClient? ITuiCommandSurface.PanelData => optional.PanelData;

    /// <summary>Images staged by <c>/attach</c> for the next user turn (#386).</summary>
    internal readonly ImageAttachmentStash _attachments = new();

    internal readonly ReplCommandCatalog _catalog = ReplCommandCatalog.CreateDefault(
        new ImageAttachmentReader(core.ProviderRegistry, core.Logger),
        // #3109: one threshold store for the palette command, the legacy
        // dispatcher and the stats observer in ReplLifecycle.
        core.Slashes.CostAlerts);

    // ── Extracted collaborators (SRP: the runner owns the shared state and
    // the ITuiCommandSurface surface; sessions/titles/prompts/input/commands/lifecycle
    // live in focused classes that collaborate through it).
    internal SlashCommandDispatcher Slashes => core.Slashes;
    private PromptPipeline? _pipeline;
    internal PromptPipeline Pipeline => _pipeline ??= new PromptPipeline(
        this, _catalog, core.Logger, core.Slashes, Setup,
        optional.TurnChanges);
    internal void DisposePipeline() => _pipeline?.Dispose();
    private SessionSwitchManager? _sessions;
    internal SessionSwitchManager Sessions => _sessions ??= new SessionSwitchManager(
        this,
        () =>
        {
            Pipeline.ClearQueue();
            _composer.ClearDraft();
        },
        ApplySessionTitle);
    private SessionTitleService? _titles;
    internal SessionTitleService Titles => _titles ??= new SessionTitleService(this, core.Logger);
    private ReplInputLoop? _input;
    internal ReplInputLoop Input => _input ??= new ReplInputLoop(this);
    private SessionPromptHistory? _promptHistory;
    internal SessionPromptHistory PromptHistory => _promptHistory ??= new SessionPromptHistory(_composer);
    private AbortGestureTracker? _abortGesture;
    internal AbortGestureTracker AbortGesture => _abortGesture ??= new AbortGestureTracker();
    private ReplClickRouter? _clickRouter;
    internal ReplClickRouter ClickRouter => _clickRouter ??= new ReplClickRouter(this);
    private ReplAnnotateController? _annotate;
    internal ReplAnnotateController Annotate => _annotate ??= new ReplAnnotateController(this);
    private ShellResizeController? _resize;
    internal ShellResizeController Resize => _resize ??= new ShellResizeController(this);
    private ReplShellCoordinator? _shell;
    internal ReplShellCoordinator Shell => _shell ??= new ReplShellCoordinator(this);
    private ReplConnectionMonitor? _connection;
    internal ReplConnectionMonitor Connection => _connection ??= new ReplConnectionMonitor(this);
    private ReplTabCoordinator? _tabs;
    internal ReplTabCoordinator Tabs => _tabs ??= new ReplTabCoordinator(this, optional.SessionStore);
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

    // ── Internal accessors for the collaborators (G2 split seam): captured
    // ctor parameters are invisible outside this class, so the input loop,
    // command host and lifecycle reach them through these. ITuiCommandSurface stays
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
    internal Session SessionModel
    {
        get => sessionModel;
        set => sessionModel = value;
    }
    internal IConfigStore ConfigStore => core.ConfigStore;
    internal AuthStore AuthStore => core.AuthStore;
    internal HarborUiStore StoreState => _replStore;
    internal Harbor.Ipc.IHarborSettingsClient? SettingsClient =>
        optional.SettingsClient
        ?? (Harbor.Ipc.IHarborSettingsClient?)optional.ClientHost?.Client;
    internal IProviderHealthCheck? HealthCheck => optional.HealthCheck;
    internal IProviderRegistry ProviderRegistry => core.ProviderRegistry;
    internal IAgentRegistry AgentRegistry => core.AgentRegistry;
    ImageAttachmentStash? ITuiCommandSurface.Attachments => _attachments;

    /// <summary>Leader chord hand-off for async slash commands: the chord resolves
    /// into catalog execution on the frame loop (async work can't run inside Bind actions).</summary>
    internal string? _leaderSlash;

    /// <summary>Leader digit hand-off: the quick-switch chord resolves into a
    /// session switch on the frame loop (async work can't run inside Bind actions).</summary>
    internal char? _quickSwitchChord;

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

    /// <summary>
    /// Fullscreen image zoom viewer (KILLER_FEATURES §2.7 Feature 12, issue
    /// #387). Seated on the z-stack by <c>Screen.SyncOverlays</c>; the host
    /// only opens it — zoom, dismiss and the input barrier live in the overlay
    /// and its layer, so no key can slip past to the agent while it is up.
    /// </summary>
    internal ImageViewerOverlay Images => Screen.ImageViewer;

    internal void EnableWelcomeSplash(string modelLine)
    {
        WelcomeController welcome = WelcomeController;
        welcome.EnableSplash(
            $"Harbor — modular AI coding agent [{Harbor.App.Cli.Hosting.TuiMode.CellForgeId}]",
            modelLine);
        UiSettings current = SettingsFlow.Current;
        WelcomeSplashPanel splash = Screen.Timeline.Welcome;
        splash.Pack = SettingsFlow.ActivePanelPack;
        splash.Quips = SettingsFlow.Quips;
        splash.ArtStyle = MascotArtStyles.Parse(current.MascotStyle);
        WelcomeStagePanel stage = Screen.Timeline.Stage;
        stage.ArtStyle = MascotArtStyles.Parse(current.MascotStyle);
        SettingsFlow.SyncWelcomeWidgets();

        _ = SettingsFlow.Quips.OnWelcome();
    }

    internal void NotifyMascotQuip(MascotQuipEvent evt, int count = 0)
    {
        _ = SettingsFlow.Quips.Trigger(evt, count);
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
            _ = SettingsFlow.Quips.OnBoop();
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
        _ = SettingsFlow.Quips.OnDealWithIt();

        WelcomeSplashPanel welcome = Screen.Timeline.Welcome;
        if (welcome.Visible && welcome.IsThreeD)
        {
            welcome.BoopCommand(now);
        }

        if (Screen.Mascot is null)
        {
            _ = SettingsFlow.Quips.OnBoop();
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
                    _ = SettingsFlow.Quips.OnBoop();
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
                    _ = SettingsFlow.Quips.OnDealWithIt();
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

    internal bool IsAwaitingApproval => _status.Mode == StatusBarMode.AwaitingApproval;

    Task ITuiCommandSurface.OpenModelPickerAsync(CancellationToken ct) => Overlays.ModelPicker.OpenAsync(ct);

    void ITuiCommandSurface.OpenSettings() => SettingsFlow.OpenSettings();
    void ITuiCommandSurface.ToggleSettings() => SettingsFlow.ToggleSettings();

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

        if (!PaletteController.State.Visible
            || !string.Equals(PaletteController.State.CurrentBreadcrumb, "about", StringComparison.Ordinal))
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

    string ITuiCommandSurface.CurrentSessionId => sessionModel.Id;
    Task<bool> ITuiCommandSurface.TryOpenSessionPickerAsync(CancellationToken ct) =>
        Sessions.TryOpenSessionPickerAsync(ct);

    Task ITuiCommandSurface.OpenProviderAuthAsync(string? providerId, CancellationToken ct) =>
        Overlays.ProviderAuth.OpenAsync(providerId, ct);

    internal int _timelineViewportH;

    internal void ApplySessionTitle()
    {
        TerminalActivityState state = Bridge.IsStreaming
            || _replStore.State.Chat.IsAgentRunning
            || _status.Mode is StatusBarMode.Running or StatusBarMode.Compacting
                ? TerminalActivityState.Busy
                : TerminalActivityState.Idle;
        ReplLifecycle.SetSessionTitle(ScreenSession, sessionModel, state);
        FrameModel.ResetTimelineGeometry();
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
                _ = _replStore.Dispatch(new HarborAppMsg.HydrateSession(
                    sessionModel.Model,
                    sessionModel.ProviderId,
                    sessionModel.Agent,
                    lines,
                    sessionModel.Status));
            }

            SessionMetadata seed = Harbor.Ui.App.Client.SessionUsageProjection.SeedMetadata(sessionModel, messages);
            CostSnapshot cost = Harbor.Ui.App.Client.SessionUsageProjection.CostFromMetadata(seed);
            _ = _replStore.Dispatch(new HarborAppMsg.Agent(new SessionStatsEvent(sessionModel.Id, seed)));
            SideBarUsageSync.ApplyToSidebar(Screen.Sidebar, cost, _timeline.Count, sessionModel.Directory);
            SideBarUsageSync.ApplyToStatus(_status, cost);
            FrameModel.InvalidateStatusSnapshot();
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
    /// version check but still pace through the ticker. The baseline itself
    /// lives on <see cref="ReplFrameModel"/>.
    /// </summary>
    internal readonly FrameTicker _frameTicker = new();
    internal long _frameDirtySeq;

    /// <summary>Addressable subgraph damage (issue #2354). Broad/untrackable
    /// changes are marked on the store's damage ledger; precise ones name a
    /// view id or rect. The frame loop resolves them through this DirtyRect
    /// tracker into narrow hints, replacing the old broad-only flag.</summary>
    internal readonly Harbor.Tui.CellForge.Rendering.ViewDamageTracker DamageTracker = new();
    internal readonly List<string> _damageIdScratch = [];
    internal readonly List<UIR.Rect> _damageRectScratch = [];
    internal readonly UIR.Rect[] _fxDamageScratch = new UIR.Rect[VirtualizedChatTimeline.MaxFxDamage];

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
        Tabs.WireScreenActions();
        _ = Panels.Registry;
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
            leaveScreen: token => Backend.WriteAsync(Encoding.UTF8.GetBytes(SeqLeaveAltScreen), token),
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
            leaveScreen: token => Backend.WriteAsync(Encoding.UTF8.GetBytes(SeqLeaveAltScreen), token),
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
        await Backend.WriteAsync(Encoding.UTF8.GetBytes(SeqEnterAltScreen), ct).ConfigureAwait(false);
        ScreenSession.Front.BlankAll();
        ScreenSession.DamageAll();
        _replStore.DamageAll();
        _frameDirtySeq++;
        _wake.Writer.TryWrite(null);
    }
}
