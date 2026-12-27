using System.Collections.Concurrent;
using Harbor.Abstractions.Permissions;
using Harbor.Terminal.Abstractions;
using Harbor.Terminal.Abstractions.ViewModels;
using Harbor.Tui.CellForge.Panels;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Dialogs;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.Framework.State;
namespace Harbor.Tui.CellForge.Streaming;

/// <summary>
///     Thin CellForge adapter over the renderer-neutral
///     <see cref="ApprovalGateController" /> (ADR-088 S8): timeline block
///     binding, render-thread drain, key/click routing and status signal. The
///     gate lifecycle, pending/decided/stale state, reject reasons, always
///     patterns and stage machines live in <see cref="ApprovalUiState" />.
/// </summary>
public sealed class ApprovalGateRouter(ChatTimelinePanel panel, StatusViewModel status)
{
    private readonly ApprovalGateController _controller = new();
    private readonly ConcurrentDictionary<string, ApprovalGateView> _bindings = new(StringComparer.Ordinal);

    /// <summary>Optional approval coordinator stamped on every recorded decision.</summary>
    public IApprovalCoordinator? Coordinator
    {
        get => _controller.Coordinator;
        set => _controller.Coordinator = value;
    }

    /// <summary>Optional shared TEA store; approval state folds into <see cref="HarborUiState.Approval" />.</summary>
    public HarborUiStore? Store
    {
        get => _controller.Store;
        set => _controller.Store = value;
    }

    /// <summary>Current renderer-neutral approval slice.</summary>
    public ApprovalUiState State => _controller.State;

    public IReadOnlyList<string> AlwaysPatterns => _controller.AlwaysPatterns;

    public string GetRejectReason(string? gateId) => _controller.GetRejectReason(gateId);

    public string GetRejectFeedback(string? gateId) => _controller.GetRejectFeedback(gateId);

    /// <summary>Streaming-input guard: partial deltas never feed a permission presentation.</summary>
    public static string SanitizeGateDetail(string? detail, bool isStreaming) =>
        isStreaming ? string.Empty : (detail ?? string.Empty).Trim();

    /// <summary>One-line footer density built from the shared permission presentation.</summary>
    public static string DescribeMiniLine(
        string? toolName,
        string? detail,
        int maxWidth = PermissionMiniLine.DefaultMaxWidth,
        bool mono = false) =>
        PermissionPresentation.BuildMiniLine(toolName, detail, maxWidth: maxWidth, mono: mono);

    public PermissionStage GateStage(string gateId) => _controller.GateStage(gateId);

    public bool RequestAlwaysStage(string gateId) => _controller.RequestAlwaysStage(gateId);

    public bool RequestRejectStage(string gateId) => _controller.RequestRejectStage(gateId);

    public void CancelStage(string gateId) => _controller.CancelStage(gateId);

    public IReadOnlyList<string> PermissionAlwaysLines(string? toolName) =>
        _controller.PermissionAlwaysLines(toolName);

    /// <summary>
    /// Thread-safe approval request for the agent-loop side: creates a gate the
    /// caller can await via <c>DecisionRecorded</c> or the coordinator, and
    /// queues it so the frame loop appends it onto the timeline on its next
    /// tick — all list mutation stays on the render thread.
    /// </summary>
    public ApprovalGateView RequestApprovalGate(string toolName, string detail, string? invocationId = null, int generation = 1, bool isStreaming = false)
    {
        ApprovalGateState gateState = ApprovalGateFactory.Create(
            toolName, SanitizeGateDetail(detail, isStreaming), invocationId, generation);
        ApprovalGateView view = Bind(gateState);
        _controller.QueueGate(gateState);
        status.SignalMascot(MascotReaction.ApprovalWiggle);
        return view;
    }

    /// <summary>Appends a permission gate to the timeline and arms it at the pending tail.</summary>
    public ApprovalGateView BeginApprovalGate(string toolName, string detail, string? invocationId = null, int generation = 1, bool isStreaming = false)
    {
        ApprovalGateState gateState = ApprovalGateFactory.Create(
            toolName, SanitizeGateDetail(detail, isStreaming), invocationId, generation);
        _controller.BeginGate(gateState);
        ApprovalGateView view = Bind(gateState);
        panel.Timeline.Append(view);
        panel.Timeline.MarkLastDirty();
        status.SignalMascot(MascotReaction.ApprovalWiggle);
        return view;
    }

    /// <summary>Render-thread drain of gates requested off-thread.</summary>
    public void DrainQueued()
    {
        var drained = _controller.DrainQueued();
        bool appended = false;
        for (int i = 0; i < drained.Length; i++)
        {
            if (_bindings.TryGetValue(drained[i], out ApprovalGateView? gate) && gate is not null)
            {
                panel.Timeline.Append(gate);
                appended = true;
            }
        }

        if (appended)
        {
            panel.Timeline.MarkLastDirty();
        }
    }

    /// <summary>Routes one key event to the oldest pending gate before composer input.</summary>
    public bool TryRouteApprovalKey(in KeyEvent key)
    {
        _controller.PruneResolved();
        string? id = _controller.OldestPendingId;
        if (id is null || !_bindings.TryGetValue(id, out ApprovalGateView? gate) || gate is null)
        {
            return false;
        }

        if (!gate.HandleKey(key))
        {
            return false;
        }

        panel.Timeline.MarkLastDirty();
        return true;
    }

    /// <summary>Routes a left-button press/click to the oldest pending gate's hint-row zones.</summary>
    public bool TryRouteApprovalClick(in Input.MouseEvent mouse)
    {
        _controller.PruneResolved();
        string? id = _controller.OldestPendingId;
        if (id is null || !_bindings.TryGetValue(id, out ApprovalGateView? gate) || gate is null)
        {
            return false;
        }

        if (mouse.Type is not (Input.MouseEventType.Press or Input.MouseEventType.Click)
            || mouse.Button != Input.MouseButton.Left)
        {
            return false;
        }

        if (gate.TryHitDenyReason(mouse.Column, mouse.Row))
        {
            _ = gate.BeginReasonEntry();
            panel.Timeline.MarkLastDirty();
            return true;
        }

        if (gate.TryHitDecision(mouse.Column, mouse.Row) is not { } choice
            || !gate.TryDecide(choice))
        {
            return false;
        }

        panel.Timeline.MarkLastDirty();
        return true;
    }

    /// <summary>
    /// Commits the approval modal's choice to the oldest pending gate: fail
    /// closed on unknown choices, explicit Deny reason retained for audit.
    /// </summary>
    public bool CommitModalDecision(ApprovalChoice choice, string? rejectReason = null)
    {
        if (!_controller.CommitModalDecision(choice, rejectReason))
        {
            return false;
        }

        panel.Timeline.MarkLastDirty();
        return true;
    }

    /// <summary>
    /// Steps through the diff preview: a single renderer-neutral table owns the
    /// action-to-message decision; with a store the step dispatches through it,
    /// otherwise the legacy view-model command executes.
    /// </summary>
    public void RouteDiffNavigation(DiffPreviewViewModel diffVm, ChatAction action)
    {
        if (!ApprovalDiffNavigation.TryCreateMessage(action, out HarborAppMsg? message) || message is null)
        {
            return;
        }

        if (Store is { } store)
        {
            _ = store.Dispatch(message);
            return;
        }

        if (diffVm is null)
        {
            return;
        }

        if (action == ChatAction.ScrollDownLine)
        {
            diffVm.NextDiffCommand.Execute(null);
        }
        else if (action == ChatAction.ScrollUpLine)
        {
            diffVm.PreviousDiffCommand.Execute(null);
        }
    }

    private ApprovalGateView Bind(ApprovalGateState gateState)
    {
        var view = new ApprovalGateView(
            gateState,
            () => _controller.FindGate(gateState.Id) ?? gateState,
            next => _controller.SetGateState(next));
        _bindings[gateState.Id] = view;
        return view;
    }
}
