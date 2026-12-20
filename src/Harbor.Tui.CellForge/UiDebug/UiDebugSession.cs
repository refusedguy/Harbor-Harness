using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.DesignSystem;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;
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

    public UiDebugSession(UiDebugScenario scenario)
    {
        _scenario = scenario ?? throw new ArgumentNullException(nameof(scenario));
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
        _contextWindow = scenario.ContextWindow;
        _activeSessionId = scenario.SessionId;

        _previousTheme = TerminalColorPalette.Current;
        TerminalColorPalette.Apply(HarborTheme.ByName(_themeName));
        MotionPreference.SetOverrideForTests(_reducedMotion);
        MascotMode mascot = ParseMascot(scenario.Mascot);

        _writer = new AnsiWriter(_backend, syncUpdates: true);
        _session = new ScreenSession(
            _writer,
            _cols,
            _rows,
            null,
            ScreenSession.ScreenCapabilities.None);
        _statusVm = new StatusViewModel
        {
            Model = _modelLabel,
            Mode = StatusBarMode.Idle,
            Phase = AgentPhase.Auto,
        };
        _screen = ChatScreen.Build(
            _composer,
            _statusVm,
            includeSidebar: scenario.IncludeSidebar,
            mascotMode: mascot,
            includeTabStrip: scenario.IncludeTabStrip,
            enableEntranceFx: false,
            fixedTick: 0);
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
        _ = _store.Dispatch(new ChatAppMsg.ConfigureRuntime(
            scenario.Model,
            scenario.Provider,
            scenario.Agent));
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
        _bridge.Dispose();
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
            or "palette" or "openpalette" or "closepalette" or "opentab" or "closetab")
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
                for (int i = 0; i < count; i++)
                {
                    _nowMs += 16;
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
                AssistantMessage partial = AssistantMessage.Empty(_activeSessionId, _scenario.Model);
                FeedSync(new MessageUpdateEvent(new StepFinishEvent(0, "stop", usage), partial));
                _contextUsed = input;
                _hasContextUsage = true;
                if (_contextWindow > 0)
                {
                    _statusVm.SetContext(_contextUsed, _contextWindow);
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
                    _screen.Toasts.Show(
                        "⧉ скопировано " + step.Text.Length.ToString(CultureInfo.InvariantCulture) + " симв.",
                        ToastKind.Success);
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
            {
                DialogKind kind = ParseDialogKind(step.Kind);
                string title = string.IsNullOrWhiteSpace(step.Title)
                    ? kind == DialogKind.Alert ? "Alert" : KindTitle(kind)
                    : step.Title!;
                string message = step.Message ?? step.Text ?? string.Empty;
                _screen.Dialog.OpenDialog(
                    kind,
                    title,
                    message,
                    defaultValue: step.Args ?? step.Detail,
                    options: step.Options,
                    selectedIndex: Math.Max(0, step.X ?? 0),
                    okLabel: step.Button,
                    cancelLabel: step.Type,
                    toolName: step.Tool,
                    diffText: step.Output,
                    filePath: step.Name);
                return Result.Success();
            }

            case "closedialog":
                _screen.Dialog.Dismiss();
                return Result.Success();

            case "palette":
            case "openpalette":
            {
                if (step.Options is { Count: > 0 } items)
                {
                    var commands = new List<CommandItem>(items.Count);
                    for (int i = 0; i < items.Count; i++)
                    {
                        commands.Add(new CommandItem("cmd-" + i.ToString(CultureInfo.InvariantCulture), items[i]));
                    }

                    _palette.Show(commands);
                }
                else
                {
                    _palette.ShowDefaultCatalog();
                }

                return Result.Success();
            }

            case "closepalette":
                _palette.Hide();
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
                    string title = string.IsNullOrWhiteSpace(step.Title) ? rawId : step.Title!;
                    var tab = new SessionTab(
                        id,
                        title,
                        WorkingDirectory: step.Detail ?? string.Empty,
                        ShortStatus: step.Kind ?? "idle",
                        IsDirty: step.Dirty ?? false,
                        IsPinned: step.Pinned ?? false,
                        HasError: step.IsError ?? false);
                    _ = _store.Dispatch(new ChatAppMsg.OpenTab(tab));
                    if (step.Active ?? true)
                    {
                        _ = _store.Dispatch(new ChatAppMsg.ActivateTab(id));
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
                    _ = _store.Dispatch(new ChatAppMsg.CloseTab(sessionId.Value));
                    return Result.Success();
                }

                return sessionId.ConvertFailure();
            }

            case "focuspanel":
            {
                if (string.IsNullOrWhiteSpace(step.Name))
                {
                    return Result.Failure("focusPanel requires 'name'");
                }

                if (!_screen.Tree.TryGetPanel(step.Name!, out Panel? target) || target is null)
                {
                    return Result.Failure($"unknown panel '{step.Name}'");
                }

                foreach (Panel panel in _screen.Tree.Panels)
                {
                    panel.Focused = ReferenceEquals(panel, target);
                }

                return Result.Success();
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

            default:
                return Result.Failure($"unknown step op '{step.Op}'");
        }
    }

    private UiDebugSnapshot RenderFrame()
    {
        _frameIndex++;
        _nowMs += 16;
        _bridge.Tick(_nowMs);

        _screen.Composer.AgentBusy = _bridge.IsStreaming || _statusVm.Mode == StatusBarMode.Running;
        _screen.Composer.WindowFocused = true;
        _screen.Status.WindowFocused = true;
        _screen.Composer.NowMs = _nowMs;
        _screen.Status.NowMs = _nowMs;
        _screen.Timeline.Timeline.NowMs = _nowMs;
        _screen.Status.ProjectedRetry = null;

        _screen.SyncTabStrip(_store.State.Chat.TabStrip, _rows);
        _screen.SyncMarkup(_store.State.Chat.Markup);
        _screen.Tree.Solve(_cols, _rows);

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
            var viewport = new Rect(0, 0, _cols, _rows);
            _screen.SyncOverlays(viewport);
            if (_palette.Visible)
            {
                _paletteLayer.Sync(viewport);
                _screen.Tree.Overlays.Push(_paletteLayer);
            }
            else
            {
                _screen.Tree.Overlays.Remove(DebugPaletteLayer.LayerId);
            }

            _screen.Tree.PaintAll(_session.PaintBuffer);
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

    private void ProjectStore()
    {
        UiState state = _store.State;
        _screen.Status.ProjectedState = state;
        if (_screen.Sidebar is { } sidebar)
        {
            SideBarState projected = SideBarView.Project(state, _sidebarCache);
            sidebar.State = projected with
            {
                SessionTitle = _scenario.SessionTitle,
                SessionId = _scenario.SessionId,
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
        RegisterDamageRegion(tracker, ChatScreen.StatusId, statusRect);
        RegisterDamageRegion(tracker, ChatScreen.ComposerId, _screen.Composer.Rect);
        RegisterDamageRegion(tracker, ChatScreen.TimelineId, _screen.Timeline.Rect);
        if (mascotRect.Height > 0)
        {
            RegisterDamageRegion(tracker, ChatScreen.MascotId, mascotRect);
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

        Rect viewport = new(0, 0, _cols, _rows);
        Rect toastBounds = _screen.Toasts.ComputeBounds(viewport);
        var toasts = new UiDebugToasts(
            _screen.Toasts.Count,
            _screen.Toasts.Active.Count,
            !_screen.Toasts.IsEmpty && toastBounds.Width > 0 && toastBounds.Height > 0,
            ToDebugRect(toastBounds),
            toastItems);

        var blocks = new List<UiDebugTimelineBlock>();
        _screen.Timeline.Timeline.CaptureDebugTimeline(_screen.Timeline.Rect, blocks, out UiDebugScroll scroll);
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
        var status = new UiDebugStatus(statusMode, statusRow, statusSegments);

        UiDebugSidebar sidebar = CaptureSidebar();
        IReadOnlyList<string>? grid = _scenario.Grid ? CaptureGrid() : null;
        UiDebugNode tree = CaptureTree(
            damage,
            timeline,
            status,
            sidebar,
            composer,
            out IReadOnlyList<UiDebugCell>? cellGrid);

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
            cellGrid);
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
        int contextPercent = state.ContextWindow > 0
            ? ContextUsage.PercentUsed(state.TokensIn, state.TokensOut, state.ContextWindow)
            : 0;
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
            sections);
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

        _ = _store.Dispatch(new ChatAppMsg.Agent(evt));
    }

    private void HandleKey(KeyEvent key)
    {
        // The live host routes modal overlay keys directly (ReplInputLoop);
        // OverlayStack.RouteKey is the dead plane this host does not call.
        if (_palette.Visible)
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

        if (_bridge.TryRouteApprovalKey(key))
        {
            return;
        }

        if (_composer.Buffer.IsEmpty && _bridge.TryRouteToolCardKey(key))
        {
            return;
        }

        _ = _composer.HandleKey(key);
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
        var mouse = new Input.MouseEvent(
            type,
            button,
            step.X ?? 0,
            step.Y ?? 0,
            Input.KeyModifiers.None);
        if (_bridge.TryRouteApprovalClick(mouse))
        {
            return;
        }

        if (_bridge.TryRouteToolCardClick(mouse))
        {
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

    private static DialogKind ParseDialogKind(string? raw)
    {
        string kind = Normalize(raw ?? "alert");
        if (kind == "confirm") return DialogKind.Confirm;
        if (kind == "prompt") return DialogKind.Prompt;
        if (kind == "select") return DialogKind.Select;
        if (kind == "radio") return DialogKind.Radio;
        if (kind == "multiline") return DialogKind.Multiline;
        if (kind == "approval") return DialogKind.Approval;
        return DialogKind.Alert;
    }

    private static string KindTitle(DialogKind kind) =>
        kind switch
        {
            DialogKind.Confirm => "Confirm",
            DialogKind.Prompt => "Prompt",
            DialogKind.Select => "Select",
            DialogKind.Radio => "Radio",
            DialogKind.Multiline => "Multiline",
            DialogKind.Approval => "Approval",
            _ => "Alert",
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
            "footer" => MascotMode.Footer,
            "panel" => MascotMode.Panel,
            _ => MascotMode.Off,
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

        public bool Visible => _palette.Visible && Bounds.Width > 0 && Bounds.Height > 0;

        public bool Opaque => true;

        public bool HitTransparent => false;

        public bool IsModal => true;

        public void Sync(Rect viewport)
        {
            int cols = viewport.Width;
            int rows = viewport.Height;
            if (!_palette.Visible || cols <= 0 || rows <= 0)
            {
                Bounds = default;
                return;
            }

            int width = Math.Clamp(cols - 8, 20, 56);
            int height = Math.Min(_palette.Results.Count + 5, Math.Max(5, rows - 4));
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
