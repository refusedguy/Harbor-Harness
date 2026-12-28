using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.DesignSystem;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Panels;
using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Auth;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.SessionPicker;
using Harbor.Ui.App.State;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Welcome;
namespace Harbor.Tui.CellForge.UiDebug;

/// <summary>
///     Owns the headless UI debug host stack: real screen/session widgets,
///     overlay layers, panel services, settings/mascot wiring and process-wide
///     theme/motion/mascot overrides for one scenario session.
/// </summary>
internal sealed class UiDebugHost : IDisposable
{
    private readonly UiDebugScenario _scenario;
    private readonly MascotPack? _customPack;
    private readonly HarborTheme _previousTheme;
    private readonly DebugRecordingBackend _backend = new();
    private readonly AnsiWriter _writer;
    private readonly ScreenSession _session;
    private readonly ComposerController _composer;
    private readonly StatusViewModel _statusVm;
    private readonly ChatScreen _screen;
    private readonly HarborUiStore _store = HarborAppReducer.CreateStore();
    private readonly ChatScreenBridge _bridge;
    private readonly CommandPaletteController _paletteController;
    private readonly CommandPaletteView _palette;
    private readonly DebugPaletteLayer _paletteLayer;
    private readonly HarborPanelCatalog _panels;
    private readonly PanelServices _panelServices;
    private readonly UiDebugSessionStore _sessionStore;
    private readonly UiDebugInlineImageSink? _kittySink;
    private readonly UiDebugSettingsStore _settingsStore;
    private readonly SettingsController _settingsController;
    private readonly SettingsWindow _settingsWindow;
    private readonly SettingsWindowLayer _settingsWindowLayer;
    private readonly SessionPickerOverlay _sessionPicker = new(new SessionPickerUiState());
    private readonly SessionPickerOverlayLayer _sessionPickerLayer;
    private readonly ModelPickerController _modelPickerController;
    private readonly ModelPickerOverlay _modelPicker;
    private readonly ModelPickerOverlayLayer _modelPickerLayer;
    private readonly ProviderAuthController _providerAuthController;
    private readonly ProviderAuthOverlay _providerAuth;
    private readonly ProviderAuthOverlayLayer _providerAuthLayer;
    private readonly ContextBreakdownOverlay _contextBreakdown = new();
    private readonly ContextBreakdownLayer _contextBreakdownLayer;
    private readonly FilePickerView _filePicker = new();
    private readonly FilePickerOverlayLayer _filePickerLayer;
    private string _panelSignature = string.Empty;
    private readonly UiDebugClock _clock = new();
    private int _cols;
    private int _rows;
    private string _themeName;
    private readonly string _modelLabel;
    private bool _reducedMotion;
    private bool _forceFullRedraw;
    private int _contextWindow;
    private int _contextUsed;
    private bool _hasContextUsage;
    private string _activeSessionId;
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
    private readonly WelcomeController _welcome;

    public UiDebugHost(
        UiDebugScenario scenario,
        MascotPack? customPack = null,
        ISyncTerminalBackend? liveBackend = null)
    {
        _scenario = scenario ?? throw new ArgumentNullException(nameof(scenario));
        _composer = new ComposerController(_store);
        _customPack = customPack;
        _cols = scenario.Cols;
        _rows = scenario.Rows;
        _themeName = scenario.Theme;
        _modelLabel = string.IsNullOrEmpty(scenario.Provider)
            ? scenario.Model
            : string.IsNullOrEmpty(scenario.Model)
                ? scenario.Provider
                : scenario.Provider + "/" + scenario.Model;
        _paletteController = new CommandPaletteController(_store);
        _palette = new CommandPaletteView(_paletteController);
        _paletteLayer = new DebugPaletteLayer(_palette);
        _reducedMotion = scenario.ReducedMotion;
        _mascotArtStyle = MascotArtStyles.Parse(scenario.MascotStyle);
        _welcomeBackdrop = UiSettings.ParseWelcomeBackdrop(scenario.WelcomeBackdrop);
        _welcomeSceneSetting = UiSettings.ParseWelcomeScene(scenario.WelcomeScene);
        _welcomeEffects = UiSettings.ParseWelcomeEffects(scenario.WelcomeEffects);
        _welcomeFrameTimeMs = scenario.WelcomeTimeMs ?? scenario.MascotTick ?? 0;
        _welcomeStage = scenario.WelcomeStage;
        _contextWindow = scenario.ContextWindow;
        _activeSessionId = scenario.SessionId;
        _sessionStore = new UiDebugSessionStore(_activeSessionId);
        UiSettings initialSettings = BuildInitialSettings();
        _settingsStore = new UiDebugSettingsStore(initialSettings);
        _settingsController = new SettingsController(_settingsStore);
        _welcome = new WelcomeController(_store);
        _welcome.ApplySettings(initialSettings, startup: true);
        _ = _welcome.ResolveScene(initialSettings, WelcomeSeed);
        _panels = HarborPanelCatalog.CreateDefault();
        _panelServices = new PanelServices
        {
            Store = _store,
            PanelRegistry = _panels.Registry,
            PanelData = new UiDebugFileTreeLoader(),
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
        _modelPickerController = new ModelPickerController(
            new UiDebugModelPickerCatalog(),
            new UiDebugModelPickerPort(_scenario),
            _store,
            new UiDebugModelPickerPort(_scenario));
        _modelPicker = new ModelPickerOverlay(_modelPickerController);
        _modelPickerLayer = new ModelPickerOverlayLayer(_modelPicker);
        _providerAuthController = new ProviderAuthController(_store);
        _providerAuth = new ProviderAuthOverlay(_providerAuthController);
        _providerAuthLayer = new ProviderAuthOverlayLayer(_providerAuth);
        _contextBreakdownLayer = new ContextBreakdownLayer(_contextBreakdown);
        _filePickerLayer = new FilePickerOverlayLayer(_filePicker);

        _previousTheme = TerminalColorPalette.Current;
        TerminalColorPalette.Apply(HarborTheme.ByName(_themeName));
        MotionPreference.SetOverrideForTests(_reducedMotion);
        string candidateRequest = (scenario.MascotCandidate ?? string.Empty).Trim();
        bool namedCandidate = UiDebugStepParser.IsNamedCanvasCandidate(candidateRequest);
        _mascotCandidate = string.IsNullOrWhiteSpace(candidateRequest) || namedCandidate
            ? MascotCandidateEnv.Value
            : MascotCandidateEnv.Parse(candidateRequest);
        MascotCandidateEnv.SetOverrideForTests(_mascotCandidate);
        if (!string.IsNullOrWhiteSpace(scenario.MascotState)
            && UiDebugStepParser.TryParseMascotState(scenario.MascotState, out MascotVisualState parsedState))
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
            _clock.SetInitial(initialMs);
        }

        MascotMode mascot = UiDebugStepParser.ParseMascot(scenario.Mascot);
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
        if (scenario.Kitty)
        {
            _session.Images.Kind = Harbor.Tui.CellForge.Capabilities.InlineImageKind.KittyApc;
            _kittySink = new UiDebugInlineImageSink(_session.Images);
        }
        else
        {
            _session.Images.Kind = Harbor.Tui.CellForge.Capabilities.InlineImageProbe.Detect();
        }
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
            UiDebugStepParser.ParseQuips(scenario.Quips),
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
            _welcome.EnableSplash(welcome.Banner, welcome.ModelLine);
            _ = _mascotQuips.OnWelcome();
        }

        if (_screen.Tabs is { } tabs)
        {
            tabs.Dispatch = msg => _ = DispatchMessage(msg);
        }

        _ = _store.Dispatch(new HarborAppMsg.ConfigureRuntime(
            scenario.Model,
            scenario.Provider,
            scenario.Agent));
    }

    internal UiDebugScenario Scenario => _scenario;

    internal DebugRecordingBackend DebugBackend => _backend;

    internal ScreenSession Session => _session;

    internal IInlineImageSink Images => (IInlineImageSink?)_kittySink ?? _session.Images;

    internal UiDebugInlineImageSink? KittySink => _kittySink;

    internal bool KittyImagesEnabled => _kittySink is not null;

    internal ComposerController Composer => _composer;

    internal StatusViewModel StatusVm => _statusVm;

    internal ChatScreen Screen => _screen;

    internal HarborUiStore Store => _store;

    internal ChatScreenBridge Bridge => _bridge;

    internal CommandPaletteView Palette => _palette;

    internal CommandPaletteController PaletteController => _paletteController;

    internal DebugPaletteLayer PaletteLayer => _paletteLayer;

    internal HarborPanelCatalog Panels => _panels;

    internal PanelServices PanelServices => _panelServices;

    internal SettingsController SettingsController => _settingsController;

    internal SettingsWindow SettingsWindow => _settingsWindow;

    internal SettingsWindowLayer SettingsWindowLayer => _settingsWindowLayer;

    internal SessionPickerOverlay SessionPicker => _sessionPicker;

    internal SessionPickerOverlayLayer SessionPickerLayer => _sessionPickerLayer;

    internal ModelPickerController ModelPickerController => _modelPickerController;

    internal ModelPickerOverlay ModelPicker => _modelPicker;

    internal ModelPickerOverlayLayer ModelPickerLayer => _modelPickerLayer;

    internal ProviderAuthOverlay ProviderAuth => _providerAuth;

    internal ProviderAuthController ProviderAuthController => _providerAuthController;

    internal ProviderAuthOverlayLayer ProviderAuthLayer => _providerAuthLayer;

    internal ContextBreakdownOverlay ContextBreakdown => _contextBreakdown;

    internal ContextBreakdownLayer ContextBreakdownLayer => _contextBreakdownLayer;

    internal FilePickerView FilePicker => _filePicker;

    internal FilePickerOverlayLayer FilePickerLayer => _filePickerLayer;

    internal UiDebugClock Clock => _clock;

    internal int Cols => _cols;

    internal int Rows => _rows;

    internal string ThemeName => _themeName;

    internal string ModelLabel => _modelLabel;

    internal bool ReducedMotion => _reducedMotion;

    internal int ContextWindow => _contextWindow;

    internal string ActiveSessionId => _activeSessionId;

    internal MascotPack? CustomPack => _customPack;

    internal MascotPack ActivePack => _activePack;

    internal MascotVisualState? MascotState => _mascotState;

    internal MascotColorMode? MascotColor => _mascotColor;

    internal MascotQuips MascotQuips => _mascotQuips;

    internal long WelcomeFrameTimeMs => _welcomeFrameTimeMs;

    internal bool WelcomeStage => _welcomeStage;

    internal WelcomeSceneId ResolvedWelcomeScene => WelcomeSceneIds.ToSceneId(_welcome.State.ResolvedScene);

    internal SubAgentCardBlock EnsureSubAgentCard() => _bridge.SubAgentCard;

    internal SubAgentCardBlock? AttachedSubAgentCard =>
        _bridge.SubAgentCard.Tracker.Count > 0 ? _bridge.SubAgentCard : null;

    internal void DamageAll() => _store.DamageAll();

    internal void RequestFullRedraw() => _forceFullRedraw = true;

    internal bool ConsumeFullRedraw()
    {
        bool value = _forceFullRedraw;
        _forceFullRedraw = false;
        return value;
    }

    internal void ApplyTheme(string themeName)
    {
        _themeName = themeName;
        TerminalColorPalette.Apply(HarborTheme.ByName(themeName));
        _store.DamageAll();
    }

    internal void SetReducedMotion(bool value)
    {
        _reducedMotion = value;
        MotionPreference.SetOverrideForTests(_reducedMotion);
    }

    internal void Resize(int cols, int rows)
    {
        _cols = cols;
        _rows = rows;
        _session.Resize(cols, rows);
        _store.DamageAll();
    }

    internal void SetMascotState(MascotVisualState? state)
    {
        _mascotState = state;
        if (_screen.Mascot is { } statePanel)
        {
            statePanel.StateOverride = _mascotState;
        }
    }

    internal void SetMascotColor(MascotColorMode? color)
    {
        _mascotColor = color;
        if (_screen.Mascot is { } colorPanel)
        {
            colorPanel.ColorModeOverride = _mascotColor;
        }

        _screen.Timeline.Welcome.ColorModeOverride = _mascotColor;
    }

    internal void ApplyMascotCandidate(MascotCandidateId candidate)
    {
        _mascotCandidate = candidate;
        MascotCandidateEnv.SetOverrideForTests(candidate);
        if (_activePack.IsBuiltIn || UiDebugStepParser.IsNamedCanvasPack(_activePack))
        {
            ApplyMascotPack(MascotPack.BuiltIn);
        }

        if (_screen.Mascot is { } candidatePanel)
        {
            candidatePanel.Candidate = candidate;
            candidatePanel.WindowFocused = true;
        }
    }

    internal void BeginHistory(string sessionId, int? contextWindow)
    {
        if (contextWindow is > 0)
        {
            _contextWindow = contextWindow.Value;
        }

        _activeSessionId = sessionId;
    }

    internal void RefreshContextStatus()
    {
        if (_contextWindow > 0 && _hasContextUsage)
        {
            _statusVm.SetContext(_contextUsed, _contextWindow);
        }
    }

    internal void RecordStepFinishUsage(string sid, int input, int cacheRead = 0, int cacheWrite = 0)
    {
        if (string.Equals(sid, _activeSessionId, StringComparison.Ordinal))
        {
            long total = (long)input + cacheRead + cacheWrite;
            _contextUsed = total > int.MaxValue ? int.MaxValue : (int)Math.Max(0, total);
            _hasContextUsage = true;
            if (_contextWindow > 0)
            {
                _statusVm.SetContext(_contextUsed, _contextWindow);
            }
        }
    }

    internal void SetActiveSession(string sessionId)
    {
        _activeSessionId = sessionId;
        Result<SessionId> parsed = SessionId.TryCreate(sessionId);
        if (parsed.IsSuccess
            && !string.Equals(_store.State.Chat.ActiveSessionId?.Value, sessionId, StringComparison.Ordinal))
        {
            _ = _store.Dispatch(new HarborAppMsg.SyncSessions(
                _store.State.Chat.Sessions,
                parsed.Value));
        }
    }

    internal HarborEffect DispatchMessage(HarborAppMsg msg)
    {
        HarborEffect effect = _store.Dispatch(msg);
        ApplyEffect(effect);
        return effect;
    }

    private void ApplyEffect(HarborEffect effect)
    {
        if (effect is HarborEffect.ActivateSession activate)
        {
            SetActiveSession(activate.SessionId.Value);
        }
    }

    internal Rect OverlayViewport()
    {
        Rect timeline = _screen.Timeline.Rect;
        return timeline.Width > 0 && timeline.Height > 0
            ? timeline
            : new Rect(0, 0, _cols, Math.Max(1, _rows - 1));
    }

    internal string ResolvedWelcomeEffects()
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

    internal bool HasNonInputOverlay() =>
        AttachedSubAgentCard?.IsTranscriptOpen == true
        || _settingsWindow.Visible
        || _palette.State.Visible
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

    internal void CloseHostOverlays()
    {
        _paletteController.Hide();
        _settingsWindow.Close();
        _modelPickerController.Hide();
        _sessionPicker.Hide();
        _providerAuth.Hide();
        _contextBreakdown.Hide();
        _filePicker.Hide();
    }

    internal void SyncPanelDock()
    {
        IPanelProvider? preload = PanelArbiter.ResolveActive(_panels.Registry, _store.State);
        if (preload is not null
            && string.Equals(preload.Id, "file-tree", StringComparison.Ordinal))
        {
            _panelServices.PanelData?.RequestFileTree(
                preload.Id,
                _store.State.Workspace.ResolvePanelDirectory(preload.Id),
                _store);
        }

        HarborUiState state = _store.State;
        IPanelProvider? active = PanelArbiter.ResolveActive(_panels.Registry, state);
        if (active is not null && _screen.Shell.Mode != ChatScreenMode.Workspace && !_screen.Shell.SupportsShell)
        {
            _screen.Shell.SetMode(ChatScreenMode.Workspace);
            _screen.Shell.SetWelcomeSidebarHidden(false);
        }

        string signature = string.Empty;
        if (active is not null)
        {
            int size = state.Ui.PanelSizes.TryGetValue(active.Id, out int stored) && stored > 0
                ? stored
                : active.DefaultSize;
            signature = _screen.Shell.SupportsShell
                ? $"{active.Id}:{size}:{ShellChromeLayout.ResolvePanelsPlacement(_screen.Shell.Config, _cols)}:{_cols}:{_screen.Shell.Config.Width}"
                : $"{active.Id}:{size}";
        }

        if (!string.Equals(signature, _panelSignature, StringComparison.Ordinal))
        {
            ChatScreenPanelDock.AttachPanels(
                _screen,
                _panels.Registry,
                state,
                _panelServices,
                _cols,
                _rows);
            _panelSignature = signature;
        }
        else if (active is not null)
        {
            ChatScreenPanelDock.UpdatePanels(_screen, _panels.Registry, state, _panelServices);
        }
    }

    internal void SyncHostOverlays(Rect viewport, Rect fullViewport)
    {
        if (_providerAuth.Visible)
        {
            _providerAuthLayer.Sync(fullViewport);
            _screen.Tree.Overlays.Push(_providerAuthLayer);
        }
        else
        {
            _screen.Tree.Overlays.Remove(ProviderAuthOverlayLayer.LayerId);
        }

        if (_settingsWindow.Visible)
        {
            _settingsWindowLayer.Sync(fullViewport);
            _screen.Tree.Overlays.Push(_settingsWindowLayer);
        }
        else
        {
            _screen.Tree.Overlays.Remove(SettingsWindowLayer.LayerId);
        }

        if (_modelPicker.Visible)
        {
            _modelPickerLayer.Sync(fullViewport);
            _screen.Tree.Overlays.Push(_modelPickerLayer);
        }
        else
        {
            _screen.Tree.Overlays.Remove(ModelPickerOverlayLayer.LayerId);
        }

        if (_sessionPicker.Visible)
        {
            _sessionPickerLayer.Sync(fullViewport);
            _screen.Tree.Overlays.Push(_sessionPickerLayer);
        }
        else
        {
            _screen.Tree.Overlays.Remove(SessionPickerOverlayLayer.LayerId);
        }

        if (_contextBreakdown.Visible)
        {
            _contextBreakdownLayer.Sync(viewport);
            _screen.Tree.Overlays.Push(_contextBreakdownLayer);
        }
        else
        {
            _screen.Tree.Overlays.Remove(ContextBreakdownLayer.LayerId);
        }

        if (_filePicker.Visible)
        {
            _filePickerLayer.Sync(viewport);
            _screen.Tree.Overlays.Push(_filePickerLayer);
        }
        else
        {
            _screen.Tree.Overlays.Remove(FilePickerOverlayLayer.LayerId);
        }
    }

    internal void ApplyMascotPack(MascotPack pack)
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
            mascot.NowMs = _clock.NowMs;
            mascot.StateOverride = _mascotState;
            mascot.ColorModeOverride = _mascotColor;
            mascot.WindowFocused = true;
            mascot.Images = Images;
            mascot.KittyMode = kittyMode;
            mascot.ArtStyle = _mascotArtStyle;
        }

        _screen.Status.FooterPack = threeDMode && pack.IsBuiltIn ? renderPack : pack;
        _screen.Timeline.Welcome.Pack = renderPack;
        _screen.Timeline.Welcome.Quips = _mascotQuips;
        _screen.Timeline.Welcome.ColorModeOverride = _mascotColor;
        _screen.Timeline.Welcome.WindowFocused = true;
        _screen.Timeline.Welcome.Images = Images;
        _screen.Timeline.Welcome.KittyMode = kittyMode;
        _screen.Timeline.Welcome.StateOverride = _mascotState;
        _screen.Timeline.Welcome.ArtStyle = _mascotArtStyle;
        _screen.Timeline.Welcome.Backdrop = _welcome.State.Backdrop;
        _bridge.Quips = _mascotQuips;
        _store.DamageAll();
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

    private UiSettings BuildInitialSettings()
    {
        UiSettings settings = UiSettings.Default with
        {
            Theme = _themeName,
            Mascot = UiDebugStepParser.ParseMascot(_scenario.Mascot),
            Quips = UiDebugStepParser.ParseQuips(_scenario.Quips),
            QuipLocale = _scenario.QuipLocale,
            MascotCandidate = string.IsNullOrWhiteSpace(_scenario.MascotCandidate)
                ? UiSettings.Default.MascotCandidate
                : _scenario.MascotCandidate,
            MascotPack = _customPack is null ? MascotPack.BuiltInId : _customPack.Id,
            MascotStyle = UiSettings.ParseMascotStyle(_scenario.MascotStyle),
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
        _welcome.ApplySettings(e.Current, startup: false);
        if (!string.Equals(e.Previous.WelcomeScene, e.Current.WelcomeScene, StringComparison.OrdinalIgnoreCase))
        {
            _ = _welcome.ResolveScene(e.Current, WelcomeSeed);
        }

        if (_screen.Timeline.Welcome is { } welcome)
        {
            welcome.Backdrop = _welcome.State.Backdrop;
        }

        if (_screen.Shell.SupportsShell)
        {
            _screen.Shell.SetConfig(e.Current.ToShellChrome());
            _screen.Shell.SetCollapsed(e.Current.Sidebar == SidebarMode.Rail);
        }

        _store.DamageAll();
    }

    private int WelcomeSeed => unchecked((int)(_welcomeFrameTimeMs ^ (_welcomeFrameTimeMs >> 32)));

    internal WelcomeStageProjection ProjectWelcome(bool nonInputOverlay)
    {
        HarborUiState state = _store.State;
        var inputs = new WelcomeProjectionInputs(
            Revision: _store.Revision,
            Cols: _cols,
            Rows: _rows,
            Welcome: state.Welcome,
            ComposerText: state.Composer.Draft,
            ComposerCursor: state.Composer.Cursor,
            TimelineEmpty: _screen.Timeline.Timeline.Count == 0,
            ChatLinesEmpty: state.Chat.Lines.Length == 0,
            ShellSupportsShell: _screen.Shell.SupportsShell,
            HasActivePanel: false,
            ShellPageActive: _screen.Shell.PageActive,
            ShellModeIsWelcome: _screen.Shell.Mode == ChatScreenMode.Welcome,
            WindowFocused: true,
            ReducedMotion: _reducedMotion,
            KittyInlineImage: _session.Images.Kind == Harbor.Tui.CellForge.Capabilities.InlineImageKind.KittyApc,
            ImagesEnabled: _session.Images.Enabled,
            NonInputOverlay: nonInputOverlay,
            ConnectionBanner: null,
            NowMs: _clock.NowMs,
            LastSceneBucket: long.MinValue);
        return WelcomeProjection.Project(inputs);
    }
}
