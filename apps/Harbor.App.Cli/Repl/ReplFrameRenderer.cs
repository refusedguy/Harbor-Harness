using System.Text;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Application.Configuration;
using Harbor.DesignSystem;
using Harbor.Hosting.Themes;
using Harbor.Tui.CellForge;
using Harbor.Tui.CellForge.Capabilities;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Ui.Framework.Projection;
using Harbor.Ui.Framework.State;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Raster.Welcome;
using Microsoft.Extensions.Logging;
using Harbor.Registries.Providers;
// #436: same shared-name pins as Harbor.Tui.CellForge/GlobalUsings.cs — the
// Rendering vocabulary keeps its historical meaning in this file; engine-typed
// sites qualify through EngineCells.
using Cell = Harbor.Ui.Framework.Rendering.Cell;
using Rect = Harbor.Ui.Framework.Rendering.Rect;
using ScreenBuffer = Harbor.Ui.Framework.Rendering.ScreenBuffer;
using CellStyle = Harbor.Ui.Framework.Rendering.CellStyle;
using PackedColor = Harbor.Ui.Framework.Rendering.PackedColor;
using StyleAttr = Harbor.Ui.Framework.Rendering.StyleAttr;
using UnicodeWidth = Harbor.Ui.Framework.Rendering.UnicodeWidth;
using KeyEvent = Harbor.Ui.Framework.Rendering.Input.KeyEvent;
using KeyCode = Harbor.Ui.Framework.Rendering.Input.KeyCode;
using KeyModifiers = Harbor.Ui.Framework.Rendering.Input.KeyModifiers;
using KeyEventType = Harbor.Ui.Framework.Rendering.Input.KeyEventType;
using IFocusTarget = Harbor.Ui.Framework.Rendering.Input.IFocusTarget;
using UiKeyDto = Harbor.Ui.Framework.Rendering.Input.UiKeyDto;
using UiKeyKind = Harbor.Ui.Framework.Rendering.Input.UiKeyKind;
using UiKeyMods = Harbor.Ui.Framework.Rendering.Input.UiKeyMods;
using EngineCells = Harbor.Tui.CellForge.Rendering;
// #436: the OSC-11 probe and its color were ALSO ported into the engine
// (Capabilities), so the host-side theme path pins the DesignSystem home.
using DsProbe = Harbor.DesignSystem.TerminalBackgroundProbe;
using DsRgb = Harbor.Ui.Framework.Projection.RgbColor;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     Frame rendering behind the CellForge REPL (#95 slice, issue #1506):
///     the ENG7-gated frame, the gate baseline, the status-snapshot memo,
///     the full frame solve/paint/flush and the partial-scan damage hints.
///     Extracted verbatim from <see cref="ReplLifecycle"/>, which keeps thin
///     forwarders — run/loop orchestration, the sidebar spring policy, the
///     gate-glow arming and theme work stay there. Stateless service — all
///     mutable state stays on the runner and is reached through its internal
///     accessors, so the split moves code without moving behavior.
/// </summary>
internal sealed class ReplFrameRenderer(CellForgeReplRunner host)
{
    // Dim the Kitty mascot beneath the Settings modal; cell fallback is dimmed
    // by OverlayBackdrop. The PNG alpha composites in linear light in Ghostty,
    // so 0.10 keeps the real sprite visually as muted as the dimmed cells.
    internal const float SettingsMascotOpacity = 0.10f;

    private DecscusrCursorShape.Shape? _lastCursorShape;
    private readonly WelcomeTransitionController _welcomeTransition = new();
    private readonly WelcomeStageKittyTiles _welcomeTiles = new();
    private long _lastWelcomeSceneBucket = long.MinValue;
    private bool _welcomeStagePainted;
    private int _transitionCols = -1;
    private int _transitionRows = -1;
    private bool WelcomeEmpty =>
        host._timeline.Count == 0
        && host._replStore.State.Chat.Lines.Length == 0
        && host.Screen.Timeline.Welcome.Enabled;

    private bool WelcomeActive =>
        WelcomeEmpty && (host.Screen.Shell.SupportsShell || !host.Panels.HasActivePanel);

    private bool WelcomeStageAnimating =>
        WelcomeActive
        && !(host.Screen.Shell.SupportsShell && host.Screen.Shell.PageActive)
        && host._windowFocused
        && !MotionPreference.ReducedMotion;

    private bool WelcomeKittyOwnsStage =>
        WelcomeStageAnimating
        && host._inlineImage == InlineImageKind.KittyApc
        && host.ScreenSession.Images.Enabled
        && !HasNonInputOverlay();

    private static long WelcomeSceneBucket(long nowMs) =>
        Math.Max(0, nowMs) / WelcomeStageKittyTiles.RefreshBucketMs;

    /// <summary>
    /// ENG7 (issue #278) gated frame — render on tick, not on event. A wake
    /// whose model version (TEA store revision + pump dirty seq + geometry)
    /// equals the last rendered one short-circuits: no solve/paint/flush, so
    /// idle produces zero backend writes. Forced frames (ENG5 animation clock
    /// running, layout springs settling, geometry change) bypass the version
    /// check — wall-clock visuals must never freeze — but still pace through
    /// the 60 fps ticker: a dirty frame inside the interval is deferred with
    /// <see cref="FrameTicker.MsUntilDue"/>, never dropped. Painted output is
    /// byte-identical to the ungated loop: every mutation still renders, only
    /// redundant frames disappear.
    /// </summary>
    internal async Task RenderFrameGatedAsync(AnimationClock animationClock, CancellationToken ct)
    {
        long nowMs = Environment.TickCount64;
        // Idempotent (ApplyResize dedups); RenderFrameAsync repeats it — the
        // gate must see geometry changes before deciding to skip.
        host.ScreenSession.CheckAutoSize();
        int cols = host.ScreenSession.CurrentCols;
        int rows = host.ScreenSession.CurrentRows;

        bool versionChanged = host._replStore.State.Revision != host._lastFrameStoreRevision
            || host._frameDirtySeq != host._lastFrameDirtySeq;
        bool welcomeFrameDue = WelcomeStageAnimating
            && (!WelcomeKittyOwnsStage || WelcomeSceneBucket(nowMs) != _lastWelcomeSceneBucket);
        bool force = animationClock.IsRunning
            || host.Screen.Tree.IsAnimating
            || host._timeline.HasActiveAnimation
            || host.Screen.Status.IsAnimating
            || host.Screen.Composer.IsAnimating
            || !host.Screen.Toasts.IsEmpty
            || welcomeFrameDue
            || _welcomeTransition.IsActive
            || cols != host._lastFrameCols
            || rows != host._lastFrameRows;

        if (!versionChanged && !force)
        {
            host._frameTicker.MarkSuppressed();
            if (WelcomeStageAnimating && WelcomeKittyOwnsStage)
            {
                // Keep the 60 Hz wake cadence without repainting an identical
                // Kitty frame between scene refresh buckets.
                await Task.Delay(16, ct).ConfigureAwait(false);
                host._wake.Writer.TryWrite(null);
            }

            return;
        }

        long waitMs = host._frameTicker.MsUntilDue(nowMs);
        if (waitMs > 0)
        {
            host._frameTicker.MarkPaced();
            await Task.Delay((int)Math.Min(waitMs, int.MaxValue), ct).ConfigureAwait(false);
        }

        await RenderFrameAsync(ct).ConfigureAwait(false);
        SnapshotFrameModel();
        host._frameTicker.MarkRendered(Environment.TickCount64);
    }

    /// <summary>Adopts the current model version as last-rendered (ENG7 gate baseline).</summary>
    internal void SnapshotFrameModel()
    {
        host._lastFrameStoreRevision = host._replStore.State.Revision;
        host._lastFrameDirtySeq = host._frameDirtySeq;
        host._lastFrameCols = host.ScreenSession.CurrentCols;
        host._lastFrameRows = host.ScreenSession.CurrentRows;
    }

    /// <summary>
    ///     Builds the status snapshot the footer projects from
    ///     (<see cref="StatusProjector" />), reusing <paramref name="prev" />
    ///     when no projected input changed: the footer caches on reference
    ///     equality, so an identical instance is what makes quiet frames free.
    ///     Internal for the status-projection unit tests (InternalsVisibleTo).
    /// </summary>
    /// <param name="prev">Last projected snapshot (<c>null</c> on the first frame).</param>
    /// <param name="storeState">Live TEA store state — chrome, usage snapshot, scroll.</param>
    /// <param name="viewportLines">Rows the terminal can show.</param>
    /// <param name="totalLines">Measured timeline extent for the scroll range.</param>
    /// <remarks>
    ///     The store's <see cref="CostSnapshot" /> is the one usage stream for the
    ///     footer: tokens, cache read/write, cost and context all ride it, so the
    ///     local and IPC-attach paths paint the same numbers. Scroll likewise:
    ///     the store counts rows <em>lifted from the tail</em> (0 = live tail,
    ///     reset on every new message) while the projector reports the position
    ///     from the top of the range, so the offset is mapped here — the same
    ///     <c>ScrollY = max - offset</c> convention
    ///     <see cref="VirtualizedChatTimeline" /> uses in
    ///     <c>ApplyStoreState</c>.
    /// </remarks>
    internal static UiState BuildStatusSnapshot(
        UiState? prev,
        UiState storeState,
        int viewportLines,
        int totalLines)
    {
        var storeChat = storeState.Chat;

        // Same range the projector derives from the snapshot it is handed, so
        // the memo key and the painted text can never disagree.
        int maxScroll = Math.Max(0, totalLines - Math.Max(1, viewportLines));
        int scrollOffset = Math.Clamp(maxScroll - storeState.Ui.ScrollOffset, 0, maxScroll);

        if (prev is not null
            && prev.Chat.Status == storeChat.Status
            && prev.Chat.Model == storeChat.Model
            && prev.Chat.Provider == storeChat.Provider
            && prev.Chat.AgentName == storeChat.AgentName
            && prev.Chat.Cost == storeChat.Cost
            && prev.Ui.ScrollOffset == scrollOffset
            && prev.Ui.ViewportLines == viewportLines
            && prev.Ui.TotalLines == totalLines)
        {
            return prev;
        }

        return new UiState
        {
            Chat = new ChatDomainState
            {
                Status = storeChat.Status,
                Model = storeChat.Model,
                Provider = storeChat.Provider,
                AgentName = storeChat.AgentName,
                Cost = storeChat.Cost,
            },
            Ui = new TerminalUiState
            {
                ScrollOffset = scrollOffset,
                ViewportLines = viewportLines,
                TotalLines = totalLines
            }
        };
    }

    internal async ValueTask RenderFrameAsync(CancellationToken ct)
    {
        host.ScreenSession.CheckAutoSize();
        int cols = host.ScreenSession.CurrentCols;
        int rows = host.ScreenSession.CurrentRows;
        if (_welcomeTransition.IsActive && (cols != _transitionCols || rows != _transitionRows))
        {
            _welcomeTransition.Cancel(host.ScreenSession);
            _welcomeTiles.Reset();
        }

        if (host._mascotReloadRequested)
        {
            host._mascotReloadRequested = false;
            host.ReloadMascotCatalog();
        }
        long nowMs = Environment.TickCount64;
        host._timeline.NowMs = nowMs;
        host.Screen.Status.NowMs = nowMs;
        host.Screen.Composer.NowMs = nowMs;

        host.Screen.Composer.AgentBusy = host.Bridge.IsStreaming || host._status.Mode == StatusBarMode.Running;
        host.Screen.Composer.VimEnabled = host._vim.Enabled;
        host.Screen.Composer.VimNormalMode = host._vim.NormalMode;
        host.Screen.Composer.WindowFocused = host._windowFocused;
        host.Screen.Status.WindowFocused = host._windowFocused;
        if (host.Screen.Mascot is { } mascotPanel)
        {
            mascotPanel.NowMs = nowMs;
            mascotPanel.WindowFocused = host._windowFocused;
            mascotPanel.Reconnecting = host.ConnectionStatus.IsReconnecting;
        }

        host.Screen.Timeline.Welcome.WindowFocused = host._windowFocused;

        if (host.Screen.Sidebar is { } sidebar)
        {
            TokenDetailMode tokenMode = host.Settings.Controller.Current.TokenMode;
            if (sidebar.State.TokenDetail != tokenMode)
            {
                sidebar.State = sidebar.State with { TokenDetail = tokenMode };
            }
        }

        host.Lifecycle.ApplySidebarResizePolicy(cols);
        // Welcome owns the full viewport through ChatScreenMode.Welcome; the
        // workspace chrome is hidden until the first prompt lands.
        bool welcomeActive = WelcomeActive;
        bool leavingWelcome = !welcomeActive
            && (host.Screen.Shell.Mode == ChatScreenMode.Welcome || _welcomeStagePainted);
        if (welcomeActive)
        {
            host.Screen.Shell.SetMode(ChatScreenMode.Welcome);
        }
        else
        {
            host.Screen.Shell.SetMode(ChatScreenMode.Workspace);
            host.Screen.Shell.SetWelcomeSidebarHidden(false);
        }

        host.SyncShellChrome(cols, rows);
        host.Panels.SyncShellPanelDockIfNeeded(cols, rows);
        // Issue #389: claim the strip's rows before the solve, so it is part of
        // this frame's layout rather than a post-paint overlay, and so a resize
        // re-derives the row count from the new height.
        host.Screen.SyncTabStrip(host._replStore.State.Chat.TabStrip, rows);
        // Markup overlay (issue #400): the store owns the session, the overlay
        // only paints the snapshot — same TEA mirror as the tab strip above.
        host.Screen.SyncMarkup(host._replStore.State.Chat.Markup);
        host.Screen.Tree.Solve(cols, rows);
        if (leavingWelcome)
        {
            if (host.WelcomeTransitionEnabled && _welcomeStagePainted)
            {
                WelcomeTransitionLayout layout = WelcomeTransitionLayout.From(
                    host.Screen, host.Screen.Timeline.Stage.LastLayout);
                _welcomeTransition.Begin(
                    host.ScreenSession,
                    layout,
                    MotionPreference.ReducedMotion,
                    style: host.Settings.Controller.Current.WelcomeTransition);
                if (_welcomeTransition.IsActive)
                {
                    _transitionCols = cols;
                    _transitionRows = rows;
                }
            }
            else
            {
                _welcomeTransition.Cancel(host.ScreenSession);
            }

            _welcomeTiles.Reset();
            _welcomeStagePainted = false;
        }

        if (host.Screen.Mascot is not null)
        {
            host.Screen.Shell.SyncMascotFooter(welcomeActive);
        }

        // CF-D-002: feed projected state from the view-model snapshot so
        // StatusPanel renders through StatusProjector (glyphs, scroll segment,
        // token/cost formatting) instead of the legacy BuildSegments path.
        // #76: the retry slot renders through SetProjectedRetry (structured
        // attempt/max/remaining from the pipeline mirror); null clears it.
        if (host.ConnectionBannerText is { } connectionBanner)
        {
            host.Screen.Status.ProjectedRetry = connectionBanner;
        }
        else if (host.Pipeline.TryGetRetryProjection(out int retryAttempt, out int retryMax, out int retryRemaining))
        {
            host.Screen.Status.SetProjectedRetry(retryAttempt, retryMax, retryRemaining);
        }
        else
        {
            host.Screen.Status.ProjectedRetry = null;
        }

        CostSnapshot storeCost = host._replStore.State.Chat.Cost;
        int contextWindow = host._status.ContextWindow > 0
            ? host._status.ContextWindow
            : host.Screen.Sidebar?.State.ContextWindow ?? 0;
        if (contextWindow > 0)
        {
            int tokens = (int)Math.Min(storeCost.ContextTokens, int.MaxValue);
            if (tokens > 0
                || host._status.ContextTokensUsed is null
                || host._status.ContextWindow != contextWindow)
            {
                host._status.SetContext(tokens, contextWindow);
            }
        }

        // Spring resize (P1.6): while a layout spring is in flight the rects
        // move every frame — self-wake keeps frames flowing until it settles.
        if (host.Screen.Tree.IsAnimating)
        {
            host._wake.Writer.TryWrite(null);
        }

        Rect tlRect = host.Screen.Timeline.Rect;
        host._timelineViewportH = Math.Max(0, tlRect.Height);
        int timelineWidth = tlRect.Width > 0 ? tlRect.Width : cols;

        // Epic C (read-switching flip): the TEA store is the single scroll
        // authority. Mirror its offset into the timeline and run layout from
        // it; the host then reports settled geometry back (viewport height,
        // real timeline rows, clamped max) so wheel/PageUp/PageDown/Home/End
        // and the footer scroll segment all share one measured range — never
        // the block count, which was not rows.
        _ = host._timeline.ApplyStoreState(
            host._replStore.State, timelineWidth, host._timelineViewportH);

        int frameTotal = (int)Math.Min(host._timeline.TotalHeight, int.MaxValue);
        if (frameTotal != host._lastStoreTotal
            || host._timelineViewportH != host._lastStoreViewport)
        {
            host._lastStoreTotal = frameTotal;
            host._lastStoreViewport = host._timelineViewportH;
            foreach (AppMsg msg in host._timeline.MeasureMsgs(host._timelineViewportH))
            {
                _ = host._replStore.Dispatch(msg);
            }
        }

        // Read-switching step 4a: chrome identity (status/model/provider/agent)
        // and the usage snapshot (tokens/cache/cost/context) come from the TEA
        // store (seeded + dual-written on local and attach paths); geometry
        // stays measured (unified under goldens). Memoized: identical inputs
        // reuse the instance so the projector's reference-equality fast path
        // skips re-projection on quiet frames. The scroll range is the settled
        // timeline geometry above.
        var storeState = host._replStore.State;
        var prev = BuildStatusSnapshot(
            host._lastStatusSnapshot,
            storeState,
            host._timelineViewportH,
            frameTotal);
        host._lastStatusSnapshot = prev;
        host.Screen.Status.ProjectedState = prev;

        // The frame scope owns the palette pin: everything between here and
        // the flush can throw (a widget at the layout boundary), and an
        // exception used to leave the pin armed on the render thread for
        // good — the theme never updated again until restart (#458).
        // Toast lifetime is frame-driven: the frame loop owns the only clock,
        // so an idle copy toast still expires instead of lingering forever.
        host.Screen.Toasts.Tick();

        using var frame = host.ScreenSession.BeginFrameScope();
        // Issue #2219: DECSCUSR mirrors the vim composer mode — steady block
        // in NORMAL, steady bar in insert. The emitter is inert unless the
        // probe confirmed support and dedupes repeated shapes.
        DecscusrCursorShape.Shape cursorShape = host._vim.Enabled && host._vim.NormalMode
            ? DecscusrCursorShape.Shape.SteadyBlock
            : DecscusrCursorShape.Shape.SteadyBar;
        host.ScreenSession.CursorShape.Set(cursorShape);
        bool cursorShapeChanged = _lastCursorShape is { } previousShape && previousShape != cursorShape;
        _lastCursorShape = cursorShape;
        // CellForge paints its own caret. Hide the hardware cursor every frame
        // and force a DECTCEM reset after a DECSCUSR change; while a read-only
        // transcript or any non-input overlay owns the screen, park the cursor
        // at the origin too so a terminal that ignores DECTCEM cannot leave a
        // wandering block over transcript text.
        if (host.Bridge.HasOpenSubAgentTranscript || HasNonInputOverlay())
        {
            host.ScreenSession.HideAndParkHardwareCursor(0, 0);
        }
        else if (cursorShapeChanged)
        {
            host.ScreenSession.ForceHideHardwareCursor();
        }
        else
        {
            host.ScreenSession.HideHardwareCursor();
        }
        // PRIM2c: dialog/toast paint through LayoutTree.Overlays (hidden layers
        // stay off the stack, so quiet frames are byte-identical to panels-only).
        Rect overlayViewport = OverlayViewport(cols, rows);
        host.Screen.SyncOverlays(overlayViewport);
        SyncHostOverlays(overlayViewport, new Rect(0, 0, cols, rows));
        if (host._palette.Visible && host.Screen.Tree.Overlays.TopModal is not null)
        {
            host._palette.Hide();
        }

        bool welcomeOverlay = HasNonInputOverlay();
        bool welcomeStageActive = welcomeActive
            && !(host.Screen.Shell.SupportsShell && host.Screen.Shell.PageActive);
        if (welcomeActive && !welcomeStageActive)
        {
            _welcomeStagePainted = false;
            _welcomeTiles.Reset();
        }

        bool welcomeTransitionActive = _welcomeTransition.IsActive;
        bool settingsVisible = host.Settings.Visible;
        host.ScreenSession.Images.SuppressCellSkip = welcomeTransitionActive;
        if (host.Screen.Mascot is { } transitionMascot)
        {
            transitionMascot.SuppressPaint = false;
            transitionMascot.SuppressKitty = false;
            float mascotOpacity = welcomeTransitionActive
                ? Math.Clamp((_welcomeTransition.EasedProgress - 0.2f) / 0.8f, 0f, 1f)
                : 1f;
            transitionMascot.KittyOpacity = settingsVisible
                ? mascotOpacity * SettingsMascotOpacity
                : mascotOpacity;
        }

        host.Screen.Timeline.SuppressWelcomeSplash = welcomeStageActive;
        host.Screen.Tree.PaintPanels(host.ScreenSession.PaintBuffer);
        if (welcomeStageActive)
        {
            PaintWelcomeStage(cols, rows, nowMs, welcomeOverlay);
        }

        host.Screen.Tree.Overlays.PaintOver(host.ScreenSession.PaintBuffer);

        // Copy-on-select highlight (P6.4): transient Reverse overlay — the
        // next repaint without an active selection clears it for free.
        if (host._selection.IsActive)
        {
            host._selection.Paint(host.ScreenSession.PaintBuffer);
        }

        if (host._palette.Visible)
        {
            host._palette.Paint(host.ScreenSession.PaintBuffer, PaletteRect(cols, rows));
        }

        if (host.ScreenSession.Hyperlinks.Enabled)
        {
            host.ScreenSession.Hyperlinks.ClearAll();
            _ = FileLineLinker.Apply(
                host.ScreenSession.PaintBuffer,
                host.ScreenSession.Hyperlinks,
                host.SessionModel.Directory);
        }

        // Partial-scan damage (renderer-moat): quiet animation frames narrow
        // the diff to the rects that can actually have changed; every other
        // frame — input, events, layout animation, theme swap — full scan.
        if (welcomeActive || _welcomeTransition.IsActive || host.Settings.Visible || host.ModelPicker.Visible)
        {
            host.ScreenSession.DamageAll();
        }
        else
        {
            ApplyFrameDamageHints(cols);
        }

        host.Lifecycle.ArmGateGlow();

        await frame.FlushAsync(ct).ConfigureAwait(false);
        if (welcomeStageActive && host._windowFocused && !MotionPreference.ReducedMotion)
        {
            host._wake.Writer.TryWrite(null);
        }

        if (_welcomeTransition.IsActive)
        {
            host._wake.Writer.TryWrite(null);
        }
    }

    private void PaintWelcomeStage(int cols, int rows, long nowMs, bool overlayUp)
    {
        WelcomeStagePanel stage = host.Screen.Timeline.Stage;
        WelcomeSplashPanel legacy = host.Screen.Timeline.Welcome;
        stage.InputCard.ModelLine = legacy.ModelLine;
        stage.InputCard.Hints = host.Settings.Controller.Current.Hints
            ? host.ConnectionBannerText ?? WelcomeInputCard.DefaultHints
            : string.Empty;
        stage.ArtStyle = legacy.ArtStyle;
        stage.SceneId = host.ResolvedWelcomeScene;
        stage.Layers.CopyFrom(WelcomeLayerStack.ForEffects(
            host.Settings.Controller.Current.WelcomeEffects,
            MotionPreference.ReducedMotion));

        bool kitty = host._inlineImage == InlineImageKind.KittyApc && host.ScreenSession.Images.Enabled;
        bool kittyTiles = kitty && !overlayUp;
        stage.KittyAvailable = kittyTiles;
        Rect area = host.Screen.Shell.SupportsShell
            ? host.Screen.Shell.ChatRect
            : new Rect(0, 0, cols, rows);
        if (area.Width <= 0 || area.Height <= 0)
        {
            return;
        }

        var frame = new WelcomeStageFrame(
            stage.SceneId,
            nowMs,
            MotionPreference.ReducedMotion,
            CellFallbackMode.Quadrant,
            TrueColor: true,
            Focused: host._windowFocused && !overlayUp);
        stage.PaintStage(host.ScreenSession.PaintBuffer, area, frame, host._composer);
        _welcomeTiles.Paint(host.ScreenSession.Images, stage, frame, area, kittyTiles);
        _lastWelcomeSceneBucket = WelcomeSceneBucket(nowMs);
        _welcomeStagePainted = true;
    }

    private bool HasNonInputOverlay() =>
        host.FloatingTerminal.IsAttached
        || host.Sheet.IsOpen
        || host.Screen.Markup.Visible
        || host.Images.Visible
        || host.Onboarding.Active
        || host._palette.Visible
        || host.Screen.SetupChecklist.Visible
        || host.Screen.Dialog.Visible
        || host.Settings.Visible
        || host.ModelPicker.Visible
        || host.ProviderAuth.Visible
        || host.SessionPicker.Visible
        || host.IsQueuedDockOpen
        || host.ContextBreakdown.Visible
        || host.FilePicker.Visible
        || host.Tabs.ContextMenu.Visible
        || host.Screen.Tree.Overlays.HasModalBarrier;

    private Rect OverlayViewport(int cols, int rows)
    {
        Rect timeline = host.Screen.Timeline.Rect;
        return timeline.Width > 0 && timeline.Height > 0
            ? timeline
            : new Rect(0, 0, cols, Math.Max(1, rows - 1));
    }

    private void SyncHostOverlays(Rect viewport, Rect fullViewport)
    {
        host.DrainProviderAuthUpdates();

        if (host.ProviderAuth.Visible)
        {
            host.ProviderAuth.Layer.Sync(fullViewport);
            host.Screen.Tree.Overlays.Push(host.ProviderAuth.Layer);
        }
        else
        {
            host.Screen.Tree.Overlays.Remove(ProviderAuthOverlayLayer.LayerId);
        }

        if (host.Settings.Visible)
        {
            // Settings dims the entire terminal (sidebar + dock included) and
            // stays centered on the full viewport, like a modal command palette.
            host.SettingsLayer.Sync(fullViewport);
            host.Screen.Tree.Overlays.Push(host.SettingsLayer);
        }
        else
        {
            host.Screen.Tree.Overlays.Remove(SettingsWindowLayer.LayerId);
        }

        if (host.ModelPicker.Visible)
        {
            host.ModelPickerLayer.Sync(fullViewport);
            host.Screen.Tree.Overlays.Push(host.ModelPickerLayer);
        }
        else
        {
            host.Screen.Tree.Overlays.Remove(ModelPickerOverlayLayer.LayerId);
        }

        if (host.SessionPicker.Visible)
        {
            host.SessionPickerLayer.Sync(fullViewport);
            host.Screen.Tree.Overlays.Push(host.SessionPickerLayer);
        }
        else
        {
            host.Screen.Tree.Overlays.Remove(SessionPickerOverlayLayer.LayerId);
        }

        if (host.IsQueuedDockOpen)
        {
            host.QueuedDock.Layer.Sync(viewport);
            host.Screen.Tree.Overlays.Push(host.QueuedDock.Layer);
        }
        else
        {
            host.Screen.Tree.Overlays.Remove(QueuedPromptDockLayer.LayerId);
        }

        if (host.ContextBreakdown.Visible)
        {
            host.ContextBreakdownLayer.Sync(viewport);
            host.Screen.Tree.Overlays.Push(host.ContextBreakdownLayer);
        }
        else
        {
            host.Screen.Tree.Overlays.Remove(ContextBreakdownLayer.LayerId);
        }

        if (host.FilePicker.Visible)
        {
            host.FilePickerLayer.Sync(viewport);
            host.Screen.Tree.Overlays.Push(host.FilePickerLayer);
        }
        else
        {
            host.Screen.Tree.Overlays.Remove(FilePickerOverlayLayer.LayerId);
        }

        if (host.Tabs.ContextMenu.Visible)
        {
            host.Tabs.ContextMenuLayer.Sync(fullViewport);
            host.Screen.Tree.Overlays.Push(host.Tabs.ContextMenuLayer);
        }
        else
        {
            host.Screen.Tree.Overlays.Remove(TabContextMenuLayer.LayerId);
        }
    }

    /// <summary>
    /// Translates the frame's change sources into diff hints. Conservative by
    /// construction: a broad mark (input/events, layout animation, timeline
    /// fx) keeps the fused full scan; precise marks on the store's damage
    /// ledger are resolved through a <see cref="EngineCells.ViewDamageTracker"/>
    /// <see cref="EngineCells.DirtyRect"/> tree into narrow hints, so a single
    /// edited composer row no longer repaints the whole screen (issue #2354).
    /// </summary>
    internal void ApplyFrameDamageHints(int cols)
    {
        int rows = host.ScreenSession.CurrentRows;
        int fxCount = 0;
        bool fxFullScan = host._timeline.ConsumeFrameDamage(host._fxDamageScratch, out fxCount);

        // Take the addressable ledger exactly once per frame. A broad mark
        // keeps the old conservative behavior; precise marks name a subgraph.
        var tracker = host.DamageTracker;
        bool broad = host._replStore.DamageLedger.DrainInto(host._damageIdScratch, host._damageRectScratch);
        broad |= host.Screen.Tree.IsAnimating || fxFullScan;
        if (broad)
        {
            tracker.Reset();
            return; // hints empty → engine runs the fused full scan
        }

        // Status bar: 1 row — spinner frames, mascot animation, mode
        // crossfades and the retry countdown all live here. Hinting one row
        // is negligible next to the 500-row feed it protects.
        if (host.Screen.Status.Rect.Height > 0)
        {
            host.ScreenSession.Damage(new Rect(0, host.Screen.Status.Rect.Y, cols, host.Screen.Status.Rect.Height));
        }

        // Panel-mode mascot (mascot-brand T2): 3 animated rows beside the
        // composer — same rationale as the status row hint.
        Rect mascotRect = host.Screen.Mascot?.Rect ?? default;
        if (mascotRect.Height > 0)
        {
            host.ScreenSession.Damage(mascotRect);
        }

        if (host.Screen.Composer.IsAnimating && host.Screen.Composer.Rect.Height > 0)
        {
            host.ScreenSession.Damage(host.Screen.Composer.Rect);
        }

        if (host._palette.Visible && rows > 0)
        {
            host.ScreenSession.Damage(PaletteRect(cols, rows));
        }

        for (int i = 0; i < fxCount; i++)
        {
            host.ScreenSession.Damage(host._fxDamageScratch[i]);
        }

        // Addressable subgraph damage: register this frame's view geometry,
        // transfer the ledger's marks, and emit only the intersecting rects.
        tracker.SetViewport(cols, rows);
        tracker.ClearRegions();
        RegisterDamageRegion(tracker, StatusPanel.DefaultId, host.Screen.Status.Rect);
        RegisterDamageRegion(tracker, ComposerPanel.DefaultId, host.Screen.Composer.Rect);
        RegisterDamageRegion(tracker, ChatTimelinePanel.DefaultId, host.Screen.Timeline.Rect);
        RegisterDamageRegion(tracker, MascotPanel.DefaultId, mascotRect);
        if (host._palette.Visible && rows > 0)
        {
            Rect paletteRect = PaletteRect(cols, rows);
            tracker.Register("palette", new EngineCells.Rect(paletteRect.X, paletteRect.Y, paletteRect.Width, paletteRect.Height));
        }

        var ids = host._damageIdScratch;
        for (int i = 0; i < ids.Count; i++)
        {
            tracker.Damage(ids[i]);
        }

        var rects = host._damageRectScratch;
        for (int i = 0; i < rects.Count; i++)
        {
            var r = rects[i];
            tracker.Damage(new EngineCells.Rect(r.X, r.Y, r.Width, r.Height));
        }

        Span<EngineCells.Rect> hints = stackalloc EngineCells.Rect[16];
        if (!tracker.Drain(hints, out int hintCount))
        {
            for (int i = 0; i < hintCount; i++)
            {
                var h = hints[i];
                host.ScreenSession.Damage(new Rect(h.X, h.Y, h.Width, h.Height));
            }
        }
    }

    internal Rect PaletteRect(int cols, int rows)
    {
        if (cols <= 0 || rows <= 0)
        {
            return default;
        }

        if (host._palette.IsCompact)
        {
            return CompactPaletteRect(cols, rows);
        }

        int maxWidth = Math.Min(Math.Max(1, cols), Math.Max(8, cols - 8));
        int w = Math.Min(host._palette.FitWidth(maxWidth), Math.Max(1, cols));
        int h = Math.Min(host._palette.PreferredHeight, Math.Max(5, rows - 4));
        h = Math.Min(h, Math.Max(1, rows));
        int x = Math.Max(0, (cols - w) / 2);
        int y = Math.Max(0, (rows - h) / 3);
        return new Rect(x, y, w, h);
    }

    /// <summary>
    /// Anchored compact picker: centered over the composer (or the welcome
    /// input card while the composer is hidden) and flush above its top edge.
    /// Width follows the composer and height stays within the rows above it,
    /// so the picker never covers the input.
    /// </summary>
    private Rect CompactPaletteRect(int cols, int rows)
    {
        Rect anchor = PaletteAnchor(cols, rows);
        int maxWidth = Math.Min(cols, Math.Max(1, anchor.Width));
        int width = Math.Min(host._palette.FitWidth(maxWidth), maxWidth);
        int maxHeight = Math.Min(rows, Math.Max(0, anchor.Y));
        int height = Math.Min(host._palette.PreferredHeight, maxHeight);
        int x = anchor.X + Math.Max(0, (anchor.Width - width) / 2);
        x = Math.Clamp(x, 0, Math.Max(0, cols - width));
        int y = Math.Clamp(anchor.Y - height, 0, Math.Max(0, rows - height));
        return new Rect(x, y, width, height);
    }

    private Rect PaletteAnchor(int cols, int rows)
    {
        Rect composer = host.Screen.Composer.Rect;
        if (composer.Width > 0 && composer.Height > 0)
        {
            return composer;
        }

        WelcomeOverlayLayout layout = host.Screen.Timeline.Stage.LastLayout;
        if (layout.IsValid)
        {
            return layout.Card;
        }

        WelcomeOverlayLayout computed = WelcomeInputCard.ComputeLayout(new Rect(0, 0, cols, rows), host._composer);
        if (computed.IsValid)
        {
            return computed.Card;
        }

        return new Rect(0, Math.Max(0, rows - 4), Math.Max(1, cols), Math.Max(1, Math.Min(4, rows)));
    }

    private static void RegisterDamageRegion(
        Harbor.Tui.CellForge.Rendering.ViewDamageTracker tracker, string id, Rect rect) =>
        tracker.Register(id, new EngineCells.Rect(rect.X, rect.Y, rect.Width, rect.Height));
}
