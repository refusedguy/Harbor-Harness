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
using Harbor.Ui.App.Projection;
using Harbor.Ui.App.State;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Tui.CellForge.Welcome;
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
using Harbor.Ui.App.Settings;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     Frame rendering behind the CellForge REPL (#95 slice, issue #1506):
///     the ENG7-gated frame, the full frame solve/paint/flush and the
///     partial-scan damage hints. The pure frame model and status snapshot
///     live on <see cref="ReplFrameModel"/>; the welcome stage state and
///     transition live on <see cref="ReplWelcomePresenter"/>. Startup theme
///     sources live on <see cref="ReplThemeController"/> and the sidebar spring
///     policy on <see cref="ReplShellCoordinator"/>; <see cref="ReplLifecycle"/>
///     keeps terminal lifecycle and loop orchestration.
/// </summary>
internal sealed class ReplFrameRenderer(CellForgeReplRunner host)
{
    // Dim the Kitty mascot beneath the Settings modal; cell fallback is dimmed
    // by OverlayBackdrop. The PNG alpha composites in linear light in Ghostty,
    // so 0.10 keeps the real sprite visually as muted as the dimmed cells.
    internal const float SettingsMascotOpacity = 0.10f;

    /// <summary>Fastest frame cadence while live animation/frame debt is present (~60 fps cap).</summary>
    private const int FastHeartbeatMs = 16;

    /// <summary>Heartbeat cadence while a spinner/mascot reaction runs (12.5 Hz).</summary>
    private const int StandardHeartbeatMs = 80;

    private DecscusrCursorShape.Shape? _lastCursorShape;

    /// <summary>Post-render glow slots (renderer-moat T3): preallocated effect
    /// instances + the frame's glow-region scratch — the pipeline itself lives
    /// on the <see cref="ScreenSession"/> and is refreshed per frame.</summary>
    internal readonly GlowEffect[] _glowEffects = new GlowEffect[VirtualizedChatTimeline.MaxFxDamage];
    internal readonly GlowRegion[] _glowScratch = new GlowRegion[VirtualizedChatTimeline.MaxFxDamage];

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

        bool versionChanged = host.FrameModel.IsModelVersionChanged(
            host._replStore.Revision,
            host._frameDirtySeq);
        bool welcomeFrameDue = host.Welcome.IsFrameDue(nowMs);
        bool force = animationClock.IsRunning
            || host.Screen.Tree.IsAnimating
            || host._timeline.HasActiveAnimation
            || host.Screen.Status.IsAnimating
            || host.Screen.Composer.IsAnimating
            || !host.Screen.Toasts.IsEmpty
            || welcomeFrameDue
            || host.Welcome.TransitionActive
            || host.FrameModel.IsGeometryChanged(cols, rows);

        if (!versionChanged && !force)
        {
            host._frameTicker.MarkSuppressed();
            if (host.Welcome.KittyOwnsStage)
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
        host.FrameModel.SnapshotFrameModel();
        host._frameTicker.MarkRendered(Environment.TickCount64);
    }

    internal async ValueTask RenderFrameAsync(CancellationToken ct)
    {
        host.ScreenSession.CheckAutoSize();
        int cols = host.ScreenSession.CurrentCols;
        int rows = host.ScreenSession.CurrentRows;
        host.Welcome.CancelTransitionOnResize(cols, rows);

        host.SettingsFlow.ReloadMascotCatalogIfRequested();
        long nowMs = Environment.TickCount64;
        host._timeline.NowMs = nowMs;
        host.Screen.Status.NowMs = nowMs;
        host.Screen.Composer.NowMs = nowMs;

        host.Screen.Composer.AgentBusy = host.Bridge.IsStreaming || host._status.Mode == StatusBarMode.Running;
        host.Screen.Composer.VimEnabled = host._composer.VimEnabled;
        host.Screen.Composer.VimNormalMode = host._composer.VimNormalMode;
        host.Screen.Composer.WindowFocused = host._windowFocused;
        host.Screen.Status.WindowFocused = host._windowFocused;
        if (host.Screen.Mascot is { } mascotPanel)
        {
            mascotPanel.NowMs = nowMs;
            mascotPanel.WindowFocused = host._windowFocused;
            mascotPanel.Reconnecting = host.Connection.Status.IsReconnecting;
        }

        host.Screen.Timeline.Welcome.WindowFocused = host._windowFocused;

        if (host.Screen.Sidebar is { } sidebar)
        {
            TokenDetailMode tokenMode = host.SettingsFlow.Current.TokenMode;
            if (sidebar.State.TokenDetail != tokenMode)
            {
                sidebar.State = sidebar.State with { TokenDetail = tokenMode };
            }
        }

        host.Shell.ApplySidebarResizePolicy(cols);
        // Welcome owns the full viewport through ChatScreenMode.Welcome; the
        // workspace chrome is hidden until the first prompt lands.
        bool welcomeActive = host.Welcome.Active;
        bool leavingWelcome = host.Welcome.IsLeaving(welcomeActive);
        if (welcomeActive)
        {
            host.Screen.Shell.SetMode(ChatScreenMode.Welcome);
            host.Screen.Shell.SetWelcomeSidebarHidden(true);
        }
        else
        {
            host.Screen.Shell.SetMode(ChatScreenMode.Workspace);
            host.Screen.Shell.SetWelcomeSidebarHidden(false);
        }

        host.Shell.Sync(cols, rows);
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
            host.Welcome.FinishLeavingWelcome(cols, rows);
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
        if (host.Connection.BannerText is { } connectionBanner)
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

        host.FrameModel.SyncStatusContext();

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
        host.FrameModel.PublishTimelineGeometry(frameTotal, host._timelineViewportH);

        // Read-switching step 4a: chrome identity (status/model/provider/agent)
        // and the usage snapshot (tokens/cache/cost/context) come from the TEA
        // store (seeded + dual-written on local and attach paths); geometry
        // stays measured (unified under goldens). Memoized: identical inputs
        // reuse the instance so the projector's reference-equality fast path
        // skips re-projection on quiet frames. The scroll range is the settled
        // timeline geometry above.
        var storeState = host._replStore.State;
        host.Screen.Status.ProjectedState = host.FrameModel.ProjectStatusSnapshot(
            storeState,
            host._timelineViewportH,
            frameTotal);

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
        DecscusrCursorShape.Shape cursorShape = host._composer.VimEnabled && host._composer.VimNormalMode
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
        if (host.Bridge.HasOpenSubAgentTranscript || host.Overlays.HasNonInputOverlay())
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
        host.Overlays.Sync(overlayViewport, new Rect(0, 0, cols, rows));
        if (host._palette.State.Visible && host.Screen.Tree.Overlays.TopModal is not null)
        {
            host._palette.Controller.Hide();
        }

        bool welcomeOverlay = host.Overlays.HasNonInputOverlay();
        bool welcomeStageActive = host.Welcome.ResolveStageActive(welcomeActive);

        bool welcomeTransitionActive = host.Welcome.TransitionActive;
        bool settingsVisible = host.SettingsFlow.Window.Visible;
        host.ScreenSession.Images.SuppressCellSkip = welcomeTransitionActive;
        if (host.Screen.Mascot is { } transitionMascot)
        {
            transitionMascot.SuppressPaint = false;
            transitionMascot.SuppressKitty = false;
            float mascotOpacity = welcomeTransitionActive
                ? Math.Clamp((host.Welcome.TransitionEasedProgress - 0.2f) / 0.8f, 0f, 1f)
                : 1f;
            transitionMascot.KittyOpacity = settingsVisible
                ? mascotOpacity * SettingsMascotOpacity
                : mascotOpacity;
        }

        host.Screen.Timeline.SuppressWelcomeSplash = welcomeStageActive;
        host.Screen.Tree.PaintPanels(host.ScreenSession.PaintBuffer);
        if (welcomeStageActive)
        {
            host.Welcome.PaintStage(cols, rows, nowMs, welcomeOverlay);
        }

        host.Screen.Tree.Overlays.PaintOver(host.ScreenSession.PaintBuffer);

        // Copy-on-select highlight (P6.4): transient Reverse overlay — the
        // next repaint without an active selection clears it for free.
        if (host._selection.IsActive)
        {
            host._selection.Paint(host.ScreenSession.PaintBuffer);
        }

        if (host._palette.State.Visible)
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
        if (welcomeActive || host.Welcome.TransitionActive || host.SettingsFlow.Window.Visible || host.Overlays.ModelPicker.Visible)
        {
            host.ScreenSession.DamageAll();
        }
        else
        {
            ApplyFrameDamageHints(cols);
        }

        ArmGateGlow();

        await frame.FlushAsync(ct).ConfigureAwait(false);
        if (welcomeStageActive && host._windowFocused && !MotionPreference.ReducedMotion)
        {
            host._wake.Writer.TryWrite(null);
        }

        if (host.Welcome.TransitionActive)
        {
            host._wake.Writer.TryWrite(null);
        }
    }

    /// <summary>
    /// Post-render glow (renderer-moat T3): translates the timeline's gate
    /// glow ledger into the session's effect pipeline — warning accents on
    /// pending approval gates bloom toward a hot tone after the diff selects
    /// them and before SGR encoding. Zero pending gates → empty pipeline →
    /// frames byte-identical to the plain path.
    /// </summary>
    /// <remarks>
    /// Internal for the slot-aging unit tests (InternalsVisibleTo) — #889. This is the
    /// CONSUMER half of the gate glow: <c>PostFxTests</c> covers the ledger this reads
    /// (<c>VirtualizedChatTimeline.ConsumeGlowRegions</c>) and nothing covered the method
    /// that acts on it, so the drain below could be deleted with a fully green suite.
    /// It could not be reached from a test otherwise: the only other path in is
    /// <c>LoopAsync</c> → <c>RenderFrameGatedAsync</c>, which is gated by a 60 fps frame
    /// ticker, a version-equality short-circuit and an animation clock — a wall-clock
    /// test in the one domain that has already produced a flake (#648). This method
    /// touches no clock, no timer and no async, so opening it is the whole cost.
    /// </remarks>
    internal void ArmGateGlow()
    {
        int count = host._timeline.ConsumeGlowRegions(_glowScratch);
        for (int i = 0; i < count; i++)
        {
            (_glowEffects[i] ??= new GlowEffect()).Update(_glowScratch[i]);
            host.ScreenSession.Effects.Set(i, _glowEffects[i]);
        }

        for (int i = count; i < VirtualizedChatTimeline.MaxFxDamage; i++)
        {
            host.ScreenSession.Effects.Set(i, null);
        }
    }

    /// <summary>Heartbeat cadence while a spinner/mascot reaction runs or animation debt exists.</summary>
    internal void ArmSpinner(Timer spinnerTimer, AnimationClock animationClock)
    {
        bool fxDebt = host._timeline.HasActiveAnimation
            || host.Screen.Status.IsAnimating
            || host.Screen.Composer.IsAnimating
            || !host.Screen.Toasts.IsEmpty;
        bool idleMicro = host.Screen.Status.WantsIdleMicroMotion;
        bool mascot = host.Bridge.IsMascotAnimating;
        bool reconnecting = host.Connection.Status.IsReconnecting;
        bool keep = ShouldKeepHeartbeat(
            host._status.Mode,
            mascot || idleMicro,
            host._windowFocused,
            fxDebt,
            reconnecting);
        int intervalMs = !keep
            ? Timeout.Infinite
            : reconnecting
                ? 250
                : fxDebt || host.Bridge.IsStreaming || host._status.Mode is StatusBarMode.Running or StatusBarMode.Compacting
                    ? FastHeartbeatMs
                    : idleMicro && !mascot
                        ? host.Screen.Status.IdleMicroMotionDelayMs
                        : StandardHeartbeatMs;
        spinnerTimer.Change(keep ? intervalMs : Timeout.Infinite, Timeout.Infinite);

        // ENG5: the background animation clock lives exactly as long as the
        // frame heartbeat — no timer thread in quiet Idle. Start is idempotent.
        if (keep)
        {
            animationClock.Start();
        }
        else
        {
            animationClock.Stop();
        }
    }

    /// <summary>
    /// Heartbeat condition (#170): the Running/Compacting spinner plus any
    /// mascot reaction/latch still playing out in Idle — the error/success face
    /// revives by itself once the latch expires instead of freezing mid-sequence
    /// forever. #2218 adds the focus gate: an unfocused window never keeps a
    /// heartbeat, regardless of mode, so animation pauses in the background.
    /// Animation debt (entrance, smooth scroll, approval pulse, status/composer
    /// transitions) also keeps frames flowing until it settles.
    /// Internal for the heartbeat unit tests (InternalsVisibleTo).
    /// </summary>
    internal static bool ShouldKeepHeartbeat(
        StatusBarMode mode,
        bool mascotAnimating,
        bool windowFocused = true,
        bool animationDebt = false,
        bool reconnecting = false) =>
        windowFocused && (mode is StatusBarMode.Running or StatusBarMode.Compacting || mascotAnimating || animationDebt || reconnecting);

    private Rect OverlayViewport(int cols, int rows)
    {
        Rect timeline = host.Screen.Timeline.Rect;
        return timeline.Width > 0 && timeline.Height > 0
            ? timeline
            : new Rect(0, 0, cols, Math.Max(1, rows - 1));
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

        if (host._palette.State.Visible && rows > 0)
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
        if (host._palette.State.Visible && rows > 0)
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

        if (host._palette.State.IsCompact)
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
