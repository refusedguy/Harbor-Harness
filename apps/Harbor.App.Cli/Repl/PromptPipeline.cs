using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Extensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Providers;
using Harbor.App.Cli.Commands;
using Harbor.App.Cli.Repl.Commands;
using Harbor.Application.Observability;
using Harbor.Tui.CellForge.Capabilities;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering.Widgets;
using Microsoft.Extensions.Logging;

using Harbor.Ui.App.State;
using Harbor.Ui.App.Commands;
using Harbor.Ui.App.Composer;
namespace Harbor.App.Cli.Repl;

/// <summary>
///     Submit pipeline behind the CellForge REPL (SRP extraction from the runner):
///     composer submit → slash catalog → legacy dispatcher fallback → model turn,
///     plus claude-style queued prompts, the 30 s long-turn notify timer, the
///     retry-countdown mirror, and the token/cost footer feed. Owns all of that
///     state; the frame loop only calls the small public surface below.
///     The waiting prompts themselves live in the composer (O7 #1176), so
///     undo/cancel can hand the text back to the buffer; this pipeline only
///     routes enqueue/drain/clear and mirrors the depth into the bridge dock-counter.
///     Abort/switch queue clearing (decided: queue never survives either) goes
///     through <see cref="ClearQueue"/>.
/// </summary>
internal sealed class PromptPipeline(
    ITuiCommandSurface host,
    ReplCommandCatalog catalog,
    ILogger logger,
    SlashCommandDispatcher dispatcher,
    SetupChecklistController? setupChecklist = null,
    TurnChangeOracle? turnChanges = null) : IDisposable
{
    /// <summary>Stream-retry budget mirrored from AgentLoop's C7 policy —
    /// kept in sync for the countdown's «n/3» display only.</summary>
    private const int MaxStreamRetries = 3;

    private volatile bool _promptInFlight;

    /// <summary>
    ///     The reader over the harness-side change oracle (#1745). It yields
    ///     one line per turn that changed the workspace, and nothing at all
    ///     when the host registered no oracle.
    /// </summary>
    private readonly TurnChangeSummary _changeSummary = new(turnChanges);

    private int _retryAttempt;
    private int _retryMax = MaxStreamRetries;
    private bool _retryFromTool;
    private long _retryErrorMs = -1;
    private int _retryTotalSec;

    private volatile string? _pendingNotifySequence;
    private Timer? _notifyTimer;

    private CostSnapshot _lastUsage;
    private bool _hasUsageProjection;
    private int _lastMessageCount = -1;

    /// <summary>True while a turn runs or a queued prompt waits on the latch.</summary>
    public bool IsBusy => _promptInFlight || host.Agent.IsRunning();

    /// <summary>Transport hint from the OSC 99 capability probe (frame thread).</summary>
    public DesktopNotifyKind NotifyHint { get; set; }

    /// <summary>Destructive read of the staged notify sequence (frame thread).</summary>
    public string? TakeNotifySequence()
    {
        string? seq = _pendingNotifySequence;
        _pendingNotifySequence = null;
        return seq;
    }

    /// <summary>
    /// Injects one prompt taken from the queue dock directly into the active
    /// turn (steering) instead of waiting for the next idle drain.
    /// </summary>
    public void InjectQueuedPrompt(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (host.Agent.IsRunning() || _promptInFlight)
        {
            var message = new UserMessage(
                Guid.NewGuid().ToString("N"),
                host.SessionModel.Id,
                DateTimeOffset.UtcNow,
                text,
                host.SessionModel.Agent,
                host.SessionModel.Model);
            host.Agent.Steer(message);
            host.Timeline.Append(new UserBlock(text));
            host.Status.Mode = StatusBarMode.Running;
            host.Bridge.AppendSystemLine("⤴ queued prompt injected");
            host.WakeUp();
            return;
        }

        StartPromptRun(text, CancellationToken.None);
    }

    /// <summary>Drop queued prompts — abort and session switch both clear.</summary>
    public void ClearQueue()
    {
        host.Composer.ClearQueued();
        host.Bridge.SetQueuedCount(0);

        // #386: staged images belong to the session they were attached in, so
        // a switch must not carry them into an unrelated conversation.
        host.Attachments?.Clear();
    }

    /// <summary>Abort path (O7 #1176, opencode's cancel→composer): drops the
    /// queue but hands the newest payload back to the composer instead of
    /// losing it — never sent after a kill, just restored as editable text.</summary>
    public void AbortAndRestoreQueuedToComposer()
    {
        if (host.Composer.ClearQueuedReturningLast(out string? last) && last is not null)
        {
            host.Composer.RestoreToComposer(last);
            host.Bridge.AppendSystemLine("↩ queued prompt returned to composer");
        }

        host.Bridge.SetQueuedCount(0);

        // Same #386 session rule as ClearQueue: staged images do not survive.
        host.Attachments?.Clear();
        host.WakeUp();
    }

    public async Task SubmitAsync(CancellationToken ct)
    {
        // Pure classification (S7): empty drop, local shell escape, busy queue,
        // slash routing or model prompt. The host effects stay below.
        PromptSubmitDecision decision = PromptSubmitPolicy.Classify(
            host.Composer.TakeText(),
            host.Agent.IsRunning() || _promptInFlight);

        if (decision.Kind == PromptSubmitKind.Empty)
        {
            return;
        }

        // Local shell escape (!cmd): runs in the session directory and paints
        // its output; it is never sent to the model and never consumes a turn.
        if (decision.Kind == PromptSubmitKind.LocalShell)
        {
            await RunLocalShellAsync(decision.Payload, ct).ConfigureAwait(false);
            return;
        }

        // Queued prompts (claude-style): typing while busy appends to the
        // queue instead of refusing — drained in order when the loop idles.
        // Slash commands still resolve immediately (UI ops, no model turn).
        if (decision.Kind == PromptSubmitKind.QueueWhileBusy)
        {
            host.Composer.EnqueueQueued(decision.Text);
            host.Bridge.SetQueuedCount(host.Composer.QueuedCount);
            host.Bridge.AppendSystemLine($"⏳ queued ({host.Composer.QueuedCount}) — will send when idle");
            host.WakeUp();
            return;
        }

        if (decision.Kind == PromptSubmitKind.BusySlash)
        {
            host.Bridge.AppendSystemLine("⚠ Agent is busy — wait for completion or press Esc / Ctrl+C to abort.");
            host.WakeUp();
            return;
        }

        if (decision.Kind == PromptSubmitKind.SlashCommand)
        {
            await SubmitSlashAsync(decision.Payload, ct).ConfigureAwait(false);
            return;
        }

        // Fresh abort token per prompt (no-op guard while a run is active).
        StartPromptRun(decision.Text, ct);
    }

    private async Task RunLocalShellAsync(string command, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return;
        }

        string directory = string.IsNullOrWhiteSpace(host.SessionModel.Directory)
            ? Environment.CurrentDirectory
            : host.SessionModel.Directory;
        string program;
        string[] arguments;
        if (OperatingSystem.IsWindows())
        {
            program = "cmd";
            arguments = ["/c", $"cd /d \"{directory.Replace("\"", "\"\"", StringComparison.Ordinal)}\" && {command}"];
        }
        else
        {
            program = "sh";
            arguments = ["-c", $"cd -- {QuotePosix(directory)} && {command}"];
        }

        string header = "! " + command;
        Result<string> result = await GhProcessRunner.RunAsync(
            program,
            arguments,
            TimeSpan.FromSeconds(60),
            ct,
            allowEmptyStdout: true).ConfigureAwait(false);
        if (result is { IsSuccess: true, Value: var stdout })
        {
            string output = stdout.TrimEnd();
            host.Timeline.Append(new SystemBlock(
                output.Length == 0 ? header : header + "\n" + output,
                isError: false));
        }
        else
        {
            host.Timeline.Append(new SystemBlock(
                header + "\n! " + result.Error,
                isError: true));
        }

        host.WakeUp();
    }

    private static string QuotePosix(string value) =>
        "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    /// <summary>
    ///     Resolve and execute one complete slash line through the same catalog
    ///     first / legacy fallback path as composer submit. Shared with the
    ///     slash palette when the typed query carries arguments.
    /// </summary>
    internal async Task SubmitSlashAsync(string text, CancellationToken ct)
    {
        string[] parts = text[1..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string cmd = parts.Length > 0 ? parts[0].ToLowerInvariant() : string.Empty;

        if (SlashCommandCatalog.Find(cmd) is { } descriptor
            && !descriptor.Allows(CommandSurface.Slash))
        {
            host.Bridge.AppendSystemLine(
                $"/{cmd} is a Ctrl+P palette command — press Ctrl+P to open {descriptor.DisplayTitle}.");
            host.WakeUp();
            return;
        }

        // Same catalog as palette commits — one resolution point.
        // The full slash line travels in RawInput (info commands need args).
        if (catalog.TryResolve(cmd, out var slashCmd) && slashCmd is not null)
        {
            await slashCmd.ExecuteAsync(new TuiCommandContext(host, cmd, text), ct).ConfigureAwait(false);
            return;
        }

        // Uncatalogued slash text falls through to the shared slash dispatcher.
        var outcome = await dispatcher.DispatchAsync(
            text,
            line => { host.Bridge.AppendSystemLine(line); host.WakeUp(); },
            prompt =>
            {
                host.Bridge.AppendSystemLine($"{prompt} — интерактивный ввод недоступен в consoleex, используйте legacy TUI (/exit)");
                host.WakeUp();
                return Task.FromResult(string.Empty);
            },
            host.Agent, host.AgentRegistry, host.ConfigStore, host.AuthStore,
            host.ProviderRegistry, host.SessionModel).ConfigureAwait(false);

        if (outcome.ShouldQuit)
        {
            host.RequestQuit(outcome.ExitCode);
        }
    }

    /// <summary>Begin a model turn for already-extracted text (submit + queue drain share it).</summary>
    /// <param name="text">User-turn text (composer buffer or a caller-built preamble).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <param name="extra">
    ///     Caller-built attachments (issue #402: the markup overlay's "send to
    ///     agent" bypasses the composer — the preamble IS the text). Combined
    ///     with the drained stash so a staged <c>/attach</c> image is never
    ///     stranded behind an image turn.
    /// </param>
    private void StartPromptRun(string text, CancellationToken ct, IReadOnlyList<ImageAttachment>? extra = null)
    {
        // #386: staged images ride THIS turn and only this one — draining here
        // (not at compose time) keeps a queued prompt from stealing them.
        IReadOnlyList<ImageAttachment>? staged = host.Attachments?.Drain();
        IReadOnlyList<ImageAttachment>? images = CombineAttachments(extra, staged);

        host.Agent.ResetAbortSource();
        ResetRetryCountdown();
        host.Timeline.Append(new UserBlock(text));
        host.Status.Mode = StatusBarMode.Running;

        // Setup guide (issue #383): the first prompt that actually reaches the
        // agent completes the checklist's last session-scoped task.
        setupChecklist?.MarkPromptSent();
        host.WakeUp();

        _promptInFlight = true;
        ArmLongTurnNotify();

        // Detached ON PURPOSE: the REPL frame loop must not wait for a model
        // turn, so the prompt task cannot be awaited here. Observed ON PURPOSE
        // (#1852): the house fire-and-forget helper reads the task's
        // exception, so a fault is REPORTED at this call site instead of
        // being parked on a discarded Task until finalization — which, for a
        // REPL that lives for hours, is never.
        //
        // `RunPromptAsync` has a catch-all of its own; that is the INNER
        // barrier. This is the OUTER one, and it is the one that survives the
        // refactor that removes the inner one.
        Harbor.Abstractions.Tools.TaskFireAndForget.Forget(
            RunPromptAsync(text, images, ct),
            ex => PromptPipelineLog.PromptTaskFaulted(logger, ex),
            ct);
    }

    /// <summary>
    ///     Submit an explicit image turn built by the caller (issue #402: the
    ///     markup overlay's "send to agent" bypasses the composer — the
    ///     preamble IS the text). Same busy discipline as
    ///     <see cref="SubmitAsync" />: a running turn refuses with a timeline
    ///     note instead of queueing a billing surprise behind the user's back.
    /// </summary>
    public Task SubmitImageTurnAsync(string text, IReadOnlyList<ImageAttachment> images, CancellationToken ct)
    {
        Ensure.NotNull(images);
        if (string.IsNullOrWhiteSpace(text) || images.Count == 0)
        {
            return Task.CompletedTask;
        }

        if (host.Agent.IsRunning() || _promptInFlight)
        {
            host.Bridge.AppendSystemLine("⚠ Agent is busy — wait for completion or press Esc / Ctrl+C to abort.");
            host.WakeUp();
            return Task.CompletedTask;
        }

        StartPromptRun(text, ct, images);
        return Task.CompletedTask;
    }

    /// <summary>
    ///     Merge caller-built attachments with the drained stash (issue #402):
    ///     either side alone passes through untouched, so text-only turns keep
    ///     the exact null-stash path they had before.
    /// </summary>
    private static IReadOnlyList<ImageAttachment>? CombineAttachments(
        IReadOnlyList<ImageAttachment>? extra, IReadOnlyList<ImageAttachment>? staged)
    {
        if (extra is not { Count: > 0 })
        {
            return staged;
        }

        if (staged is not { Count: > 0 })
        {
            return extra;
        }

        var all = new List<ImageAttachment>(extra.Count + staged.Count);
        all.AddRange(extra);
        all.AddRange(staged);
        return all;
    }

    /// <summary>
    /// Long-turn desktop notification (osc-sprint §777): a run still active
    /// after 30 s fires one notification through the terminal — kitty OSC 99
    /// when the probe answered, OSC 777 for the urxvt family, nothing when
    /// the terminal gave no signal (suppression is the conservative default).
    /// </summary>
    private void ArmLongTurnNotify()
    {
        _notifyTimer ??= new Timer(OnLongTurnNotifyFire, null, Timeout.Infinite, Timeout.Infinite);
        _notifyTimer.Change(TimeSpan.FromSeconds(30), Timeout.InfiniteTimeSpan);
    }

    private void DisarmLongTurnNotify() => _notifyTimer?.Change(Timeout.Infinite, Timeout.Infinite);

    private void OnLongTurnNotifyFire(object? state)
    {
        DisarmLongTurnNotify();
        if (!host.Agent.IsRunning())
        {
            return; // turn finished inside the window — nothing to notify about
        }

        var kind = NotifyHint is DesktopNotifyKind.Osc99 ? NotifyHint : NotifyProbe.Detect();
        NotifyHint = kind;
        if (kind is DesktopNotifyKind.None)
        {
            return;
        }

        _pendingNotifySequence = kind == DesktopNotifyKind.Osc99
            ? Osc99Notify.Encode("Harbor", "ход всё ещё выполняется (дольше 30 с)")
            : Osc777Notify.Encode("Harbor", "ход всё ещё выполняется (дольше 30 с)");
        host.WakeUp();
    }

    /// <summary>Fire-and-forget WITH full observation: every failure lands in
    /// the timeline, cancellation is expected, the wake always fires.</summary>
    private async Task RunPromptAsync(
        string text, IReadOnlyList<ImageAttachment>? images, CancellationToken ct)
    {
        try
        {
            // #386: an image turn submits a pre-built UserMessage; a text turn
            // keeps the existing string overload untouched.
            var result = images is { Count: > 0 }
                ? await host.Agent.PromptAsync(BuildUserMessage(text, images), ct).ConfigureAwait(false)
                : await host.Agent.PromptAsync(text, ct).ConfigureAwait(false);
            if (result.IsFailure)
            {
                // Abort path surfaces as a Result failure ("…cancelled.")
                // rather than OCE — normalize to the friendly abort line.
                host.Bridge.AppendSystemLine(IsCancellation(result.Error) ? "ход прерван" : "! " + result.Error);
            }
        }
        catch (OperationCanceledException)
        {
            host.Bridge.AppendSystemLine("ход прерван");
        }
        catch (Exception ex)
        {
            PromptPipelineLog.PromptFailed(logger, ex);
            host.Bridge.AppendSystemLine("! " + ex.Message);
        }
        finally
        {
            DisarmLongTurnNotify();
            _promptInFlight = false;
            if (!host.Agent.IsRunning())
            {
                host.Status.Mode = StatusBarMode.Idle;
                ResetRetryCountdown();
            }

            // #1745: what the turn actually changed, as the harness saw it.
            // One line per turn, and the line says when the harness could not
            // see through a tool — the summary is never «nothing changed»
            // when it only means «nothing I could see changed».
            foreach (string line in _changeSummary.TakeNewLines())
            {
                host.Bridge.AppendSystemLine(line);
            }

            DrainPromptQueue(ct);
            host.WakeUp();
        }
    }

    /// <summary>
    ///     Build the user turn carrying staged images (#386). The model/agent
    ///     names come from the live agent state, matching what
    ///     <c>DefaultAgent.PromptAsync(string)</c> would have stamped.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    ///     The agent has no bound session yet. The only caller is the image
    ///     branch of <see cref="RunPromptAsync" />, so reaching here unbound means
    ///     a bridge was driven before <c>ReplRunner</c> called
    ///     <c>IAgent.Initialize</c> — naming that beats an NRE three frames deeper
    ///     (#559).
    /// </exception>
    private UserMessage BuildUserMessage(string text, IReadOnlyList<ImageAttachment> images)
    {
        AgentState state = host.Agent.State.GetValueOrThrow(
            "Harbor REPL built a user message from an agent that has not been initialized.");
        return new UserMessage(
            Guid.NewGuid().ToString("N"),
            state.SessionId,
            DateTimeOffset.UtcNow,
            text,
            state.Agent.Name.Value,
            state.Agent.Model,
            Attachments: images);
    }

    /// <summary>Queue drain: the next queued prompt starts when the loop is
    /// truly idle (no run in flight, agent settled).</summary>
    private void DrainPromptQueue(CancellationToken ct)
    {
        if (IsBusy)
        {
            return;
        }

        if (host.Composer.TryDequeueQueued(out var next))
        {
            host.Bridge.SetQueuedCount(host.Composer.QueuedCount);
            host.Bridge.AppendSystemLine($"⏵ sending queued prompt ({host.Composer.QueuedCount} left)");
            StartPromptRun(next, ct);
        }
    }

    /// <summary>Token/cache/cost footer + sidebar mirror (sprint UI-V2 P6.2/P4):
    /// projects the TEA store's usage snapshot onto both surfaces on the render
    /// thread. Local and attach paths share this read, so a reattach seeded from
    /// session metadata renders the same numbers as the live stream.
    /// Returns true when the projection changed (caller repaints chrome).</summary>
    public bool RefreshUsageIfDirty()
    {
        CostSnapshot cost = host.Store.State.Chat.Cost;
        int messageCount = host.Timeline.Count;
        if (_hasUsageProjection && _lastUsage == cost && _lastMessageCount == messageCount)
        {
            return false;
        }

        _hasUsageProjection = true;
        _lastUsage = cost;
        _lastMessageCount = messageCount;
        SideBarUsageSync.ApplyToStatus(host.Status, cost);
        SideBarUsageSync.ApplyToSidebar(host.Screen.Sidebar, cost, messageCount, host.SessionModel.Directory);
        return true;
    }

    /// <summary>Retry countdown feed (sprint UI-V2 P6.3): a transient provider
    /// error while the agent runs starts the UI-side backoff clock. The agent
    /// loop retries on its own policy; the status bar only mirrors the window.
    /// #76 adds the tool-dispatcher mirror: a retry-scheduled update carries
    /// attempt/max/backoff and feeds the same single slot (last-writer-wins —
    /// stream and tool retries are sequential turn phases). Render-only; the
    /// frame loop pumps <see cref="TryGetRetryProjection"/> into
    /// <c>SetProjectedRetry</c>, never back into the dispatcher.</summary>
    public void ObserveEvent(AgentEvent evt)
    {
        if (evt is MessageUpdateEvent { LlmEvent: ErrorEvent { Kind: var kind } }
            && ProviderErrors.IsTransient(kind)
            && host.Agent.IsRunning())
        {
            _retryAttempt++;
            _retryMax = MaxStreamRetries;
            _retryFromTool = false;
            _retryErrorMs = Environment.TickCount64;
            _retryTotalSec = RetryCountdown.BackoffSeconds(Math.Min(_retryAttempt, MaxStreamRetries));
            host.Status.Retry = RetryCountdown.Line(_retryAttempt, _retryMax, _retryTotalSec);
        }
        else if (evt is ToolExecutionUpdateEvent { RetryAttempt: not null, RetryMaxAttempts: not null } retry
            && host.Agent.IsRunning())
        {
            _retryAttempt = retry.RetryAttempt.Value;
            _retryMax = retry.RetryMaxAttempts.Value;
            _retryFromTool = true;
            _retryErrorMs = Environment.TickCount64;
            _retryTotalSec = Math.Max(0, (int)Math.Ceiling(retry.RetryBackoffSeconds ?? 0));
            host.Status.Retry = RetryCountdown.Line(_retryAttempt, _retryMax, _retryTotalSec);
        }
        else if (evt is ToolExecutionEndEvent && _retryFromTool)
        {
            // The retried call settled (success or final failure) — drop the
            // mirror. Stream-retry windows are untouched (own clock, own flag).
            _retryFromTool = false;
            _retryErrorMs = -1;
            host.Status.Retry = null;
        }
    }

    /// <summary>Structured retry mirror for the frame loop (#76): the current
    /// attempt fraction plus live remaining seconds, or false when no retry is
    /// pending. The runner feeds this into <c>SetProjectedRetry</c> every frame;
    /// the panel owns pixels, the pipeline owns state, the dispatcher owns the
    /// schedule — the UI never triggers.</summary>
    public bool TryGetRetryProjection(out int attempt, out int maxAttempts, out int secondsRemaining)
    {
        if (_retryErrorMs < 0)
        {
            attempt = 0;
            maxAttempts = 0;
            secondsRemaining = 0;
            return false;
        }

        int remaining = _retryTotalSec - (int)((Environment.TickCount64 - _retryErrorMs) / 1000);
        attempt = _retryAttempt;
        maxAttempts = _retryMax;
        secondsRemaining = Math.Max(0, remaining);
        return true;
    }

    /// <summary>Recomputes the countdown from wall clock each frame; expires
    /// silently at zero (no timer — frames already fire on the 80 ms heartbeat).</summary>
    public void UpdateRetryCountdown()
    {
        if (_retryErrorMs < 0)
        {
            return;
        }

        int remaining = _retryTotalSec - (int)((Environment.TickCount64 - _retryErrorMs) / 1000);
        if (remaining > 0)
        {
            host.Status.Retry = RetryCountdown.Line(_retryAttempt, _retryMax, remaining);
        }
        else
        {
            _retryErrorMs = -1;
            host.Status.Retry = null;
        }
    }

    /// <summary>Clears the retry window — new prompt or finished turn.</summary>
    private void ResetRetryCountdown()
    {
        _retryAttempt = 0;
        _retryMax = MaxStreamRetries;
        _retryFromTool = false;
        _retryErrorMs = -1;
        host.Status.Retry = null;
    }

    /// <summary>True when the failure text represents a cancelled/aborted run
    /// (AgentLoop's "…cancelled." family) — rendered as the friendly abort line.</summary>
    private static bool IsCancellation(string error) =>
        error.Contains("cancel", StringComparison.OrdinalIgnoreCase) ||
        error.Contains("canceled", StringComparison.OrdinalIgnoreCase);

    public void Dispose() => _notifyTimer?.Dispose();
}

/// <summary>
///     SG9: BCL <c>[LoggerMessage]</c> delegates for <see cref="PromptPipeline" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class PromptPipelineLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Prompt failed in CellForge REPL")]
    public static partial void PromptFailed(ILogger logger, Exception ex);

    /// <summary>
    ///     The detached prompt task faulted. The prompt runner has a
    ///     catch-all of its own, so reaching this event means the fault
    ///     escaped that net — and the detach site is the only thing that can
    ///     observe it (#1852).
    /// </summary>
    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "Prompt task faulted in CellForge REPL; the fault was observed at the detach site")]
    public static partial void PromptTaskFaulted(ILogger logger, Exception ex);
}
