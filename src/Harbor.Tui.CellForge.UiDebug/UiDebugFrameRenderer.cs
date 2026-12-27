using System.Diagnostics;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Tui.CellForge.Widgets;
using EngineCells = Harbor.Tui.CellForge.Rendering;

using Harbor.Ui.App.SessionPicker;
using Harbor.Ui.App.State;
using Harbor.Ui.App.Settings;
namespace Harbor.Tui.CellForge.UiDebug;

internal sealed record UiDebugFrameCapture(
    long FrameIndex,
    UiDebugDamage Damage,
    UiDebugRendererStats Renderer,
    IReadOnlyList<UiDebugKittyImage>? Images = null);

/// <summary>
///     Renders one headless frame through the real screen stack and captures
///     the damage ledger, renderer stats, frame counter and viewport scratch.
/// </summary>
internal sealed class UiDebugFrameRenderer
{
    private readonly UiDebugHost _host;
    private readonly UiDebugCopyTracker _copy;
    private readonly ViewDamageTracker _damageTracker = new();
    private readonly List<string> _damageIds = [];
    private readonly List<Rect> _damageRects = [];
    private readonly Rect[] _fxScratch = new Rect[VirtualizedChatTimeline.MaxFxDamage];
    private readonly SideBarProjectionCache _sidebarCache = new();
    private readonly WelcomeStageKittyTiles _welcomeTiles = new();
    private int _lastTotal = -1;
    private int _lastViewport = -1;
    private long _frameIndex;

    public UiDebugFrameRenderer(UiDebugHost host, UiDebugCopyTracker copy)
    {
        _host = host;
        _copy = copy;
    }

    public UiDebugFrameCapture RenderFrame()
    {
        _frameIndex++;
        _host.Clock.Advance(16);
        long nowMs = _host.Clock.NowMs;
        _host.Bridge.Tick(nowMs);
        _host.AttachedSubAgentCard?.Tracker.Refresh(_host.Clock.Now);

        ChatScreen screen = _host.Screen;
        screen.Composer.AgentBusy = _host.Bridge.IsStreaming || _host.StatusVm.Mode == StatusBarMode.Running;
        screen.Composer.WindowFocused = true;
        screen.Status.WindowFocused = true;
        screen.Composer.NowMs = nowMs;
        screen.Status.NowMs = nowMs;
        screen.Timeline.Timeline.NowMs = nowMs;
        if (screen.Mascot is { } mascotPanel)
        {
            mascotPanel.NowMs = nowMs;
            mascotPanel.WindowFocused = true;
            mascotPanel.StateOverride = _host.MascotState;
            mascotPanel.ColorModeOverride = _host.MascotColor;
        }

        screen.Timeline.Welcome.WindowFocused = true;
        screen.Timeline.Welcome.ColorModeOverride = _host.MascotColor;
        screen.Timeline.Welcome.StateOverride = _host.MascotState;

        screen.Status.ProjectedRetry = null;

        bool welcomeEmpty = screen.Timeline.Timeline.Count == 0 && screen.Timeline.Welcome.Enabled;
        if (screen.Shell.SupportsShell)
        {
            screen.Shell.SetMode(welcomeEmpty ? ChatScreenMode.Welcome : ChatScreenMode.Workspace);
        }

        screen.Shell.SetWelcomeSidebarHidden(welcomeEmpty);
        _host.SyncPanelDock();
        screen.Shell.ApplyLayout(_host.Cols, _host.Rows);
        screen.SyncTabStrip(_host.Store.State.Chat.TabStrip, _host.Rows);
        screen.SyncMarkup(_host.Store.State.Chat.Markup);
        screen.Tree.Solve(_host.Cols, _host.Rows);
        if (screen.Mascot is { } solvedMascot)
        {
            screen.Status.FooterMascotEnabled = !welcomeEmpty && solvedMascot.Rect.Height <= 0;
        }

        Rect timelineRect = screen.Timeline.Rect;
        int timelineWidth = timelineRect.Width > 0 ? timelineRect.Width : _host.Cols;
        int timelineHeight = Math.Max(0, timelineRect.Height);
        _ = screen.Timeline.Timeline.ApplyStoreState(_host.Store.State, timelineWidth, timelineHeight);
        int frameTotal = (int)Math.Min(screen.Timeline.Timeline.TotalHeight, int.MaxValue);
        if (frameTotal != _lastTotal || timelineHeight != _lastViewport)
        {
            _lastTotal = frameTotal;
            _lastViewport = timelineHeight;
            foreach (HarborAppMsg message in screen.Timeline.Timeline.MeasureMsgs(timelineHeight))
            {
                _ = _host.Store.Dispatch(message);
            }
        }

        ProjectStore();
        screen.Status.ProjectedElapsed = null;

        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        long started = Stopwatch.GetTimestamp();
        int writesBefore = _host.DebugBackend.Writes;
        long bytesBefore = _host.DebugBackend.TotalBytes;
        int changedCells;
        UiDebugDamage damage;
        IReadOnlyList<UiDebugKittyImage>? kittyImages = null;
        _host.KittySink?.ResetFrame();
        using (ScreenSession.FrameScope frame = _host.Session.BeginFrameScope())
        {
            Rect viewport = _host.OverlayViewport();
            Rect fullViewport = new(0, 0, _host.Cols, _host.Rows);
            screen.SyncOverlays(viewport);
            _host.SyncHostOverlays(viewport, fullViewport);

            if (_host.Palette.Model.Visible && screen.Tree.Overlays.TopModal is not null)
            {
                _host.Palette.Model.Hide();
            }

            if (_host.Palette.Model.Visible)
            {
                _host.PaletteLayer.Sync(viewport);
                screen.Tree.Overlays.Push(_host.PaletteLayer);
            }
            else
            {
                screen.Tree.Overlays.Remove(DebugPaletteLayer.LayerId);
            }

            if (_host.HasNonInputOverlay())
            {
                _host.Session.HideAndParkHardwareCursor(0, 0);
            }
            else
            {
                _host.Session.HideHardwareCursor();
            }

            _copy.ClearFrameHits();
            bool welcomeStageActive = _host.WelcomeStage
                && screen.Timeline.Timeline.Count == 0
                && screen.Timeline.Welcome.Enabled
                && !(screen.Shell.SupportsShell && screen.Shell.PageActive);
            bool forceFullRedraw = _host.ConsumeFullRedraw() || welcomeStageActive;
            screen.Timeline.SuppressWelcomeSplash = welcomeStageActive;
            screen.Tree.PaintPanels(_host.Session.PaintBuffer);
            if (welcomeStageActive)
            {
                PaintWelcomeStage(_host.HasNonInputOverlay());
            }

            screen.Tree.Overlays.PaintOver(_host.Session.PaintBuffer);
            changedCells = CountChangedCells(_host.Session.PaintBuffer, _host.Session.Back, _host.Cols, _host.Rows);
            damage = CaptureDamage(forceFullRedraw);
            kittyImages = _host.KittySink?.Capture();
            frame.Flush();
        }

        double frameMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        long allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        int bytesWritten = (int)Math.Clamp(_host.DebugBackend.TotalBytes - bytesBefore, 0, int.MaxValue);
        int backendWrites = _host.DebugBackend.Writes - writesBefore;

        return new UiDebugFrameCapture(
            _frameIndex,
            damage,
            new UiDebugRendererStats(allocBytes, frameMs, changedCells, bytesWritten, backendWrites),
            kittyImages);
    }

    private void PaintWelcomeStage(bool overlayUp)
    {
        WelcomeStagePanel stage = _host.Screen.Timeline.Stage;
        WelcomeSplashPanel legacy = _host.Screen.Timeline.Welcome;
        stage.InputCard.ModelLine = legacy.ModelLine;
        stage.InputCard.Hints = _host.SettingsController.Current.Hints ? WelcomeInputCard.DefaultHints : string.Empty;
        stage.ArtStyle = legacy.ArtStyle;
        stage.SceneId = _host.ResolvedWelcomeScene;
        stage.Layers.CopyFrom(WelcomeLayerStack.ForEffects(
            _host.SettingsController.Current.WelcomeEffects,
            _host.ReducedMotion));
        bool kittyTiles = _host.KittyImagesEnabled && !overlayUp;
        stage.KittyAvailable = kittyTiles;
        Rect area = _host.Screen.Shell.SupportsShell
            ? _host.Screen.Shell.ChatRect
            : new Rect(0, 0, _host.Cols, _host.Rows);
        if (area.Width <= 0 || area.Height <= 0)
        {
            return;
        }

        var frame = new WelcomeStageFrame(
            stage.SceneId,
            _host.Clock.NowMs,
            _host.ReducedMotion,
            CellFallbackMode.Quadrant,
            TrueColor: true,
            Focused: !overlayUp);
        stage.PaintStage(_host.Session.PaintBuffer, area, frame, _host.Composer);
        _welcomeTiles.Paint(_host.Images, stage, frame, area, kittyTiles);
    }

    private void ProjectStore()
    {
        HarborUiState state = _host.Store.State;
        ChatScreen screen = _host.Screen;
        screen.Status.ProjectedState = state;
        if (screen.Sidebar is { } sidebar)
        {
            SideBarState projected = SideBarProjection.Project(state, _sidebarCache);
            string? activeTitle = null;
            string? activeId = _host.ActiveSessionId;
            for (int i = 0; i < state.Chat.TabStrip.Tabs.Length; i++)
            {
                SessionTab tab = state.Chat.TabStrip.Tabs[i];
                if (string.Equals(tab.SessionId.Value, _host.ActiveSessionId, StringComparison.Ordinal))
                {
                    activeTitle = tab.Title;
                    activeId = tab.SessionId.Value;
                    break;
                }
            }

            SideBarState contextState = projected with
            {
                SessionTitle = activeTitle ?? _host.Scenario.SessionTitle,
                SessionId = activeId,
                Model = _host.ModelLabel,
                Agent = _host.Scenario.Agent,
                ContextWindow = _host.ContextWindow,
            };
            sidebar.State = contextState;

            if (screen.Shell.SupportsShell)
            {
                ShellChromeConfig config = screen.Shell.Config;
                TabStripState strip = _host.Store.State.Chat.TabStrip;
                ShellSidebarState shellSidebarState = BuildShellSidebarState(contextState, strip, activeId ?? string.Empty);
                ShellHeaderState headerState = BuildShellHeaderState(contextState, strip, config, _host.Cols);
                if (screen.ShellSidebar is { } shellSidebar)
                {
                    shellSidebar.ShellState = shellSidebarState;
                    shellSidebar.HeaderState = headerState;
                }

                if (screen.Header is { } header)
                {
                    header.ShellState = shellSidebarState;
                    header.HeaderState = headerState;
                }
            }
        }
    }

    private ShellSidebarState BuildShellSidebarState(
        SideBarState projected,
        TabStripState strip,
        string activeSessionId)
    {
        DateTimeOffset now = _host.Clock.Now;
        var rows = new List<ShellSessionRow>();
        if (projected.Sessions is { Count: > 0 } sessions)
        {
            for (int i = 0; i < sessions.Count; i++)
            {
                SessionInfo session = sessions[i];
                if (session.IsSubagent)
                {
                    continue;
                }

                bool active = string.Equals(session.SessionId.Value, activeSessionId, StringComparison.Ordinal);
                SessionTab? openTab = strip.Find(session.SessionId);
                SessionPickerStatus status = active && _host.Bridge.IsStreaming
                    ? SessionPickerStatus.Running
                    : string.Equals(session.Status, "unread", StringComparison.OrdinalIgnoreCase)
                        ? SessionPickerStatus.Unread
                        : SessionPickerStatus.None;
                string title = string.IsNullOrWhiteSpace(session.Title) ? "(untitled)" : session.Title.Trim();
                rows.Add(new ShellSessionRow(
                    session.SessionId.Value,
                    title,
                    SessionRowProjection.FormatCompactAge(session.LastActivityAt, now),
                    string.Empty,
                    active,
                    IsOpenTab: openTab is not null,
                    StatusKind: status));
            }
        }

        return new ShellSidebarState(
            Sessions: rows,
            Panels: Array.Empty<ShellPanelRow>(),
            SelectedIndex: -1,
            IsFocused: false,
            SearchFocused: false,
            ActiveIcon: "sessions",
            Hint: string.Empty);
    }

    private ShellHeaderState BuildShellHeaderState(
        SideBarState projected,
        TabStripState strip,
        ShellChromeConfig config,
        int cols)
    {
        var tabs = new List<ShellSessionRow>();
        string activeTabId = strip.ActiveTabId?.Value ?? string.Empty;
        for (int i = 0; i < strip.Tabs.Length; i++)
        {
            SessionTab tab = strip.Tabs[i];
            bool active = string.Equals(tab.SessionId.Value, activeTabId, StringComparison.Ordinal);
            tabs.Add(new ShellSessionRow(
                tab.SessionId.Value,
                tab.Title,
                Status: active ? "●" : string.Empty,
                IsActive: active));
        }

        return new ShellHeaderState(
            Mode: config.Mode,
            Title: projected.SessionTitle ?? _host.Scenario.SessionTitle,
            Tabs: tabs,
            IsCompact: ShellChromeLayout.IsNarrow(cols),
            Hint: string.Empty);
    }

    private UiDebugDamage CaptureDamage(bool forceFullRedraw)
    {
        ChatScreen screen = _host.Screen;
        VirtualizedChatTimeline timeline = screen.Timeline.Timeline;
        UiDebugRect? dirtyRect = null;
        if (timeline.HasDirtyRect && timeline.TryGetDebugDirtyRect(out Rect dirty))
        {
            dirtyRect = UiDebugCaptureHelpers.ToDebugRect(dirty);
        }

        int fxCount = 0;
        bool fxFullScan = timeline.ConsumeFrameDamage(_fxScratch, out fxCount);
        var timelineRects = new List<UiDebugRect>(fxCount);
        for (int i = 0; i < fxCount; i++)
        {
            timelineRects.Add(UiDebugCaptureHelpers.ToDebugRect(_fxScratch[i]));
        }

        bool storeBroad = _host.Store.DamageLedger.DrainInto(_damageIds, _damageRects);
        var storeIds = new List<string>(_damageIds);
        var storeRects = new List<UiDebugRect>(_damageRects.Count);
        for (int i = 0; i < _damageRects.Count; i++)
        {
            storeRects.Add(UiDebugCaptureHelpers.ToDebugRect(_damageRects[i]));
        }

        ViewDamageTracker tracker = _damageTracker;
        bool broad = forceFullRedraw || storeBroad || screen.Tree.IsAnimating || fxFullScan;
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
        Rect statusRect = screen.Status.Rect;
        if (statusRect.Height > 0)
        {
            var rect = new Rect(0, statusRect.Y, _host.Cols, statusRect.Height);
            _host.Session.Damage(rect);
            hints.Add(UiDebugCaptureHelpers.ToDebugRect(rect));
        }

        Rect mascotRect = screen.Mascot?.Rect ?? default;
        if (mascotRect.Height > 0)
        {
            _host.Session.Damage(mascotRect);
            hints.Add(UiDebugCaptureHelpers.ToDebugRect(mascotRect));
        }

        if (screen.Composer.IsAnimating && screen.Composer.Rect.Height > 0)
        {
            _host.Session.Damage(screen.Composer.Rect);
            hints.Add(UiDebugCaptureHelpers.ToDebugRect(screen.Composer.Rect));
        }

        for (int i = 0; i < fxCount; i++)
        {
            _host.Session.Damage(_fxScratch[i]);
            hints.Add(UiDebugCaptureHelpers.ToDebugRect(_fxScratch[i]));
        }

        tracker.SetViewport(_host.Cols, _host.Rows);
        tracker.ClearRegions();
        RegisterDamageRegion(tracker, StatusPanel.DefaultId, statusRect);
        RegisterDamageRegion(tracker, ComposerPanel.DefaultId, screen.Composer.Rect);
        RegisterDamageRegion(tracker, ChatTimelinePanel.DefaultId, screen.Timeline.Rect);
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
                _host.Session.Damage(rect);
                hints.Add(UiDebugCaptureHelpers.ToDebugRect(rect));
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
}
