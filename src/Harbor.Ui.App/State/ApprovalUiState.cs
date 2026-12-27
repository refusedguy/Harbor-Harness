using System.Collections.Immutable;

namespace Harbor.Ui.App.State;

/// <summary>User decision produced by a permission gate.</summary>
public enum ApprovalChoice : byte
{
    /// <summary>Still waiting.</summary>
    None = 0,
    Approve,
    Deny,
    /// <summary>Approve AND remember for this run (host decides the scope).</summary>
    AlwaysAllow,
}

/// <summary>
///     Position in the three-stage permission flow: permission prompt →
///     optional always-stage (scoped pattern) or reject-stage (feedback text).
/// </summary>
public enum PermissionStage : byte
{
    /// <summary>Initial prompt: approve once / always / deny.</summary>
    Permission = 0,

    /// <summary>Pattern list — confirm persists a scoped always-rule.</summary>
    Always,

    /// <summary>Message field — confirm denies and sends the text back as feedback.</summary>
    Reject,
}

/// <summary>Immutable per-gate three-stage machine state.</summary>
public sealed record PermissionMachineState
{
    public PermissionStage Stage { get; init; } = PermissionStage.Permission;

    public string ConfirmedPattern { get; init; } = string.Empty;

    public string ConfirmedRejectMessage { get; init; } = string.Empty;
}

/// <summary>
///     Immutable presentation/decision state of one approval gate. The renderer
///     paints this record; the controller/reducer owns every transition so one
///     snapshot always paints the same card.
/// </summary>
public sealed record ApprovalGateState
{
    public string Id { get; init; } = string.Empty;

    public string ToolName { get; init; } = "?";

    public string Detail { get; init; } = string.Empty;

    public string? InvocationId { get; init; }

    public int Generation { get; init; } = 1;

    public ApprovalChoice Decision { get; init; }

    public string RejectReason { get; init; } = string.Empty;

    public bool EditingReason { get; init; }

    public string ReasonInput { get; init; } = string.Empty;

    public bool Focused { get; init; }

    public bool IsPending => Decision == ApprovalChoice.None;

    /// <summary>Record a one-shot decision; returns <c>this</c> when already resolved.</summary>
    public ApprovalGateState Decide(ApprovalChoice choice, string? reason = null)
    {
        if (!IsPending || choice == ApprovalChoice.None)
        {
            return this;
        }

        string reject = choice == ApprovalChoice.Deny && !string.IsNullOrWhiteSpace(reason)
            ? reason.Trim()
            : RejectReason;
        return this with
        {
            Decision = choice,
            RejectReason = choice == ApprovalChoice.Deny ? reject : RejectReason,
            EditingReason = false,
            ReasonInput = string.Empty,
        };
    }

    public ApprovalGateState WithFocused(bool focused) => this with { Focused = focused };

    public ApprovalGateState BeginReasonEntry()
    {
        if (!IsPending || EditingReason)
        {
            return this;
        }

        return this with { EditingReason = true, ReasonInput = string.Empty };
    }

    public ApprovalGateState CancelReasonEntry()
    {
        if (!IsPending)
        {
            return this;
        }

        return this with { EditingReason = false, ReasonInput = string.Empty };
    }

    public ApprovalGateState AppendReason(string text)
    {
        if (!IsPending || !EditingReason || string.IsNullOrEmpty(text))
        {
            return this;
        }

        return this with { ReasonInput = ReasonInput + text };
    }

    public ApprovalGateState BackspaceReason()
    {
        if (!IsPending || !EditingReason || ReasonInput.Length == 0)
        {
            return this;
        }

        return this with { ReasonInput = ReasonInput[..^1] };
    }
}

/// <summary>Allocates stable, collision-free gate ids across tools and hosts.</summary>
public static class ApprovalGateIds
{
    private static long _next;

    public static string Next(string toolName) => $"approval:{Interlocked.Increment(ref _next)}:{toolName}";
}

/// <summary>Sanitized gate factory: controls/bidi stripped before any paint or state.</summary>
public static class ApprovalGateFactory
{
    public static ApprovalGateState Create(string? toolName, string? detail, string? invocationId, int generation)
    {
        string safe = Harbor.Abstractions.Extensions.TerminalTextSanitizer.SanitizeSingleLine(toolName);
        string tool = safe.Length == 0 ? "?" : safe;
        string body = Harbor.Abstractions.Extensions.TerminalTextSanitizer.Sanitize(detail).Trim();
        return new ApprovalGateState
        {
            Id = ApprovalGateIds.Next(tool),
            ToolName = tool,
            Detail = body,
            InvocationId = invocationId,
            Generation = generation,
        };
    }
}

/// <summary>
///     Immutable approval slice stored in <see cref="HarborUiState.Approval" />.
///     Holds the gate list, pending queue order (oldest first), reject reasons,
///     always-pattern allowlist and per-gate stage machines. Pure methods live
///     here; the reducer and controller only route messages and host effects.
/// </summary>
public sealed record ApprovalUiState
{
    public const int MaxPendingGates = 8;
    public const int MaxRejectReasons = 32;
    public const int MaxAlwaysPatterns = 32;

    public static readonly ApprovalUiState Empty = new();

    public ImmutableArray<ApprovalGateState> Gates { get; init; } = ImmutableArray<ApprovalGateState>.Empty;

    /// <summary>Pending gate ids, oldest first.</summary>
    public ImmutableArray<string> PendingIds { get; init; } = ImmutableArray<string>.Empty;

    public ImmutableArray<string> AlwaysPatterns { get; init; } = ImmutableArray<string>.Empty;

    public ImmutableDictionary<string, string> RejectReasons { get; init; } =
        ImmutableDictionary<string, string>.Empty.WithComparers(StringComparer.Ordinal);

    internal ImmutableArray<string> RejectReasonOrder { get; init; } = ImmutableArray<string>.Empty;

    public ImmutableDictionary<string, PermissionMachineState> Machines { get; init; } =
        ImmutableDictionary<string, PermissionMachineState>.Empty.WithComparers(StringComparer.Ordinal);

    /// <summary>Oldest pending gate id, or null when none is waiting.</summary>
    public string? OldestPendingId => PendingIds.Length == 0 ? null : PendingIds[0];

    public ApprovalGateState? FindGate(string? gateId)
    {
        if (string.IsNullOrEmpty(gateId))
        {
            return null;
        }

        for (int i = 0; i < Gates.Length; i++)
        {
            if (string.Equals(Gates[i].Id, gateId, StringComparison.Ordinal))
            {
                return Gates[i];
            }
        }

        return null;
    }

    public ApprovalGateState GetGate(string gateId) =>
        FindGate(gateId) ?? throw new KeyNotFoundException($"Unknown approval gate: {gateId}");

    private ApprovalUiState WithGates(ImmutableArray<ApprovalGateState> gates) => this with { Gates = gates };

    private ApprovalUiState AddOrReplaceGate(ApprovalGateState gate)
    {
        var builder = Gates.ToBuilder();
        for (int i = 0; i < builder.Count; i++)
        {
            if (string.Equals(builder[i].Id, gate.Id, StringComparison.Ordinal))
            {
                builder[i] = gate;
                return WithGates(builder.ToImmutable());
            }
        }

        builder.Add(gate);
        return WithGates(builder.ToImmutable());
    }

    /// <summary>Record a gate requested off-thread; it is not pending until drained.</summary>
    public ApprovalUiState AddQueuedGate(ApprovalGateState gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        return AddOrReplaceGate(gate);
    }

    /// <summary>Append a gate and arm it for routing; overflow auto-denies the oldest.</summary>
    public ApprovalUiState BeginGate(ApprovalGateState gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        ApprovalUiState next = AddOrReplaceGate(gate);
        return next.AddPending(gate.Id);
    }

    /// <summary>Add a gate id to the pending queue (deduplicated), auto-denying past the cap.</summary>
    public ApprovalUiState AddPending(string gateId)
    {
        if (string.IsNullOrEmpty(gateId) || PendingIds.Contains(gateId, StringComparer.Ordinal))
        {
            return this;
        }

        ApprovalGateState? gate = FindGate(gateId);
        if (gate is null || !gate.IsPending)
        {
            return this;
        }

        ApprovalUiState next = this with { PendingIds = PendingIds.Add(gateId) };
        while (next.PendingIds.Length > MaxPendingGates)
        {
            string dropped = next.PendingIds[0];
            var droppedGate = next.FindGate(dropped);
            if (droppedGate is null || !droppedGate.IsPending)
            {
                next = next with { PendingIds = next.PendingIds.RemoveAt(0) };
                continue;
            }

            next = next.ApplyDecision(droppedGate.Decide(ApprovalChoice.Deny), modalRejectReason: null, recordModalReason: false);
        }

        return next;
    }

    /// <summary>Replace a pending gate's editable fields (focus, reason editing buffer).</summary>
    public ApprovalUiState ReplaceGate(ApprovalGateState gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        var current = FindGate(gate.Id);
        if (current is null || !current.IsPending || !gate.IsPending)
        {
            return this;
        }

        return AddOrReplaceGate(gate);
    }

    /// <summary>Apply a decision already computed by the caller (fail closed outside).</summary>
    public ApprovalUiState DecideGate(ApprovalGateState next, string? modalRejectReason = null, bool recordModalReason = false)
    {
        ArgumentNullException.ThrowIfNull(next);
        var current = FindGate(next.Id);
        if (current is null || !current.IsPending || next.IsPending)
        {
            return this;
        }

        return ApplyDecision(next, modalRejectReason, recordModalReason);
    }

    private ApprovalUiState ApplyDecision(ApprovalGateState next, string? modalRejectReason, bool recordModalReason)
    {
        ApprovalUiState updated = AddOrReplaceGate(next);
        if (PendingIds.Contains(next.Id, StringComparer.Ordinal))
        {
            updated = updated with { PendingIds = updated.PendingIds.Remove(next.Id) };
        }

        if (next.Decision == ApprovalChoice.AlwaysAllow)
        {
            string pattern = AlwaysPatternFor(next.ToolName);
            updated = updated.RecordAlwaysPattern(pattern);
            updated = updated.SetMachine(next.Id, updated.MachineFor(next.Id) with
            {
                Stage = PermissionStage.Always,
                ConfirmedPattern = pattern,
            });
        }
        else if (next.Decision == ApprovalChoice.Deny)
        {
            if (recordModalReason && !string.IsNullOrWhiteSpace(modalRejectReason))
            {
                updated = updated.RecordRejectReason(next.Id, modalRejectReason);
            }
            else if (next.RejectReason.Length > 0)
            {
                updated = updated.RecordRejectReason(next.Id, next.RejectReason);
            }

            updated = updated.SetMachine(next.Id, updated.MachineFor(next.Id) with
            {
                Stage = PermissionStage.Reject,
                ConfirmedRejectMessage = updated.GetRejectReason(next.Id),
            });
        }

        return updated;
    }

    /// <summary>One-shot decision for a gate id (view key/click path).</summary>
    public ApprovalUiState Decide(string gateId, ApprovalChoice choice, string? reason = null)
    {
        var current = FindGate(gateId);
        if (current is null || !current.IsPending || choice == ApprovalChoice.None)
        {
            return this;
        }

        return ApplyDecision(current.Decide(choice, reason), modalRejectReason: null, recordModalReason: false);
    }

    /// <summary>
    ///     Modal commit: oldest pending gate, fail-closed coercion of unknown
    ///     choices to Deny, explicit Deny reason retained for audit/feedback.
    /// </summary>
    public ApprovalUiState CommitModalDecision(ApprovalChoice choice, string? rejectReason, out bool applied)
    {
        ApprovalUiState pruned = PruneResolvedPending();
        applied = false;
        var oldest = pruned.FindGate(pruned.OldestPendingId);
        if (oldest is null || !oldest.IsPending)
        {
            return pruned;
        }

        ApprovalChoice effective = choice is ApprovalChoice.Approve or ApprovalChoice.AlwaysAllow
            ? choice
            : ApprovalChoice.Deny;
        ApprovalGateState next = oldest.Decide(effective);
        bool explicitDeny = choice == ApprovalChoice.Deny && !string.IsNullOrWhiteSpace(rejectReason);
        applied = true;
        return pruned.ApplyDecision(next, rejectReason, recordModalReason: explicitDeny);
    }

    public ApprovalUiState PruneResolvedPending()
    {
        var builder = ImmutableArray.CreateBuilder<string>(PendingIds.Length);
        bool changed = false;
        foreach (string id in PendingIds)
        {
            var gate = FindGate(id);
            if (gate is not null && gate.IsPending)
            {
                builder.Add(id);
            }
            else
            {
                changed = true;
            }
        }

        return changed ? this with { PendingIds = builder.ToImmutable() } : this;
    }

    /// <summary>Reason recorded for a denied gate (empty when none).</summary>
    public string GetRejectReason(string? gateId) =>
        gateId is not null && RejectReasons.TryGetValue(gateId, out string? reason) ? reason : string.Empty;

    /// <summary>Deny feedback text returned to the agent.</summary>
    public string GetRejectFeedback(string? gateId) => GetRejectReason(gateId);

    private ApprovalUiState RecordRejectReason(string gateId, string reason)
    {
        string trimmed = reason.Trim();
        if (trimmed.Length == 0)
        {
            return this;
        }

        var dictionary = RejectReasons;
        var order = RejectReasonOrder;
        if (!dictionary.ContainsKey(gateId))
        {
            if (dictionary.Count >= MaxRejectReasons && order.Length > 0)
            {
                string oldest = order[0];
                dictionary = dictionary.Remove(oldest);
                order = order.RemoveAt(0);
            }

            order = order.Add(gateId);
        }

        dictionary = dictionary.SetItem(gateId, trimmed);
        return this with { RejectReasons = dictionary, RejectReasonOrder = order };
    }

    private ApprovalUiState RecordAlwaysPattern(string pattern)
    {
        if (AlwaysPatterns.Contains(pattern, StringComparer.Ordinal))
        {
            return this;
        }

        ImmutableArray<string> next = AlwaysPatterns.Add(pattern);
        if (next.Length > MaxAlwaysPatterns)
        {
            next = next.RemoveAt(0);
        }

        return this with { AlwaysPatterns = next };
    }

    private static string AlwaysPatternFor(string? toolName) =>
        (string.IsNullOrWhiteSpace(toolName) ? "?" : toolName.Trim()) + ":*";

    private PermissionMachineState MachineFor(string? gateId) =>
        gateId is not null && Machines.TryGetValue(gateId, out PermissionMachineState? machine)
            ? machine
            : new PermissionMachineState();

    private ApprovalUiState SetMachine(string gateId, PermissionMachineState machine) =>
        this with { Machines = Machines.SetItem(gateId, machine) };

    public PermissionStage GateStage(string gateId) => MachineFor(gateId).Stage;

    public ApprovalUiState RequestAlwaysStage(string gateId, out bool changed)
    {
        PermissionMachineState machine = MachineFor(gateId);
        changed = machine.Stage == PermissionStage.Permission;
        return changed
            ? SetMachine(gateId, machine with { Stage = PermissionStage.Always })
            : this;
    }

    public ApprovalUiState RequestRejectStage(string gateId, out bool changed)
    {
        PermissionMachineState machine = MachineFor(gateId);
        changed = machine.Stage != PermissionStage.Reject;
        return changed
            ? SetMachine(gateId, machine with { Stage = PermissionStage.Reject })
            : this;
    }

    public ApprovalUiState CancelStage(string gateId)
    {
        PermissionMachineState machine = MachineFor(gateId);
        return machine.Stage == PermissionStage.Permission
            ? this
            : SetMachine(gateId, machine with { Stage = PermissionStage.Permission });
    }

    /// <summary>Scoped pattern lines shown at the always-stage (stored first, then candidate).</summary>
    public ImmutableArray<string> PermissionAlwaysLines(string? toolName)
    {
        string candidate = AlwaysPatternFor(toolName);
        if (AlwaysPatterns.Contains(candidate, StringComparer.Ordinal))
        {
            return AlwaysPatterns;
        }

        return AlwaysPatterns.Add(candidate);
    }
}

/// <summary>Renderer-neutral message union folded by <see cref="ApprovalReducer" />.</summary>
public abstract record ApprovalMsg
{
    public sealed record QueueGate(ApprovalGateState Gate) : ApprovalMsg;

    public sealed record BeginGate(ApprovalGateState Gate) : ApprovalMsg;

    public sealed record AddPending(string GateId) : ApprovalMsg;

    public sealed record ReplaceGate(ApprovalGateState Gate) : ApprovalMsg;

    public sealed record DecideGate(ApprovalGateState Gate) : ApprovalMsg;

    public sealed record CommitModal(ApprovalChoice Choice, string? RejectReason) : ApprovalMsg;

    public sealed record RequestAlwaysStage(string GateId) : ApprovalMsg;

    public sealed record RequestRejectStage(string GateId) : ApprovalMsg;

    public sealed record CancelStage(string GateId) : ApprovalMsg;

    public sealed record PruneResolved : ApprovalMsg;

    public sealed record Replace(ApprovalUiState State) : ApprovalMsg;
}

/// <summary>Pure fold for <see cref="ApprovalUiState" />.</summary>
public static class ApprovalReducer
{
    public static ApprovalUiState Reduce(ApprovalUiState state, ApprovalMsg msg)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(msg);

        return msg switch
        {
            ApprovalMsg.QueueGate q => state.AddQueuedGate(q.Gate),
            ApprovalMsg.BeginGate b => state.BeginGate(b.Gate),
            ApprovalMsg.AddPending p => state.AddPending(p.GateId),
            ApprovalMsg.ReplaceGate r => state.ReplaceGate(r.Gate),
            ApprovalMsg.DecideGate d => state.DecideGate(d.Gate),
            ApprovalMsg.CommitModal m => state.CommitModalDecision(m.Choice, m.RejectReason, out _),
            ApprovalMsg.RequestAlwaysStage a => state.RequestAlwaysStage(a.GateId, out _),
            ApprovalMsg.RequestRejectStage j => state.RequestRejectStage(j.GateId, out _),
            ApprovalMsg.CancelStage c => state.CancelStage(c.GateId),
            ApprovalMsg.PruneResolved => state.PruneResolvedPending(),
            ApprovalMsg.Replace replace => replace.State,
            _ => state,
        };
    }
}
