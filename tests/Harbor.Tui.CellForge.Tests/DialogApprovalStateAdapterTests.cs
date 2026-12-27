using System.Text;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Ui.App.State;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
///     ADR-088 S8: CellForge widgets are thin adapters over Harbor.Ui.App
///     slices; store-backed overlays/routers fold into the shared HarborUiState
///     while standalone construction keeps the existing behavior.
/// </summary>
public class DialogApprovalStateAdapterTests
{
    [Test]
    public async Task DialogOverlay_StoreBacked_FoldsShowSelectMoveAndDismiss()
    {
        var store = HarborAppReducer.CreateStore();
        var dialog = new DialogOverlay(store);
        dialog.ShowSelect("Pick", "Choose", ["a", "b", "c"], selectedIndex: 1);

        await Assert.That(store.State.Dialog.Visible).IsTrue();
        await Assert.That(store.State.Dialog.Kind).IsEqualTo(DialogUiKind.Select);
        await Assert.That(store.State.Dialog.SelectedIndex).IsEqualTo(1);

        _ = dialog.HandleKey(Keys.SpecialKey(ConsoleKey.DownArrow));
        await Assert.That(store.State.Dialog.SelectedIndex).IsEqualTo(2);
        await Assert.That(dialog.SelectedOption).IsEqualTo("c");

        _ = dialog.HandleKey(Keys.SpecialKey(ConsoleKey.Escape));
        await Assert.That(store.State.Dialog.Visible).IsFalse();
    }

    [Test]
    public async Task ApprovalGateRouter_StoreBacked_ProjectsPendingAndDecision()
    {
        var store = HarborAppReducer.CreateStore();
        var panel = new ChatTimelinePanel("chat", 40, 6);
        var router = new ApprovalGateRouter(panel, new StatusViewModel()) { Store = store };

        var gate = router.BeginApprovalGate("bash", "ls -la");
        await Assert.That(store.State.Approval.OldestPendingId).IsEqualTo(gate.Id);
        await Assert.That(store.State.Approval.GetGate(gate.Id).IsPending).IsTrue();

        await Assert.That(router.TryRouteApprovalKey(KeyEvent.Char(new Rune('y')))).IsTrue();
        await Assert.That(store.State.Approval.GetGate(gate.Id).Decision).IsEqualTo(ApprovalChoice.Approve);
        await Assert.That(store.State.Approval.PendingIds).IsEmpty();
    }

    [Test]
    public async Task QuestionFormView_PublishesFocusAndTabSelectionToState()
    {
        var state = QuestionFormState.Create(2);
        var form = new QuestionFormView(
            [
                new QuestionItem("q1", "First?", [new("a")]),
                new QuestionItem("q2", "Second?", [new("b")]),
            ],
            () => state,
            next => state = next);

        form.OnFocusChanged(true);
        await Assert.That(state.Focused).IsTrue();

        await Assert.That(form.HandleKey(KeyEvent.Simple(KeyCode.Tab))).IsTrue();
        await Assert.That(state.SelectedQuestion).IsEqualTo(1);
        await Assert.That(form.SelectedQuestion).IsEqualTo(1);
    }
}
