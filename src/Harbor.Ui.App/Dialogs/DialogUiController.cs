using Harbor.Ui.App.State;

namespace Harbor.Ui.App.Dialogs;

/// <summary>
///     Renderer-neutral dialog form controller. Owns <see cref="DialogUiState" />
///     locally or folds every transition into the shared
///     <see cref="HarborUiStore" /> through <see cref="HarborAppMsg.Dialog" />.
/// </summary>
public sealed class DialogUiController
{
    private readonly Lock _gate = new();
    private HarborUiStore? _store;
    private DialogUiState _local = DialogUiState.Hidden;

    public DialogUiController()
    {
    }

    public DialogUiController(HarborUiStore store)
    {
        Store = store ?? throw new ArgumentNullException(nameof(store));
    }

    /// <summary>Optional shared store; when set the dialog slice is store-backed.</summary>
    public HarborUiStore? Store
    {
        get => _store;
        set
        {
            lock (_gate)
            {
                if (_store is not null)
                {
                    _local = _store.State.Dialog;
                }

                _store = value;
                if (_store is not null && _local.Visible)
                {
                    _ = _store.Dispatch(new HarborAppMsg.Dialog(new DialogMsg.Replace(_local)));
                }
            }
        }
    }

    public DialogUiState State => _store?.State.Dialog ?? Volatile.Read(ref _local);

    public bool Visible => State.Visible;

    public void Dispatch(DialogMsg msg)
    {
        ArgumentNullException.ThrowIfNull(msg);
        lock (_gate)
        {
            DialogUiState before = State;
            DialogUiState next = DialogReducer.Reduce(before, msg);
            if (ReferenceEquals(before, next))
            {
                return;
            }

            if (_store is not null)
            {
                _ = _store.Dispatch(new HarborAppMsg.Dialog(msg));
            }
            else
            {
                Volatile.Write(ref _local, next);
            }
        }
    }

    public void Replace(DialogUiState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Dispatch(new DialogMsg.Replace(state));
    }

    public void OpenAlert(string title, string message, string okLabel = "OK") =>
        Dispatch(new DialogMsg.Alert(title, message, okLabel));

    public void OpenConfirm(string title, string message, string okLabel = "OK", string cancelLabel = "Cancel") =>
        Dispatch(new DialogMsg.Confirm(title, message, okLabel, cancelLabel));

    public void OpenPrompt(string title, string message, string defaultValue = "", string okLabel = "OK", string cancelLabel = "Cancel") =>
        Dispatch(new DialogMsg.Prompt(title, message, defaultValue, okLabel, cancelLabel));

    public void OpenSelect(
        string title,
        string message,
        IReadOnlyList<string> options,
        int selectedIndex = 0,
        string okLabel = "OK",
        string cancelLabel = "Cancel") =>
        Dispatch(new DialogMsg.Select(title, message, [.. options], selectedIndex, okLabel, cancelLabel));

    public void OpenRadio(
        string title,
        string message,
        IReadOnlyList<string> options,
        int selectedIndex = 0,
        string okLabel = "OK",
        string cancelLabel = "Cancel") =>
        Dispatch(new DialogMsg.Radio(title, message, [.. options], selectedIndex, okLabel, cancelLabel));

    public void OpenMultiline(string title, string message, string defaultValue = "", string okLabel = "OK", string cancelLabel = "Cancel") =>
        Dispatch(new DialogMsg.Multiline(title, message, defaultValue, okLabel, cancelLabel));

    public void OpenApproval(
        string? toolName,
        string? detail,
        string? diffText = null,
        string? filePath = null,
        int selectedIndex = 0,
        string okLabel = "Confirm",
        string cancelLabel = "Cancel") =>
        Dispatch(new DialogMsg.Approval(toolName, detail, diffText, filePath, selectedIndex, okLabel, cancelLabel));

    public void Dismiss() => Dispatch(new DialogMsg.Dismiss());

    public void CycleFocus(bool forward) => Dispatch(new DialogMsg.CycleFocus(forward));

    public void AppendInput(string text) => Dispatch(new DialogMsg.AppendInput(text));

    public void BackspaceInput() => Dispatch(new DialogMsg.BackspaceInput());

    public void MoveSelection(int delta) => Dispatch(new DialogMsg.MoveSelection(delta));

    public void MoveSelectionTo(int index) => Dispatch(new DialogMsg.MoveSelectionTo(index));

    public void EditorInsertChar(char c) => Dispatch(new DialogMsg.EditorInsertChar(c));

    public void EditorInsertText(string text) => Dispatch(new DialogMsg.EditorInsertText(text));

    public void EditorInsertNewline() => Dispatch(new DialogMsg.EditorInsertNewline());

    public void EditorBackspace() => Dispatch(new DialogMsg.EditorBackspace());

    public void EditorDeleteForward() => Dispatch(new DialogMsg.EditorDeleteForward());

    public void EditorMoveLeft() => Dispatch(new DialogMsg.EditorMoveLeft());

    public void EditorMoveRight() => Dispatch(new DialogMsg.EditorMoveRight());

    public void EditorMoveUp() => Dispatch(new DialogMsg.EditorMoveUp());

    public void EditorMoveDown() => Dispatch(new DialogMsg.EditorMoveDown());

    public void EditorMoveToLineStart() => Dispatch(new DialogMsg.EditorMoveToLineStart());

    public void EditorMoveToLineEnd() => Dispatch(new DialogMsg.EditorMoveToLineEnd());
}
