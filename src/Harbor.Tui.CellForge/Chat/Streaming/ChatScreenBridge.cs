using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Permissions;
using Harbor.Terminal.Abstractions;
using Harbor.Terminal.Abstractions.Renderers;
using Harbor.Terminal.Abstractions.ViewModels;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.State;
using Harbor.Ui.App.Streaming;
namespace Harbor.Tui.CellForge.Streaming;

/// <summary>
/// Alt-screen counterpart of <see cref="InlineAgentStreamBridge"/> (CE-3 W2.4):
/// feeds agent events into the <see cref="ChatTimelinePanel"/> feed instead of
/// the inline scrollback. Deltas pass through the CE-1
/// <see cref="CommitTickPacer"/> — completed source lines queue up and reveal
/// at typing rate in Smooth mode or burst in CatchUp (widgets §3.4), so token
/// storms never outpace frames. The event bus remains the only seam: no
/// direct AgentLoop coupling.
///
/// Thin coordinator since #172: streaming markdown/thinking lives in
/// <see cref="StreamCoalescer"/>, tool cards in <see cref="ToolCardTracker"/>,
/// the context-window segment in <see cref="ContextSegmentSync"/> and the bus
/// subscription in <see cref="EventSubscription"/>. WP8b: agent/LLM/history
/// visitors live in their own files, <see cref="HistoryReplay"/> owns replay
/// bookkeeping and timeline mutation, and <see cref="InlineImageAdapter"/>
/// owns pending inline-image payloads. This class owns event adaptation,
/// history/approval/mascot orchestration and the public bridge surface.
///
/// Event → block map:
///   AgentStart            → history replay (UserBlock / AssistantMarkdownBlock)
///   MessageStart          → live StreamingMarkdownBlock appended
///   TextDelta             → pacer-gated pushes into the live block
///   ToolCallStart         → ToolCallBlock(Running)
///   ToolExecutionStart    → args summary + start timestamp
///   ToolExecutionEnd      → Ok/Error + duration (+ unified-diff body when present)
///   MessageEnd            → committed AssistantMarkdownBlock replaces the stream slot
///   AgentError/AgentEnd   → SystemBlock notice, footer back to Idle
/// </summary>
public sealed class ChatScreenBridge : IDisposable
{
    private readonly ChatTimelinePanel _panel;
    private readonly StatusViewModel _status;
    private readonly StreamCoalescer _streams;
    private readonly HistoryReplay _history;
    private readonly InlineImageAdapter _images;

    /// <summary>
    ///     #1494: one reusable LlmEvent dispatcher. A fresh visitor per delta
    ///     would put an allocation on the streaming hot path, so the instance is
    ///     owned by the bridge and shared by every MessageUpdateEvent.
    /// </summary>
    private readonly LlmEventVisitor _llmEvents;

    /// <summary>
    ///     #1485: the render path's single AgentEvent dispatcher. Created once
    ///     per bridge, like <see cref="_llmEvents"/>, so the streaming hot path
    ///     stays allocation-free.
    /// </summary>
    private readonly AgentEventDispatcher _agentEvents;

    private readonly StreamingController _streaming;
    private readonly ToolCardTracker _cards;
    private readonly SubAgentCardBlock _subAgentCard;
    private readonly SubAgentCardFeed _subAgentFeed;
    private readonly ContextSegmentSync _context;
    private readonly EventSubscription _subscription;
    private bool _subAgentCardAttached;
    private bool _currentEventIsChild;
    private bool _lastAcceptedEventWasChild;

    private static bool ShouldPublishSubAgentSnapshot(AgentEvent evt) =>
        evt is not (MessageUpdateEvent
            or ToolExecutionUpdateEvent
            or MessageStartEvent
            or TurnStartEvent
            or TurnEndEvent
            or CompactionStartedEvent
            or CompactionCompletedEvent
            or CompactionFailedEvent);

    /// <summary>Bound on simultaneously pending gates; overflow auto-denies the
    /// oldest so its host-side await always wakes and no unreachable
    /// <c>IsPending</c> block survives.</summary>
    private readonly ApprovalGateRouter _gates;

    public ChatScreenBridge(
        IEventBus bus,
        ChatTimelinePanel panel,
        StatusViewModel status,
        bool autoSubscribe = true,
        IApprovalCoordinator? coordinator = null)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(bus);
        _panel = panel ?? throw new ArgumentNullException(nameof(panel));
        _status = status ?? throw new ArgumentNullException(nameof(status));
        _streams = new StreamCoalescer(panel, status);
        _images = new InlineImageAdapter(panel);
        _history = new HistoryReplay(panel, _streams, _images);
        _llmEvents = new BridgeLlmEventVisitor(this);
        _agentEvents = new AgentEventDispatcher(this);
        _streaming = new StreamingController();
        _cards = new ToolCardTracker(panel, _images, _streaming);
        _subAgentCard = new SubAgentCardBlock("subagents", _streaming.SubAgents);
        _subAgentFeed = new SubAgentCardFeed(_streaming.Feed, bus, autoSubscribe: false);
        _context = new ContextSegmentSync(status);
        _gates = new ApprovalGateRouter(panel, status) { Coordinator = coordinator };
        // Auto-subscribe suits fire-and-forget hosts (CE-3 tests). A driven
        // host (CellForge REPL frame loop) passes false and pumps events via
        // <see cref="AcceptAsync"/> so all timeline mutation stays on the
        // render thread — zero cross-thread access to the block list.
        _subscription = new EventSubscription(bus, HandleEvent, autoSubscribe);
        Subscription = _subscription.Subscription;
    }

    public IDisposable Subscription { get; }

    /// <summary>Local quip engine driven by live bridge events; disabled by default.</summary>
    public MascotQuips Quips { get; set; } = MascotQuips.Disabled;

    /// <summary>True when the event most recently accepted belonged to a child
    /// sub-agent session. Parent-session stores and footers must skip it.</summary>
    public bool LastAcceptedEventWasChild => _lastAcceptedEventWasChild;

    internal SubAgentCardBlock SubAgentCard => _subAgentCard;

    internal StreamCoalescer Streams => _streams;

    internal ToolCardTracker Cards => _cards;

    internal StreamingController Streaming => _streaming;

    internal ContextSegmentSync Context => _context;

    internal StatusViewModel Status => _status;

    internal LlmEventVisitor LlmEvents => _llmEvents;

    internal HistoryReplay History => _history;

    internal bool CurrentEventIsChild => _currentEventIsChild;

    /// <summary>
    ///     Loop-driven entry point: process one real bus event on the caller's
    ///     (render) thread. Pair with <c>autoSubscribe: false</c>.
    /// </summary>
    public ValueTask AcceptAsync(AgentEvent evt, CancellationToken ct = default) => HandleEvent(evt, ct);

    /// <summary>Monotonic clock injection point (frame pipeline calls each tick).
    /// Render-thread drain of gates requested off-thread; every queued gate
    /// lands on the timeline in arrival order.</summary>
    public void Tick(long nowMs)
    {
        _gates.DrainQueued();
        _cards.NowMs = nowMs;
        _streams.DrainPaced(nowMs);
        bool waiting = _status.Mode is StatusBarMode.Running or StatusBarMode.Compacting or StatusBarMode.AwaitingApproval;
        Quips.Tick(waiting);
    }

    private ValueTask HandleEvent(AgentEvent evt, CancellationToken ct)
    {
        // #1485: the one traversal over the AgentEvent union on the render path.
        // Per-event control flow (child routing, history replay, status/gates)
        // lives in the dispatcher; the nested LlmEvent dispatch stays with the
        // #1494 visitor owned by this bridge.
        if (evt is AgentStartEvent { Kind: SessionKind.Subagent })
        {
            _cards.RemoveTaskCards();
            if (!_subAgentCardAttached)
            {
                _subAgentCardAttached = true;
                _panel.Timeline.Append(_subAgentCard);
            }
        }

        _subAgentFeed.Apply(evt);
        _currentEventIsChild = _subAgentFeed.LastEventWasChild;
        _lastAcceptedEventWasChild = _currentEventIsChild;
        if (_currentEventIsChild && ShouldPublishSubAgentSnapshot(evt))
        {
            _ = _streaming.Publish();
        }
        if (_mascotPanel is not null)
        {
            _mascotPanel.ActiveSubagents = _subAgentCard.Tracker.RunningCount;
        }

        if (evt is AgentStartEvent { Kind: SessionKind.Subagent })
        {
            _ = Quips.OnSubagents(_subAgentCard.Tracker.Count);
        }

        if (_subAgentCardAttached && _currentEventIsChild)
        {
            // The card mutates in place; without this the layout cache keeps its
            // first measured height and clips later sub-agent rows.
            _panel.Timeline.MarkDirty(_subAgentCard);
        }

        _agentEvents.Accept(evt);
        return ValueTask.CompletedTask;
    }

    // ── History replay ───────────────────────────────────────────────────────

    /// <summary>Replays persisted history into the timeline (session switch).</summary>
    public void ReplayHistory(IReadOnlyList<AgentMessage> messages) => _history.Replay(messages);

    /// <summary>
    ///     Prepends an older history page ahead of the resident transcript. The
    ///     block list is built first and handed to the timeline as one prepend so
    ///     the scroll anchor is adjusted once.
    /// </summary>
    public void PrependHistory(IReadOnlyList<AgentMessage> messages) => _history.Prepend(messages);

    public void ResetMessageTracking() => _history.ResetMessageTracking();

    // ── Stream surface (internals owned by StreamCoalescer) ─────────────────

    /// <summary>Queued-prompt dock-counter mirror (O7 #1176): the composer owns
    /// the queue, the coalescer paints the count — this shim is the only path
    /// between them, mirroring the stream shims above.</summary>
    public void SetQueuedCount(int count) => _streams.SetQueuedCount(count);

    /// <summary>Render-side busy signal for submit-while-busy routing.</summary>
    public bool IsStreaming => _streams.IsStreaming;

    // ── Inline images (owned by InlineImageAdapter) ─────────────────────────

    /// <summary>Dequeues the next image attachment awaiting inline emission
    /// (kitty APC / OSC 1337 per terminal capability); false when drained.</summary>
    public bool TryTakePendingImage(out InlineImage image) => _images.TryTakePendingImage(out image);

    /// <summary>
    ///     Host-driven image card into the timeline (issue #400: the annotated
    ///     copy the markup overlay baked). Same card the attachment path
    ///     appends, so the saved PNG renders with its real dimensions.
    /// </summary>
    public void AppendImageCard(string path, string mime, long sizeBytes, byte[]? data) =>
        _images.AppendImageCard(path, mime, sizeBytes, data);

    /// <summary>Host-driven notice into the timeline (slash-command output,
    /// submit errors). Rendered as a system line and flagged dirty.</summary>
    public void AppendSystemLine(string text)
    {
        // The REPL prints a banner line followed by a "model: ... | help ..."
        // line at startup. Fold the second into the banner so the welcome is
        // one quiet line instead of a two-row model/help wall (sidebar and
        // status already carry the model).
        var timeline = _panel.Timeline;
        if (text.StartsWith("model: ", StringComparison.Ordinal)
            && timeline.Count > 0
            && timeline.BlockAt(timeline.Count - 1) is SystemBlock last
            && last.RawText().StartsWith("Harbor — modular AI coding agent", StringComparison.Ordinal))
        {
            string banner = last.RawText();
            string model = text;
            int separator = model.IndexOf('|');
            if (separator > 0)
            {
                model = model[..separator].TrimEnd();
            }

            // Keep the banner and model on separate logical rows: a narrow
            // 60-column resize must not split "model: <id>" across a wrap.
            timeline.ReplaceLast(new SystemBlock(
                banner + "\n" + model + " · Ctrl+C×2 — выход", isError: false));
            timeline.MarkLastDirty();
            return;
        }

        AppendSystem(text);
        timeline.MarkLastDirty();
    }

    internal void AppendSystem(string text) =>
        _panel.Timeline.Append(new SystemBlock(text, SystemBlock.LooksLikeError(text)));

    // ── Approval gates ─────────────────────────────────────────────────────

    /// <summary>Approval gates live in <see cref="ApprovalGateRouter"/> —
    /// the bridge keeps the public surface (tests + permission asker).</summary>
    public ApprovalGateView RequestApprovalGate(string toolName, string detail, string? invocationId = null, int generation = 1)
    {
        _ = Quips.OnPermissionRequest();
        return _gates.RequestApprovalGate(toolName, detail, invocationId, generation);
    }

    public ApprovalGateView BeginApprovalGate(string toolName, string detail, string? invocationId = null, int generation = 1)
    {
        _ = Quips.OnApprovalRequest();
        return _gates.BeginApprovalGate(toolName, detail, invocationId, generation);
    }

    public bool TryRouteApprovalKey(in KeyEvent key) => _gates.TryRouteApprovalKey(key);

    public bool TryRouteApprovalClick(in Input.MouseEvent mouse) => _gates.TryRouteApprovalClick(mouse);

    // ── Tool cards ─────────────────────────────────────────────────────────

    /// <summary>
    /// Toggles the expanded state of one tool card by id (feed Enter path).
    /// Returns false when no card carries <paramref name="toolCallId"/>.
    /// </summary>
    public bool ToggleToolCard(string toolCallId) => _cards.ToggleToolCard(toolCallId);

    /// <summary>
    /// Routes a plain Enter/Space press to the newest visible collapsible block
    /// on the feed that actually hides content ([UX2] #262: single expand gesture
    /// — Enter/click/space — everywhere). Hosts call this after approval routing
    /// and before the composer so feed-Enter expands blocks while composer-Enter
    /// still submits — ordering stays host-side. Returns false when the key is
    /// not a plain Enter/Space press or no eligible block overflows.
    /// </summary>
    public bool TryRouteToolCardKey(in KeyEvent key) => _cards.TryRouteToolCardKey(key);

    /// <summary>True while the sub-agent card is showing a child transcript.</summary>
    public bool HasOpenSubAgentTranscript => _subAgentCard.IsTranscriptOpen;

    /// <summary>Routes Enter/Esc/navigation keys to the sub-agent card.</summary>
    public bool TryRouteSubAgentCardKey(in KeyEvent key)
    {
        if (!_subAgentCardAttached || _subAgentCard.Tracker.Count == 0)
        {
            return false;
        }

        if (!KeyEventMapper.TryMap(key, out UiKeyDto dto))
        {
            return false;
        }

        if (!_subAgentCard.HandleKey(KeyEventAdapter.ToUiKey(dto)))
        {
            return false;
        }

        _panel.Timeline.MarkDirty(_subAgentCard);
        _panel.Timeline.MarkViewportWide();
        return true;
    }

    /// <summary>Routes a left click on the sub-agent card header or child row.</summary>
    public bool TryRouteSubAgentCardClick(in Input.MouseEvent mouse)
    {
        if (!_subAgentCardAttached || _subAgentCard.Tracker.Count == 0)
        {
            return false;
        }

        if (mouse.Type is not (Input.MouseEventType.Press or Input.MouseEventType.Click)
            || mouse.Button != Input.MouseButton.Left)
        {
            return false;
        }

        if (!_subAgentCard.HandleClick(mouse.Column, mouse.Row))
        {
            return false;
        }

        _panel.Timeline.MarkDirty(_subAgentCard);
        _panel.Timeline.MarkViewportWide();
        return true;
    }

    /// <summary>Expands every eligible collapsible block in the feed.</summary>
    public int ExpandAllBlocks() => _cards.SetAllExpanded(true);

    /// <summary>Collapses every eligible collapsible block in the feed.</summary>
    public int CollapseAllBlocks() => _cards.SetAllExpanded(false);

    /// <summary>Full raw source of the newest assistant answer, if any.</summary>
    public string? LastAssistantRawText()
    {
        var tl = _panel.Timeline;
        for (int i = tl.Count - 1; i >= 0; i--)
        {
            if (tl.BlockAt(i) is AssistantMarkdownBlock block)
            {
                string text = block.RawText();
                if (text.Length > 0)
                {
                    return text;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Routes a plain Enter press to the newest image block so the host can open
    /// the fullscreen zoom viewer (KILLER_FEATURES §2.7 Feature 12, issue #387).
    /// Returns the block to show, or null when the feed holds no image row.
    /// </summary>
    public ImageBlock? TryOpenImageViewer(in KeyEvent key) => _cards.TryOpenImageViewer(key);

    /// <summary>
    /// Routes a left-button press/click on a collapsible block's header to
    /// expand/collapse ([UX2] #262; mirrors <see cref="TryRouteApprovalClick"/>).
    /// Returns false when the click lands outside every collapsible header —
    /// callers keep normal scroll/selection behavior.
    /// </summary>
    public bool TryRouteToolCardClick(in Input.MouseEvent mouse) => _cards.TryRouteToolCardClick(mouse);

    /// <summary>
    /// Routes a left-button click on a code block's <c>[copy]</c> button to
    /// <see cref="CodeBlockCopy"/>: writes the OSC 52 sequence through
    /// <paramref name="writeClipboard"/> and raises a toast.
    /// </summary>
    public bool TryRouteCodeCopyClick(in Input.MouseEvent mouse, ToastOverlay toasts, Action<string> writeClipboard)
    {
        if (mouse.Type is not (Input.MouseEventType.Press or Input.MouseEventType.Click)
            || mouse.Button != Input.MouseButton.Left)
        {
            return false;
        }

        return CodeBlockCopy.TryHandle(_panel.Timeline, mouse.Column, mouse.Row, toasts, writeClipboard);
    }

    /// <summary>
    /// Optional TEA store passthrough (epic C contour): when set, the gate
    /// router steps diff navigation through the store instead of executing
    /// the diff view-model commands directly. See
    /// <see cref="ApprovalGateRouter.Store"/>.
    /// </summary>
    public HarborUiStore? Store
    {
        get => _gates.Store;
        set
        {
            _gates.Store = value;
            _streaming.Store = value;
        }
    }

    /// <summary>
    ///     Shared store for the renderer-neutral streaming slice only
    ///     (ADR-088 S14): the host wires this without touching approval-gate
    ///     store ownership.
    /// </summary>
    public HarborUiStore? StreamingStore
    {
        get => _streaming.Store;
        set => _streaming.Store = value;
    }

    private MascotPanel? _mascotPanel;
    private StatusPanel? _statusPanel;

    /// <summary>
    /// Wires the mascot hosts for <see cref="IsMascotAnimating"/> (#170): the
    /// panel cat and the footer cat each own a <c>MascotDirector</c>, and the
    /// heartbeat must outlive Idle while either still owes motion. Called once
    /// by the frame-loop owner (the runner); the bridge never paints from them.
    /// </summary>
    public void TrackMascot(MascotPanel? panel, StatusPanel? status)
    {
        _mascotPanel = panel;
        _statusPanel = status;
        if (panel is not null)
        {
            panel.ActiveSubagents = _subAgentCard.Tracker.RunningCount;
        }
    }

    /// <summary>
    /// True while either mascot director still owes motion (a reaction is armed
    /// or the mood latch is live). The runner keeps the 80 ms heartbeat on Idle
    /// frames while this holds, so the error/success sequence plays out and the
    /// mascot revives by itself. Allocation-free.
    /// </summary>
    public bool IsMascotAnimating =>
        (_mascotPanel?.IsMascotAnimating ?? false)
        || (_statusPanel?.IsMascotAnimating ?? false)
        || Quips.IsVisible;

    public void Dispose()
    {
        _subAgentFeed.Dispose();
        _subscription.Dispose();
    }

    public void RouteDiffNavigation(DiffPreviewViewModel diffVm, ChatAction action) =>
        _gates.RouteDiffNavigation(diffVm, action);
}
