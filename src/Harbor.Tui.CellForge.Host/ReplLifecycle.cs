using System.Text;
using Harbor.Abstractions.Env;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Filesystem;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.DesignSystem;
using Harbor.Tui.CellForge.Capabilities;
using Harbor.Tui.CellForge.Input;
using Harbor.Ui.Framework.Projection;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Tui.CellForge.Widgets;
using Microsoft.Extensions.Logging;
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

using Harbor.Ui.App.State;
namespace Harbor.Tui.CellForge.Host;

/// <summary>
///     Terminal lifecycle + frame loop behind the CellForge REPL (G2 split
///     of <see cref="CellForgeReplRunner"/>, issue #174): screen enter/leave,
///     the event-driven loop and terminal title projection. Frame rendering
///     (gated frame, status snapshot, solve/paint/flush, damage hints,
///     gate-glow slots and heartbeat cadence) lives on
///     <see cref="ReplFrameRenderer"/> (#95 slice, issue #1506), with the
///     pure frame model on <see cref="ReplFrameModel"/>, welcome stage state
///     on <see cref="ReplWelcomePresenter"/>, startup theme sources on
///     <see cref="ReplThemeController"/> and sidebar spring policy on
///     <see cref="ReplShellCoordinator"/>.
///     Inline-image capability wiring (issue #387) lives here too: the probe
///     verdict is handed to the session's image layer and to the timeline at
///     startup.
///     Stateless service — all mutable state stays on the runner and
///     is reached through its internal accessors, so the split moves code
///     without moving behavior.
/// </summary>
internal sealed class ReplLifecycle(CellForgeReplRunner host)
{
    private string? _lastConnectionBanner;
    private bool _attachConnectedOnce;

    private static bool IsThinAttach(CellForgeReplRunner runner) =>
        runner.Ports.IsAttach;

    /// <summary>
    ///     Runs the REPL until quit. Returns the exit code
    ///     (slash <c>/exit</c> wins over the loop's own, mirroring legacy).
    /// </summary>
    internal async Task<int> RunAsync(CancellationToken ct = default)
    {
        ReplLifecycleLog.ReplStarting(host.Log);
        try
        {
            host.ModeController.Enter();
        }
        catch (PlatformNotSupportedException ex)
        {
            ReplLifecycleLog.UnavailableOnTerminal(host.Log, ex);
            return 1;
        }
        catch (InvalidOperationException ex)
        {
            ReplLifecycleLog.RequiresTty(host.Log, ex);
            return 1;
        }
        await host.Backend.WriteAsync(Encoding.UTF8.GetBytes(CellForgeReplRunner.SeqEnterAltScreen), ct).ConfigureAwait(false);

        // OSC 11 auto-theme probe (sprint UI-V2 P3.3): ask the terminal for its
        // background; the answer surfaces as a Capability event and flips the
        // palette before the first frame. A custom JSON theme (ReplThemeController)
        // applied later always wins over the auto pick.
        await host.Backend.WriteAsync(Encoding.UTF8.GetBytes(DsProbe.Query), ct).ConfigureAwait(false);

        // OSC 99 notification capability probe (osc-sprint §777): terminals
        // without the protocol ignore the query silently — answers flip the
        // notify transport to kitty's native family; the urxvt 777 family is
        // the env-detected fallback at fire time.
        await host.Backend.WriteAsync(Encoding.UTF8.GetBytes(TerminalQueries.Osc99NotifyProbe), ct).ConfigureAwait(false);

        host.SettingsFlow.ApplyStartupSettings();
        host.ScreenSession.SetDeltaClock(() => Environment.TickCount64);
        await host.Welcome.PrepareStartupAsync().ConfigureAwait(false);
        host._replStore.Dispatch(new HarborAppMsg.ConfigureRuntime(host.SessionModel.Model, host.SessionModel.ProviderId, host.SessionModel.Agent));
        await host.LoadInitialHistoryAsync(ct).ConfigureAwait(false);
        host.Theme.ArmWatcher();

        // Inline-image capability (issue #387): the probe ran once at startup,
        // so hand its verdict to the session's image layer and to the timeline
        // and image blocks can place their bytes. Both stay inert when the
        // probe said None — pipes, CI, tmux/screen keep the text card, byte
        // for byte.
        host.ScreenSession.Images.Kind = host._inlineImage;
        host.Screen.Timeline.Timeline.InlineImages = host.ScreenSession.Images;

        // Issue #2219: OSC 7 tells the terminal where this session lives
        // ("open in editor" / new-tab-here). Inert when the probe said no.
        host.ScreenSession.WorkingDirectory.Set(host.Ports.Files.CurrentDirectory);
        ReplLifecycleLog.InlineImageProtocol(
            host.Log,
            host._inlineImage,
            host._inlineImage == InlineImageKind.None ? "text cards only" : "inline graphics");

        bool thinAttach = IsThinAttach(host);
        if (!thinAttach)
        {
            // Setup guide (issue #383): local setup detection + first-run gating.
            // The provider probe it starts runs off-thread; a detection failure
            // leaves the checklist empty and never blocks the first frame.
            await host.Setup.InitializeAsync(ct).ConfigureAwait(false);

            // PX2 slice 2 (issue #1248): first-run enters CellForge with the setup
            // overlay up — the legacy wizard survives only behind
            // HARBOR_LEGACY_SETUP=1 (gated in ReplRunner). An unloadable config
            // counts as "never completed", mirroring HasCompletedSetupAsync. The
            // checklist above may have opened too; the input loop offers keys to
            // the onboarding flow first, so the dialog owns the keyboard while it
            // is up. Never throws: setup is a convenience surface, not startup.
            try
            {
                // IsSuccess ternary, not a bare `.Value` — the guarded shape
                // RunInteractiveAsync uses above. The default arm doubles as the
                // unloadable-config rule: HarborConfig.Default is !Onboarded, so a
                // config that cannot be read counts as "never completed",
                // mirroring HasCompletedSetupAsync.
                var firstRunConfig = await host.Config.LoadAsync(ct).ConfigureAwait(false);
                bool onboarded = false;
                if (firstRunConfig.IsSuccess)
                {
                    onboarded = firstRunConfig.Value.Onboarded;
                }

                if (!onboarded && !host.Onboarding.Active)
                {
                    await host.Onboarding.OpenAsync(ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // REPL is shutting down — nothing to set up.
            }
            catch (Exception ex)
            {
                ReplLifecycleLog.SetupOverlayFailed(host.Log, ex);
            }
        }

        // Issue #1490: gentle star reminder on top of the existing toast seat.
        // IsEnabled() keeps plain/CI/headless/demo processes silent, and the
        // file-backed store remembers both the launch count and "never".
        // A failure here is a missed reminder, never a broken startup.
        if (Harbor.Tui.CellForge.StarNag.StarNagCard.IsEnabled())
        {
            if (host.Ports.StarNagCardFactory?.Invoke() is { } starNag)
            {
                _ = starNag.TryShow(host.Screen.Toasts);
            }
        }

        // #170: the heartbeat must outlive Idle while a mascot reaction/latch
        // still owes motion — the bridge polls both directors every frame.
        host.Bridge.TrackMascot(host.Screen.Mascot, host.Screen.Status);

        var inputTask = host.InputSource.RunAsync(ct);
        host.Commands.BindLeaderKeys();

        // Renderer-moat T3: approval-gate warn pulses bloom through the
        // post-render effect pipeline (diff → transform → SGR encode).
        host._timeline.EnablePostFx = true;

        using var busPump = host.EventBus
            .Subscribe((evt, _) =>
            {
                host._events.Writer.TryWrite(evt);
                host._wake.Writer.TryWrite(null);
                return ValueTask.CompletedTask;
            });

        // #2218: CSI ?1004h is armed after the capability probes and the bus
        // subscription above. It is a DEC private mode, so terminals without
        // the protocol ignore it and never report focus. The session then keeps
        // animating as before. CSI I / CSI O arrive as typed Focus input events
        // and park the heartbeat while the window is unfocused.
        await host.Backend.WriteAsync(Encoding.UTF8.GetBytes(TerminalQueries.FocusTrackingEnable), ct).ConfigureAwait(false);

        // One spinner heartbeat while the status bar animates; re-armed per frame.
        using var spinnerTimer = new Timer(
            _ => host._wake.Writer.TryWrite(null),
            null, Timeout.Infinite, Timeout.Infinite);

        // ENG5 (issue #276): background ~10 Hz animation clock for the status
        // spinner/reactions — wall-clock ticks instead of frame-driven ones.
        // Runs exactly while the heartbeat does (see ArmSpinner); the panel
        // falls back to per-paint ticks when it is stopped.
        using var animationClock = new AnimationClock();
        host.Screen.Status.AnimationClock = animationClock;
        bool updateWired = false;

        try
        {
            if (!host.Update.IsInert)
            {
                host.Update.Changed += host.OnUpdateChanged;
                updateWired = true;
                host.Update.StartAutomaticCheck();
            }

            await LoopAsync(inputTask, spinnerTimer, animationClock, ct).ConfigureAwait(false);
        }
        finally
        {
            if (updateWired)
            {
                host.Update.Changed -= host.OnUpdateChanged;
            }

            host.Screen.Status.AnimationClock = null;
            host.DisposePipeline();
            host.Theme.Dispose();
            host._settingsFlow?.Dispose();
            // #674: stop pushing core diagnostics into a store the REPL is
            // leaving. The aggregator outlives the REPL (it is a process
            // singleton), so the handler has to come off explicitly.
            host._diagnosticsSync?.Dispose();
            try
            {
                // #2218: drop focus reporting before leaving the alternate
                // screen so a stale ?1004h never survives into the caller's
                // shell. The leave sequence itself stays byte-identical.
                await host.Backend.WriteAsync(Encoding.UTF8.GetBytes(TerminalQueries.FocusTrackingDisable + CellForgeReplRunner.SeqLeaveAltScreen), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Terminal may already be gone (kill, closed pipe). The mode
                // restore below must still run — a skipped Restore() leaves
                // Windows consoles stuck in raw/VT mode after exit.
                ReplLifecycleLog.LeaveAltScreenWriteFailed(host.Log, ex);
            }

            host.ModeController.Restore();
            host.InputSource.Dispose();
        }

        ReplLifecycleLog.ReplEnded(host.Log, host._quitRequested, host._slashExitCode);
        return host._slashExitCode ?? 0;
    }

    /// <summary>
    /// Replaces the bridge's generic <c>history compacted</c> notice with the
    /// one-line token pill and updates the live context occupancy.
    /// </summary>
    internal void ApplyCompactionCompleted(CompactionCompletedEvent completedEvent)
    {
        int before = host._status.TryGetContextTokens(out int usedContext)
            ? usedContext
            : Math.Max(completedEvent.TokensSaved, 0);
        int after = Math.Max(0, before - completedEvent.TokensSaved);
        var pill = new CompactionPillBlock(before, after);
        if (host._timeline.Count > 0
            && host._timeline.BlockAt(host._timeline.Count - 1) is SystemBlock last
            && string.Equals(last.RawText(), "history compacted", StringComparison.Ordinal))
        {
            host._timeline.ReplaceLast(pill);
        }
        else
        {
            host._timeline.Append(pill);
            host._timeline.MarkLastDirty();
        }

        if (host._status.ContextWindow > 0)
        {
            host._status.SetContext(after, host._status.ContextWindow);
        }
    }

    // ── Frame loop ─────────────────────────────────────────────────────────

    internal async Task LoopAsync(Task inputTask, Timer spinnerTimer, AnimationClock animationClock, CancellationToken ct)
    {
        var inputReader = host.InputSource.Events;

        await host.Renderer.RenderFrameAsync(ct).ConfigureAwait(false);
        host.Ports.StartupProbe.MarkFirstFrame();
        host.Ports.StartupProbe.Checkpoint("first-frame");
        host.Ports.StartupProbe.ReportOnce(host.Log);
        host.FrameModel.SnapshotFrameModel();
        host._frameTicker.MarkRendered(Environment.TickCount64);
        host.Renderer.ArmSpinner(spinnerTimer, animationClock);

        // EOF (pipe closed / Ctrl+D) stops INPUT waiting but must not cut off
        // an in-flight turn: the loop exits only when the queue is quiet.
        bool inputClosed = false;
        while (!host._quitRequested && !ct.IsCancellationRequested)
        {
            // ENG7 (issue #278): per-iteration paint-state mutation ledger —
            // any true bumps host._frameDirtySeq before the gated frame, so a
            // wake with an unchanged model short-circuits with zero writes.
            bool inputChanged = false;
            bool eventsChanged = false;
            bool imagesChanged = false;
            bool themeChanged = false;
            bool notified = false;
            bool usageChanged = false;
            bool retryChanged = false;
            bool connectionChanged = false;

            Task<bool> inputWait = inputClosed
                ? Task.FromResult(false)
                : inputReader.WaitToReadAsync(ct).AsTask();
            Task<bool> wakeWait = host._wake.Reader.WaitToReadAsync(CancellationToken.None).AsTask();
            var completed = await Task.WhenAny(inputWait, wakeWait).ConfigureAwait(false);

            if (!inputClosed && completed == inputWait && inputWait.Result)
            {
                while (inputReader.TryRead(out var evt))
                {
                    await host.Input.HandleInputAsync(evt, ct).ConfigureAwait(false);
                    inputChanged = true;
                }
            }
            else if (completed == wakeWait && wakeWait.Result)
            {
                DrainWake();
            }

            if (!inputClosed && inputTask.IsCompleted)
            {
                inputClosed = true;
            }

            // Agent events replay onto the render thread in arrival order.
            // Dual-write (epic C step 1): bridge paints today, the TEA store
            // accumulates for projection tomorrow. Behavior unchanged.
            while (host._events.Reader.TryRead(out var agentEvt))
            {
                await host.Bridge.AcceptAsync(agentEvt, ct).ConfigureAwait(false);
                bool childEvent = host.Bridge.LastAcceptedEventWasChild;
                host._selection.Clear();
                if (!childEvent)
                {
                    host.Pipeline.ObserveEvent(agentEvt);
                    if (agentEvt is CompactionCompletedEvent completedEvent)
                    {
                        ApplyCompactionCompleted(completedEvent);
                    }

                    // #3109: the core's cumulative spend is the only price source.
                    // A threshold set by /cost-alert turns the next snapshot into
                    // one visible warning line, never a new cost computation here.
                    if (agentEvt is SessionStatsEvent stats)
                    {
                        host._catalog.CostAlerts.Notify(stats, host.Bridge.AppendSystemLine);
                    }

                    // Issue #2219: zero-width terminal reports. OSC 7501 says
                    // whether the agent is working or done; OSC 9;4 gives an
                    // indeterminate busy bar for the duration of a tool call.
                    // Both emitters are probe-gated, so no bytes reach an
                    // unsupported terminal.
                    if (agentEvt is AgentStartEvent)
                    {
                        host.ScreenSession.ProgramStatus.Set(ProgramStatusState.Working, "harbor");
                        SetAgentTitle(host.ScreenSession, agentEvt);
                    }

                    if (agentEvt is ToolExecutionStartEvent)
                    {
                        host.ScreenSession.Progress.Set(ProgressState.Indeterminate);
                    }

                    if (agentEvt is ToolExecutionEndEvent)
                    {
                        host.ScreenSession.Progress.Clear();
                        // #1120: yield a frame now, while the just-completed card
                        // is still inside the follow-tail viewport. This drain
                        // applies every queued event before a single paint; under a
                        // rapid follow-up flood that coalesces turn-1's success card
                        // (the only one before the flood) into a frame where it has
                        // already scrolled off the virtualized feed, so its success
                        // bytes never reach the wire even though the tool ran (the
                        // probe on disk proves it). One completion per frame keeps
                        // every result visible when it is painted. Remaining events
                        // stay queued for the next iteration. Their wake tokens may
                        // already have been consumed by DrainWake() this iteration,
                        // so re-arm the level-triggered wake before yielding.
                        eventsChanged = true;
                        host._wake.Writer.TryWrite(null);
                        break;
                    }

                    if (agentEvt is AgentEndEvent)
                    {
                        host.ScreenSession.ProgramStatus.Set(ProgramStatusState.Done, "harbor");
                        host.ScreenSession.Progress.Clear();
                        SetAgentTitle(host.ScreenSession, agentEvt);
                        await host.Titles.MaybeAutoTitleAsync(ct).ConfigureAwait(false);
                    }
                }
                else if (agentEvt is ToolExecutionEndEvent)
                {
                    eventsChanged = true;
                    host._wake.Writer.TryWrite(null);
                    break;
                }

                eventsChanged = true;
            }

            await host.DrainFrameActionsAsync(ct).ConfigureAwait(false);

            host.SyncAboutPalette();

            // Inline images (issue #387): the hand-off queue is DRAINED, not
            // written. It started life as an out-of-band emit path (a separate
            // backend write racing the cell diff); the drawing now belongs to
            // ImageBlock, which hands its cached payload to
            // ScreenSession.Images during paint so the escape bytes ride the
            // frame's own single write. What is left of the queue is a
            // "something new landed" signal — one boolean, drained so it stays
            // bounded for the rest of the session.
            bool imageLanded = false;
            while (host.Bridge.TryTakePendingImage(out _))
            {
                imageLanded = true;
            }

            if (imageLanded)
            {
                imagesChanged = true;
            }

            if (IsThinAttach(host) && !_attachConnectedOnce)
            {
                // First paint is the connecting banner itself; the initial
                // Reconnecting -> Connected transition is not a lost/restored
                // session, so keep it out of the transcript.
                _ = host.Connection.TakeDisconnectNotice();
                _ = host.Connection.TakeReconnectNotice();
                if (!host.Connection.Status.IsReconnecting)
                {
                    _attachConnectedOnce = true;
                }
            }
            else
            {
                if (host.Connection.TakeDisconnectNotice())
                {
                    bool interrupted = IsRunActive(host);
                    if (interrupted)
                    {
                        await EndInterruptedRunAsync(host, "⚠ connection lost — active run interrupted; reconnecting…", ct)
                            .ConfigureAwait(false);
                    }
                    else
                    {
                        host.Bridge.AppendSystemLine("⚠ connection lost — reconnecting…");
                    }

                    host._replStore.DamageAll();
                    connectionChanged = true;
                }

                if (host.Connection.TakeReconnectNotice())
                {
                    if (IsRunActive(host))
                    {
                        await EndInterruptedRunAsync(host, "✓ connection restored — interrupted run closed", ct)
                            .ConfigureAwait(false);
                    }
                    else
                    {
                        host.Bridge.AppendSystemLine("✓ connection restored");
                    }

                    host._replStore.DamageAll();
                    connectionChanged = true;
                }
            }

            string? connectionBanner = host.Connection.BannerText;
            if (!string.Equals(_lastConnectionBanner, connectionBanner, StringComparison.Ordinal))
            {
                _lastConnectionBanner = connectionBanner;
                connectionChanged = true;
            }

            host.Bridge.Tick(Environment.TickCount64);
            string? retryBefore = host._status.Retry;
            host.Pipeline.UpdateRetryCountdown();
            if (host.Theme.TakeReloadLine() is { } themeLine)
            {
                host.Bridge.AppendSystemLine(themeLine);
                host._replStore.DamageAll(); // live theme swap re-projects every style
                themeChanged = true;
            }

            // Long-turn notification (osc-sprint §777): staged by the timer
            // thread, written here where backend ownership lives.
            if (host.Pipeline.TakeNotifySequence() is { } notifySeq)
            {
                await host.Backend.WriteAsync(Encoding.UTF8.GetBytes(notifySeq), ct).ConfigureAwait(false);
                host.Bridge.AppendSystemLine("⏱ ход идёт дольше 30 с — уведомление отправлено");
                host._replStore.DamageAll();
                notified = true;
            }

            if (host.Pipeline.RefreshUsageIfDirty())
            {
                host._replStore.DamageAll(); // status + sidebar both re-render
                usageChanged = true;
            }

            // Setup checklist (issue #383): a task completing off-thread staged
            // its box rect — applied here, on the frame thread that owns the
            // diff engine's hint list.
            if (host._setupChecklistDamagePending)
            {
                host._setupChecklistDamagePending = false;
                Rect setupDamage = host._setupChecklistDamage;
                host._setupChecklistDamage = default;
                if (setupDamage.Width > 0 && setupDamage.Height > 0)
                {
                    host.ScreenSession.Damage(setupDamage);
                }
            }

            if (!string.Equals(retryBefore, host._status.Retry, StringComparison.Ordinal))
            {
                retryChanged = true;
            }

            if (inputChanged || eventsChanged || imagesChanged || themeChanged || notified || usageChanged || retryChanged || connectionChanged)
            {
                host._frameDirtySeq++;
            }

            await host.Renderer.RenderFrameGatedAsync(animationClock, ct).ConfigureAwait(false);
            host.Ports.StartupProbe.NotifyFrameRendered();
            host.Renderer.ArmSpinner(spinnerTimer, animationClock);

            // A detached prompt can finish (event pump wrote the last events
            // while this iteration awaited its paced frame) between the drain
            // above and this check; keep looping until the queue is empty.
            if (inputClosed && !host.Pipeline.IsBusy && !host._events.Reader.TryPeek(out _))
            {
                ReplLifecycleLog.StdinEofExiting(host.Log);
                break;
            }
        }
    }

    /// <summary>Drains pending wakeup signals — one repaint coalesces them all.</summary>
    private void DrainWake()
    {
        int drained = 0;
        while (host._wake.Reader.TryRead(out _))
        {
            drained++;
        }

        _ = drained; // count intentionally unused; coalescing is the point
    }


    private static bool IsRunActive(CellForgeReplRunner host) =>
        host._replStore.State.Chat.IsAgentRunning
        || host._replStore.State.Chat.Status == "running"
        || host.Bridge.IsStreaming
        || host.Pipeline.IsBusy
        || host._status.Mode is StatusBarMode.Running or StatusBarMode.Compacting;

    private static async ValueTask EndInterruptedRunAsync(CellForgeReplRunner host, string notice, CancellationToken ct)
    {
        host.Bridge.AppendSystemLine(notice);
        var ended = new AgentEndEvent([], Cancelled: true);
        _ = host._replStore.Dispatch(new HarborAppMsg.Agent(ended));
        await host.Bridge.AcceptAsync(ended, ct).ConfigureAwait(false);
    }

    /// <summary>
    ///     Projects a session switch/create onto the window title through the
    ///     existing <see cref="ScreenSession.SetTerminalTitle" /> seam.
    /// </summary>
    internal static void SetSessionTitle(ScreenSession session, Session model, TerminalActivityState state = TerminalActivityState.Idle)
    {
        string subject = string.IsNullOrWhiteSpace(model.Title) ? "Harbor" : model.Title;
        session.SetTerminalTitle(subject, AgentTitleGlyph.For(model.Agent), state);
    }

    /// <summary>
    ///     #3102: projects a run boundary onto the window title. The frame
    ///     loop calls this for AgentStart and AgentEnd; the title bytes ride
    ///     the next frame through <see cref="ScreenSession.SetTerminalTitle" />.
    ///     Internal for the title behavior test (InternalsVisibleTo).
    /// </summary>
    internal static void SetAgentTitle(ScreenSession session, AgentEvent evt)
    {
        if (evt is AgentStartEvent)
        {
            session.SetTerminalTitle("Harbor", null, TerminalActivityState.Busy);
        }
        else if (evt is AgentEndEvent)
        {
            session.SetTerminalTitle("Harbor", null, TerminalActivityState.Done);
        }
    }
}

/// <summary>
///     SG9: BCL <c>[LoggerMessage]</c> delegates for <see cref="ReplLifecycle" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class ReplLifecycleLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "CellForge REPL starting — composer-driven frames over DiffEngine")]
    public static partial void ReplStarting(ILogger logger);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "CellForge unavailable on this terminal/platform")]
    public static partial void UnavailableOnTerminal(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "CellForge requires a real tty")]
    public static partial void RequiresTty(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "Inline image protocol: {Kind} (image blocks render {Mode})")]
    public static partial void InlineImageProtocol(ILogger logger, InlineImageKind kind, string mode);

    [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "First-run setup overlay failed to open — continuing without it")]
    public static partial void SetupOverlayFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "Leave-alt-screen write failed — restoring console mode anyway")]
    public static partial void LeaveAltScreenWriteFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 7, Level = LogLevel.Information, Message = "CellForge REPL ended (quit={Quit}, slashExit={SlashExit})")]
    public static partial void ReplEnded(ILogger logger, bool quit, int? slashExit);

    [LoggerMessage(EventId = 8, Level = LogLevel.Information, Message = "stdin EOF and agent idle — CellForge REPL exiting")]
    public static partial void StdinEofExiting(ILogger logger);
}
