using System.Collections.Concurrent;
using System.Collections.Immutable;
using Harbor.Abstractions.Permissions;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;

namespace Harbor.Ui.App.Dialogs;

/// <summary>
///     Renderer-neutral approval-gate controller. Owns the gate lifecycle
///     (queue/begin/drain), pending-key routing state, modal commits, reject
///     reasons, always patterns and coordinator stamping. When constructed over
///     a shared <see cref="HarborUiStore" /> every transition folds through
///     <see cref="HarborAppMsg.Approval" /> into <see cref="HarborUiState.Approval" />;
///     without a store it keeps the same immutable snapshot locally for
///     standalone widgets and tests.
/// </summary>
public sealed class ApprovalGateController
{
    private readonly Lock _gate = new();
    private readonly ConcurrentQueue<string> _queuedIds = new();
    private HarborUiStore? _store;
    private ApprovalUiState _localState = ApprovalUiState.Empty;
    private IApprovalCoordinator? _coordinator;

    public ApprovalGateController()
    {
    }

    public ApprovalGateController(HarborUiStore store)
    {
        Store = store ?? throw new ArgumentNullException(nameof(store));
    }

    /// <summary>Optional shared store; when set the approval slice is store-backed.</summary>
    public HarborUiStore? Store
    {
        get => _store;
        set
        {
            lock (_gate)
            {
                if (_store is not null)
                {
                    _localState = _store.State.Approval;
                }

                _store = value;
                if (_store is not null && _localState.Gates.Length > 0)
                {
                    _ = _store.Dispatch(new HarborAppMsg.Approval(new ApprovalMsg.Replace(_localState)));
                }
            }
        }
    }

    /// <summary>Optional approval coordinator stamped on every recorded decision.</summary>
    public IApprovalCoordinator? Coordinator
    {
        get => _coordinator;
        set => _coordinator = value;
    }

    /// <summary>Current approval slice (store-backed when a store is attached).</summary>
    public ApprovalUiState State => _store?.State.Approval ?? Volatile.Read(ref _localState);

    public ApprovalGateState? FindGate(string? gateId) => State.FindGate(gateId);

    public ApprovalGateState GetGate(string gateId) => State.GetGate(gateId);

    public string? OldestPendingId => State.OldestPendingId;

    public IReadOnlyList<string> AlwaysPatterns => State.AlwaysPatterns;

    public IReadOnlyList<string> PermissionAlwaysLines(string? toolName) =>
        [.. State.PermissionAlwaysLines(toolName)];

    public string GetRejectReason(string? gateId) => State.GetRejectReason(gateId);

    public string GetRejectFeedback(string? gateId) => State.GetRejectFeedback(gateId);

    public PermissionStage GateStage(string gateId) => State.GateStage(gateId);

    /// <summary>Record a gate requested off-thread; it joins the pending queue on drain.</summary>
    public ApprovalGateState QueueGate(ApprovalGateState gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        lock (_gate)
        {
            _ = ApplyLocked(new ApprovalMsg.QueueGate(gate));
            _queuedIds.Enqueue(gate.Id);
        }

        return gate;
    }

    /// <summary>Append a gate and arm it immediately for render-thread routing.</summary>
    public ApprovalGateState BeginGate(ApprovalGateState gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        lock (_gate)
        {
            _ = ApplyLocked(new ApprovalMsg.BeginGate(gate));
        }

        return gate;
    }

    /// <summary>Drain off-thread requests into the pending queue in arrival order.</summary>
    public ImmutableArray<string> DrainQueued()
    {
        lock (_gate)
        {
            var drained = ImmutableArray.CreateBuilder<string>();
            while (_queuedIds.TryDequeue(out string? id))
            {
                _ = ApplyLocked(new ApprovalMsg.AddPending(id));
                drained.Add(id);
            }

            return drained.ToImmutable();
        }
    }

    /// <summary>Apply one raw gate-state transition published by a bound view.</summary>
    public void SetGateState(ApprovalGateState next)
    {
        ArgumentNullException.ThrowIfNull(next);
        lock (_gate)
        {
            ApprovalUiState before = State;
            var current = before.FindGate(next.Id);
            if (current is null)
            {
                return;
            }

            if (current.IsPending && !next.IsPending)
            {
                _ = ApplyLocked(new ApprovalMsg.DecideGate(next));
            }
            else if (current.IsPending && next.IsPending)
            {
                _ = ApplyLocked(new ApprovalMsg.ReplaceGate(next));
            }
        }
    }

    /// <summary>Record a decision by gate id (one-shot; fail-closed outside).</summary>
    public bool Decide(string gateId, ApprovalChoice choice, string? reason = null)
    {
        lock (_gate)
        {
            ApprovalUiState before = State;
            var current = before.FindGate(gateId);
            if (current is null || !current.IsPending || choice == ApprovalChoice.None)
            {
                return false;
            }

            ApprovalUiState after = before.Decide(gateId, choice, reason);
            return ReferenceEquals(before, after) ? false : CommitLocked(before, after);
        }
    }

    /// <summary>Commit the modal approval choice to the oldest pending gate.</summary>
    public bool CommitModalDecision(ApprovalChoice choice, string? rejectReason = null)
    {
        lock (_gate)
        {
            ApprovalUiState before = State;
            ApprovalUiState after = before.CommitModalDecision(choice, rejectReason, out bool applied);
            if (!applied || ReferenceEquals(before, after))
            {
                return false;
            }

            return CommitLocked(before, after);
        }
    }

    /// <summary>Drop gates already resolved off the routing path.</summary>
    public void PruneResolved()
    {
        lock (_gate)
        {
            ApprovalUiState before = State;
            ApprovalUiState after = before.PruneResolvedPending();
            if (!ReferenceEquals(before, after))
            {
                _ = CommitLocked(before, after);
            }
        }
    }

    public bool RequestAlwaysStage(string gateId)
    {
        lock (_gate)
        {
            ApprovalUiState before = State;
            ApprovalUiState after = before.RequestAlwaysStage(gateId, out bool changed);
            if (!changed)
            {
                return false;
            }

            _ = CommitLocked(before, after);
            return true;
        }
    }

    public bool RequestRejectStage(string gateId)
    {
        lock (_gate)
        {
            ApprovalUiState before = State;
            ApprovalUiState after = before.RequestRejectStage(gateId, out bool changed);
            if (!changed)
            {
                return false;
            }

            _ = CommitLocked(before, after);
            return true;
        }
    }

    public void CancelStage(string gateId)
    {
        lock (_gate)
        {
            ApprovalUiState before = State;
            ApprovalUiState after = before.CancelStage(gateId);
            if (!ReferenceEquals(before, after))
            {
                _ = CommitLocked(before, after);
            }
        }
    }

    private bool ApplyLocked(ApprovalMsg msg)
    {
        ApprovalUiState before = State;
        ApprovalUiState after = ApprovalReducer.Reduce(before, msg);
        if (ReferenceEquals(before, after))
        {
            return false;
        }

        return CommitLocked(before, after);
    }

    private bool CommitLocked(ApprovalUiState before, ApprovalUiState after)
    {
        HarborUiStore? store = _store;
        if (store is not null)
        {
            _ = store.Dispatch(new HarborAppMsg.Approval(new ApprovalMsg.Replace(after)));
            after = store.State.Approval;
        }
        else
        {
            Volatile.Write(ref _localState, after);
        }

        StampNewDecisions(before, after);
        return true;
    }

    private void StampNewDecisions(ApprovalUiState before, ApprovalUiState after)
    {
        IApprovalCoordinator? coordinator = _coordinator;
        if (coordinator is null)
        {
            return;
        }

        for (int i = 0; i < after.Gates.Length; i++)
        {
            ApprovalGateState gate = after.Gates[i];
            if (gate.IsPending)
            {
                continue;
            }

            ApprovalGateState? previous = before.FindGate(gate.Id);
            if (previous is null || !previous.IsPending)
            {
                continue;
            }

            Stamp(coordinator, gate);
        }
    }

    private static void Stamp(IApprovalCoordinator coordinator, ApprovalGateState gate)
    {
        ApprovalResolution resolution = MapChoice(gate.Decision);
        if (gate.InvocationId is null)
        {
            coordinator.DecideApproval(gate.Id, resolution);
            return;
        }

        coordinator.DecideApproval(gate.Id, gate.InvocationId, gate.Generation, resolution);
    }

    private static ApprovalResolution MapChoice(ApprovalChoice choice) => choice switch
    {
        ApprovalChoice.Approve => new ApprovalResolution(Approved: true, PersistDecision: false),
        ApprovalChoice.AlwaysAllow => new ApprovalResolution(Approved: true, PersistDecision: true),
        _ => new ApprovalResolution(Approved: false, PersistDecision: false),
    };
}

/// <summary>
///     Renderer-neutral diff-navigation decision table for the approval diff
///     preview: down/next scrolls on <see cref="ChatAction.ScrollDownLine" />,
///     up/previous on <see cref="ChatAction.ScrollUpLine" />. Other actions are
///     ignored. A new navigable action adds one row here, never a second switch.
/// </summary>
public static class ApprovalDiffNavigation
{
    public static bool TryCreateMessage(ChatAction action, out HarborAppMsg message)
    {
        switch (action)
        {
            case ChatAction.ScrollDownLine:
                message = new HarborAppMsg.KeyInput(ChatAction.ScrollDownLine, new UiKey(UiKeyCode.Down));
                return true;
            case ChatAction.ScrollUpLine:
                message = new HarborAppMsg.KeyInput(ChatAction.ScrollUpLine, new UiKey(UiKeyCode.Up));
                return true;
            default:
                message = null!;
                return false;
        }
    }

    public static bool IsDiffNavigationAction(ChatAction action) =>
        action is ChatAction.ScrollDownLine or ChatAction.ScrollUpLine;
}
