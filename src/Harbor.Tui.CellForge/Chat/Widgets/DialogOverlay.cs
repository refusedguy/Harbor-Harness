using System.Collections.Immutable;
using Harbor.Ui.App.Dialogs;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Widgets;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Modal dialog kind. Drives button layout and default Enter behaviour.
/// The form state itself lives in the renderer-neutral
/// <see cref="DialogUiState" /> (ADR-088 S8); this enum is the CellForge paint
/// vocabulary mapped 1:1 onto <see cref="DialogUiKind" />.
/// </summary>
public enum DialogKind
{
    Alert,
    Confirm,
    Prompt,
    /// <summary>Single-column option list.</summary>
    Select,
    /// <summary>Single-row mutually-exclusive options.</summary>
    Radio,
    /// <summary>Multiline text field.</summary>
    Multiline,
    /// <summary>Approval modal: fixed choice row + reject-reason editor + diff preview.</summary>
    Approval,
}

/// <summary>One button on a <see cref="DialogOverlay"/>.</summary>
public sealed record DialogButton(string Label, string Id);

/// <summary>
/// Cell-native modal dialog overlay (CellForge EPIC H). Thin paint/hit/key
/// adapter over <see cref="DialogUiController" />: state, validation,
/// selection and editing transitions live in Harbor.Ui.App.
/// </summary>
public sealed partial class DialogOverlay
{
    public const int MinWidth = 20;
    public const int MaxWidth = 72;
    public const int MinHeight = 5;
    public const int MaxHeight = 18;
    /// <summary>Max option rows a select dialog reserves (the list scrolls past this).</summary>
    public const int MaxSelectRows = DialogUiState.MaxSelectRows;
    /// <summary>Max editor rows a multiline dialog reserves (extra lines clip).</summary>
    public const int MaxMultilineRows = DialogUiState.MaxMultilineRows;
    /// <summary>Max diff preview rows an approval modal reserves (extra lines clip).</summary>
    public const int MaxApprovalDiffRows = DialogUiState.MaxApprovalDiffRows;
    /// <summary>Max reason rows an approval modal reserves (extra lines clip).</summary>
    public const int MaxApprovalReasonRows = DialogUiState.MaxApprovalReasonRows;
    private const int Padding = 1;
    private const int ButtonRowHeight = 2;
    private const int SelectPageRows = DialogUiState.SelectPageRows;

    /// <summary>Fixed choice labels of an approval modal (radio order = <see cref="ApprovalChoice"/> order).</summary>
    public static readonly IReadOnlyList<string> ApprovalChoices = DialogUiState.ApprovalChoiceLabels;

    private const string ApprovalReasonCaption = "reject reason (deny only):";

    private readonly DialogUiController _controller;
    private readonly DialogMultilineInput _editor;
    private readonly DialogSelectList _selectCache = new();
    private readonly DialogRadioGroup _radioCache = new();
    private ImmutableArray<string> _lastSelectOptions = ImmutableArray<string>.Empty;
    private ImmutableArray<string> _lastRadioOptions = ImmutableArray<string>.Empty;

    public DialogOverlay()
    {
        _controller = new DialogUiController();
        _editor = new DialogMultilineInput(() => State);
    }

    /// <summary>Store-backed overlay over the shared dialog slice.</summary>
    public DialogOverlay(Harbor.UiStore store)
    {
        _controller = new DialogUiController(store);
        _editor = new DialogMultilineInput(() => State);
    }

    private DialogUiState State => _controller.State;

    private DialogKind _kind => State.Kind switch
    {
        DialogUiKind.Alert => DialogKind.Alert,
        DialogUiKind.Confirm => DialogKind.Confirm,
        DialogUiKind.Prompt => DialogKind.Prompt,
        DialogUiKind.Select => DialogKind.Select,
        DialogUiKind.Radio => DialogKind.Radio,
        DialogUiKind.Multiline => DialogKind.Multiline,
        _ => DialogKind.Approval,
    };

    private string _title => State.Title;

    private string _message => State.Message;

    private string _input => State.Input;

    private string _approvalFile => State.ApprovalFilePath;

    private int _focusedButton => State.FocusedButtonIndex;

    private IReadOnlyList<DialogButton> _buttons
    {
        get
        {
            var source = State.Buttons;
            if (source.Length == 0)
            {
                return Array.Empty<DialogButton>();
            }

            var buttons = new DialogButton[source.Length];
            for (int i = 0; i < source.Length; i++)
            {
                buttons[i] = new DialogButton(source[i].Label, source[i].Id);
            }

            return buttons;
        }
    }

    private IReadOnlyList<DiffViewerLine> _approvalDiff
    {
        get
        {
            var source = State.ApprovalDiff;
            if (source.Length == 0)
            {
                return Array.Empty<DiffViewerLine>();
            }

            var lines = new DiffViewerLine[source.Length];
            for (int i = 0; i < source.Length; i++)
            {
                DialogUiDiffLine line = source[i];
                lines[i] = new DiffViewerLine(
                    line.Kind switch
                    {
                        DialogUiDiffKind.Added => DiffViewerLineKind.Added,
                        DialogUiDiffKind.Removed => DiffViewerLineKind.Removed,
                        _ => DiffViewerLineKind.Context,
                    },
                    line.Text);
            }

            return lines;
        }
    }

    private DialogSelectList _select
    {
        get
        {
            SyncSelectCache();
            return _selectCache;
        }
    }

    private DialogRadioGroup _radio
    {
        get
        {
            SyncRadioCache();
            return _radioCache;
        }
    }

    private void SyncSelectCache()
    {
        DialogUiState state = State;
        if (!EqualityComparer<ImmutableArray<string>>.Default.Equals(_lastSelectOptions, state.Options))
        {
            _lastSelectOptions = state.Options;
            _selectCache.SetItems(state.Options);
        }

        if (_selectCache.SelectedIndex != state.SelectedIndex)
        {
            _selectCache.MoveTo(state.SelectedIndex);
        }
    }

    private void SyncRadioCache()
    {
        DialogUiState state = State;
        if (!EqualityComparer<ImmutableArray<string>>.Default.Equals(_lastRadioOptions, state.Options))
        {
            _lastRadioOptions = state.Options;
            _radioCache.SetOptions(state.Options, state.SelectedIndex);
        }
        else
        {
            _radioCache.MoveTo(state.SelectedIndex);
        }
    }

    public bool Visible => State.Visible;

    public string Title => State.Title;

    public string Message => State.Message;

    /// <summary>
    /// Text value: the prompt buffer for <see cref="DialogKind.Prompt"/>, the
    /// multiline editor text for <see cref="DialogKind.Multiline"/>.
    /// </summary>
    public string Input => _kind == DialogKind.Multiline ? State.Editor.Text : State.Input;

    /// <summary>Choice options for <see cref="DialogKind.Select"/> / <see cref="DialogKind.Radio"/> (empty otherwise).</summary>
    public IReadOnlyList<string> Options =>
        _kind is DialogKind.Select or DialogKind.Radio or DialogKind.Approval ? State.Options : Array.Empty<string>();

    /// <summary>Selected choice index (-1 when the kind has no options).</summary>
    public int SelectedIndex =>
        _kind is DialogKind.Select or DialogKind.Radio or DialogKind.Approval ? State.SelectedIndex : -1;

    /// <summary>Selected choice text (empty when the kind has no options).</summary>
    public string SelectedOption
    {
        get
        {
            int index = SelectedIndex;
            IReadOnlyList<string> options = Options;
            return index >= 0 && index < options.Count ? options[index] : string.Empty;
        }
    }

    /// <summary>Multiline editor state (meaningful for <see cref="DialogKind.Multiline"/> and the <see cref="DialogKind.Approval"/> reject-reason field).</summary>
    public DialogMultilineInput Editor => _editor;

    /// <summary>Select-list paint cache (white-box scroll asserts; meaningful for <see cref="DialogKind.Select"/>).</summary>
    internal DialogSelectList SelectList => _select;

    /// <summary>Radio-group paint cache (white-box asserts; meaningful for <see cref="DialogKind.Radio"/>).</summary>
    internal DialogRadioGroup RadioGroup => _radio;

    public IReadOnlyList<DialogButton> Buttons => _buttons;

    public int FocusedButtonIndex => State.FocusedButtonIndex;

    public DialogKind Kind => _kind;

    public void ShowAlert(string title, string message, string okLabel = "OK") =>
        _controller.OpenAlert(title, message, okLabel);

    public void ShowConfirm(
        string title,
        string message,
        string okLabel = "OK",
        string cancelLabel = "Cancel") =>
        _controller.OpenConfirm(title, message, okLabel, cancelLabel);

    public void ShowPrompt(
        string title,
        string message,
        string defaultValue = "",
        string okLabel = "OK",
        string cancelLabel = "Cancel") =>
        _controller.OpenPrompt(title, message, defaultValue, okLabel, cancelLabel);

    public void ShowSelect(
        string title,
        string message,
        IReadOnlyList<string> options,
        int selectedIndex = 0,
        string okLabel = "OK",
        string cancelLabel = "Cancel") =>
        _controller.OpenSelect(title, message, options, selectedIndex, okLabel, cancelLabel);

    public void ShowRadio(
        string title,
        string message,
        IReadOnlyList<string> options,
        int selectedIndex = 0,
        string okLabel = "OK",
        string cancelLabel = "Cancel") =>
        _controller.OpenRadio(title, message, options, selectedIndex, okLabel, cancelLabel);

    public void ShowMultiline(
        string title,
        string message,
        string defaultValue = "",
        string okLabel = "OK",
        string cancelLabel = "Cancel") =>
        _controller.OpenMultiline(title, message, defaultValue, okLabel, cancelLabel);

    public void ShowApproval(
        string? toolName,
        string? detail,
        string? diffText = null,
        string? filePath = null,
        int selectedIndex = 0,
        string okLabel = "Confirm",
        string cancelLabel = "Cancel") =>
        _controller.OpenApproval(toolName, detail, diffText, filePath, selectedIndex, okLabel, cancelLabel);

    /// <summary>Tool the visible approval modal asks for (empty unless <see cref="DialogKind.Approval"/>).</summary>
    public string ApprovalTool => _kind == DialogKind.Approval ? State.ApprovalTool : string.Empty;

    /// <summary>Display path above the approval diff preview (empty when none).</summary>
    public string ApprovalFilePath => _kind == DialogKind.Approval ? State.ApprovalFilePath : string.Empty;

    /// <summary>Parsed, capped diff preview rows (empty when the modal has no diff).</summary>
    public IReadOnlyList<DiffViewerLine> ApprovalDiff => _approvalDiff;

    /// <summary>
    /// Choice the approval modal commits: radio index 0/1/2 maps to
    /// Approve / AlwaysAllow / Deny (out-of-range degrades to Deny, fail closed).
    /// Meaningful only for <see cref="DialogKind.Approval"/>.
    /// </summary>
    public ApprovalChoice SelectedApproval => _kind == DialogKind.Approval
        ? State.SelectedApproval
        : ApprovalChoice.Deny;

    /// <summary>
    /// Reject-reason text (trimmed editor content; empty when the user typed
    /// nothing). The host attaches it to Deny commits; Allow commits ignore it.
    /// </summary>
    public string RejectReason => _kind == DialogKind.Approval ? State.ApprovalReason : string.Empty;

    /// <summary>
    /// Headless UI-debug seam: maps a scenario dialog kind onto the overlay's
    /// dedicated Show* factories without adding new shipping call sites outside
    /// this widget.
    /// </summary>
    internal void ShowScenario(
        DialogKind kind,
        string title,
        string message,
        IReadOnlyList<string>? options = null,
        string? detail = null,
        string? toolName = null,
        string? diffText = null,
        string? filePath = null,
        int selectedIndex = 0)
    {
        if (options is { Count: > 0 })
        {
            ShowSelect(title, message, options, selectedIndex);
            return;
        }

        if (kind == DialogKind.Approval)
        {
            ShowApproval(toolName ?? "bash", message, diffText, filePath, selectedIndex);
            return;
        }

        if (kind == DialogKind.Alert)
        {
            ShowAlert(title, message);
            return;
        }

        if (kind == DialogKind.Prompt)
        {
            ShowPrompt(title, message, detail ?? string.Empty);
            return;
        }

        if (kind == DialogKind.Multiline)
        {
            ShowMultiline(title, message, detail ?? string.Empty);
            return;
        }

        ShowConfirm(title, message);
    }

    public void Dismiss() => _controller.Dismiss();

    /// <summary>
    ///     Copies the renderer-neutral onboarding dialog slice (ADR-088 S5) onto
    ///     this overlay so the host paints the app-owned dialog state. The slice
    ///     carries no raw secrets; the auth step passes masked bullets only.
    /// </summary>
    public void SyncFrom(Harbor.Ui.App.Onboarding.OnboardingDialogState source)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(source);
        if (!source.Visible)
        {
            Dismiss();
            return;
        }

        var buttons = ImmutableArray.CreateBuilder<DialogUiButton>(source.Buttons.Length);
        for (int i = 0; i < source.Buttons.Length; i++)
        {
            buttons.Add(new DialogUiButton(source.Buttons[i].Label, source.Buttons[i].Id));
        }

        var next = new DialogUiState
        {
            Visible = true,
            Kind = source.Kind == Harbor.Ui.App.Onboarding.OnboardingDialogKind.Prompt
                ? DialogUiKind.Prompt
                : DialogUiKind.Alert,
            Title = source.Title,
            Message = source.Message,
            Input = source.Input,
            Buttons = buttons.ToImmutable(),
            FocusedButtonIndex = buttons.Count == 0
                ? 0
                : Math.Clamp(source.FocusedButtonIndex, 0, buttons.Count - 1),
        };
        _controller.Replace(next);
    }

    public void SyncFrom(DialogOverlay source)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(source);
        if (ReferenceEquals(this, source))
        {
            return;
        }

        _controller.Replace(source.State);
    }

    public void Tick()
    {
        // Reserved for future spinner/animation integration.
    }

    /// <summary>
    /// Routes a legacy console key. Escape dismisses, Tab cycles buttons,
    /// Enter submits to the host (returns false — the host commits and reads
    /// <see cref="Input"/> / <see cref="SelectedOption"/>); navigation and
    /// editing are kind-specific. The <see cref="DialogKind.Prompt"/> path is
    /// frozen legacy (arrows cycle buttons); <see cref="DialogKind.Multiline"/>
    /// owns the horizontal arrows as caret moves.
    /// </summary>
    public bool HandleKey(ConsoleKeyInfo key)
    {
        if (!Visible)
        {
            return false;
        }

        switch (key.Key)
        {
            case ConsoleKey.Escape:
                Dismiss();
                return true;
            case ConsoleKey.Tab:
                CycleFocus(forward: true);
                return true;
            case ConsoleKey.LeftArrow:
            case ConsoleKey.RightArrow:
                bool forward = key.Key == ConsoleKey.RightArrow;
                if (_kind is DialogKind.Radio or DialogKind.Approval)
                {
                    _controller.MoveSelection(forward ? 1 : -1);
                    return true;
                }
                if (_kind == DialogKind.Multiline)
                {
                    if (forward)
                    {
                        _controller.EditorMoveRight();
                    }
                    else
                    {
                        _controller.EditorMoveLeft();
                    }
                    return true;
                }
                CycleFocus(forward);
                return true;
        }
        return _kind switch
        {
            DialogKind.Prompt => HandlePromptKey(key),
            DialogKind.Select => HandleSelectKey(key),
            DialogKind.Radio => HandleRadioKey(key),
            DialogKind.Approval => HandleApprovalKey(key),
            DialogKind.Multiline => HandleMultilineKey(key),
            _ => false,
        };
    }

    /// <summary>
    /// Routes a decoded key (kitty-capable hosts). Mirrors the
    /// <see cref="ConsoleKeyInfo"/> contract, plus Shift/Alt+Enter inserts a
    /// newline in <see cref="DialogKind.Multiline"/>. A RELEASE applies nothing.
    /// </summary>
    public bool HandleKey(in KeyEvent key)
    {
        if (!Visible || key.EventType == KeyEventType.Release)
        {
            return false;
        }

        switch (key.Key)
        {
            case KeyCode.Escape:
                Dismiss();
                return true;
            case KeyCode.Tab:
                CycleFocus(forward: true);
                return true;
            case KeyCode.Left:
            case KeyCode.Right:
                bool forward = key.Key == KeyCode.Right;
                if (_kind is DialogKind.Radio or DialogKind.Approval)
                {
                    _controller.MoveSelection(forward ? 1 : -1);
                    return true;
                }
                if (_kind == DialogKind.Multiline)
                {
                    if (forward)
                    {
                        _controller.EditorMoveRight();
                    }
                    else
                    {
                        _controller.EditorMoveLeft();
                    }
                    return true;
                }
                CycleFocus(forward);
                return true;
            case KeyCode.Enter:
                if ((_kind == DialogKind.Multiline || _kind == DialogKind.Approval)
                    && (key.Modifiers & KeyModifiers.Ctrl) == 0
                    && (key.Modifiers & (KeyModifiers.Shift | KeyModifiers.Alt)) != 0)
                {
                    _controller.EditorInsertNewline();
                    return true;
                }
                return false;
            case KeyCode.Up:
                if (_kind == DialogKind.Select)
                {
                    _controller.MoveSelection(-1);
                    return true;
                }
                if (_kind is DialogKind.Radio or DialogKind.Approval)
                {
                    _controller.MoveSelection(-1);
                    return true;
                }
                if (_kind == DialogKind.Multiline)
                {
                    _controller.EditorMoveUp();
                    return true;
                }
                return false;
            case KeyCode.Down:
                if (_kind == DialogKind.Select)
                {
                    _controller.MoveSelection(1);
                    return true;
                }
                if (_kind is DialogKind.Radio or DialogKind.Approval)
                {
                    _controller.MoveSelection(1);
                    return true;
                }
                if (_kind == DialogKind.Multiline)
                {
                    _controller.EditorMoveDown();
                    return true;
                }
                return false;
            case KeyCode.PageUp:
                if (_kind == DialogKind.Select)
                {
                    _controller.MoveSelection(-SelectPageRows);
                    return true;
                }
                return false;
            case KeyCode.PageDown:
                if (_kind == DialogKind.Select)
                {
                    _controller.MoveSelection(SelectPageRows);
                    return true;
                }
                return false;
            case KeyCode.Home:
                if (_kind == DialogKind.Select)
                {
                    _controller.MoveSelectionTo(0);
                    return true;
                }
                if (_kind is DialogKind.Radio or DialogKind.Approval)
                {
                    _controller.MoveSelectionTo(0);
                    return true;
                }
                if (_kind == DialogKind.Multiline)
                {
                    _controller.EditorMoveToLineStart();
                    return true;
                }
                return false;
            case KeyCode.End:
                if (_kind == DialogKind.Select)
                {
                    _controller.MoveSelectionTo(State.Options.Length - 1);
                    return true;
                }
                if (_kind is DialogKind.Radio or DialogKind.Approval)
                {
                    _controller.MoveSelectionTo(State.Options.Length - 1);
                    return true;
                }
                if (_kind == DialogKind.Multiline)
                {
                    _controller.EditorMoveToLineEnd();
                    return true;
                }
                return false;
            case KeyCode.Backspace:
                if (_kind == DialogKind.Prompt)
                {
                    _controller.BackspaceInput();
                    return true;
                }
                if (_kind is DialogKind.Multiline or DialogKind.Approval)
                {
                    _controller.EditorBackspace();
                    return true;
                }
                return false;
            case KeyCode.Delete:
                if (_kind is DialogKind.Multiline or DialogKind.Approval)
                {
                    _controller.EditorDeleteForward();
                    return true;
                }
                return false;
            case KeyCode.Char:
                if (key.Modifiers.IsCommandModifier())
                {
                    return false;
                }
                if (_kind is DialogKind.Multiline or DialogKind.Approval)
                {
                    string chars = key.Character.ToString();
                    for (int i = 0; i < chars.Length; i++)
                    {
                        _controller.EditorInsertChar(chars[i]);
                    }
                    return true;
                }
                if (_kind == DialogKind.Prompt)
                {
                    string text = key.Character.ToString();
                    if (text.Length == 0 || char.IsControl(text[0]))
                    {
                        return false;
                    }
                    _controller.AppendInput(text);
                    return true;
                }
                return false;
            default:
                return false;
        }
    }

    private bool HandlePromptKey(ConsoleKeyInfo key)
    {
        if (key.Key == ConsoleKey.Enter)
        {
            return false;
        }
        if (key.Key == ConsoleKey.Backspace)
        {
            _controller.BackspaceInput();
            return true;
        }
        if (AcceptsTypedChar(key))
        {
            _controller.AppendInput(key.KeyChar.ToString());
            return true;
        }
        return false;
    }

    private static bool AcceptsTypedChar(ConsoleKeyInfo key) =>
        key.Modifiers.AcceptsTypedChar()
        && !char.IsControl(key.KeyChar);

    private bool HandleSelectKey(ConsoleKeyInfo key) => SelectModeState.Instance.HandleConsoleKey(this, key);

    private bool HandleRadioKey(ConsoleKeyInfo key) => RadioModeState.Instance.HandleConsoleKey(this, key);

    private bool HandleApprovalKey(ConsoleKeyInfo key) => ApprovalModeState.Instance.HandleConsoleKey(this, key);

    private bool HandleMultilineKey(ConsoleKeyInfo key) => MultilineModeState.Instance.HandleConsoleKey(this, key);

    private void CycleFocus(bool forward)
    {
        if (State.Buttons.Length == 0)
        {
            return;
        }

        _controller.CycleFocus(forward);
    }

    // ── [GoF State] #1497: one state object per dispatched DialogKind ─────────
    // The states are stateless singletons that only ROUTE; the dialog slice
    // state lives in Harbor.Ui.App. Kept in this file so the key-dispatch
    // census and key-family rules keep measuring the same shape.

    private abstract class DialogModeState
    {
        public abstract bool HandleConsoleKey(DialogOverlay overlay, ConsoleKeyInfo key);

        protected static bool EditBuffer(DialogOverlay overlay, ConsoleKeyInfo key)
        {
            switch (key.Key)
            {
                case ConsoleKey.Backspace:
                    overlay._controller.EditorBackspace();
                    return true;
                case ConsoleKey.Delete:
                    overlay._controller.EditorDeleteForward();
                    return true;
            }
            if (AcceptsTypedChar(key))
            {
                overlay._controller.EditorInsertChar(key.KeyChar);
                return true;
            }
            return false;
        }
    }

    private abstract class DialogChoiceNavState : DialogModeState
    {
        protected abstract void MoveBy(DialogOverlay overlay, int step);

        protected abstract void MoveToEdge(DialogOverlay overlay, int edge);

        public override bool HandleConsoleKey(DialogOverlay overlay, ConsoleKeyInfo key)
        {
            switch (key.Key)
            {
                case ConsoleKey.UpArrow:
                    MoveBy(overlay, -1);
                    return true;
                case ConsoleKey.DownArrow:
                    MoveBy(overlay, 1);
                    return true;
                case ConsoleKey.Home:
                    MoveToEdge(overlay, 0);
                    return true;
                case ConsoleKey.End:
                    MoveToEdge(overlay, -1);
                    return true;
                default:
                    return false;
            }
        }
    }

    private sealed class SelectModeState : DialogChoiceNavState
    {
        internal static readonly SelectModeState Instance = new();

        public override bool HandleConsoleKey(DialogOverlay overlay, ConsoleKeyInfo key)
        {
            switch (key.Key)
            {
                case ConsoleKey.PageUp:
                    overlay._controller.MoveSelection(-SelectPageRows);
                    return true;
                case ConsoleKey.PageDown:
                    overlay._controller.MoveSelection(SelectPageRows);
                    return true;
            }
            return base.HandleConsoleKey(overlay, key);
        }

        protected override void MoveBy(DialogOverlay overlay, int step) => overlay._controller.MoveSelection(step);

        protected override void MoveToEdge(DialogOverlay overlay, int edge) =>
            overlay._controller.MoveSelectionTo(edge == 0 ? 0 : overlay.State.Options.Length - 1);
    }

    private sealed class RadioModeState : DialogChoiceNavState
    {
        internal static readonly RadioModeState Instance = new();

        protected override void MoveBy(DialogOverlay overlay, int step) => overlay._controller.MoveSelection(step);

        protected override void MoveToEdge(DialogOverlay overlay, int edge) =>
            overlay._controller.MoveSelectionTo(edge == 0 ? 0 : overlay.State.Options.Length - 1);
    }

    private sealed class ApprovalModeState : DialogChoiceNavState
    {
        internal static readonly ApprovalModeState Instance = new();

        public override bool HandleConsoleKey(DialogOverlay overlay, ConsoleKeyInfo key)
        {
            if (base.HandleConsoleKey(overlay, key))
            {
                return true;
            }
            return EditBuffer(overlay, key);
        }

        protected override void MoveBy(DialogOverlay overlay, int step) => overlay._controller.MoveSelection(step);

        protected override void MoveToEdge(DialogOverlay overlay, int edge) =>
            overlay._controller.MoveSelectionTo(edge == 0 ? 0 : overlay.State.Options.Length - 1);
    }

    private sealed class MultilineModeState : DialogModeState
    {
        internal static readonly MultilineModeState Instance = new();

        public override bool HandleConsoleKey(DialogOverlay overlay, ConsoleKeyInfo key)
        {
            switch (key.Key)
            {
                case ConsoleKey.Enter:
                    return false;
                case ConsoleKey.UpArrow:
                    overlay._controller.EditorMoveUp();
                    return true;
                case ConsoleKey.DownArrow:
                    overlay._controller.EditorMoveDown();
                    return true;
                case ConsoleKey.Home:
                    overlay._controller.EditorMoveToLineStart();
                    return true;
                case ConsoleKey.End:
                    overlay._controller.EditorMoveToLineEnd();
                    return true;
            }
            return EditBuffer(overlay, key);
        }
    }
}
