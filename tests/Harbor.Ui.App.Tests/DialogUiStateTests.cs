using Harbor.Ui.App.Dialogs;
using Harbor.Ui.App.State;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Ui.App.Tests;

/// <summary>
///     ADR-088 S8: dialog form state, validation, focus/selection/editor
///     transitions and approval-modal parsing live in Harbor.Ui.App.
/// </summary>
public sealed class DialogUiStateTests
{
    private static DialogUiState Step(DialogUiState state, DialogMsg msg) => DialogReducer.Reduce(state, msg);

    [Test]
    public async Task ShowSelect_ClampsInitial_AndEmptyThrows()
    {
        DialogUiState state = DialogUiState.CreateSelect("Pick", "Choose", ["a", "b", "c"], selectedIndex: 9);
        await Assert.That(state.Visible).IsTrue();
        await Assert.That(state.Kind).IsEqualTo(DialogUiKind.Select);
        await Assert.That(state.SelectedIndex).IsEqualTo(2);
        await Assert.That(state.Options[state.SelectedIndex]).IsEqualTo("c");

        await Assert.That(() => DialogUiState.CreateSelect("T", "m", []))
            .Throws<ArgumentException>();
        await Assert.That(() => DialogUiState.CreateRadio("T", "m", []))
            .Throws<ArgumentException>();
    }

    [Test]
    public async Task Select_MovesClamp_RadioWraps_EdgeJumps()
    {
        DialogUiState select = DialogUiState.CreateSelect("T", "m", ["a", "b", "c"]);
        for (int i = 0; i < 5; i++)
        {
            select = Step(select, new DialogMsg.MoveSelection(1));
        }

        await Assert.That(select.SelectedIndex).IsEqualTo(2);
        select = Step(select, new DialogMsg.MoveSelectionTo(0));
        await Assert.That(select.SelectedIndex).IsEqualTo(0);

        DialogUiState radio = DialogUiState.CreateRadio("T", "m", ["yes", "no", "maybe"]);
        radio = Step(radio, new DialogMsg.MoveSelection(-1));
        await Assert.That(radio.SelectedIndex).IsEqualTo(2);
        radio = Step(radio, new DialogMsg.MoveSelection(1));
        await Assert.That(radio.SelectedIndex).IsEqualTo(0);
        radio = Step(radio, new DialogMsg.MoveSelectionTo(9));
        await Assert.That(radio.SelectedIndex).IsEqualTo(2);
    }

    [Test]
    public async Task Prompt_TypesAndBackspaces_FocusCycles_AndDismissKeepsHidden()
    {
        DialogUiState state = DialogUiState.CreatePrompt("Auth", "Key:", "seed");
        state = Step(state, new DialogMsg.AppendInput("a"));
        await Assert.That(state.Input).IsEqualTo("seeda");
        state = Step(state, new DialogMsg.BackspaceInput());
        await Assert.That(state.Input).IsEqualTo("seed");

        state = Step(state, new DialogMsg.CycleFocus(Forward: true));
        await Assert.That(state.FocusedButtonIndex).IsEqualTo(1);
        state = Step(state, new DialogMsg.CycleFocus(Forward: true));
        await Assert.That(state.FocusedButtonIndex).IsEqualTo(0);

        state = Step(state, new DialogMsg.Dismiss());
        await Assert.That(state.Visible).IsFalse();
    }

    [Test]
    public async Task MultilineEditor_Types_LineMoves_Delete_AndSurrogates()
    {
        DialogUiState state = DialogUiState.CreateMultiline("Notes", "Edit:", "one\ntwo");
        await Assert.That(state.Editor.LineCount).IsEqualTo(2);
        await Assert.That(state.Editor.Cursor).IsEqualTo("one\ntwo".Length);

        state = Step(state, new DialogMsg.EditorMoveUp());
        await Assert.That(state.Editor.Cursor).IsEqualTo(3);
        state = Step(state, new DialogMsg.EditorMoveToLineStart());
        await Assert.That(state.Editor.Cursor).IsEqualTo(0);
        state = Step(state, new DialogMsg.EditorMoveToLineEnd());
        await Assert.That(state.Editor.Cursor).IsEqualTo(3);
        state = Step(state, new DialogMsg.EditorInsertNewline());
        await Assert.That(state.Editor.LineCount).IsEqualTo(3);
        state = Step(state, new DialogMsg.EditorBackspace());
        await Assert.That(state.Editor.Text).IsEqualTo("one\ntwo");
        state = Step(state, new DialogMsg.EditorMoveRight());
        state = Step(state, new DialogMsg.EditorDeleteForward());
        await Assert.That(state.Editor.Text).IsEqualTo("one\nwo");

        DialogUiState astral = DialogUiState.CreateMultiline("N", "m");
        astral = Step(astral, new DialogMsg.EditorInsertChar('\uD83D'));
        astral = Step(astral, new DialogMsg.EditorInsertChar('\uDE00'));
        await Assert.That(astral.Editor.Text).IsEqualTo("😀");
        astral = Step(astral, new DialogMsg.EditorBackspace());
        await Assert.That(astral.Editor.Text).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task ApprovalModal_ParsesCappedDiff_SanitizesTool_AndMapsChoices()
    {
        DialogUiState state = DialogUiState.CreateApproval(
            "  ",
            "run rm?",
            "--- a/main.cs\n+++ b/main.cs\n@@ -1,2 +1,2 @@\n-gone\n+added-line\n context\n\\ No newline\n+extra1\n+extra2\n+extra3\n+extra4",
            "main.cs",
            selectedIndex: 9);

        await Assert.That(state.Kind).IsEqualTo(DialogUiKind.Approval);
        await Assert.That(state.ApprovalTool).IsEqualTo("?");
        await Assert.That(state.SelectedIndex).IsEqualTo(2);
        await Assert.That(state.SelectedApproval).IsEqualTo(ApprovalChoice.Deny);
        await Assert.That(state.ApprovalDiff.Length).IsEqualTo(DialogUiState.MaxApprovalDiffRows);
        await Assert.That(state.ApprovalDiff[0].Kind).IsEqualTo(DialogUiDiffKind.Context);
        await Assert.That(state.ApprovalDiff[1].Kind).IsEqualTo(DialogUiDiffKind.Removed);
        await Assert.That(state.ApprovalDiff[1].Text).IsEqualTo("gone");
        await Assert.That(state.ApprovalDiff[2].Kind).IsEqualTo(DialogUiDiffKind.Added);
        await Assert.That(state.ApprovalFilePath).IsEqualTo("main.cs");

        state = Step(state, new DialogMsg.MoveSelection(-1));
        await Assert.That(state.SelectedApproval).IsEqualTo(ApprovalChoice.AlwaysAllow);
        state = Step(state, new DialogMsg.EditorInsertText("why"));
        await Assert.That(state.ApprovalReason).IsEqualTo("why");
    }

    [Test]
    public async Task Controller_StoreBacked_FoldsDialogSlice()
    {
        var store = HarborAppReducer.CreateStore();
        var controller = new DialogUiController(store);
        controller.OpenAlert("Hello", "world");
        await Assert.That(store.State.Dialog.Visible).IsTrue();
        await Assert.That(store.State.Dialog.Kind).IsEqualTo(DialogUiKind.Alert);

        controller.OpenSelect("T", "m", ["a", "b"], 1);
        await Assert.That(store.State.Dialog.SelectedIndex).IsEqualTo(1);
        controller.Dismiss();
        await Assert.That(store.State.Dialog.Visible).IsFalse();
    }

    [Test]
    public async Task Controller_Detached_KeepsLocalSnapshot()
    {
        var controller = new DialogUiController();
        controller.OpenPrompt("T", "m", "seed");
        controller.AppendInput("!");
        await Assert.That(controller.State.Input).IsEqualTo("seed!");

        var store = HarborAppReducer.CreateStore();
        controller.Store = store;
        await Assert.That(store.State.Dialog.Input).IsEqualTo("seed!");
        controller.BackspaceInput();
        await Assert.That(store.State.Dialog.Input).IsEqualTo("seed");
    }
}
