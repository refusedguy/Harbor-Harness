using Harbor.Abstractions.Permissions;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Ui.App.Dialogs;
using Harbor.Ui.App.State;

namespace Harbor.Tui.CellForge.Host;

/// <summary>
///     Интерактивный permission-prompt CellForge REPL'а: подменяет
///     fail-closed deny у <c>PermissionService</c> на карточку
///     <see cref="Harbor.Tui.CellForge.Widgets.ApprovalGateView" /> в
///     таймлайне и ожидание y/n/a. Description/mapping live in the shared
///     <see cref="PermissionAskFlow" />; this adapter wires the bridge and
///     coordinator only.
/// </summary>
internal sealed class CellForgePermissionAsker(
    Func<ChatScreenBridge> bridge,
    IApprovalCoordinator coordinator)
{
    public async Task<PermissionResponse> AskAsync(PermissionRequest request, CancellationToken ct)
    {
        var gate = bridge().RequestApprovalGate(request.Permission, PermissionAskFlow.Describe(request), request.InvocationId, request.Generation);
        if (request.InvocationId is null)
        {
            coordinator.RegisterGate(gate.Id);
        }
        else
        {
            coordinator.RegisterGate(gate.Id, request.InvocationId, request.Generation);
        }

        var outcome = await coordinator.WaitForDecisionAsync(gate.Id, ct).ConfigureAwait(false);
        if (outcome.IsFailure)
        {
            // #1508: "cancelled" — cancel won: fail closed and resolve the card
            // visually so it does not linger as pending.
            gate.TryDecide(ApprovalChoice.Deny);
            return PermissionAskFlow.Deny();
        }

        return PermissionAskFlow.Map(outcome.Value);
    }

    /// <summary>One-line request target shared with the plain fallback.</summary>
    internal static string Describe(PermissionRequest request) => PermissionAskFlow.Describe(request);
}
