using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.DesignSystem;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Generic.Widgets;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Panels;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Input;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.Framework.Services;
using Harbor.Ui.Framework.State;
using EngineCells = Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.UiDebug;

/// <summary>
///     Drives the real CellForge screen stack (ChatScreen + LayoutTree +
///     ScreenSession + ChatScreenBridge + UiStore) from a declarative scenario
///     and returns structured JSONL-rendered snapshots per rendered frame.
/// </summary>
public sealed partial class UiDebugSession : IDisposable
{
    private const char ArrowUpChar = '\u2191';
    private const char ArrowDownChar = '\u2193';

    private readonly UiDebugScenario _scenario;
    private readonly HarborTheme _previousTheme;
    private readonly DebugRecordingBackend _backend = new();
    private readonly AnsiWriter _writer;
    private readonly ScreenSession _session;
    private readonly ComposerController _composer = new();
    private readonly StatusViewModel _statusVm;
    private readonly ChatScreen _screen;
    private readonly UiStore _store = new();
    private readonly SideBarProjectionCache _sidebarCache = new();
    private readonly ChatScreenBridge _bridge;
    private readonly ViewDamageTracker _damageTracker = new();
    private readonly List<string> _damageIds = [];
    private readonly List<Rect> _damageRects = [];
    private readonly Rect[] _fxScratch = new Rect[VirtualizedChatTimeline.MaxFxDamage];
    private readonly StringBuilder _streamText = new();
    private readonly CommandPaletteView _palette = new();
    private readonly DebugPaletteLayer _paletteLayer;
    private readonly CellForgePanelRegistry _panels;
    private readonly PanelServices _panelServices;
    private readonly UiDebugSessionStore _sessionStore;
    private readonly UiDebugSettingsStore _settingsStore;
    private readonly SettingsController _settingsController;
    private readonly SettingsWindow _settingsWindow;
    private readonly SettingsWindowLayer _settingsWindowLayer;
    private readonly SessionPickerOverlay _sessionPicker = new();
    private readonly SessionPickerOverlayLayer _sessionPickerLayer;
    private readonly ModelPickerOverlay _modelPicker = new();
    private readonly ModelPickerOverlayLayer _modelPickerLayer;
    private readonly ProviderAuthOverlay _providerAuth = new();
    private readonly ProviderAuthOverlayLayer _providerAuthLayer;
    private readonly ContextBreakdownOverlay _contextBreakdown = new();
    private readonly ContextBreakdownLayer _contextBreakdownLayer;
    private readonly FilePickerView _filePicker = new();
    private readonly FilePickerOverlayLayer _filePickerLayer;
    private string _panelSignature = string.Empty;
    private readonly DebugClock _clock = new();
    private readonly List<CopyHit> _copyHits = [];
    private int _subAgentToolSeq;
    private int _subAgentMessageSeq;

    private int _cols;
    private int _rows;
    private string _themeName;
    private readonly string _modelLabel;
    private bool _reducedMotion;
    private long _nowMs;
    private long _frameIndex;
    private int _contextWindow;
    private int _contextUsed;
    private bool _hasContextUsage;
    private int _streamGeneration;
    private string _activeSessionId;
    private string _streamId = "stream-0";
    private int _lastTotal = -1;
    private int _lastViewport = -1;
    private string? _clipboardText;
    private string? _clipboardSource;
    private int _copyCount;
    private readonly MascotPack? _customPack;
    private readonly MascotQuips _mascotQuips;
    private MascotPack _activePack = MascotPack.BuiltIn;
    private MascotCandidateId _mascotCandidate;
    private MascotVisualState? _mascotState;
    private MascotColorMode? _mascotColor;
    private readonly MascotArtStyle _mascotArtStyle;
    private readonly WelcomeBackdropMode _welcomeBackdrop;
    private readonly string _welcomeSceneSetting;
    private readonly WelcomeEffectsMode _welcomeEffects;
    private readonly long _welcomeFrameTimeMs;
    private readonly bool _welcomeStage;
    private WelcomeSceneId _resolvedWelcomeScene;

    public UiDebugSession(
        UiDebugScenario scenario,
        MascotPack? customPack = null,
        ISyncTerminalBackend? liveBackend = null)
    {
        _scenario = scenario ?? throw new ArgumentNullException(nameof(scenario));
        _customPack = customPack;
        _cols = scenario.Cols;
        _rows = scenario.Rows;
        _themeName = scenario.Theme;
        _modelLabel = string.IsNullOrEmpty(scenario.Provider)
            ? scenario.Model
            : string.IsNullOrEmpty(scenario.Model)
                ? scenario.Provider
                : scenario.Provider + "/" + scenario.Model;
        _paletteLayer = new DebugPaletteLayer(_palette);
        _reducedMotion = scenario.ReducedMotion;
        _mascotArtStyle = UiSettings.ParseMascotStyle(scenario.MascotStyle);
        _welcomeBackdrop = UiSettings.ParseWelcomeBackdrop(scenario.WelcomeBackdrop);
        _welcomeSceneSetting = UiSettings.ParseWelcomeScene(scenario.WelcomeScene);
        _welcomeEffects = UiSettings.ParseWelcomeEffects(scenario.WelcomeEffects);
        _welcomeFrameTimeMs = scenario.WelcomeTimeMs ?? scenario.MascotTick ?? 0;
        _welcomeStage = scenario.WelcomeStage;
        _resolvedWelcomeScene = ResolveWelcomeScene(_welcomeSceneSetting);
        _contextWindow = scenario.ContextWindow;
        _activeSessionId = scenario.SessionId;
        _sessionStore = new UiDebugSessionStore(_activeSessionId);
        UiSettings initialSettings = BuildInitialSettings();
        _settingsStore = new UiDebugSettingsStore(initialSettings);
        _settingsController = new SettingsController(_settingsStore);
        _panels = CellForgePanelRegistry.CreateDefault();
        _panelServices = new PanelServices
        {
            Store = _store,
            PanelRegistry = _panels.Registry,
            FileTrees = new UiDebugFileTreeLoader(),
            Diagnostics = new UiDebugDiagnosticsPanel(),
            SessionStore = _sessionStore,
        };
        _ = _panels.EnsureSeeded(_store);
        _settingsWindow = new SettingsWindow(_settingsController, BuildSettingsContext());
        _settingsWindowLayer = new SettingsWindowLayer(_settingsWindow);
        _settingsController.Changed += OnSettingsChanged;
        _sessionPickerLayer = new SessionPickerOverlayLayer(_sessionPicker);
        _sessionPicker.State.Clock = () => new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        _sessionPicker.State.CurrentProjectDirectory = "/work/harbor";
        _modelPickerLayer = new ModelPickerOverlayLayer(_modelPicker);
        _providerAuthLayer = new ProviderAuthOverlayLayer(_providerAuth);
        _contextBreakdownLayer = new ContextBreakdownLayer(_contextBreakdown);
        _filePickerLayer = new FilePickerOverlayLayer(_filePicker);

        _previousTheme = TerminalColorPalette.Current;
        TerminalColorPalette.Apply(HarborTheme.ByName(_themeName));
        MotionPreference.SetOverrideForTests(_reducedMotion);
        string candidateRequest = (scenario.MascotCandidate ?? string.Empty).Trim();
        bool namedCandidate = IsNamedCanvasCandidate(candidateRequest);
        _mascotCandidate = string.IsNullOrWhiteSpace(candidateRequest) || namedCandidate
            ? MascotCandidateEnv.Value
            : MascotCandidateEnv.Parse(candidateRequest);
        MascotCandidateEnv.SetOverrideForTests(_mascotCandidate);
        if (!string.IsNullOrWhiteSpace(scenario.MascotState)
            && TryParseMascotState(scenario.MascotState, out MascotVisualState parsedState))
        {
            _mascotState = parsedState;
        }

        if (!string.IsNullOrWhiteSpace(scenario.MascotColor)
            && MascotStateMap.TryParseColorMode(scenario.MascotColor, out MascotColorMode parsedColor))
        {
            _mascotColor = parsedColor;
        }

        long initialMs = scenario.MascotTick ?? 0;
        if (initialMs > 0)
        {
            _nowMs = initialMs;
            _clock.AdvanceMs(initialMs);
        }

        MascotMode mascot = ParseMascot(scenario.Mascot);
        if (mascot == MascotMode.Auto)
        {
            mascot = MascotModeEnv.ResolveAuto();
        }
        MascotModeEnv.SetOverrideForTests(mascot);

        ISyncTerminalBackend writerBackend = liveBackend is null
            ? _backend
            : new TeeTerminalBackend(_backend, liveBackend);
        _writer = new AnsiWriter(writerBackend, syncUpdates: true);
        _session = new ScreenSession(
            _writer,
            _cols,
            _rows,
            null,
            ScreenSession.ScreenCapabilities.None);
        _session.Images.Kind = Harbor.Tui.CellForge.Capabilities.InlineImageProbe.Detect();
        _statusVm = new StatusViewModel
        {
            Model = _modelLabel,
            Mode = StatusBarMode.Idle,
            Phase = AgentPhase.Auto,
        };
        ShellChromeConfig? shell = !string.IsNullOrWhiteSpace(scenario.ShellPreset)
            ? initialSettings.ToShellChrome()
            : null;
        _screen = ChatScreen.Build(
            _composer,
            _statusVm,
            includeSidebar: scenario.IncludeSidebar,
            mascotMode: mascot,
            includeTabStrip: scenario.IncludeTabStrip,
            timeProvider: _clock,
            enableEntranceFx: false,
            fixedTick: 0,
            sidebarWidth: scenario.SidebarWidth > 0 ? scenario.SidebarWidth : SideBarLayout.DefaultWidth,
            shell: shell);
        _screen.Composer.ShowChrome = scenario.Chrome;
        _screen.Composer.ShowFeedback = scenario.Chrome;
        _screen.Status.ShowChrome = scenario.Chrome;
        _screen.Timeline.Timeline.ShowSeparators = scenario.Chrome;
        _screen.Timeline.Timeline.ShowScrollbar = scenario.Chrome;
        _screen.Timeline.Timeline.BudgetBytes = Math.Max(
            _screen.Timeline.Timeline.BudgetBytes,
            16L << 20);

        _bridge = new ChatScreenBridge(
            new NullDebugEventBus(),
            _screen.Timeline,
            _statusVm,
            autoSubscribe: false);
        _bridge.TrackMascot(_screen.Mascot, _screen.Status);
        MascotPack initialPack = customPack
            ?? (namedCandidate ? MascotPack.ForCandidateName(candidateRequest) : MascotPack.BuiltIn);
        _mascotQuips = new MascotQuips(
            ParseQuips(scenario.Quips),
            scenario.QuipLocale,
            customPack ?? (namedCandidate ? initialPack : MascotPack.ForCandidate(_mascotCandidate)),
            _clock);
        _bridge.Quips = _mascotQuips;
        ApplyMascotPack(initialPack);
        WelcomeSplashPanel welcome = _screen.Timeline.Welcome;
        welcome.Enabled = scenario.Welcome;
        welcome.Banner = "Harbor — modular AI coding agent [cellforge]";
        welcome.ModelLine = string.IsNullOrEmpty(_modelLabel) ? "model: mock/model" : "model: " + _modelLabel;
        welcome.Quips = _mascotQuips;
        welcome.ColorModeOverride = _mascotColor;
        welcome.WindowFocused = true;
        if (scenario.Welcome)
        {
            _ = _mascotQuips.OnWelcome();
        }

        if (_screen.Tabs is { } tabs)
        {
            tabs.Dispatch = msg => _ = DispatchMessage(msg);
        }

        _ = _store.Dispatch(new ChatAppMsg.ConfigureRuntime(
            scenario.Model,
            scenario.Provider,
            scenario.Agent));
        if (!string.IsNullOrWhiteSpace(scenario.Panel))
        {
            _ = ApplyPanelOpen(scenario.Panel!.Trim());
        }

        if (!string.IsNullOrWhiteSpace(scenario.Overlay))
        {
            _ = ApplyOverlayOpen(scenario.Overlay!.Trim());
        }

        _store.DamageAll();
    }

    private UiSettings BuildInitialSettings()
    {
        UiSettings settings = UiSettings.Default with
        {
            Theme = _themeName,
            Mascot = ParseMascot(_scenario.Mascot),
            Quips = ParseQuips(_scenario.Quips),
            QuipLocale = _scenario.QuipLocale,
            MascotCandidate = string.IsNullOrWhiteSpace(_scenario.MascotCandidate)
                ? UiSettings.Default.MascotCandidate
                : _scenario.MascotCandidate,
            MascotPack = _customPack is null ? MascotPack.BuiltInId : _customPack.Id,
            MascotStyle = _mascotArtStyle,
            WelcomeBackdrop = _welcomeBackdrop,
            WelcomeScene = _welcomeSceneSetting,
            LastWelcomeScene = UiSettings.ParseLastWelcomeScene(_scenario.LastWelcomeScene),
            WelcomeEffects = _welcomeEffects,
            SidebarWidth = _scenario.SidebarWidth > 0
                ? _scenario.SidebarWidth
                : UiSettings.Default.SidebarWidth,
            ContextSidebarWidth = _scenario.ContextWidth > 0
                ? _scenario.ContextWidth
                : UiSettings.Default.ContextSidebarWidth,
            ContextSidebarCollapsed = _scenario.ContextCollapsed
                ?? UiSettings.Default.ContextSidebarCollapsed,
            Panels = string.IsNullOrWhiteSpace(_scenario.PanelsPlacement)
                ? UiSettings.Default.Panels
                : UiSettings.ParsePanelsPlacement(_scenario.PanelsPlacement),
        };
        if (!string.IsNullOrWhiteSpace(_scenario.ShellPreset))
        {
            settings = settings.WithShellPreset(_scenario.ShellPreset);
        }

        return settings;
    }

    private SettingsContext BuildSettingsContext()
    {
        var panels = new List<SettingsPanelOption>(_panels.Registry.All.Count);
        foreach (IPanelProvider provider in _panels.Registry.All)
        {
            panels.Add(new SettingsPanelOption(provider.Id, provider.Title));
        }

        return new SettingsContext(
            _scenario.Model,
            _scenario.Provider,
            _scenario.Agent)
        {
            MascotPacks = [MascotPack.BuiltInId],
            QuipLocales = UiSettings.QuipLocaleChoices,
            ProviderChoices = ["kilocode", "openrouter", "anthropic", "openai", "ollama"],
            ModelChoices = ["test/model", "kilocode/demo-model", "openrouter/demo-model"],
            AgentChoices = ["code", "plan", "explore"],
            Panels = panels,
        };
    }

    private void OnSettingsChanged(object? sender, UiSettingsChangedEventArgs e)
    {
        if (!string.Equals(e.Previous.WelcomeScene, e.Current.WelcomeScene, StringComparison.OrdinalIgnoreCase))
        {
            _resolvedWelcomeScene = ResolveWelcomeScene(e.Current.WelcomeScene);
        }

        if (_screen.Timeline.Welcome is { } welcome)
        {
            welcome.Backdrop = e.Current.WelcomeBackdrop;
        }

        if (_screen.Shell.SupportsShell)
        {
            _screen.Shell.SetConfig(e.Current.ToShellChrome());
            _screen.Shell.SetCollapsed(e.Current.Sidebar == SidebarMode.Rail);
        }

        _store.DamageAll();
    }

    private void ApplyMascotPack(MascotPack pack)
    {
        _activePack = pack;
        bool threeDMode = MascotModeEnv.Current is MascotMode.Panel or MascotMode.Kitty;
        MascotPack renderPack = pack.IsBuiltIn
            ? threeDMode ? MascotPack.ForCandidate(_mascotCandidate) : MascotPack.BuiltIn
            : pack;
        _mascotQuips.Update(_mascotQuips.Mode, _mascotQuips.Locale, pack);
        bool kittyMode = MascotModeEnv.Current == MascotMode.Kitty;
        if (_screen.Mascot is { } mascot)
        {
            mascot.Pack = renderPack;
            mascot.Candidate = _mascotCandidate;
            mascot.Quips = _mascotQuips;
            mascot.ShowQuipBubble = true;
            mascot.NowMs = _nowMs;
            mascot.StateOverride = _mascotState;
            mascot.ColorModeOverride = _mascotColor;
            mascot.WindowFocused = true;
            mascot.Images = _session.Images;
            mascot.KittyMode = kittyMode;
            mascot.ArtStyle = _mascotArtStyle;
        }

        _screen.Status.FooterPack = threeDMode && pack.IsBuiltIn ? renderPack : pack;
        _screen.Timeline.Welcome.Pack = renderPack;
        _screen.Timeline.Welcome.Quips = _mascotQuips;
        _screen.Timeline.Welcome.ColorModeOverride = _mascotColor;
        _screen.Timeline.Welcome.WindowFocused = true;
        _screen.Timeline.Welcome.Images = _session.Images;
        _screen.Timeline.Welcome.KittyMode = kittyMode;
        _screen.Timeline.Welcome.StateOverride = _mascotState;
        _screen.Timeline.Welcome.ArtStyle = _mascotArtStyle;
        _screen.Timeline.Welcome.Backdrop = _settingsController.Current.WelcomeBackdrop;
        _bridge.Quips = _mascotQuips;
        _store.DamageAll();
    }

    public UiDebugScenario Scenario => _scenario;

    public Result<Maybe<UiDebugSnapshot>> Apply(UiDebugStep step)
    {
        var frames = new List<UiDebugSnapshot>();
        Result result = ApplyStep(step, frames);
        if (result.IsFailure)
        {
            return result.ConvertFailure<Maybe<UiDebugSnapshot>>();
        }

        Maybe<UiDebugSnapshot> last = frames.Count > 0
            ? Maybe.From(frames[^1])
            : Maybe<UiDebugSnapshot>.None;
        return Result.Success(last);
    }

    public Result<IReadOnlyList<UiDebugSnapshot>> Run()
    {
        var frames = new List<UiDebugSnapshot>();
        foreach (UiDebugStep step in _scenario.StepList)
        {
            Result result = ApplyStep(step, frames);
            if (result.IsFailure)
            {
                return result.ConvertFailure<IReadOnlyList<UiDebugSnapshot>>();
            }
        }

        return Result.Success<IReadOnlyList<UiDebugSnapshot>>(frames);
    }

    public void Dispose()
    {
        _settingsController.Changed -= OnSettingsChanged;
        _bridge.Dispose();
        MascotModeEnv.SetOverrideForTests(null);
        MascotCandidateEnv.SetOverrideForTests(null);
        MotionPreference.SetOverrideForTests(null);
        TerminalColorPalette.Apply(_previousTheme);
    }

    private Result ApplyStep(UiDebugStep step, List<UiDebugSnapshot> frames)
    {
        string op = Normalize(step.Op);
        if (op is "key" or "text" or "paste" or "mouse" or "resize" or "theme" or "reducedmotion"
            or "reconnect" or "collapseall" or "expandall" or "toggletool" or "toggletoolcard"
            or "scroll" or "scrolltop" or "scrollend" or "toast" or "copy" or "toasttick"
            or "opendialog" or "closedialog" or "focuspanel" or "panelvisible" or "stats"
            or "palette" or "openpalette" or "closepalette" or "opentab" or "closetab"
            or "activatetab" or "selecttab" or "system" or "mode" or "status"
            or "settings" or "opensettings" or "closesettings"
            or "mascotpack" or "quip" or "boop"
            or "toolread" or "tooledit" or "toolbash" or "compacting" or "dealwithit"
            or "cachehit" or "highcontext"
            or "mascotstate" or "mascotcandidate" or "mascotcolor"
            or "subagentstart" or "subagenttool" or "subagentstats" or "subagenttranscript" or "subagentend"
            or "openpanel" or "closepanel" or "resizepanel" or "paneldir"
            or "demosessions" or "diagnostics"
            or "settingscategory" or "settingssearch"
            or "openmodelpicker" or "modelpicker" or "closemodelpicker"
            or "opensessionpicker" or "sessionpicker" or "closesessionpicker"
            or "openproviderauth" or "providerauth" or "closeproviderauth"
            or "opencontext" or "contextbreakdown" or "closecontext"
            or "openfilepicker" or "filepicker" or "closefilepicker"
            or "closeoverlay" or "closemodal")
        {
            // Mirrors the host: input, chrome and sidebar/usage updates take
            // the conservative full-scan path; pure timeline events let the
            // timeline's own damage ledger choose hinted vs full scan.
            _store.DamageAll();
        }

        switch (op)
        {
            case "frame":
            {
                int count = Math.Max(1, step.Count ?? 1);
                for (int i = 0; i < count; i++)
                {
                    frames.Add(RenderFrame());
                }

                return Result.Success();
            }

            case "tick":
            {
                int count = Math.Max(1, step.Count ?? 1);
                long stepMs = Math.Max(1, step.Ms ?? 16);
                for (int i = 0; i < count; i++)
                {
                    _nowMs += stepMs;
                    _clock.AdvanceMs(stepMs);
                    _bridge.Tick(_nowMs);
                }

                return Result.Success();
            }

            case "key":
            {
                if (string.IsNullOrWhiteSpace(step.Key))
                {
                    return Result.Failure("key step requires 'key'");
                }

                if (!TryParseKey(step.Key, out KeyEvent key, out string? error))
                {
                    return Result.Failure(error!);
                }

                HandleKey(key);
                return Result.Success();
            }

            case "text":
                SendText(step.Text ?? string.Empty);
                return Result.Success();

            case "paste":
            {
                if (_screen.Dialog.Visible
                    || _screen.ImageViewer.Visible
                    || _screen.Sheet.IsOpen
                    || _screen.Markup.Visible
                    || _screen.Tree.Overlays.HasModalBarrier)
                {
                    return Result.Success();
                }

                PasteSanitizeResult sanitized = PasteSanitizer.Sanitize(step.Text ?? string.Empty);
                _composer.RestoreToComposer(sanitized.Text);
                return Result.Success();
            }

            case "mouse":
                RouteMouse(step);
                return Result.Success();

            case "resize":
            {
                int cols = step.Cols ?? _cols;
                int rows = step.Rows ?? _rows;
                if (cols <= 0 || rows <= 0)
                {
                    return Result.Failure("resize requires positive cols and rows");
                }

                _cols = cols;
                _rows = rows;
                _session.Resize(cols, rows);
                _store.DamageAll();
                return Result.Success();
            }

            case "theme":
            {
                string themeName = step.Theme ?? step.Name ?? "harbor-dark";
                _themeName = themeName;
                TerminalColorPalette.Apply(HarborTheme.ByName(themeName));
                _store.DamageAll();
                return Result.Success();
            }

            case "reducedmotion":
                _reducedMotion = step.Value ?? true;
                MotionPreference.SetOverrideForTests(_reducedMotion);
                return Result.Success();

            case "history":
            case "reconnect":
                HandleAgentStart(step.Messages, step.SessionId, step.ContextWindow);
                return Result.Success();

            case "startstream":
            {
                string sid = string.IsNullOrWhiteSpace(step.SessionId) ? _activeSessionId : step.SessionId!;
                _streamGeneration++;
                _streamId = "stream-" + _streamGeneration.ToString(CultureInfo.InvariantCulture);
                _streamText.Clear();
                AssistantMessage empty = AssistantMessage.Empty(sid, _scenario.Model);
                FeedSync(new MessageStartEvent(empty));
                return Result.Success();
            }

            case "delta":
            {
                string delta = step.Text ?? string.Empty;
                _streamText.Append(delta);
                AssistantMessage partial = AssistantMessage.Empty(_activeSessionId, _scenario.Model);
                FeedSync(new MessageUpdateEvent(new TextDeltaEvent(_streamId, delta), partial));
                return Result.Success();
            }

            case "endstream":
            {
                string text = _streamText.ToString();
                var parts = new List<ContentPart>();
                if (text.Length > 0)
                {
                    parts.Add(new TextPart(text));
                }

                var message = new AssistantMessage(
                    _streamId,
                    _activeSessionId,
                    DateTimeOffset.UnixEpoch,
                    parts,
                    StopReason.Stop,
                    new Usage(0, 0),
                    _scenario.Model);
                FeedSync(new MessageEndEvent(message));
                return Result.Success();
            }

            case "toolstart":
            {
                string id = string.IsNullOrWhiteSpace(step.Id) ? "tc1" : step.Id!;
                string tool = string.IsNullOrWhiteSpace(step.Tool) ? "bash" : step.Tool!;
                string args = string.IsNullOrWhiteSpace(step.Args) ? "{}" : step.Args!;
                try
                {
                    using JsonDocument document = JsonDocument.Parse(args);
                    FeedSync(ToolExecutionStartEvent.Create(id, tool, document.RootElement));
                }
                catch (JsonException ex)
                {
                    return Result.Failure("invalid tool args JSON: " + ex.Message);
                }

                return Result.Success();
            }

            case "toolend":
            {
                string id = string.IsNullOrWhiteSpace(step.Id) ? "tc1" : step.Id!;
                bool isError = step.IsError ?? false;
                var result = new ToolResult(step.Output ?? string.Empty, isError);
                FeedSync(new ToolExecutionEndEvent(id, result, isError));
                return Result.Success();
            }

            case "approval":
            {
                string tool = string.IsNullOrWhiteSpace(step.Tool) ? "bash" : step.Tool!;
                _ = _bridge.RequestApprovalGate(tool, step.Detail ?? string.Empty, step.Id);
                return Result.Success();
            }

            case "agentend":
                FeedSync(new AgentEndEvent(Array.Empty<AgentMessage>(), step.Cancelled ?? false));
                return Result.Success();

            case "agenterror":
                FeedSync(new AgentErrorEvent(step.Message ?? step.Text ?? "error"));
                return Result.Success();

            case "stepfinish":
            {
                int input = step.InputTokens ?? 0;
                int output = step.OutputTokens ?? 0;
                int? cacheRead = step.CacheRead is { } read ? ClampToInt(read) : null;
                int? cacheWrite = step.CacheWrite is { } write ? ClampToInt(write) : null;
                var usage = new Usage(input, output, null, cacheRead, cacheWrite);
                string sid = string.IsNullOrWhiteSpace(step.SessionId) ? _activeSessionId : step.SessionId!;
                AssistantMessage partial = AssistantMessage.Empty(sid, _scenario.Model);
                FeedSync(new MessageUpdateEvent(new StepFinishEvent(0, "stop", usage), partial) { Timestamp = DebugNow() });
                if (string.Equals(sid, _activeSessionId, StringComparison.Ordinal))
                {
                    _contextUsed = input;
                    _hasContextUsage = true;
                    if (_contextWindow > 0)
                    {
                        _statusVm.SetContext(_contextUsed, _contextWindow);
                    }
                }

                return Result.Success();
            }

            case "stats":
            {
                string sid = string.IsNullOrWhiteSpace(step.SessionId) ? _activeSessionId : step.SessionId!;
                var metadata = new SessionMetadata(
                    (decimal)(step.CostUsd ?? 0),
                    step.InputTokens ?? 0,
                    step.OutputTokens ?? 0,
                    0,
                    ClampToInt(step.CacheRead ?? 0),
                    ClampToInt(step.CacheWrite ?? 0),
                    0,
                    null,
                    true);
                FeedSync(new SessionStatsEvent(sid, metadata));
                return Result.Success();
            }

            case "collapseall":
                _ = _bridge.CollapseAllBlocks();
                return Result.Success();

            case "expandall":
                _ = _bridge.ExpandAllBlocks();
                return Result.Success();

            case "toggletool":
            case "toggletoolcard":
            {
                if (string.IsNullOrWhiteSpace(step.Id))
                {
                    return Result.Failure("toggleToolCard requires 'id'");
                }

                _ = _bridge.ToggleToolCard(step.Id!);
                return Result.Success();
            }

            case "scroll":
                DispatchScroll(step.Delta ?? 0);
                return Result.Success();

            case "scrolltop":
                _ = _store.Dispatch(VirtualizedChatTimeline.ScrollTopMsg());
                return Result.Success();

            case "scrollend":
                _ = _store.Dispatch(VirtualizedChatTimeline.ScrollBottomMsg());
                return Result.Success();

            case "toast":
                _screen.Toasts.Show(step.Text ?? string.Empty, ParseToastKind(step.Kind));
                return Result.Success();

            case "copy":
            {
                if (string.IsNullOrEmpty(step.Text))
                {
                    _screen.Toasts.Show("⧉ нечего копировать", ToastKind.Warning);
                }
                else
                {
                    CopyText(step.Text!, "scenario");
                }

                return Result.Success();
            }

            case "toasttick":
            {
                int count = Math.Max(1, step.Count ?? 1);
                for (int i = 0; i < count; i++)
                {
                    _screen.Toasts.Tick();
                }

                return Result.Success();
            }

            case "opendialog":
                _palette.Model.Hide();
                _screen.Dialog.ShowSelect(
                    string.IsNullOrWhiteSpace(step.Title) ? "Dialog" : step.Title!,
                    step.Message ?? step.Text ?? string.Empty,
                    new[] { "OK" });
                return Result.Success();

            case "closedialog":
                _screen.Dialog.Dismiss();
                return Result.Success();

            case "palette":
            case "openpalette":
                return ApplyPaletteOpen(step);

            case "closepalette":
                _palette.Model.Hide();
                return Result.Success();

            case "opentab":
            {
                string rawId = string.IsNullOrWhiteSpace(step.SessionId)
                    ? string.IsNullOrWhiteSpace(step.Id) ? "tab-" + (_store.State.Chat.TabStrip.Tabs.Length + 1).ToString(CultureInfo.InvariantCulture) : step.Id!
                    : step.SessionId!;
                Result<SessionId> sessionId = SessionId.TryCreate(rawId);
                if (sessionId.IsSuccess)
                {
                    SessionId id = sessionId.Value;
                    SessionId? previous = _store.State.Chat.TabStrip.ActiveTabId;
                    string title = string.IsNullOrWhiteSpace(step.Title) ? rawId : step.Title!;
                    var tab = new SessionTab(
                        id,
                        title,
                        WorkingDirectory: step.Detail ?? string.Empty,
                        ShortStatus: step.Kind ?? "idle",
                        IsDirty: step.Dirty ?? false,
                        IsPinned: step.Pinned ?? false,
                        HasError: step.IsError ?? false);
                    _ = DispatchMessage(new ChatAppMsg.OpenTab(tab));
                    if (!(step.Active ?? true) && previous is { } restore)
                    {
                        _ = DispatchMessage(new ChatAppMsg.ActivateTab(restore));
                    }
                    else if ((step.Active ?? true) && !string.Equals(_activeSessionId, id.Value, StringComparison.Ordinal))
                    {
                        SetActiveSession(id.Value);
                    }

                    return Result.Success();
                }

                return sessionId.ConvertFailure();
            }

            case "closetab":
            {
                string rawId = string.IsNullOrWhiteSpace(step.SessionId) ? step.Id ?? string.Empty : step.SessionId!;
                Result<SessionId> sessionId = SessionId.TryCreate(rawId);
                if (sessionId.IsSuccess)
                {
                    _ = DispatchMessage(new ChatAppMsg.CloseTab(sessionId.Value));
                    return Result.Success();
                }

                return sessionId.ConvertFailure();
            }

            case "activatetab":
            case "selecttab":
            {
                string rawId = string.IsNullOrWhiteSpace(step.SessionId) ? step.Id ?? string.Empty : step.SessionId!;
                Result<SessionId> sessionId = SessionId.TryCreate(rawId);
                if (sessionId.IsSuccess)
                {
                    _ = DispatchMessage(new ChatAppMsg.ActivateTab(sessionId.Value));
                    return Result.Success();
                }

                return sessionId.ConvertFailure();
            }

            case "system":
                _bridge.AppendSystemLine(step.Text ?? string.Empty);
                return Result.Success();

            case "mode":
            {
                _statusVm.Mode = ParseStatusBarMode(step.Text ?? step.Kind ?? step.Name);
                if (!string.IsNullOrWhiteSpace(step.Detail))
                {
                    _statusVm.Phase = ParseAgentPhase(step.Detail);
                }

                _ = _store.Dispatch(new ChatAppMsg.StatusChanged(NormalizeStatusName(_statusVm.Mode)));
                return Result.Success();
            }

            case "status":
            {
                string status = NormalizeStatusName(step.Text ?? step.Kind ?? step.Name ?? "idle");
                _ = _store.Dispatch(new ChatAppMsg.StatusChanged(status));
                if (_statusVm.Phase is AgentPhase.Succeeded or AgentPhase.Errored or AgentPhase.Thinking or AgentPhase.ToolCall)
                {
                    _statusVm.Phase = AgentPhase.Auto;
                }

                return Result.Success();
            }

            case "settings":
            case "opensettings":
            case "opensettingswindow":
                _palette.Model.Hide();
                _settingsWindow.Open();
                return Result.Success();

            case "closesettings":
            case "closesettingswindow":
                _settingsWindow.Close();
                return Result.Success();

            case "settingscategory":
                return ApplySettingsCategoryStep(step);

            case "settingssearch":
                return ApplySettingsSearchStep(step);

            case "openmodelpicker":
            case "modelpicker":
                return ApplyModelPickerStep(step);

            case "closemodelpicker":
                _modelPicker.Hide();
                return Result.Success();

            case "opensessionpicker":
            case "sessionpicker":
                return ApplySessionPickerStep(step);

            case "closesessionpicker":
                _sessionPicker.Hide();
                return Result.Success();

            case "openproviderauth":
            case "providerauth":
                return ApplyProviderAuthStep(step);

            case "closeproviderauth":
                _providerAuth.Hide();
                return Result.Success();

            case "opencontext":
            case "contextbreakdown":
                _contextBreakdown.Show(BuildContextBreakdownData(step));
                return Result.Success();

            case "closecontext":
                _contextBreakdown.Hide();
                return Result.Success();

            case "openfilepicker":
            case "filepicker":
                _filePicker.Show(UiDebugFixtures.FilePickerItems);
                if (!string.IsNullOrWhiteSpace(step.Text))
                {
                    foreach (System.Text.Rune rune in step.Text!.EnumerateRunes())
                    {
                        _ = _filePicker.HandleKey(KeyEvent.Char(rune));
                    }
                }

                return Result.Success();

            case "closefilepicker":
                _filePicker.Hide();
                return Result.Success();

            case "closeoverlay":
            case "closemodal":
                CloseHostOverlays();
                return Result.Success();

            case "openpanel":
                return ApplyPanelOpen(step.Name ?? step.Text ?? string.Empty);

            case "closepanel":
                return ApplyPanelClose(step.Name ?? step.Text);

            case "resizepanel":
                return ApplyPanelResize(step.Name ?? step.Text ?? string.Empty, step.Delta ?? 0);

            case "paneldir":
                return ApplyPanelDirectory(step.Name ?? string.Empty, step.Text ?? string.Empty);

            case "demosessions":
                return ApplyDemoSessions();

            case "diagnostics":
                return ApplyDemoDiagnostics();

            case "mascotpack":
            {
                string key = Normalize(step.Name ?? step.Text ?? string.Empty);
                MascotPack next;
                if (_customPack is not null
                    && (key.Length == 0
                        || key == Normalize(_customPack.Id)
                        || key is "custom" or "demo"))
                {
                    next = _activePack.Id == _customPack.Id
                        ? (key.Length == 0 ? MascotPack.BuiltIn : _customPack)
                        : _customPack;
                }
                else if (key.Length > 0 && key != "builtin" && IsNamedStartupPack(key))
                {
                    next = MascotPack.ForCandidateName(key);
                }
                else
                {
                    next = MascotPack.BuiltIn;
                }

                ApplyMascotPack(next);
                return Result.Success();
            }

            case "boop":
            {
                if (_screen.Mascot is { } boopPanel)
                {
                    boopPanel.NowMs = _nowMs;
                    boopPanel.BoopCommand();
                }
                else
                {
                    _ = _mascotQuips.OnBoop();
                    _statusVm.SignalMascot(MascotReaction.SuccessBounce);
                }

                _ = _mascotQuips.OnDealWithIt();
                return Result.Success();
            }

            case "mascotstate":
            {
                string raw = step.Name ?? step.Text ?? step.Kind ?? string.Empty;
                if (string.IsNullOrWhiteSpace(raw))
                {
                    _mascotState = null;
                }
                else if (TryParseMascotState(raw, out MascotVisualState parsed))
                {
                    _mascotState = parsed;
                }
                else
                {
                    return Result.Failure($"unknown mascot state '{raw}'");
                }

                if (_screen.Mascot is { } statePanel)
                {
                    statePanel.StateOverride = _mascotState;
                }

                return Result.Success();
            }

            case "mascotcandidate":
            {
                string raw = step.Name ?? step.Text ?? string.Empty;
                if (string.IsNullOrWhiteSpace(raw))
                {
                    return Result.Failure($"unknown mascot candidate '{raw}'");
                }

                if (IsNamedCanvasCandidate(raw))
                {
                    MascotPack named = MascotPack.ForCandidateName(raw);
                    ApplyMascotPack(named);
                    return Result.Success();
                }

                if (!MascotCandidates.TryParse(raw, out MascotCandidateId candidate))
                {
                    return Result.Failure($"unknown mascot candidate '{raw}'");
                }

                _mascotCandidate = candidate;
                MascotCandidateEnv.SetOverrideForTests(candidate);
                if (_activePack.IsBuiltIn || IsNamedCanvasPack(_activePack))
                {
                    ApplyMascotPack(MascotPack.BuiltIn);
                }

                if (_screen.Mascot is { } candidatePanel)
                {
                    candidatePanel.Candidate = candidate;
                    candidatePanel.WindowFocused = true;
                }

                return Result.Success();
            }

            case "mascotcolor":
            {
                string raw = step.Name ?? step.Text ?? string.Empty;
                if (string.IsNullOrWhiteSpace(raw))
                {
                    _mascotColor = null;
                }
                else if (MascotStateMap.TryParseColorMode(raw, out MascotColorMode parsed))
                {
                    _mascotColor = parsed;
                }
                else
                {
                    return Result.Failure($"unknown mascot color mode '{raw}'");
                }

                if (_screen.Mascot is { } colorPanel)
                {
                    colorPanel.ColorModeOverride = _mascotColor;
                }

                _screen.Timeline.Welcome.ColorModeOverride = _mascotColor;
                return Result.Success();
            }

            case "quip":
                return ApplyQuipStep(step, Normalize(step.Name ?? step.Text ?? string.Empty));

            case "toolread" or "tooledit" or "toolbash" or "compacting" or "dealwithit"
                or "cachehit" or "highcontext":
                return ApplyQuipStep(step, op);

            case "focuspanel":
            {
                if (string.IsNullOrWhiteSpace(step.Name))
                {
                    return Result.Failure("focusPanel requires 'name'");
                }

                if (_screen.Tree.TryGetPanel(step.Name!, out Panel? target) && target is not null)
                {
                    foreach (Panel panel in _screen.Tree.Panels)
                    {
                        panel.Focused = ReferenceEquals(panel, target);
                    }

                    return Result.Success();
                }

                return ApplyPanelOpen(step.Name!);
            }

            case "panelvisible":
            {
                if (string.IsNullOrWhiteSpace(step.Name))
                {
                    return Result.Failure("panelVisible requires 'name'");
                }

                if (!_screen.Tree.TryGetPanel(step.Name!, out _))
                {
                    return Result.Failure($"unknown panel '{step.Name}'");
                }

                _screen.Tree.SetVisible(step.Name!, step.Value ?? true);
                return Result.Success();
            }

            case "subagentstart":
            {
                SubAgentCardBlock card = EnsureSubAgentCard();
                string id = string.IsNullOrWhiteSpace(step.Id)
                    ? "sub-" + (card.Tracker.Count + 1).ToString(CultureInfo.InvariantCulture)
                    : step.Id!;
                string role = string.IsNullOrWhiteSpace(step.Name) ? "explore" : step.Name!;
                string model = string.IsNullOrWhiteSpace(step.Title)
                    ? string.IsNullOrWhiteSpace(step.Text) ? _scenario.Model : step.Text!
                    : step.Title!;
                DateTimeOffset at = DebugNow();
                var prompt = new UserMessage(
                    "sub-user-" + id,
                    id,
                    at,
                    "prompt",
                    role,
                    model);
                FeedSync(new AgentStartEvent(id, [prompt], Kind: SessionKind.Subagent) { Timestamp = at });
                return Result.Success();
            }

            case "subagenttool":
            {
                string id = string.IsNullOrWhiteSpace(step.Id) ? "sub-1" : step.Id!;
                string tool = string.IsNullOrWhiteSpace(step.Tool) ? "read" : step.Tool!;
                string callId = "subcall-" + (++_subAgentToolSeq).ToString(CultureInfo.InvariantCulture);
                DateTimeOffset at = DebugNow();
                string argsJson = !string.IsNullOrWhiteSpace(step.Args)
                    ? step.Args!
                    : string.IsNullOrWhiteSpace(step.Detail)
                        ? "{}"
                        : "{\"detail\":\""
                            + step.Detail!.Replace("\\", "\\\\", StringComparison.Ordinal)
                                .Replace("\"", "\\\"", StringComparison.Ordinal)
                            + "\"}";
                string model = _scenario.Model;
                FeedSync(new MessageUpdateEvent(
                    new ToolCallStartEvent(callId, tool),
                    AssistantMessage.Empty(id, model)) { Timestamp = at });
                using (JsonDocument document = JsonDocument.Parse(argsJson))
                {
                    ToolExecutionStartEvent started = ToolExecutionStartEvent.Create(callId, tool, document.RootElement);
                    FeedSync(started with { Timestamp = at });
                }

                if (step.IsError is not null || step.Ms is not null)
                {
                    bool isError = step.IsError ?? false;
                    var result = new ToolResult(step.Output ?? (isError ? "error" : "ok"), isError);
                    FeedSync(new ToolExecutionEndEvent(callId, result, isError) { Timestamp = at });
                    if (step.Ms is { } ms)
                    {
                        EnsureSubAgentCard().Tracker.NoteToolEnd(
                            id,
                            callId,
                            isError,
                            TimeSpan.FromMilliseconds(ms),
                            at);
                    }
                }

                return Result.Success();
            }

            case "subagentstats":
            {
                string id = string.IsNullOrWhiteSpace(step.Id) ? "sub-1" : step.Id!;
                var metadata = new SessionMetadata(
                    (decimal)(step.CostUsd ?? 0),
                    step.InputTokens ?? 0,
                    step.OutputTokens ?? 0,
                    0,
                    ClampToInt(step.CacheRead ?? 0),
                    ClampToInt(step.CacheWrite ?? 0),
                    1,
                    null,
                    true);
                FeedSync(new SessionStatsEvent(id, metadata) { Timestamp = DebugNow() });
                return Result.Success();
            }

            case "subagenttranscript":
            {
                string id = string.IsNullOrWhiteSpace(step.Id) ? "sub-1" : step.Id!;
                string text = step.Text ?? step.Output ?? string.Empty;
                DateTimeOffset at = DebugNow();
                string model = _scenario.Model;
                int seq = ++_subAgentMessageSeq;
                string streamId = "sub-stream-" + seq.ToString(CultureInfo.InvariantCulture);
                FeedSync(new MessageStartEvent(AssistantMessage.Empty(id, model)) { Timestamp = at });
                FeedSync(new MessageUpdateEvent(
                    new TextDeltaEvent(streamId, text),
                    AssistantMessage.Empty(id, model)) { Timestamp = at });
                FeedSync(new MessageEndEvent(AssistantMessage.Empty(id, model)) { Timestamp = at });
                return Result.Success();
            }

            case "subagentend":
            {
                string id = string.IsNullOrWhiteSpace(step.Id) ? "sub-1" : step.Id!;
                SessionStatus status = ParseSubAgentStatus(step);
                DateTimeOffset at = DebugNow();
                string model = _scenario.Model;
                if (status == SessionStatus.Error)
                {
                    FeedSync(new AgentErrorEvent("error") { Timestamp = at });
                }

                FeedSync(new AgentEndEvent(
                    [AssistantMessage.Empty(id, model)],
                    Cancelled: status == SessionStatus.Aborted) { Timestamp = at });
                EnsureSubAgentCard().Tracker.UpdateSubAgentStatus(id, status, at);
                return Result.Success();
            }

            default:
                return Result.Failure($"unknown step op '{step.Op}'");
        }
    }

    private SubAgentCardBlock EnsureSubAgentCard() => _bridge.SubAgentCard;

    private SubAgentCardBlock? AttachedSubAgentCard =>
        _bridge.SubAgentCard.Tracker.Count > 0 ? _bridge.SubAgentCard : null;

    private DateTimeOffset DebugNow() => DateTimeOffset.UnixEpoch.AddMilliseconds(_nowMs);

    private static SessionStatus ParseSubAgentStatus(UiDebugStep step)
    {
        if (step.Cancelled == true)
            return SessionStatus.Aborted;
        if (step.IsError == true)
            return SessionStatus.Error;
        return Normalize(step.Kind ?? string.Empty) switch
        {
            "error" or "failed" or "fail" => SessionStatus.Error,
            "aborted" or "abort" or "cancelled" or "canceled" => SessionStatus.Aborted,
            "idle" => SessionStatus.Idle,
            _ => SessionStatus.Done,
        };
    }

    private UiDebugSnapshot RenderFrame()
    {
        _frameIndex++;
        _nowMs += 16;
        _clock.AdvanceMs(16);
        _bridge.Tick(_nowMs);
        AttachedSubAgentCard?.Tracker.Refresh(DebugNow());

        _screen.Composer.AgentBusy = _bridge.IsStreaming || _statusVm.Mode == StatusBarMode.Running;
        _screen.Composer.WindowFocused = true;
        _screen.Status.WindowFocused = true;
        _screen.Composer.NowMs = _nowMs;
        _screen.Status.NowMs = _nowMs;
        _screen.Timeline.Timeline.NowMs = _nowMs;
        if (_screen.Mascot is { } mascotPanel)
        {
            mascotPanel.NowMs = _nowMs;
            mascotPanel.WindowFocused = true;
            mascotPanel.StateOverride = _mascotState;
            mascotPanel.ColorModeOverride = _mascotColor;
        }

        _screen.Timeline.Welcome.WindowFocused = true;
        _screen.Timeline.Welcome.ColorModeOverride = _mascotColor;
        _screen.Timeline.Welcome.StateOverride = _mascotState;

        _screen.Status.ProjectedRetry = null;

        bool welcomeEmpty = _screen.Timeline.Timeline.Count == 0 && _screen.Timeline.Welcome.Enabled;
        _screen.Shell.SetWelcomeSidebarHidden(welcomeEmpty);
        SyncPanelDock();
        _screen.SyncTabStrip(_store.State.Chat.TabStrip, _rows);
        _screen.SyncMarkup(_store.State.Chat.Markup);
        _screen.Tree.Solve(_cols, _rows);
        if (_screen.Mascot is { } solvedMascot)
        {
            _screen.Status.FooterMascotEnabled = !welcomeEmpty && solvedMascot.Rect.Height <= 0;
        }

        Rect timelineRect = _screen.Timeline.Rect;
        int timelineWidth = timelineRect.Width > 0 ? timelineRect.Width : _cols;
        int timelineHeight = Math.Max(0, timelineRect.Height);
        _ = _screen.Timeline.Timeline.ApplyStoreState(_store.State, timelineWidth, timelineHeight);
        int frameTotal = (int)Math.Min(_screen.Timeline.Timeline.TotalHeight, int.MaxValue);
        if (frameTotal != _lastTotal || timelineHeight != _lastViewport)
        {
            _lastTotal = frameTotal;
            _lastViewport = timelineHeight;
            foreach (AppMsg message in _screen.Timeline.Timeline.MeasureMsgs(timelineHeight))
            {
                _ = _store.Dispatch(message);
            }
        }

        ProjectStore();
        _screen.Status.ProjectedElapsed = null;

        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        long started = Stopwatch.GetTimestamp();
        int writesBefore = _backend.Writes;
        long bytesBefore = _backend.TotalBytes;
        int changedCells;
        UiDebugDamage damage;
        using (ScreenSession.FrameScope frame = _session.BeginFrameScope())
        {
            Rect viewport = OverlayViewport();
            Rect fullViewport = new(0, 0, _cols, _rows);
            _screen.SyncOverlays(viewport);
            SyncHostOverlays(viewport, fullViewport);

            if (_palette.Model.Visible && _screen.Tree.Overlays.TopModal is not null)
            {
                _palette.Model.Hide();
            }

            if (_palette.Model.Visible)
            {
                _paletteLayer.Sync(viewport);
                _screen.Tree.Overlays.Push(_paletteLayer);
            }
            else
            {
                _screen.Tree.Overlays.Remove(DebugPaletteLayer.LayerId);
            }

            if (HasNonInputOverlay())
            {
                _session.HideAndParkHardwareCursor(0, 0);
            }
            else
            {
                _session.HideHardwareCursor();
            }

            _copyHits.Clear();
            bool welcomeStageActive = _welcomeStage
                && _screen.Timeline.Timeline.Count == 0
                && _screen.Timeline.Welcome.Enabled
                && !(_screen.Shell.SupportsShell && _screen.Shell.PageActive);
            _screen.Timeline.SuppressWelcomeSplash = welcomeStageActive;
            _screen.Tree.PaintPanels(_session.PaintBuffer);
            if (welcomeStageActive)
            {
                PaintWelcomeStage(HasNonInputOverlay());
            }

            _screen.Tree.Overlays.PaintOver(_session.PaintBuffer);
            changedCells = CountChangedCells(_session.PaintBuffer, _session.Back, _cols, _rows);
            damage = CaptureDamage();
            frame.Flush();
        }

        double frameMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        long allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        int bytesWritten = (int)Math.Clamp(_backend.TotalBytes - bytesBefore, 0, int.MaxValue);
        int backendWrites = _backend.Writes - writesBefore;

        return CaptureSnapshot(
            damage,
            new UiDebugRendererStats(allocBytes, frameMs, changedCells, bytesWritten, backendWrites));
    }

    private void PaintWelcomeStage(bool overlayUp)
    {
        WelcomeStagePanel stage = _screen.Timeline.Stage;
        WelcomeSplashPanel legacy = _screen.Timeline.Welcome;
        stage.InputCard.ModelLine = legacy.ModelLine;
        stage.InputCard.Hints = _settingsController.Current.Hints ? WelcomeInputCard.DefaultHints : string.Empty;
        stage.ArtStyle = legacy.ArtStyle;
        stage.SceneId = _resolvedWelcomeScene;
        stage.Layers.CopyFrom(WelcomeLayerStack.ForEffects(
            _settingsController.Current.WelcomeEffects,
            _reducedMotion));
        stage.KittyAvailable = false;
        Rect area = _screen.Shell.SupportsShell
            ? _screen.Shell.ChatRect
            : new Rect(0, 0, _cols, _rows);
        if (area.Width <= 0 || area.Height <= 0)
        {
            return;
        }

        var frame = new WelcomeStageFrame(
            stage.SceneId,
            _nowMs,
            _reducedMotion,
            CellFallbackMode.Quadrant,
            TrueColor: true,
            Focused: !overlayUp);
        stage.PaintStage(_session.PaintBuffer, area, frame, _composer);
    }

    private bool HasNonInputOverlay() =>
        AttachedSubAgentCard?.IsTranscriptOpen == true
        || _settingsWindow.Visible
        || _palette.Model.Visible
        || _modelPicker.Visible
        || _sessionPicker.Visible
        || _providerAuth.Visible
        || _contextBreakdown.Visible
        || _filePicker.Visible
        || _screen.Dialog.Visible
        || _screen.ImageViewer.Visible
        || _screen.Sheet.IsOpen
        || _screen.Markup.Visible
        || _screen.SetupChecklist.Visible
        || _screen.Tree.Overlays.HasModalBarrier;

    private void ProjectStore()
    {
        UiState state = _store.State;
        _screen.Status.ProjectedState = state;
        if (_screen.Sidebar is { } sidebar)
        {
            SideBarState projected = SideBarProjection.Project(state, _sidebarCache);
            string? activeTitle = null;
            string? activeId = _activeSessionId;
            for (int i = 0; i < state.Chat.TabStrip.Tabs.Length; i++)
            {
                SessionTab tab = state.Chat.TabStrip.Tabs[i];
                if (string.Equals(tab.SessionId.Value, _activeSessionId, StringComparison.Ordinal))
                {
                    activeTitle = tab.Title;
                    activeId = tab.SessionId.Value;
                    break;
                }
            }

            sidebar.State = projected with
            {
                SessionTitle = activeTitle ?? _scenario.SessionTitle,
                SessionId = activeId,
                Model = _modelLabel,
                Agent = _scenario.Agent,
                ContextWindow = _contextWindow,
            };
        }
    }

    private UiDebugDamage CaptureDamage()
    {
        VirtualizedChatTimeline timeline = _screen.Timeline.Timeline;
        UiDebugRect? dirtyRect = null;
        if (timeline.HasDirtyRect && timeline.TryGetDebugDirtyRect(out Rect dirty))
        {
            dirtyRect = ToDebugRect(dirty);
        }

        int fxCount = 0;
        bool fxFullScan = timeline.ConsumeFrameDamage(_fxScratch, out fxCount);
        var timelineRects = new List<UiDebugRect>(fxCount);
        for (int i = 0; i < fxCount; i++)
        {
            timelineRects.Add(ToDebugRect(_fxScratch[i]));
        }

        bool storeBroad = _store.DamageLedger.DrainInto(_damageIds, _damageRects);
        var storeIds = new List<string>(_damageIds);
        var storeRects = new List<UiDebugRect>(_damageRects.Count);
        for (int i = 0; i < _damageRects.Count; i++)
        {
            storeRects.Add(ToDebugRect(_damageRects[i]));
        }

        ViewDamageTracker tracker = _damageTracker;
        bool broad = storeBroad || _screen.Tree.IsAnimating || fxFullScan;
        if (broad)
        {
            tracker.Reset();
            return new UiDebugDamage(
                "full-scan",
                dirtyRect,
                fxFullScan,
                timelineRects,
                storeBroad,
                storeIds,
                storeRects,
                Array.Empty<UiDebugRect>());
        }

        var hints = new List<UiDebugRect>();
        Rect statusRect = _screen.Status.Rect;
        if (statusRect.Height > 0)
        {
            var rect = new Rect(0, statusRect.Y, _cols, statusRect.Height);
            _session.Damage(rect);
            hints.Add(ToDebugRect(rect));
        }

        Rect mascotRect = _screen.Mascot?.Rect ?? default;
        if (mascotRect.Height > 0)
        {
            _session.Damage(mascotRect);
            hints.Add(ToDebugRect(mascotRect));
        }

        if (_screen.Composer.IsAnimating && _screen.Composer.Rect.Height > 0)
        {
            _session.Damage(_screen.Composer.Rect);
            hints.Add(ToDebugRect(_screen.Composer.Rect));
        }

        for (int i = 0; i < fxCount; i++)
        {
            _session.Damage(_fxScratch[i]);
            hints.Add(ToDebugRect(_fxScratch[i]));
        }

        tracker.SetViewport(_cols, _rows);
        tracker.ClearRegions();
        RegisterDamageRegion(tracker, StatusPanel.DefaultId, statusRect);
        RegisterDamageRegion(tracker, ComposerPanel.DefaultId, _screen.Composer.Rect);
        RegisterDamageRegion(tracker, ChatTimelinePanel.DefaultId, _screen.Timeline.Rect);
        if (mascotRect.Height > 0)
        {
            RegisterDamageRegion(tracker, MascotPanel.DefaultId, mascotRect);
        }

        for (int i = 0; i < storeIds.Count; i++)
        {
            tracker.Damage(storeIds[i]);
        }

        for (int i = 0; i < storeRects.Count; i++)
        {
            UiDebugRect rect = storeRects[i];
            tracker.Damage(new EngineCells.Rect(rect.X, rect.Y, rect.Width, rect.Height));
        }

        Span<EngineCells.Rect> drained = stackalloc EngineCells.Rect[16];
        if (!tracker.Drain(drained, out int hintCount))
        {
            for (int i = 0; i < hintCount; i++)
            {
                EngineCells.Rect h = drained[i];
                var rect = new Rect(h.X, h.Y, h.Width, h.Height);
                _session.Damage(rect);
                hints.Add(ToDebugRect(rect));
            }
        }

        return new UiDebugDamage(
            hints.Count > 0 ? "hinted" : "full-scan",
            dirtyRect,
            fxFullScan,
            timelineRects,
            storeBroad,
            storeIds,
            storeRects,
            hints);
    }

    private static void RegisterDamageRegion(ViewDamageTracker tracker, string id, Rect rect)
    {
        if (rect.Width > 0 && rect.Height > 0)
        {
            tracker.Register(id, new EngineCells.Rect(rect.X, rect.Y, rect.Width, rect.Height));
        }
    }

    private UiDebugSnapshot CaptureSnapshot(UiDebugDamage damage, UiDebugRendererStats renderer)
    {
        var panels = new List<UiDebugPanel>();
        foreach (Panel panel in _screen.Tree.Panels)
        {
            Rect rect = panel.Rect;
            Rect content = panel.ContentRect;
            panels.Add(new UiDebugPanel(
                panel.Id,
                PanelKind(panel),
                ToDebugRect(rect),
                ToDebugRect(content),
                panel.IsVisible && rect.Width > 0 && rect.Height > 0,
                panel.IsVisible,
                panel.Focused,
                panel.Priority,
                panel.Min.Width,
                panel.Min.Height));
        }

        var layers = new List<UiDebugOverlay>();
        OverlayStack stack = _screen.Tree.Overlays;
        for (int i = 0; i < stack.Layers.Count; i++)
        {
            IOverlayLayer layer = stack.Layers[i];
            layers.Add(new UiDebugOverlay(
                layer.Id,
                ToDebugRect(layer.Bounds),
                layer.Visible,
                layer.Opaque,
                layer.HitTransparent,
                layer.IsModal));
        }

        var overlays = new UiDebugOverlays(
            layers,
            stack.TopModal?.Id,
            stack.HasModalBarrier);

        var toastItems = new List<UiDebugToast>();
        for (int i = 0; i < _screen.Toasts.Active.Count; i++)
        {
            ToastNotification toast = _screen.Toasts.Active[i];
            toastItems.Add(new UiDebugToast(
                toast.Id.ToString("N"),
                toast.Message,
                toast.Kind.ToString()));
        }

        Rect viewport = OverlayViewport();
        Rect toastBounds = _screen.Toasts.ComputeBounds(viewport);
        var toasts = new UiDebugToasts(
            _screen.Toasts.Count,
            _screen.Toasts.Active.Count,
            !_screen.Toasts.IsEmpty && toastBounds.Width > 0 && toastBounds.Height > 0,
            ToDebugRect(toastBounds),
            toastItems);

        var blocks = new List<UiDebugTimelineBlock>();
        _screen.Timeline.Timeline.CaptureDebugTimeline(_screen.Timeline.Rect, blocks, out UiDebugScroll scroll);
        VirtualizedChatTimeline debugTimeline = _screen.Timeline.Timeline;
        for (int i = 0; i < blocks.Count; i++)
        {
            UiDebugTimelineBlock block = blocks[i];
            if (block.Index >= 0
                && block.Index < debugTimeline.Count
                && block.Kind == "table"
                && (debugTimeline.BlockAt(block.Index) as TableBlock
                    ?? (debugTimeline.BlockAt(block.Index) as AssistantMarkdownBlock)?.DebugTable) is { } tableBlock)
            {
                blocks[i] = block with { Table = CaptureTable(tableBlock) };
            }
        }

        var timeline = new UiDebugTimelineView(
            _screen.Timeline.Timeline.Count,
            blocks,
            scroll);

        PromptBuffer buffer = _composer.Buffer;
        var composer = new UiDebugComposer(
            buffer.SnapshotText(),
            buffer.Cursor,
            buffer.Length,
            buffer.LineCount,
            _composer.QueuedCount,
            _screen.Composer.IsAnimating,
            _screen.Composer.WindowFocused);

        var statusSegments = BuildStatusSegments();
        string statusMode = _screen.Status.ProjectedState is { } projected
            ? StatusProjectorPanel.MapMode(projected.Chat.Status).ToString()
            : _screen.Status.Vm.Mode.ToString();
        string statusRow = ReadRow(
            _session.PaintBuffer,
            _screen.Status.Rect.X,
            _screen.Status.Rect.Width,
            _screen.Status.Rect.Y);
        UiDebugStatus status = CaptureStatus(statusMode, statusRow, statusSegments);

        UiDebugSidebar sidebar = CaptureSidebar();
        UiDebugTabs tabs = CaptureTabs();
        UiDebugSettings settings = CaptureSettings();
        UiDebugQuip quip = CaptureQuip();
        UiDebugWelcome welcome = CaptureWelcome();
        (int X, int Y)? cursor = _session.LastFrame.Cursor;
        var hardwareCursor = new UiDebugHardwareCursor(
            _session.HardwareCursorHidden == true,
            cursor?.X,
            cursor?.Y,
            cursor is null || (cursor.Value.X == 0 && cursor.Value.Y == 0));
        IReadOnlyList<string>? grid = _scenario.Grid ? CaptureGrid() : null;
        UiDebugNode tree = CaptureTree(
            damage,
            timeline,
            status,
            sidebar,
            composer,
            out IReadOnlyList<UiDebugCell>? cellGrid);
        var clipboard = new UiDebugClipboard(_clipboardText, _clipboardSource, _copyCount);

        return new UiDebugSnapshot(
            _frameIndex,
            _scenario.Name,
            _cols,
            _rows,
            _themeName,
            _reducedMotion,
            panels,
            overlays,
            toasts,
            timeline,
            damage,
            composer,
            status,
            sidebar,
            renderer,
            tree,
            grid,
            cellGrid,
            tabs,
            clipboard,
            settings,
            hardwareCursor,
            quip,
            welcome);
    }

    private UiDebugQuip CaptureQuip()
    {
        WelcomeSplashPanel welcome = _screen.Timeline.Welcome;
        bool welcomeBubble = welcome.Visible && welcome.BubbleText.Length > 0 && welcome.BubbleRect.Width > 0;
        Rect bubbleRect = welcomeBubble ? welcome.BubbleRect : default;
        bool panelBubble = false;
        if (!welcomeBubble && _screen.Mascot is { } mascot && mascot.LastBubbleRect.Width > 0)
        {
            bubbleRect = mascot.LastBubbleRect;
            panelBubble = _mascotQuips.IsVisible;
        }

        string text = welcomeBubble ? welcome.BubbleText : _mascotQuips.CurrentText;
        string mode = _mascotQuips.Mode switch
        {
            MascotQuipMode.RuMemes => "ru-memes",
            MascotQuipMode.En => "en",
            _ => "off",
        };
        return new UiDebugQuip(
            welcomeBubble || panelBubble,
            text,
            mode,
            _mascotQuips.Language,
            _activePack.Id,
            _activePack.Name,
            ToDebugRect(bubbleRect),
            MascotQuips.EventKeyOf(_mascotQuips.LastEvent),
            _mascotQuips.LastCount);
    }

    private UiDebugWelcome CaptureWelcome()
    {
        WelcomeSplashPanel welcome = _screen.Timeline.Welcome;
        return new UiDebugWelcome(
            welcome.Enabled,
            welcome.Visible,
            ToDebugRect(welcome.HeaderRect),
            ToDebugRect(welcome.MascotRect),
            ToDebugRect(welcome.BubbleRect),
            ToDebugRect(welcome.CheatSheetRect),
            UiSettings.ToWire(welcome.Backdrop),
            UiSettings.ToWire(welcome.ArtStyle),
            _settingsController.Current.WelcomeScene,
            UiSettings.ToWire(_settingsController.Current.WelcomeEffects),
            WelcomeSceneCatalog.ToWire(_resolvedWelcomeScene),
            ResolvedWelcomeEffects(),
            _welcomeFrameTimeMs);
    }

    private WelcomeSceneId ResolveWelcomeScene(string welcomeSceneSetting)
    {
        var settings = UiSettings.Default with
        {
            WelcomeScene = welcomeSceneSetting,
            LastWelcomeScene = UiSettings.ParseLastWelcomeScene(_scenario.LastWelcomeScene),
            Mascot = ParseMascot(_scenario.Mascot),
            MascotCandidate = string.IsNullOrWhiteSpace(_scenario.MascotCandidate)
                ? UiSettings.Default.MascotCandidate
                : _scenario.MascotCandidate,
        };
        MascotCandidateId? explicitMascot = MascotCandidates.TryParse(_scenario.MascotCandidate, out MascotCandidateId parsed)
            ? parsed
            : null;
        int seed = unchecked((int)(_welcomeFrameTimeMs ^ (_welcomeFrameTimeMs >> 32)));
        return WelcomeScenePicker.Resolve(settings, explicitMascot, seed, _scenario.LastWelcomeScene);
    }

    private string ResolvedWelcomeEffects()
    {
        WelcomeEffectsMode mode = _settingsController.Current.WelcomeEffects;
        WelcomeLayerStack stack = WelcomeLayerStack.ForEffects(mode, _reducedMotion);
        var intensities = stack.ToSceneIntensities(_reducedMotion);
        if (intensities.Light <= 0f && intensities.Water <= 0f && intensities.Particles <= 0f && intensities.PostFx <= 0f)
        {
            return "off";
        }

        return _reducedMotion ? "static" : UiSettings.ToWire(mode);
    }

    private Rect OverlayViewport()
    {
        Rect timeline = _screen.Timeline.Rect;
        return timeline.Width > 0 && timeline.Height > 0
            ? timeline
            : new Rect(0, 0, _cols, Math.Max(1, _rows - 1));
    }

    private List<UiDebugStatusSegment> BuildStatusSegments()
    {
        StatusPanel panel = _screen.Status;
        var segments = new StatusSeg[StatusProjectorPanel.MaxSegments];
        var result = new List<UiDebugStatusSegment>(StatusProjectorPanel.MaxSegments + 1);
        int count;
        if (panel.ProjectedState is { } state)
        {
            int used = 0;
            int window = 0;
            if (panel.Vm.TryGetContextTokens(out int usedTokens) && panel.Vm.ContextWindow > 0)
            {
                used = usedTokens;
                window = panel.Vm.ContextWindow;
            }

            count = StatusProjectorPanel.BuildSegments(
                state,
                segments,
                panel.ProjectedRetry,
                panel.ProjectedElapsed,
                null,
                used,
                window);
            StatusBarMode mode = StatusProjectorPanel.MapMode(state.Chat.Status);
            if (StatusProjectorPanel.MapRhythm(mode) is { } rhythm)
            {
                long spinTick = _reducedMotion ? 0 : panel.Tick;
                result.Add(new UiDebugStatusSegment(
                    SpinnerStrip.FrameString(spinTick, rhythm),
                    StatusAccent.Accent.ToString(),
                    FixedPriority: true));
            }
        }
        else
        {
            count = panel.Vm.BuildSegments(segments);
        }

        for (int i = 0; i < count; i++)
        {
            result.Add(new UiDebugStatusSegment(
                segments[i].Text,
                segments[i].Accent.ToString(),
                segments[i].FixedPriority));
        }

        return result;
    }

    private UiDebugSidebar CaptureSidebar()
    {
        if (_screen.Sidebar is not { } sidebar)
        {
            return new UiDebugSidebar(
                false,
                false,
                default,
                null,
                null,
                null,
                0,
                0,
                0,
                0,
                0,
                0,
                0,
                0,
                Array.Empty<string>(),
                0,
                0,
                0,
                Array.Empty<UiDebugSidebarSection>());
        }

        SideBarState state = sidebar.State;
        Rect rect = sidebar.Rect;
        bool visible = sidebar.IsVisible && rect.Width > 0 && rect.Height > 0;
        long promptTotal = state.TokensIn + state.TokensCacheRead + state.TokensCacheWrite;
        int cacheHit = state.TokensCacheRead + state.TokensCacheWrite <= 0 || promptTotal <= 0
            ? 0
            : (int)Math.Round(
                state.TokensCacheRead * 100.0 / promptTotal,
                MidpointRounding.AwayFromZero);
        int contextPercent = state.ContextPercent;
        int mcpConnected = 0;
        if (state.McpServers is { } servers)
        {
            for (int i = 0; i < servers.Count; i++)
            {
                if (servers[i].State == McpServerState.Connected)
                {
                    mcpConnected++;
                }
            }
        }

        IReadOnlyList<string> files = state.ModifiedFiles ?? Array.Empty<string>();
        List<UiDebugSidebarSection> sections = visible
            ? ExtractSidebarSections(_session.PaintBuffer, rect)
            : [];
        UiDebugTokensCache tokensCache = CaptureTokensCache(
            sections,
            state,
            cacheHit,
            contextPercent,
            promptTotal);

        return new UiDebugSidebar(
            true,
            visible,
            ToDebugRect(rect),
            state.SessionTitle,
            state.Model,
            state.Agent,
            state.TokensIn,
            state.TokensOut,
            state.CostUsd,
            state.TokensCacheRead,
            state.TokensCacheWrite,
            cacheHit,
            contextPercent,
            state.ContextWindow,
            files,
            state.LspErrors,
            state.LspWarnings,
            mcpConnected,
            sections,
            state.SessionId,
            tokensCache);
    }

    private static UiDebugTokensCache CaptureTokensCache(
        IReadOnlyList<UiDebugSidebarSection> sections,
        SideBarState state,
        int cacheHit,
        int contextPercent,
        long promptTotal)
    {
        string? tokensLine = null;
        string? costLine = null;
        string? cacheLine = null;
        string? contextLine = null;
        for (int i = 0; i < sections.Count; i++)
        {
            UiDebugSidebarSection section = sections[i];
            if (!string.Equals(section.Title, "TOKENS & CACHE", StringComparison.Ordinal))
            {
                continue;
            }

            for (int line = 0; line < section.Lines.Count; line++)
            {
                string text = section.Lines[line];
                if (tokensLine is null && text.Contains(ArrowUpChar))
                {
                    tokensLine = text;
                }
                else if (costLine is null && text.StartsWith('$'))
                {
                    costLine = text;
                }
                else if (cacheLine is null && text.StartsWith("cache ", StringComparison.Ordinal))
                {
                    cacheLine = text;
                }
                else if (contextLine is null && text.StartsWith("ctx ", StringComparison.Ordinal))
                {
                    contextLine = text;
                }
            }

            return new UiDebugTokensCache(
                true,
                tokensLine,
                costLine,
                cacheLine,
                contextLine,
                promptTotal,
                state.TokensCacheRead,
                state.TokensCacheWrite,
                cacheHit,
                state.CostUsd,
                contextPercent,
                state.ContextWindow);
        }

        return new UiDebugTokensCache(
            false,
            null,
            null,
            null,
            null,
            promptTotal,
            state.TokensCacheRead,
            state.TokensCacheWrite,
            cacheHit,
            state.CostUsd,
            contextPercent,
            state.ContextWindow);
    }

    private static UiDebugTable CaptureTable(TableBlock block)
    {
        var table = block.Table;
        var alignments = new List<string>(table.Alignments.Count);
        for (int i = 0; i < table.Alignments.Count; i++)
        {
            alignments.Add(table.Alignments[i].ToString());
        }

        return new UiDebugTable(
            block.RawText(),
            table.Headers.Count,
            table.Rows.Count,
            table.Headers,
            table.Rows,
            alignments);
    }

    internal static bool TryFindGlyph(
        ScreenBuffer buffer,
        Rect area,
        char glyph,
        char alternate,
        out Rect found)
    {
        int left = Math.Max(0, area.X);
        int right = Math.Min(buffer.Cols, area.Right);
        int top = Math.Max(0, area.Y);
        int bottom = Math.Min(buffer.Rows, area.Bottom);
        for (int y = top; y < bottom; y++)
        {
            for (int x = left; x < right; x++)
            {
                Cell cell = buffer.Get(x, y);
                if (cell.Width == Cell.WSkip)
                {
                    continue;
                }

                int rune = cell.Rune;
                if (rune == glyph || (alternate != '\0' && rune == alternate))
                {
                    found = new Rect(x, y, 1, 1);
                    return true;
                }
            }
        }

        found = default;
        return false;
    }

    internal static bool TryFindText(
        ScreenBuffer buffer,
        Rect area,
        string text,
        out Rect found)
    {
        found = default;
        if (text.Length == 0)
        {
            return false;
        }

        int left = Math.Max(0, area.X);
        int right = Math.Min(buffer.Cols, area.Right);
        int top = Math.Max(0, area.Y);
        int bottom = Math.Min(buffer.Rows, area.Bottom);
        for (int y = top; y < bottom; y++)
        {
            for (int x = left; x <= right - text.Length; x++)
            {
                bool match = true;
                for (int i = 0; i < text.Length; i++)
                {
                    Cell cell = buffer.Get(x + i, y);
                    if (cell.Width == Cell.WSkip || cell.Rune != text[i])
                    {
                        match = false;
                        break;
                    }
                }

                if (match)
                {
                    found = new Rect(x, y, text.Length, 1);
                    return true;
                }
            }
        }

        return false;
    }

    private UiDebugStatus CaptureStatus(
        string mode,
        string rowText,
        IReadOnlyList<UiDebugStatusSegment> segments)
    {
        string? tokensText = null;
        long? tokensIn = null;
        long? tokensOut = null;
        int? cachePercent = null;
        string? cacheText = null;
        double? costUsd = null;
        string? costText = null;
        int? contextPercent = null;

        for (int i = 0; i < segments.Count; i++)
        {
            string text = segments[i].Text;
            if (tokensText is null && text.Contains(ArrowUpChar) && text.Contains(ArrowDownChar))
            {
                tokensText = text;
                int up = text.IndexOf(ArrowUpChar);
                int down = text.IndexOf(ArrowDownChar);
                if (up > 0 && down > up)
                {
                    tokensIn = ParseCompactTokens(text[..up]);
                    tokensOut = ParseCompactTokens(text[(up + 1)..down]);
                }
            }
            else if (cacheText is null && text.StartsWith("cache ", StringComparison.Ordinal) && text.EndsWith('%'))
            {
                cacheText = text;
                if (int.TryParse(
                        text.AsSpan(6, text.Length - 7),
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out int hit))
                {
                    cachePercent = hit;
                }
            }
            else if (costText is null && (text.StartsWith('$') || text == "—"))
            {
                costText = text;
                if (text.StartsWith('$')
                    && double.TryParse(
                        text.AsSpan(1),
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture,
                        out double parsed))
                {
                    costUsd = parsed;
                }
            }
            else if (contextPercent is null && text.StartsWith("ctx ", StringComparison.Ordinal) && text.EndsWith('%'))
            {
                if (int.TryParse(
                        text.AsSpan(4, text.Length - 5),
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out int pct))
                {
                    contextPercent = pct;
                }
            }
        }

        UiDebugMascot mascot = CaptureMascot(mode, rowText);
        return new UiDebugStatus(
            mode,
            rowText,
            segments,
            _statusVm.Mode.ToString(),
            _statusVm.Phase.ToString(),
            tokensIn,
            tokensOut,
            cachePercent,
            costUsd,
            contextPercent,
            tokensText,
            cacheText,
            costText,
            mascot);
    }

    private UiDebugMascot CaptureMascot(string statusMode, string statusRow)
    {
        WelcomeSplashPanel splash = _screen.Timeline.Welcome;
        if (splash.Visible && splash.IsThreeD && splash.MascotRect.Width > 0 && splash.MascotRect.Height > 0)
        {
            MascotVisualState splashState = _mascotState
                ?? MascotStateMap.FromQuipEvent(_mascotQuips.LastEvent);
            string splashCandidate = IsNamedCanvasPack(splash.Pack)
                ? splash.Pack.Id
                : (splash.CandidateOverride ?? splash.Pack.ThreeDCandidate).ToString();
            string splashStateName = splashState.ToString();
            return new UiDebugMascot(
                true,
                splashStateName,
                null,
                splashState == MascotVisualState.Sleep,
                _statusVm.Mode.ToString(),
                _statusVm.Phase.ToString(),
                splashCandidate,
                splashStateName,
                splash.FrameHash);
        }

        if (_screen.Mascot is { } threePanel
            && threePanel.IsThreeD
            && threePanel.Rect.Width > 0
            && threePanel.Rect.Height > 0)
        {
            MascotVisualState visual = threePanel.VisualState;
            string stateName = visual.ToString();
            string candidateName = IsNamedCanvasPack(_activePack)
                ? _activePack.Id
                : threePanel.Candidate.ToString();
            return new UiDebugMascot(
                true,
                stateName,
                null,
                visual == MascotVisualState.Sleep,
                _statusVm.Mode.ToString(),
                _statusVm.Phase.ToString(),
                candidateName,
                stateName,
                threePanel.Engine?.FrameHash);
        }

        if (_screen.Status.FooterPack.IsThreeD)
        {
            MascotCandidateId candidate = _screen.Status.FooterPack.ThreeDCandidate;
            for (int i = 0; i < MascotVisualStateInfo.Count; i++)
            {
                var state = (MascotVisualState)i;
                string glyph = MascotCandidates.FooterGlyph(candidate, state).TrimEnd();
                string ascii = MascotCandidates.FooterAsciiGlyph(candidate, state).TrimEnd();
                if (statusRow.Contains(glyph, StringComparison.Ordinal)
                    || statusRow.Contains(ascii, StringComparison.Ordinal))
                {
                    string stateName = state.ToString();
                    return new UiDebugMascot(
                        true,
                        stateName,
                        glyph,
                        state == MascotVisualState.Sleep,
                        _statusVm.Mode.ToString(),
                        _statusVm.Phase.ToString(),
                        candidate.ToString(),
                        stateName);
                }
            }
        }

        string? art = null;
        if (_screen.Mascot is { } panel && panel.Rect.Width > 0 && panel.Rect.Height > 0)
        {
            var rect = new Rect(panel.Rect.X, panel.Rect.Y, panel.Rect.Width, panel.Rect.Height);
            int left = Math.Max(0, rect.X);
            int right = Math.Min(_session.PaintBuffer.Cols, rect.Right);
            int top = Math.Max(0, rect.Y);
            int bottom = Math.Min(_session.PaintBuffer.Rows, rect.Bottom);
            for (int y = top; y < bottom && art is null; y++)
            {
                string row = ReadRow(_session.PaintBuffer, left, right - left, y);
                art = MatchMascotArt(row);
            }
        }
        else if (MascotModeEnv.Current != MascotMode.Off)
        {
            art = MatchMascotArt(statusRow);
        }

        if (art is null)
        {
            return new UiDebugMascot(
                false,
                null,
                null,
                false,
                _statusVm.Mode.ToString(),
                _statusVm.Phase.ToString());
        }

        bool sleeping = ContainsMascotFrame(AmbientMascot.SleepingFrames, art);
        string mood;
        if (sleeping)
        {
            mood = nameof(MascotMood.Sleeping);
        }
        else if (ContainsMascotFrame(AmbientMascot.ErrorFrames, art)
                 || ContainsMascotFrame(AmbientMascot.ErrorBlinkFrames, art))
        {
            mood = nameof(MascotMood.Error);
        }
        else if (ContainsMascotFrame(AmbientMascot.SuccessFrames, art)
                 || ContainsMascotFrame(AmbientMascot.SuccessBounceFrames, art))
        {
            mood = nameof(MascotMood.Success);
        }
        else if (ContainsMascotFrame(AmbientMascot.AwaitingFrames, art)
                 || ContainsMascotFrame(AmbientMascot.ApprovalWiggleFrames, art))
        {
            mood = nameof(MascotMood.Awaiting);
        }
        else if (string.Equals(statusMode, nameof(StatusBarMode.Running), StringComparison.Ordinal)
                 || _statusVm.Mode == StatusBarMode.Running)
        {
            mood = nameof(MascotMood.Working);
        }
        else
        {
            mood = nameof(MascotMood.Idle);
        }

        return new UiDebugMascot(
            true,
            mood,
            art,
            sleeping,
            _statusVm.Mode.ToString(),
            _statusVm.Phase.ToString());
    }

    private static string? MatchMascotArt(string row)
    {
        MascotMood[] moods =
        [
            MascotMood.Idle,
            MascotMood.Working,
            MascotMood.Awaiting,
            MascotMood.Sleeping,
            MascotMood.Thinking,
            MascotMood.ToolCall,
            MascotMood.Error,
            MascotMood.Success,
        ];
        for (int m = 0; m < moods.Length; m++)
        {
            string[] frames = AmbientMascot.FramesOf(moods[m]);
            for (int i = 0; i < frames.Length; i++)
            {
                if (row.EndsWith(frames[i], StringComparison.Ordinal)
                    || row.Contains(frames[i], StringComparison.Ordinal))
                {
                    return frames[i];
                }
            }
        }

        string[] reactions =
        [
            .. AmbientMascot.ErrorBlinkFrames,
            .. AmbientMascot.SuccessBounceFrames,
            .. AmbientMascot.ApprovalWiggleFrames,
        ];
        for (int i = 0; i < reactions.Length; i++)
        {
            if (row.Contains(reactions[i], StringComparison.Ordinal))
            {
                return reactions[i];
            }
        }

        return null;
    }

    private static bool ContainsMascotFrame(string[] frames, string art)
    {
        for (int i = 0; i < frames.Length; i++)
        {
            if (string.Equals(frames[i], art, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static long? ParseCompactTokens(string raw)
    {
        ReadOnlySpan<char> span = raw.AsSpan().Trim();
        if (span.IsEmpty)
        {
            return null;
        }

        double multiplier = 1;
        char suffix = span[^1];
        if (suffix is 'K' or 'k')
        {
            multiplier = 1_000;
            span = span[..^1];
        }
        else if (suffix is 'M' or 'm')
        {
            multiplier = 1_000_000;
            span = span[..^1];
        }

        return double.TryParse(span, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? (long?)Math.Round(value * multiplier, MidpointRounding.AwayFromZero)
            : null;
    }

    private UiDebugTabs CaptureTabs()
    {
        SessionTabStripPanel? panel = _screen.Tabs;
        TabStripState strip = _store.State.Chat.TabStrip;
        var items = new List<UiDebugTab>(strip.Tabs.Length);
        Rect panelRect = panel?.Rect ?? default;
        TabStripPlan plan = panel?.LastPlan ?? TabStripPlan.Hidden;
        bool present = panel is not null;
        bool visible = panel is not null
            && panel.IsVisible
            && panelRect.Width > 0
            && panelRect.Height > 0
            && plan.IsVisible;

        for (int i = 0; i < strip.Tabs.Length; i++)
        {
            SessionTab tab = strip.Tabs[i];
            bool active = strip.ActiveTabId is { } activeId
                && string.Equals(activeId.Value, tab.SessionId.Value, StringComparison.Ordinal);
            UiDebugRect? rect = null;
            UiDebugRect? closeRect = null;
            if (visible)
            {
                for (int c = 0; c < plan.Cells.Length; c++)
                {
                    TabCell cell = plan.Cells[c];
                    if (cell.Index != i)
                    {
                        continue;
                    }

                    var tabRect = new Rect(panelRect.X + cell.X, panelRect.Y, cell.Width, 1);
                    rect = ToDebugRect(tabRect);
                    if (TryFindGlyph(_session.PaintBuffer, tabRect, '×', '✕', out Rect close))
                    {
                        closeRect = ToDebugRect(close);
                    }

                    break;
                }
            }

            items.Add(new UiDebugTab(
                i,
                tab.SessionId.Value,
                tab.Title,
                active,
                tab.IsPinned,
                tab.IsDirty,
                tab.HasError,
                tab.ShortStatus,
                rect,
                closeRect));
        }

        return new UiDebugTabs(
            present,
            visible,
            ToDebugRect(panelRect),
            strip.ActiveTabId?.Value,
            _activeSessionId,
            strip.Tabs.Length,
            items);
    }

    private UiDebugSettings CaptureSettings()
    {
        if (!_settingsWindow.Visible)
        {
            return new UiDebugSettings(
                false,
                null,
                0,
                0,
                null,
                0,
                0,
                null,
                null,
                false);
        }

        string? value = _settingsWindow.Editor.IsEditing
            ? _settingsWindow.Editor.EditDraft
            : _settingsWindow.Editor.ThemePreview.Length > 0 ? _settingsWindow.Editor.ThemePreview : null;
        return new UiDebugSettings(
            true,
            _settingsWindow.Editor.CategoryTitle,
            _settingsWindow.Editor.CategoryIndex,
            SettingsCatalog.CategoryTitles.Count,
            null,
            _settingsWindow.Editor.ControlIndex,
            0,
            value,
            string.IsNullOrEmpty(_settingsController.LastError) ? null : _settingsController.LastError,
            _settingsWindow.Editor.IsEditing,
            _settingsWindow.Editor.FocusOnControls,
            _settingsWindow.Editor.IsSearching,
            _settingsWindow.Editor.SearchQuery,
            _settingsWindow.Editor.EditDraft);
    }

    private static List<UiDebugSidebarSection> ExtractSidebarSections(ScreenBuffer buffer, Rect rect)
    {
        var sections = new List<UiDebugSidebarSection>();
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return sections;
        }

        int left = Math.Max(0, rect.X);
        int right = Math.Min(buffer.Cols, rect.Right);
        int top = Math.Max(0, rect.Y);
        int bottom = Math.Min(buffer.Rows, rect.Bottom);
        if (left >= right || top >= bottom)
        {
            return sections;
        }

        string? title = null;
        List<string>? lines = null;
        for (int y = top; y < bottom; y++)
        {
            string row = ReadRow(buffer, left, right - left, y);
            bool heading = rect.X + 2 >= 0
                && rect.X + 2 < buffer.Cols
                && buffer.Get(rect.X + 2, y).Rune == '●';
            if (heading)
            {
                if (title is not null)
                {
                    sections.Add(new UiDebugSidebarSection(title, lines ?? []));
                }

                int dot = row.IndexOf('●');
                title = (dot >= 0 ? row[(dot + 1)..] : row).Trim();
                lines = [];
                continue;
            }

            if (title is null)
            {
                continue;
            }

            string trimmed = row.Trim();
            if (trimmed.Length == 0 || trimmed == "│")
            {
                continue;
            }

            bool rule = true;
            foreach (char c in trimmed)
            {
                if (c is not ('│' or '─' or ' '))
                {
                    rule = false;
                    break;
                }
            }

            if (rule)
            {
                continue;
            }

            trimmed = trimmed.TrimStart('│').Trim();
            if (trimmed.Length > 0)
            {
                lines!.Add(trimmed);
            }
        }

        if (title is not null)
        {
            sections.Add(new UiDebugSidebarSection(title, lines ?? []));
        }

        return sections;
    }

    private List<string> CaptureGrid()
    {
        var rows = new List<string>(_rows);
        for (int y = 0; y < _rows; y++)
        {
            rows.Add(ReadRow(_session.PaintBuffer, 0, _cols, y));
        }

        return rows;
    }

    private static string ReadRow(ScreenBuffer buffer, int x, int width, int y)
    {
        if (y < 0 || y >= buffer.Rows || width <= 0)
        {
            return string.Empty;
        }

        int start = Math.Max(0, x);
        int end = Math.Min(buffer.Cols, x + width);
        if (start >= end)
        {
            return string.Empty;
        }

        var builder = new StringBuilder(end - start);
        for (int col = start; col < end; col++)
        {
            Cell cell = buffer.Get(col, y);
            if (cell.Width == Cell.WSkip)
            {
                continue;
            }

            if (Rune.IsValid(cell.Rune))
            {
                builder.Append(new Rune(cell.Rune).ToString());
            }
            else
            {
                builder.Append(' ');
            }
        }

        return builder.ToString().TrimEnd();
    }

    private static int CountChangedCells(
        ScreenBuffer painted,
        EngineCells.ScreenBuffer previous,
        int cols,
        int rows)
    {
        int changed = 0;
        int width = Math.Min(cols, Math.Min(painted.Cols, previous.Cols));
        int height = Math.Min(rows, Math.Min(painted.Rows, previous.Rows));
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                Cell next = painted.Get(x, y);
                EngineCells.Cell prev = previous.Get(x, y);
                if (next.Rune != prev.Rune
                    || next.Fg != prev.Fg
                    || next.Bg != prev.Bg
                    || next.Flags != prev.Flags
                    || next.Width != prev.Width)
                {
                    changed++;
                }
            }
        }

        return changed;
    }

    private void HandleAgentStart(
        IReadOnlyList<UiDebugMessage>? messages,
        string? sessionId,
        int? contextWindow)
    {
        if (contextWindow is > 0)
        {
            _contextWindow = contextWindow.Value;
        }

        string sid = string.IsNullOrWhiteSpace(sessionId) ? _scenario.SessionId : sessionId!;
        _activeSessionId = sid;
        IReadOnlyList<AgentMessage> history = BuildMessages(messages, sid);
        FeedSync(new AgentStartEvent(sid, history));
        if (_contextWindow > 0 && _hasContextUsage)
        {
            _statusVm.SetContext(_contextUsed, _contextWindow);
        }
    }

    private IReadOnlyList<AgentMessage> BuildMessages(
        IReadOnlyList<UiDebugMessage>? messages,
        string sessionId)
    {
        var list = new List<AgentMessage>();
        if (messages is null)
        {
            return list;
        }

        for (int i = 0; i < messages.Count; i++)
        {
            UiDebugMessage message = messages[i];
            string id = string.IsNullOrWhiteSpace(message.Id)
                ? sessionId + "-msg-" + i.ToString(CultureInfo.InvariantCulture)
                : message.Id!;
            if (string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase))
            {
                list.Add(new UserMessage(
                    id,
                    sessionId,
                    DateTimeOffset.UnixEpoch,
                    message.Text,
                    _scenario.Agent,
                    _scenario.Model));
            }
            else
            {
                list.Add(new AssistantMessage(
                    id,
                    sessionId,
                    DateTimeOffset.UnixEpoch,
                    [new TextPart(message.Text)],
                    StopReason.Stop,
                    new Usage(0, 0),
                    _scenario.Model));
            }
        }

        return list;
    }

    private void FeedSync(AgentEvent evt)
    {
        ValueTask accepted = _bridge.AcceptAsync(evt);
        if (!accepted.IsCompletedSuccessfully)
        {
            throw new InvalidOperationException(
                "ChatScreenBridge.AcceptAsync must complete synchronously for the headless driver.");
        }

        if (!_bridge.LastAcceptedEventWasChild)
        {
            _ = _store.Dispatch(new ChatAppMsg.Agent(evt));
        }
    }

    private void HandleKey(KeyEvent key)
    {
        // The live host routes modal overlay keys directly (ReplInputLoop);
        // OverlayStack.RouteKey is the dead plane this host does not call.
        if (_providerAuth.Visible)
        {
            _ = _providerAuth.HandleKey(key);
            if (_providerAuth.StateMachine.TakePendingSave() is { } save)
            {
                _providerAuth.StateMachine.CompleteSave(save.ProviderId, save.Key);
            }

            if (_providerAuth.StateMachine.TakePendingRemove() is { } remove)
            {
                _providerAuth.StateMachine.CompleteRemove(remove.ProviderId);
            }

            return;
        }

        if (_settingsWindow.Visible)
        {
            _ = _settingsWindow.HandleKey(key);
            return;
        }

        if (_modelPicker.Visible)
        {
            _ = _modelPicker.HandleKey(key);
            return;
        }

        if (_sessionPicker.Visible)
        {
            _ = _sessionPicker.HandleKey(key);
            return;
        }

        if (_contextBreakdown.Visible)
        {
            _ = _contextBreakdown.HandleKey(key);
            return;
        }

        if (_filePicker.Visible)
        {
            _ = _filePicker.HandleKey(key);
            return;
        }

        if (_palette.Model.Visible)
        {
            _ = _palette.HandleKey(key);
            return;
        }

        if (_screen.Dialog.Visible)
        {
            _ = _screen.Dialog.HandleKey(key);
            return;
        }

        if (_screen.ImageViewer.Visible)
        {
            _ = _screen.ImageViewer.HandleKey(key);
            return;
        }

        if (_screen.Sheet.IsOpen)
        {
            _ = _screen.Sheet.HandleKey(key);
            return;
        }

        if (_screen.Markup.Visible)
        {
            _ = _screen.Markup.HandleKey(key);
            return;
        }

        if (_screen.Tree.Overlays.HasModalBarrier)
        {
            return;
        }

        if (AttachedSubAgentCard is { } subAgentCard
            && KeyEventMapper.TryMap(key, out UiKeyDto subDto)
            && subAgentCard.HandleKey(KeyEventAdapter.ToUiKey(subDto)))
        {
            return;
        }

        if (!string.IsNullOrEmpty(_store.State.Ui.FocusedPanelId)
            && KeyEventMapper.TryMap(key, out UiKeyDto panelDto)
            && ChatScreenPanelDock.RoutePanelKey(
                _panels.Registry,
                _store.State,
                KeyEventAdapter.ToUiKey(panelDto),
                _panelServices,
                _cols,
                _rows,
                _screen.Shell.SupportsShell ? _screen.Shell.Config : null))
        {
            return;
        }

        if (_screen.Tabs is { } tabs && (key.Modifiers & KeyModifiers.Ctrl) != 0)
        {
            if (key.Key == KeyCode.Tab)
            {
                if ((key.Modifiers & KeyModifiers.Shift) != 0)
                {
                    _ = tabs.Previous();
                }
                else
                {
                    _ = tabs.Next();
                }

                return;
            }

            if (key.Key == KeyCode.Char
                && key.Character.Value >= '1'
                && key.Character.Value <= '9')
            {
                _ = tabs.ActivateSlot(key.Character.Value - '0');
                return;
            }
        }

        if (_bridge.TryRouteApprovalKey(key))
        {
            return;
        }

        if (_composer.Buffer.IsEmpty && _bridge.TryRouteToolCardKey(key))
        {
            return;
        }

        ComposerAction action = _composer.HandleKey(key);
        if (action == ComposerAction.Submitted
            && string.Equals(_composer.Buffer.SnapshotText().Trim(), "/settings", StringComparison.Ordinal))
        {
            _composer.Buffer.Clear();
            _settingsWindow.Open();
        }
    }

    private void SendText(string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        foreach (Rune rune in text.EnumerateRunes())
        {
            HandleKey(KeyEvent.Char(rune));
        }
    }

    private void RouteMouse(UiDebugStep step)
    {
        Input.MouseEventType type = ParseMouseType(step.Type);
        Input.MouseButton button = ParseMouseButton(step.Button);
        int x = step.X ?? 0;
        int y = step.Y ?? 0;
        var mouse = new Input.MouseEvent(
            type,
            button,
            x,
            y,
            Input.KeyModifiers.None);
        if (_bridge.TryRouteApprovalClick(mouse))
        {
            return;
        }

        if (type is Input.MouseEventType.Press or Input.MouseEventType.Click
            && button == Input.MouseButton.Left
            && AttachedSubAgentCard?.HandleClick(x, y) == true)
        {
            return;
        }

        if (_bridge.TryRouteToolCardClick(mouse))
        {
            return;
        }

        if (type is Input.MouseEventType.Press or Input.MouseEventType.Click
            && button == Input.MouseButton.Left)
        {
            if (_screen.Tabs is { } tabs
                && tabs.IsVisible
                && tabs.Rect.Width > 0
                && tabs.Rect.Contains(x, y))
            {
                Cell cell = _session.PaintBuffer.Get(x, y);
                if (cell.Width != Cell.WSkip && (cell.Rune == '×' || cell.Rune == '✕'))
                {
                    _ = tabs.CloseAt(x - tabs.Rect.X);
                }
                else
                {
                    _ = tabs.ActivateAt(x - tabs.Rect.X);
                }

                return;
            }

            for (int i = 0; i < _copyHits.Count; i++)
            {
                CopyHit hit = _copyHits[i];
                if (hit.Rect.Contains(x, y))
                {
                    CopyCodeBlock(hit.BlockIndex);
                    return;
                }
            }

            return;
        }

        if (type == Input.MouseEventType.WheelUp)
        {
            DispatchScroll(3);
        }
        else if (type == Input.MouseEventType.WheelDown)
        {
            DispatchScroll(-3);
        }
    }

    private void DispatchScroll(int delta)
    {
        if (delta == 0)
        {
            return;
        }

        ChatAction action = delta > 0 ? ChatAction.ScrollUpLine : ChatAction.ScrollDownLine;
        int steps = Math.Abs(delta);
        for (int i = 0; i < steps; i++)
        {
            _ = _store.Dispatch(new AppMsg.KeyInput(action, UiKey.Unknown));
        }
    }

    private static Input.MouseEventType ParseMouseType(string? raw) =>
        Normalize(raw ?? string.Empty) switch
        {
            "press" => Input.MouseEventType.Press,
            "release" => Input.MouseEventType.Release,
            "drag" => Input.MouseEventType.Drag,
            "wheelup" => Input.MouseEventType.WheelUp,
            "wheeldown" => Input.MouseEventType.WheelDown,
            _ => Input.MouseEventType.Click,
        };

    private static Input.MouseButton ParseMouseButton(string? raw) =>
        Normalize(raw ?? string.Empty) switch
        {
            "middle" => Input.MouseButton.Middle,
            "right" => Input.MouseButton.Right,
            "none" => Input.MouseButton.None,
            _ => Input.MouseButton.Left,
        };

    private static StatusBarMode ParseStatusBarMode(string? raw) =>
        Normalize(raw ?? string.Empty) switch
        {
            "running" => StatusBarMode.Running,
            "compacting" => StatusBarMode.Compacting,
            "awaitingapproval" => StatusBarMode.AwaitingApproval,
            _ => StatusBarMode.Idle,
        };

    private static AgentPhase ParseAgentPhase(string? raw) =>
        Normalize(raw ?? string.Empty) switch
        {
            "thinking" => AgentPhase.Thinking,
            "toolcall" => AgentPhase.ToolCall,
            "errored" => AgentPhase.Errored,
            "succeeded" => AgentPhase.Succeeded,
            _ => AgentPhase.Auto,
        };

    private static string NormalizeStatusName(StatusBarMode mode) => mode switch
    {
        StatusBarMode.Running => "running",
        StatusBarMode.Compacting => "compacting",
        _ => "idle",
    };

    private static string NormalizeStatusName(string raw) =>
        Normalize(raw) switch
        {
            "running" => "running",
            "compacting" => "compacting",
            "error" => "error",
            _ => "idle",
        };

    private static ToastKind ParseToastKind(string? raw) =>
        Normalize(raw ?? string.Empty) switch
        {
            "success" => ToastKind.Success,
            "warning" => ToastKind.Warning,
            "error" => ToastKind.Error,
            _ => ToastKind.Info,
        };

    private static MascotMode ParseMascot(string? raw) =>
        Normalize(raw ?? string.Empty) switch
        {
            "auto" => MascotMode.Auto,
            "footer" => MascotMode.Footer,
            "compact" => MascotMode.Compact,
            "panel" or "3d" => MascotMode.Panel,
            "kitty" => MascotMode.Kitty,
            _ => MascotMode.Off,
        };

    private Result ApplyQuipStep(UiDebugStep step, string evt)
    {
        // Scenario quips are synthetic demos; advance the injected clock past
        // the cooldown so each requested event can be observed in one script.
        _clock.AdvanceMs(MascotQuips.GlobalCooldownMs + 500);
        int count = step.Count ?? 0;
        string tool = string.IsNullOrWhiteSpace(step.Tool)
            ? (string.IsNullOrWhiteSpace(step.Text) ? string.Empty : step.Text!)
            : step.Tool!;
        bool shown = evt switch
        {
            "welcome" => _mascotQuips.OnWelcome(),
            "idle" => _mascotQuips.Trigger(MascotQuipEvent.Idle, count, true),
            "thinking" => _mascotQuips.Trigger(MascotQuipEvent.Thinking, count, true),
            "working" => _mascotQuips.Trigger(MascotQuipEvent.Working, count, true),
            "cache" or "cachehit" => _mascotQuips.OnCacheHit(count > 0 ? count : 92),
            "permission" => _mascotQuips.OnPermissionRequest(),
            "approval" => string.IsNullOrWhiteSpace(tool)
                ? _mascotQuips.OnApprovalRequest()
                : _mascotQuips.OnApprovalRequest(tool),
            "subagents" => _mascotQuips.OnSubagents(count > 0 ? count : 2),
            "longwait" => _mascotQuips.OnWaiting(count > 0 ? count : MascotQuips.LongWaitThresholdMs + 500),
            "reconnecting" or "reconnect" => _mascotQuips.OnConnectionLost(),
            "restored" or "restore" => _mascotQuips.OnConnectionRestored(),
            "context" or "highcontext" => _mascotQuips.OnContextUsage(count > 0 ? count : 88),
            "undo" => _mascotQuips.OnUndo(),
            "abort" => _mascotQuips.OnAbort(),
            "error" => _mascotQuips.OnError(),
            "sleep" => _mascotQuips.OnSleep(),
            "boop" => _mascotQuips.Trigger(MascotQuipEvent.Boop, 0, true),
            "night" => _mascotQuips.Trigger(MascotQuipEvent.Night, 0, true),
            "toolread" or "read" => _mascotQuips.OnTool(string.IsNullOrWhiteSpace(tool) ? "read" : tool),
            "tooledit" or "edit" => _mascotQuips.OnTool(string.IsNullOrWhiteSpace(tool) ? "edit" : tool),
            "toolbash" or "bash" => _mascotQuips.OnTool(string.IsNullOrWhiteSpace(tool) ? "bash" : tool),
            "compacting" or "compact" => _mascotQuips.OnCompacting(),
            "dealwithit" => _mascotQuips.OnDealWithIt(),
            _ => false,
        };
        _ = shown;
        return Result.Success();
    }

    private static bool IsNamedCanvasCandidate(string? raw) =>
        Normalize(raw ?? string.Empty) is "bosuncat" or "bosun" or "hermitshell" or "hermit";

    private static bool IsNamedCanvasPack(MascotPack? pack) =>
        pack is { IsBuiltIn: false }
        && pack.Id is "bosun-cat" or "hermit-shell";

    private static bool IsNamedStartupPack(string normalizedKey) =>
        normalizedKey is "portopus" or "octopus" or "beacon" or "beaconbuoy" or "buoy"
            or "bosuncat" or "bosun" or "hermitshell" or "hermit" or "seal" or "harborseal";

    private static readonly Dictionary<string, MascotVisualState> MascotStateAliases = new(StringComparer.Ordinal)
    {
        ["usertyping"] = MascotVisualState.Thinking,
        ["streaming"] = MascotVisualState.Thinking,
        ["toolread"] = MascotVisualState.Working,
        ["tooledit"] = MascotVisualState.Working,
        ["toolbash"] = MascotVisualState.Working,
        ["highcontext"] = MascotVisualState.Working,
        ["compacting"] = MascotVisualState.Working,
        ["cachejackpot"] = MascotVisualState.Success,
        ["cache"] = MascotVisualState.Success,
        ["restored"] = MascotVisualState.Success,
        ["undo"] = MascotVisualState.Idle,
        ["aborted"] = MascotVisualState.Error,
        ["abort"] = MascotVisualState.Error,
    };

    private static bool TryParseMascotState(string raw, out MascotVisualState state)
    {
        if (MascotStateMap.TryParse(raw, out state))
            return true;

        if (MascotStateAliases.TryGetValue(Normalize(raw), out state))
            return true;

        state = MascotVisualState.Idle;
        return false;
    }

    private static MascotQuipMode ParseQuips(string? raw) =>
        Normalize(raw ?? string.Empty) switch
        {
            "rumemes" => MascotQuipMode.RuMemes,
            "en" => MascotQuipMode.En,
            _ => MascotQuipMode.Off,
        };

    private static bool TryParseKey(string spec, out KeyEvent key, out string? error)
    {
        key = default;
        error = null;
        string trimmed = spec.Trim();
        if (trimmed.Length == 0)
        {
            error = "empty key spec";
            return false;
        }

        KeyModifiers modifiers = KeyModifiers.None;
        string token = trimmed;
        int plus = trimmed.LastIndexOf('+');
        if (plus > 0 && plus < trimmed.Length - 1)
        {
            token = trimmed[(plus + 1)..];
            string[] parts = trimmed[..plus].Split('+', StringSplitOptions.RemoveEmptyEntries);
            foreach (string part in parts)
            {
                switch (part.Trim().ToLowerInvariant())
                {
                    case "shift":
                        modifiers |= KeyModifiers.Shift;
                        break;
                    case "ctrl":
                    case "control":
                        modifiers |= KeyModifiers.Ctrl;
                        break;
                    case "alt":
                        modifiers |= KeyModifiers.Alt;
                        break;
                    case "meta":
                    case "cmd":
                    case "super":
                        modifiers |= KeyModifiers.Meta;
                        break;
                }
            }
        }

        string normalized = token.ToLowerInvariant();
        if (TryNamedKey(normalized, out KeyCode keyCode))
        {
            key = KeyEvent.Simple(keyCode, modifiers);
            return true;
        }

        if (normalized == "space")
        {
            key = KeyEvent.Char(new Rune(' '), modifiers);
            return true;
        }

        if (token.Length == 1)
        {
            key = KeyEvent.Char(new Rune(token[0]), modifiers);
            return true;
        }

        if (Rune.DecodeFromUtf16(token.AsSpan(), out Rune rune, out _) == System.Buffers.OperationStatus.Done
            && rune.Utf16SequenceLength == token.Length)
        {
            key = KeyEvent.Char(rune, modifiers);
            return true;
        }

        error = $"unknown key '{spec}'";
        return false;
    }

    private static bool TryNamedKey(string normalized, out KeyCode keyCode)
    {
        switch (normalized)
        {
            case "enter":
            case "return":
                keyCode = KeyCode.Enter;
                return true;
            case "tab":
                keyCode = KeyCode.Tab;
                return true;
            case "escape":
            case "esc":
                keyCode = KeyCode.Escape;
                return true;
            case "backspace":
                keyCode = KeyCode.Backspace;
                return true;
            case "delete":
            case "del":
                keyCode = KeyCode.Delete;
                return true;
            case "insert":
                keyCode = KeyCode.Insert;
                return true;
            case "up":
                keyCode = KeyCode.Up;
                return true;
            case "down":
                keyCode = KeyCode.Down;
                return true;
            case "left":
                keyCode = KeyCode.Left;
                return true;
            case "right":
                keyCode = KeyCode.Right;
                return true;
            case "home":
                keyCode = KeyCode.Home;
                return true;
            case "end":
                keyCode = KeyCode.End;
                return true;
            case "pageup":
            case "pgup":
                keyCode = KeyCode.PageUp;
                return true;
            case "pagedown":
            case "pgdn":
                keyCode = KeyCode.PageDown;
                return true;
            case "f1":
                keyCode = KeyCode.F1;
                return true;
            case "f2":
                keyCode = KeyCode.F2;
                return true;
            case "f3":
                keyCode = KeyCode.F3;
                return true;
            case "f4":
                keyCode = KeyCode.F4;
                return true;
            case "f5":
                keyCode = KeyCode.F5;
                return true;
            case "f6":
                keyCode = KeyCode.F6;
                return true;
            case "f7":
                keyCode = KeyCode.F7;
                return true;
            case "f8":
                keyCode = KeyCode.F8;
                return true;
            case "f9":
                keyCode = KeyCode.F9;
                return true;
            case "f10":
                keyCode = KeyCode.F10;
                return true;
            case "f11":
                keyCode = KeyCode.F11;
                return true;
            case "f12":
                keyCode = KeyCode.F12;
                return true;
            default:
                keyCode = default;
                return false;
        }
    }

    private static string PanelKind(Panel panel) => panel switch
    {
        ChatTimelinePanel => "timeline",
        ComposerPanel => "composer",
        StatusPanel => "status",
        SideBarPanel => "sidebar",
        SessionTabStripPanel => "tabs",
        CellForgeDockPanel => "dock",
        MascotPanel => "mascot",
        _ => "panel",
    };

    private static UiDebugRect ToDebugRect(Rect rect) =>
        new(rect.X, rect.Y, rect.Width, rect.Height);

    private static int ClampToInt(long value) =>
        (int)Math.Clamp(value, int.MinValue, int.MaxValue);

    private static string Normalize(string value) =>
        value.Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .ToLowerInvariant();

    private TuiEffect DispatchMessage(AppMsg msg)
    {
        TuiEffect effect = _store.Dispatch(msg);
        ApplyEffect(effect);
        return effect;
    }

    private void ApplyEffect(TuiEffect effect)
    {
        if (effect is TuiEffect.ActivateSession activate)
        {
            SetActiveSession(activate.SessionId.Value);
        }
    }

    private void SetActiveSession(string sessionId)
    {
        _activeSessionId = sessionId;
        Result<SessionId> parsed = SessionId.TryCreate(sessionId);
        if (parsed.IsSuccess
            && !string.Equals(_store.State.Chat.ActiveSessionId?.Value, sessionId, StringComparison.Ordinal))
        {
            _ = _store.Dispatch(new ChatAppMsg.SyncSessions(
                _store.State.Chat.Sessions,
                parsed.Value));
        }
    }

    private void CopyText(string text, string source)
    {
        _clipboardText = text;
        _clipboardSource = source;
        _copyCount++;
        _screen.Toasts.Show(
            "⧉ скопировано " + text.Length.ToString(CultureInfo.InvariantCulture) + " симв.",
            ToastKind.Success);
    }

    private void CopyCodeBlock(int blockIndex)
    {
        VirtualizedChatTimeline timeline = _screen.Timeline.Timeline;
        if (blockIndex < 0 || blockIndex >= timeline.Count)
        {
            return;
        }

        string code = ExtractCodeBlock(timeline.BlockAt(blockIndex).RawText());
        if (code.Length == 0)
        {
            _screen.Toasts.Show("⧉ нечего копировать", ToastKind.Warning);
            return;
        }

        CopyText(code, "code-block");
    }

    private static string ExtractCodeBlock(string raw)
    {
        string normalized = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        bool inFence = false;
        var builder = new StringBuilder();
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            string trimmed = line.TrimStart();
            if (!inFence && trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                inFence = true;
                continue;
            }

            if (inFence && trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                break;
            }

            if (inFence)
            {
                if (builder.Length > 0)
                {
                    builder.Append('\n');
                }

                builder.Append(line);
            }
        }

        return inFence ? builder.ToString().TrimEnd('\n') : raw.Trim();
    }

    private void RegisterCopyHit(int blockIndex, Rect rect) =>
        _copyHits.Add(new CopyHit(blockIndex, ToDebugRect(rect)));

    private readonly record struct CopyHit(int BlockIndex, UiDebugRect Rect);

    private sealed class DebugClock : TimeProvider
    {
        private long _elapsedMs;

        public override long TimestampFrequency => 1_000;

        public override long GetTimestamp() => _elapsedMs;

        public override DateTimeOffset GetUtcNow() =>
            DateTimeOffset.UnixEpoch.AddMilliseconds(_elapsedMs);

        public void AdvanceMs(long milliseconds)
        {
            if (milliseconds > 0)
            {
                _elapsedMs += milliseconds;
            }
        }
    }

    private sealed class TeeTerminalBackend(
        DebugRecordingBackend debug,
        ISyncTerminalBackend live) : ISyncTerminalBackend
    {
        public ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
        {
            debug.Write(bytes.Span);
            return live.WriteAsync(bytes, cancellationToken);
        }

        public void Write(ReadOnlySpan<byte> bytes)
        {
            debug.Write(bytes);
            live.Write(bytes);
        }
    }

    private sealed class DebugRecordingBackend : ISyncTerminalBackend
    {
        public int Writes { get; private set; }

        public long TotalBytes { get; private set; }

        public ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
        {
            Writes++;
            TotalBytes += bytes.Length;
            return ValueTask.CompletedTask;
        }

        public void Write(ReadOnlySpan<byte> bytes)
        {
            Writes++;
            TotalBytes += bytes.Length;
        }
    }

    private sealed class NullDebugEventBus : IEventBus
    {
        public Task PublishAsync(AgentEvent @event, CancellationToken ct = default) =>
            Task.CompletedTask;

        public IDisposable Subscribe(Func<AgentEvent, CancellationToken, ValueTask> handler) =>
            NoopDisposable.Instance;

        public IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, ValueTask> handler)
            where TEvent : AgentEvent => NoopDisposable.Instance;

        public IReadOnlyList<AgentEvent> GetScrollback(int maxEvents) => Array.Empty<AgentEvent>();

        private sealed class NoopDisposable : IDisposable
        {
            public static readonly NoopDisposable Instance = new();

            public void Dispose()
            {
            }
        }
    }

    private sealed class DebugPaletteLayer : IOverlayLayer
    {
        public const string LayerId = "palette";
        private readonly CommandPaletteView _palette;

        public DebugPaletteLayer(CommandPaletteView palette)
        {
            _palette = palette;
        }

        public string Id => LayerId;

        public Rect Bounds { get; private set; }

        public bool Visible => _palette.Model.Visible && Bounds.Width > 0 && Bounds.Height > 0;

        public bool Opaque => true;

        public bool HitTransparent => false;

        public bool IsModal => true;

        public void Sync(Rect viewport)
        {
            int cols = viewport.Width;
            int rows = viewport.Height;
            if (!_palette.Model.Visible || cols <= 0 || rows <= 0)
            {
                Bounds = default;
                return;
            }

            int maxWidth = Math.Min(Math.Max(1, cols), Math.Max(8, cols - 8));
            int width = Math.Min(_palette.FitWidth(maxWidth), Math.Max(1, cols));
            int height = Math.Min(_palette.PreferredHeight, Math.Max(5, rows - 4));
            height = Math.Min(height, Math.Max(1, rows));
            int x = viewport.X + Math.Max(0, (cols - width) / 2);
            int y = viewport.Y + Math.Max(0, (rows - height) / 3);
            Bounds = new Rect(x, y, Math.Min(width, cols), Math.Min(height, rows));
        }

        public bool OnKey(in KeyEvent key) => _palette.HandleKey(key);

        public void Paint(ScreenBuffer buffer, Rect clip)
        {
            if (!Visible)
            {
                return;
            }

            Rect box = Bounds.Intersect(clip);
            if (box.Width <= 0 || box.Height <= 0)
            {
                return;
            }

            _palette.Paint(buffer, Bounds);
        }
    }
}
