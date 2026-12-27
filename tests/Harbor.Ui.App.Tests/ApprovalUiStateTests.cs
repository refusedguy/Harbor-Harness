using System.Collections.Immutable;
using Harbor.Abstractions.Permissions;
using Harbor.Ui.App.Dialogs;
using Harbor.Ui.App.State;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Ui.App.Tests;

/// <summary>
///     ADR-088 S8: approval-gate state, reducer, stage machines, diff
///     navigation and controller live in Harbor.Ui.App; decisions stay one-shot
///     and fail closed with coordinator stamping and store projection.
/// </summary>
public sealed class ApprovalUiStateTests
{
    private sealed class RecordingCoordinator : IApprovalCoordinator
    {
        public List<(string GateId, string? InvocationId, int Generation, ApprovalResolution Resolution)> Decisions { get; } = [];

        public void RegisterGate(string gateId)
        {
        }

        public void RegisterGate(string gateId, string invocationId, int generation)
        {
        }

        public ApprovalDecisionDisposition DecideApproval(string gateId, ApprovalResolution decision)
        {
            Decisions.Add((gateId, null, 0, decision));
            return ApprovalDecisionDisposition.Accepted;
        }

        public ApprovalDecisionDisposition DecideApproval(
            string gateId, string invocationId, int generation, ApprovalResolution decision)
        {
            Decisions.Add((gateId, invocationId, generation, decision));
            return ApprovalDecisionDisposition.Accepted;
        }

        public Task<CSharpFunctionalExtensions.Result<ApprovalResolution>> WaitForDecisionAsync(
            string gateId, CancellationToken ct) =>
            throw new NotSupportedException();

        public void RequestCancel(Harbor.Abstractions.Agents.IAgentRunner agent)
        {
        }

        public long BeginApprovalScope() => 0;

        public bool TryCommitApproval(long scope, string invocationId, int generation) => true;

        public void CompleteInvocation(string invocationId)
        {
        }
    }

    [Test]
    public async Task BeginGate_IsPending_OldestFirst_AndOneShotDecide()
    {
        ApprovalUiState state = ApprovalUiState.Empty;
        ApprovalGateState first = ApprovalGateFactory.Create("bash", "rm -rf build", "inv-1", 1);
        ApprovalGateState second = ApprovalGateFactory.Create("edit", "patch", null, 1);

        state = ApprovalReducer.Reduce(state, new ApprovalMsg.BeginGate(first));
        state = ApprovalReducer.Reduce(state, new ApprovalMsg.BeginGate(second));

        await Assert.That(state.PendingIds.Length).IsEqualTo(2);
        await Assert.That(state.OldestPendingId).IsEqualTo(first.Id);

        state = ApprovalReducer.Reduce(state, new ApprovalMsg.DecideGate(first.Decide(ApprovalChoice.Approve)));
        await Assert.That(state.GetGate(first.Id).Decision).IsEqualTo(ApprovalChoice.Approve);
        await Assert.That(state.OldestPendingId).IsEqualTo(second.Id);

        ApprovalUiState late = ApprovalReducer.Reduce(
            state, new ApprovalMsg.DecideGate(state.GetGate(first.Id).Decide(ApprovalChoice.Deny)));
        await Assert.That(late.GetGate(first.Id).Decision).IsEqualTo(ApprovalChoice.Approve);
    }

    [Test]
    public async Task PendingOverflow_AutoDeniesOldest_FailClosed()
    {
        ApprovalUiState state = ApprovalUiState.Empty;
        var gates = new List<ApprovalGateState>();
        for (int i = 0; i < ApprovalUiState.MaxPendingGates + 1; i++)
        {
            ApprovalGateState gate = ApprovalGateFactory.Create("bash", "cmd " + i, "inv-" + i, 1);
            gates.Add(gate);
            state = ApprovalReducer.Reduce(state, new ApprovalMsg.BeginGate(gate));
        }

        await Assert.That(state.PendingIds.Length).IsEqualTo(ApprovalUiState.MaxPendingGates);
        await Assert.That(state.GetGate(gates[0].Id).Decision).IsEqualTo(ApprovalChoice.Deny);
        await Assert.That(state.GetGate(gates[1].Id).IsPending).IsTrue();
        await Assert.That(state.OldestPendingId).IsEqualTo(gates[1].Id);
    }

    [Test]
    public async Task CommitModal_DenyReason_TrimsAndRecords_ButNoneCoercionDoesNot()
    {
        ApprovalUiState state = ApprovalUiState.Empty;
        ApprovalGateState gate = ApprovalGateFactory.Create("bash", "rm -rf /", null, 1);
        state = ApprovalReducer.Reduce(state, new ApprovalMsg.BeginGate(gate));

        ApprovalUiState decided = ApprovalReducer.Reduce(state, new ApprovalMsg.CommitModal(ApprovalChoice.Deny, "  too risky  "));
        await Assert.That(decided.GetGate(gate.Id).Decision).IsEqualTo(ApprovalChoice.Deny);
        await Assert.That(decided.GetRejectReason(gate.Id)).IsEqualTo("too risky");
        await Assert.That(decided.GetRejectFeedback(gate.Id)).IsEqualTo("too risky");

        ApprovalUiState second = ApprovalUiState.Empty;
        ApprovalGateState other = ApprovalGateFactory.Create("bash", "ls", null, 1);
        second = ApprovalReducer.Reduce(second, new ApprovalMsg.BeginGate(other));
        ApprovalUiState coerced = ApprovalReducer.Reduce(second, new ApprovalMsg.CommitModal(ApprovalChoice.None, "ignored"));
        await Assert.That(coerced.GetGate(other.Id).Decision).IsEqualTo(ApprovalChoice.Deny);
        await Assert.That(coerced.GetRejectReason(other.Id)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task AlwaysAllow_RecordsScopedPattern_Bounded()
    {
        ApprovalUiState state = ApprovalUiState.Empty;
        ApprovalGateState gate = ApprovalGateFactory.Create("bash", "cmd", null, 1);
        state = ApprovalReducer.Reduce(state, new ApprovalMsg.BeginGate(gate));
        state = ApprovalReducer.Reduce(state, new ApprovalMsg.DecideGate(gate.Decide(ApprovalChoice.AlwaysAllow)));

        await Assert.That(state.AlwaysPatterns.Any(pattern => pattern == "bash:*")).IsTrue();
        await Assert.That(state.PermissionAlwaysLines("bash").Any(pattern => pattern == "bash:*")).IsTrue();
        await Assert.That(state.GateStage(gate.Id)).IsEqualTo(PermissionStage.Always);
    }

    [Test]
    public async Task ThreeStageMachine_RequestConfirmCancel()
    {
        ApprovalUiState state = ApprovalUiState.Empty;
        state = state.RequestAlwaysStage("g1", out bool always);
        await Assert.That(always).IsTrue();
        await Assert.That(state.GateStage("g1")).IsEqualTo(PermissionStage.Always);
        await Assert.That(state.RequestAlwaysStage("g1", out bool again)).IsSameReferenceAs(state);
        await Assert.That(again).IsFalse();

        state = state.CancelStage("g1");
        await Assert.That(state.GateStage("g1")).IsEqualTo(PermissionStage.Permission);

        state = state.RequestRejectStage("g1", out bool reject);
        await Assert.That(reject).IsTrue();
        await Assert.That(state.GateStage("g1")).IsEqualTo(PermissionStage.Reject);
        await Assert.That(state.RequestRejectStage("g1", out bool rejectAgain)).IsSameReferenceAs(state);
        await Assert.That(rejectAgain).IsFalse();
    }

    [Test]
    public async Task ReasonEditing_AppendBackspaceCancel_IsPureAndTrimmedOnDeny()
    {
        ApprovalGateState gate = ApprovalGateFactory.Create("bash", "rm", null, 1);
        ApprovalGateState editing = gate.BeginReasonEntry();
        await Assert.That(editing.EditingReason).IsTrue();
        editing = editing.AppendReason("no").AppendReason("t");
        editing = editing.BackspaceReason().AppendReason("!");
        editing = editing.Decide(ApprovalChoice.Deny, editing.ReasonInput);
        await Assert.That(editing.Decision).IsEqualTo(ApprovalChoice.Deny);
        await Assert.That(editing.RejectReason).IsEqualTo("not!");
        await Assert.That(editing.EditingReason).IsFalse();

        ApprovalGateState cancelled = gate.BeginReasonEntry().AppendReason("x").CancelReasonEntry();
        await Assert.That(cancelled.IsPending).IsTrue();
        await Assert.That(cancelled.EditingReason).IsFalse();
        await Assert.That(cancelled.ReasonInput).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task PermissionPresentation_FormatAlwaysLines_CapsRows()
    {
        var lines = PermissionPresentation.FormatAlwaysLines(["bash:*", "edit:*", "read:*"], max: 2);
        await Assert.That(lines.Count).IsEqualTo(2);
        await Assert.That(lines[0]).IsEqualTo("bash:*");
        await Assert.That(PermissionPresentation.FormatAlwaysLines(null)).IsEmpty();
    }

    [Test]
    public async Task DiffNavigation_Table_MapsOnlyScrollActions()
    {
        await Assert.That(ApprovalDiffNavigation.TryCreateMessage(ChatAction.ScrollDownLine, out HarborAppMsg? down)).IsTrue();
        await Assert.That(down).IsTypeOf<HarborAppMsg.KeyInput>();
        await Assert.That(ApprovalDiffNavigation.TryCreateMessage(ChatAction.ScrollUpLine, out HarborAppMsg? up)).IsTrue();
        await Assert.That(up).IsTypeOf<HarborAppMsg.KeyInput>();
        await Assert.That(ApprovalDiffNavigation.TryCreateMessage(ChatAction.Submit, out _)).IsFalse();
    }

    [Test]
    public async Task Controller_StampsCoordinator_WithMatchingTuple_AndRecordsDeferredDrain()
    {
        var coordinator = new RecordingCoordinator();
        var controller = new ApprovalGateController { Coordinator = coordinator };
        ApprovalGateState gate = ApprovalGateFactory.Create("bash", "rm -rf /", "inv-7", 2);

        controller.QueueGate(gate);
        await Assert.That(controller.OldestPendingId).IsNull();
        ImmutableArray<string> drained = controller.DrainQueued();
        await Assert.That(drained.Length).IsEqualTo(1);
        await Assert.That(controller.OldestPendingId).IsEqualTo(gate.Id);

        await Assert.That(controller.Decide(gate.Id, ApprovalChoice.AlwaysAllow)).IsTrue();
        await Assert.That(coordinator.Decisions.Single().GateId).IsEqualTo(gate.Id);
        await Assert.That(coordinator.Decisions.Single().InvocationId).IsEqualTo("inv-7");
        await Assert.That(coordinator.Decisions.Single().Generation).IsEqualTo(2);
        await Assert.That(coordinator.Decisions.Single().Resolution).IsEqualTo(new ApprovalResolution(true, true));
        await Assert.That(controller.Decide(gate.Id, ApprovalChoice.Deny)).IsFalse();
    }

    [Test]
    public async Task Controller_LegacyUnboundGate_UsesGateOnlyStamp()
    {
        var coordinator = new RecordingCoordinator();
        var controller = new ApprovalGateController { Coordinator = coordinator };
        ApprovalGateState gate = ApprovalGateFactory.Create("bash", "ls", null, 1);
        controller.BeginGate(gate);

        await Assert.That(controller.CommitModalDecision(ApprovalChoice.Deny, "no")).IsTrue();
        var stamp = coordinator.Decisions.Single();
        await Assert.That(stamp.InvocationId).IsNull();
        await Assert.That(stamp.Resolution).IsEqualTo(new ApprovalResolution(false, false));
        await Assert.That(controller.GetRejectReason(gate.Id)).IsEqualTo("no");
    }

    [Test]
    public async Task Controller_StoreBacked_FoldsIntoHarborUiState_AndSurvivesStoreAttach()
    {
        var controller = new ApprovalGateController();
        ApprovalGateState gate = ApprovalGateFactory.Create("bash", "cmd", "inv-1", 1);
        controller.BeginGate(gate);
        var store = HarborAppReducer.CreateStore();
        controller.Store = store;

        await Assert.That(store.State.Approval.OldestPendingId).IsEqualTo(gate.Id);
        await Assert.That(controller.CommitModalDecision(ApprovalChoice.Approve)).IsTrue();
        await Assert.That(store.State.Approval.GetGate(gate.Id).Decision).IsEqualTo(ApprovalChoice.Approve);
        await Assert.That(store.State.Approval.PendingIds).IsEmpty();
    }

}
