using System.Buffers;
using System.Collections.Immutable;
using System.Text;

namespace Harbor.Ui.App.State;

/// <summary>Renderer-neutral dialog kind painted by the TUI dialog overlay.</summary>
public enum DialogUiKind : byte
{
    Alert,
    Confirm,
    Prompt,
    Select,
    Radio,
    Multiline,
    Approval,
}

/// <summary>Diff-row classification shared by the approval modal preview.</summary>
public enum DialogUiDiffKind : byte
{
    Context,
    Added,
    Removed,
}

/// <summary>One dialog button (label + stable action id).</summary>
public sealed record DialogUiButton(string Label, string Id);

/// <summary>One parsed, capped approval-diff preview row.</summary>
public sealed record DialogUiDiffLine(DialogUiDiffKind Kind, string Text);

/// <summary>
///     Immutable text editor buffer behind the multiline dialog and the
///     approval reject-reason field. Mirrors the prompt editor's rune-aware
///     caret moves without carrying undo history or renderer state.
/// </summary>
public sealed record DialogTextBuffer
{
    public static readonly DialogTextBuffer Empty = new();

    public string Text { get; init; } = string.Empty;

    public int Cursor { get; init; }

    public char? PendingHighSurrogate { get; init; }

    public int LineCount
    {
        get
        {
            int lines = 1;
            for (int i = 0; i < Text.Length; i++)
            {
                if (Text[i] == '\n')
                {
                    lines++;
                }
            }

            return lines;
        }
    }

    public DialogTextBuffer SetText(string? text)
    {
        string value = text ?? string.Empty;
        return new DialogTextBuffer { Text = value, Cursor = value.Length };
    }

    public DialogTextBuffer InsertText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return this with { PendingHighSurrogate = null };
        }

        int cursor = Math.Clamp(Cursor, 0, Text.Length);
        return this with
        {
            Text = Text.Insert(cursor, text),
            Cursor = cursor + text.Length,
            PendingHighSurrogate = null,
        };
    }

    public DialogTextBuffer InsertChar(char c)
    {
        if (char.IsHighSurrogate(c))
        {
            return this with { PendingHighSurrogate = c };
        }

        if (char.IsLowSurrogate(c))
        {
            if (PendingHighSurrogate is char hi)
            {
                return InsertRune(new Rune(hi, c));
            }

            return this with { PendingHighSurrogate = null };
        }

        return InsertRune(new Rune(c));
    }

    public DialogTextBuffer InsertRune(Rune rune)
    {
        string text = rune.ToString();
        int cursor = Math.Clamp(Cursor, 0, Text.Length);
        return this with
        {
            Text = Text.Insert(cursor, text),
            Cursor = cursor + text.Length,
            PendingHighSurrogate = null,
        };
    }

    public DialogTextBuffer InsertNewline() => InsertRune(new Rune('\n'));

    public DialogTextBuffer Backspace()
    {
        int cursor = Math.Clamp(Cursor, 0, Text.Length);
        if (cursor == 0)
        {
            return this with { PendingHighSurrogate = null };
        }

        int start = PrevRuneBoundary(Text, cursor);
        return this with
        {
            Text = Text.Remove(start, cursor - start),
            Cursor = start,
            PendingHighSurrogate = null,
        };
    }

    public DialogTextBuffer DeleteForward()
    {
        int cursor = Math.Clamp(Cursor, 0, Text.Length);
        if (cursor >= Text.Length)
        {
            return this with { PendingHighSurrogate = null };
        }

        int end = NextRuneBoundary(Text, cursor);
        return this with
        {
            Text = Text.Remove(cursor, end - cursor),
            PendingHighSurrogate = null,
        };
    }

    public DialogTextBuffer MoveLeft()
    {
        int cursor = Math.Clamp(Cursor, 0, Text.Length);
        return this with
        {
            Cursor = cursor == 0 ? 0 : PrevRuneBoundary(Text, cursor),
            PendingHighSurrogate = null,
        };
    }

    public DialogTextBuffer MoveRight()
    {
        int cursor = Math.Clamp(Cursor, 0, Text.Length);
        return this with
        {
            Cursor = cursor >= Text.Length ? Text.Length : NextRuneBoundary(Text, cursor),
            PendingHighSurrogate = null,
        };
    }

    public DialogTextBuffer MoveToLineStart()
    {
        int cursor = Math.Clamp(Cursor, 0, Text.Length);
        int i = cursor - 1;
        while (i >= 0 && Text[i] != '\n')
        {
            i--;
        }

        return this with { Cursor = i + 1, PendingHighSurrogate = null };
    }

    public DialogTextBuffer MoveToLineEnd()
    {
        int cursor = Math.Clamp(Cursor, 0, Text.Length);
        int i = cursor;
        while (i < Text.Length && Text[i] != '\n')
        {
            i++;
        }

        return this with { Cursor = i, PendingHighSurrogate = null };
    }

    public DialogTextBuffer MoveUp()
    {
        int cursor = Math.Clamp(Cursor, 0, Text.Length);
        int lineStart = LineStartOf(Text, cursor);
        if (lineStart == 0)
        {
            return this with { Cursor = 0, PendingHighSurrogate = null };
        }

        int columnCells = DisplayCells(Text.AsSpan(lineStart, cursor - lineStart));
        int prevStart = LineStartOf(Text, lineStart - 1);
        int prevEnd = lineStart - 1;
        return this with
        {
            Cursor = ClampToCells(Text, prevStart, prevEnd, columnCells),
            PendingHighSurrogate = null,
        };
    }

    public DialogTextBuffer MoveDown()
    {
        int cursor = Math.Clamp(Cursor, 0, Text.Length);
        int lineEnd = LineEndOf(Text, cursor);
        if (lineEnd >= Text.Length)
        {
            return this with { Cursor = Text.Length, PendingHighSurrogate = null };
        }

        int lineStart = LineStartOf(Text, cursor);
        int columnCells = DisplayCells(Text.AsSpan(lineStart, cursor - lineStart));
        int nextStart = lineEnd + 1;
        int nextEnd = LineEndOf(Text, nextStart);
        return this with
        {
            Cursor = ClampToCells(Text, nextStart, nextEnd, columnCells),
            PendingHighSurrogate = null,
        };
    }

    private static int LineStartOf(string text, int offset)
    {
        int i = Math.Min(offset, text.Length) - 1;
        while (i >= 0 && text[i] != '\n')
        {
            i--;
        }

        return i + 1;
    }

    private static int LineEndOf(string text, int offset)
    {
        int i = Math.Max(offset, 0);
        while (i < text.Length && text[i] != '\n')
        {
            i++;
        }

        return i;
    }

    private static int PrevRuneBoundary(string text, int index)
    {
        int i = index - 1;
        if (i > 0 && char.IsLowSurrogate(text[i]) && char.IsHighSurrogate(text[i - 1]))
        {
            i--;
        }

        return i;
    }

    private static int NextRuneBoundary(string text, int index)
    {
        int i = index + 1;
        if (i < text.Length && char.IsHighSurrogate(text[index]) && char.IsLowSurrogate(text[i]))
        {
            i++;
        }

        return i;
    }

    private static int DisplayCells(ReadOnlySpan<char> slice)
    {
        int cells = 0;
        var rest = slice;
        while (!rest.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(rest, out Rune rune, out int consumed) == OperationStatus.Done)
            {
                cells += Harbor.Ui.Framework.Rendering.UnicodeWidth.Width(rune);
                rest = rest[consumed..];
            }
            else
            {
                cells += 1;
                rest = rest[1..];
            }
        }

        return cells;
    }

    private static int ClampToCells(string text, int start, int end, int cells)
    {
        int cur = start;
        int acc = 0;
        while (cur < end)
        {
            if (acc >= cells)
            {
                return cur;
            }

            if (Rune.DecodeFromUtf16(text.AsSpan(cur, end - cur), out Rune rune, out int consumed) != OperationStatus.Done)
            {
                consumed = 1;
            }

            acc += Harbor.Ui.Framework.Rendering.UnicodeWidth.Width(rune);
            cur += consumed;
            if (acc > cells)
            {
                return cur - consumed;
            }
        }

        return end;
    }
}

/// <summary>
///     Renderer-neutral dialog form state: kind, title/message, buttons/focus,
///     prompt/editor buffers, options/selection and the approval-modal fields
///     (tool/file/diff preview). Stored in <see cref="HarborUiState.Dialog" />.
/// </summary>
public sealed record DialogUiState
{
    public const int MaxSelectRows = 6;
    public const int MaxMultilineRows = 5;
    public const int MaxApprovalDiffRows = 6;
    public const int MaxApprovalReasonRows = 2;
    public const int SelectPageRows = 5;

    public static readonly IReadOnlyList<string> ApprovalChoiceLabels =
        ["Allow once", "Allow for session", "Deny"];

    public static readonly DialogUiState Hidden = new();

    public bool Visible { get; init; }

    public DialogUiKind Kind { get; init; } = DialogUiKind.Alert;

    public string Title { get; init; } = string.Empty;

    public string Message { get; init; } = string.Empty;

    /// <summary>Prompt buffer text for <see cref="DialogUiKind.Prompt" />.</summary>
    public string Input { get; init; } = string.Empty;

    public ImmutableArray<DialogUiButton> Buttons { get; init; } = ImmutableArray<DialogUiButton>.Empty;

    public int FocusedButtonIndex { get; init; }

    /// <summary>Choice options for Select / Radio / Approval (empty otherwise).</summary>
    public ImmutableArray<string> Options { get; init; } = ImmutableArray<string>.Empty;

    /// <summary>Selected choice index (-1 when the kind has no options).</summary>
    public int SelectedIndex { get; init; } = -1;

    /// <summary>Multiline editor buffer (multiline kind and approval reject reason).</summary>
    public DialogTextBuffer Editor { get; init; } = DialogTextBuffer.Empty;

    public string ApprovalTool { get; init; } = string.Empty;

    public string ApprovalFilePath { get; init; } = string.Empty;

    public ImmutableArray<DialogUiDiffLine> ApprovalDiff { get; init; } = ImmutableArray<DialogUiDiffLine>.Empty;

    public string ApprovalReason => Kind == DialogUiKind.Approval ? Editor.Text.Trim() : string.Empty;

    public ApprovalChoice SelectedApproval => Kind == DialogUiKind.Approval
        ? SelectedIndex switch
        {
            0 => ApprovalChoice.Approve,
            1 => ApprovalChoice.AlwaysAllow,
            2 => ApprovalChoice.Deny,
            _ => ApprovalChoice.Deny,
        }
        : ApprovalChoice.Deny;

    public DialogUiState Dismiss() => this with { Visible = false };

    public DialogUiState CycleFocus(bool forward)
    {
        if (Buttons.Length == 0)
        {
            return this;
        }

        int next = forward
            ? (FocusedButtonIndex + 1) % Buttons.Length
            : (FocusedButtonIndex - 1 + Buttons.Length) % Buttons.Length;
        return this with { FocusedButtonIndex = next };
    }

    public DialogUiState AppendInput(string text) =>
        Kind == DialogUiKind.Prompt && text.Length > 0 ? this with { Input = Input + text } : this;

    public DialogUiState BackspaceInput() =>
        Kind == DialogUiKind.Prompt && Input.Length > 0 ? this with { Input = Input[..^1] } : this;

    public DialogUiState MoveSelection(int delta)
    {
        if (delta == 0 || Kind is not (DialogUiKind.Select or DialogUiKind.Radio or DialogUiKind.Approval) || Options.Length == 0)
        {
            return this;
        }

        int current = Math.Clamp(SelectedIndex, 0, Options.Length - 1);
        int next;
        if (Kind == DialogUiKind.Select)
        {
            next = Math.Clamp(current + delta, 0, Options.Length - 1);
        }
        else
        {
            int n = Options.Length;
            next = ((current + delta) % n + n) % n;
        }

        return next == SelectedIndex ? this : this with { SelectedIndex = next };
    }

    public DialogUiState MoveSelectionTo(int index)
    {
        if (Kind is not (DialogUiKind.Select or DialogUiKind.Radio or DialogUiKind.Approval) || Options.Length == 0)
        {
            return this;
        }

        int next = Math.Clamp(index, 0, Options.Length - 1);
        return next == SelectedIndex ? this : this with { SelectedIndex = next };
    }

    public DialogUiState WithEditor(DialogTextBuffer editor) => this with { Editor = editor };

    /// <summary>Immutable alert snapshot.</summary>
    public static DialogUiState CreateAlert(string title, string message, string okLabel = "OK")
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(okLabel);
        return ResolveModal(
            DialogUiKind.Alert,
            title,
            message,
            input: string.Empty,
            editor: DialogTextBuffer.Empty,
            options: ImmutableArray<string>.Empty,
            selectedIndex: -1,
            buttons:
            [
                new DialogUiButton(okLabel, "ok"),
            ]);
    }

    /// <summary>Immutable confirm snapshot.</summary>
    public static DialogUiState CreateConfirm(
        string title,
        string message,
        string okLabel = "OK",
        string cancelLabel = "Cancel")
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(okLabel);
        Harbor.Abstractions.Extensions.Ensure.NotNull(cancelLabel);
        return ResolveModal(
            DialogUiKind.Confirm,
            title,
            message,
            input: string.Empty,
            editor: DialogTextBuffer.Empty,
            options: ImmutableArray<string>.Empty,
            selectedIndex: -1,
            buttons:
            [
                new DialogUiButton(okLabel, "ok"),
                new DialogUiButton(cancelLabel, "cancel"),
            ]);
    }

    /// <summary>Immutable prompt snapshot.</summary>
    public static DialogUiState CreatePrompt(
        string title,
        string message,
        string defaultValue = "",
        string okLabel = "OK",
        string cancelLabel = "Cancel")
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(okLabel);
        Harbor.Abstractions.Extensions.Ensure.NotNull(cancelLabel);
        return ResolveModal(
            DialogUiKind.Prompt,
            title,
            message,
            input: defaultValue ?? string.Empty,
            editor: DialogTextBuffer.Empty,
            options: ImmutableArray<string>.Empty,
            selectedIndex: -1,
            buttons:
            [
                new DialogUiButton(okLabel, "ok"),
                new DialogUiButton(cancelLabel, "cancel"),
            ]);
    }

    /// <summary>Immutable select-list snapshot.</summary>
    public static DialogUiState CreateSelect(
        string title,
        string message,
        IReadOnlyList<string> options,
        int selectedIndex = 0,
        string okLabel = "OK",
        string cancelLabel = "Cancel")
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(options);
        Harbor.Abstractions.Extensions.Ensure.NotNull(okLabel);
        Harbor.Abstractions.Extensions.Ensure.NotNull(cancelLabel);
        if (options.Count == 0)
        {
            throw new ArgumentException("Select dialog needs at least one option.", nameof(options));
        }

        ImmutableArray<string> normalized = NormalizeOptions(options);
        return ResolveModal(
            DialogUiKind.Select,
            title,
            message,
            input: string.Empty,
            editor: DialogTextBuffer.Empty,
            options: normalized,
            selectedIndex: Math.Clamp(selectedIndex, 0, normalized.Length - 1),
            buttons:
            [
                new DialogUiButton(okLabel, "ok"),
                new DialogUiButton(cancelLabel, "cancel"),
            ]);
    }

    /// <summary>Immutable radio-row snapshot.</summary>
    public static DialogUiState CreateRadio(
        string title,
        string message,
        IReadOnlyList<string> options,
        int selectedIndex = 0,
        string okLabel = "OK",
        string cancelLabel = "Cancel")
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(options);
        Harbor.Abstractions.Extensions.Ensure.NotNull(okLabel);
        Harbor.Abstractions.Extensions.Ensure.NotNull(cancelLabel);
        if (options.Count == 0)
        {
            throw new ArgumentException("Radio dialog needs at least one option.", nameof(options));
        }

        ImmutableArray<string> normalized = NormalizeOptions(options);
        return ResolveModal(
            DialogUiKind.Radio,
            title,
            message,
            input: string.Empty,
            editor: DialogTextBuffer.Empty,
            options: normalized,
            selectedIndex: Math.Clamp(selectedIndex, 0, normalized.Length - 1),
            buttons:
            [
                new DialogUiButton(okLabel, "ok"),
                new DialogUiButton(cancelLabel, "cancel"),
            ]);
    }

    /// <summary>Immutable multiline-editor snapshot.</summary>
    public static DialogUiState CreateMultiline(
        string title,
        string message,
        string defaultValue = "",
        string okLabel = "OK",
        string cancelLabel = "Cancel")
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(okLabel);
        Harbor.Abstractions.Extensions.Ensure.NotNull(cancelLabel);
        return ResolveModal(
            DialogUiKind.Multiline,
            title,
            message,
            input: string.Empty,
            editor: DialogTextBuffer.Empty.SetText(defaultValue ?? string.Empty),
            options: ImmutableArray<string>.Empty,
            selectedIndex: -1,
            buttons:
            [
                new DialogUiButton(okLabel, "ok"),
                new DialogUiButton(cancelLabel, "cancel"),
            ]);
    }

    /// <summary>Immutable approval-modal snapshot.</summary>
    public static DialogUiState CreateApproval(
        string? toolName,
        string? detail,
        string? diffText = null,
        string? filePath = null,
        int selectedIndex = 0,
        string okLabel = "Confirm",
        string cancelLabel = "Cancel")
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(okLabel);
        Harbor.Abstractions.Extensions.Ensure.NotNull(cancelLabel);
        string safeTool = Harbor.Abstractions.Extensions.TerminalTextSanitizer.SanitizeSingleLine(toolName);
        string tool = string.IsNullOrWhiteSpace(safeTool) ? "?" : safeTool;
        string message = Harbor.Abstractions.Extensions.TerminalTextSanitizer.Sanitize(detail);
        string file = Harbor.Abstractions.Extensions.TerminalTextSanitizer.SanitizeSingleLine(filePath);
        ImmutableArray<string> options = [.. ApprovalChoiceLabels];
        return ResolveModal(
            DialogUiKind.Approval,
            $"permission required · {tool}",
            message,
            input: string.Empty,
            editor: DialogTextBuffer.Empty,
            options: options,
            selectedIndex: Math.Clamp(selectedIndex, 0, options.Length - 1),
            buttons:
            [
                new DialogUiButton(okLabel, "ok"),
                new DialogUiButton(cancelLabel, "cancel"),
            ]) with
        {
            ApprovalTool = tool,
            ApprovalFilePath = file,
            ApprovalDiff = ParseApprovalDiff(diffText),
        };
    }

    private static DialogUiState ResolveModal(
        DialogUiKind kind,
        string? title,
        string? message,
        string input,
        DialogTextBuffer editor,
        ImmutableArray<string> options,
        int selectedIndex,
        ImmutableArray<DialogUiButton> buttons) =>
        new()
        {
            Visible = true,
            Kind = kind,
            Title = title ?? string.Empty,
            Message = message ?? string.Empty,
            Input = input,
            Editor = editor,
            Options = options,
            SelectedIndex = selectedIndex,
            Buttons = buttons,
            FocusedButtonIndex = 0,
        };

    private static ImmutableArray<string> NormalizeOptions(IReadOnlyList<string> options)
    {
        var builder = ImmutableArray.CreateBuilder<string>(options.Count);
        for (int i = 0; i < options.Count; i++)
        {
            builder.Add(options[i] ?? string.Empty);
        }

        return builder.ToImmutable();
    }

    /// <summary>Classifies a unified diff into capped preview rows.</summary>
    public static ImmutableArray<DialogUiDiffLine> ParseApprovalDiff(string? diffText)
    {
        if (string.IsNullOrWhiteSpace(diffText))
        {
            return ImmutableArray<DialogUiDiffLine>.Empty;
        }

        var rows = ImmutableArray.CreateBuilder<DialogUiDiffLine>();
        string[] lines = diffText.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length && rows.Count < MaxApprovalDiffRows; i++)
        {
            string line = lines[i].Replace("\t", "  ");
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith("--- ", StringComparison.Ordinal)
                || line.StartsWith("+++ ", StringComparison.Ordinal)
                || line is "---" or "+++")
            {
                continue;
            }

            DialogUiDiffKind kind;
            string text;
            if (line[0] == '+')
            {
                kind = DialogUiDiffKind.Added;
                text = line[1..];
            }
            else if (line[0] == '-')
            {
                kind = DialogUiDiffKind.Removed;
                text = line[1..];
            }
            else if (line[0] == '\\')
            {
                kind = DialogUiDiffKind.Context;
                text = line;
            }
            else
            {
                kind = DialogUiDiffKind.Context;
                text = line[0] == ' ' ? line[1..] : line;
            }

            rows.Add(new DialogUiDiffLine(kind, text));
        }

        return rows.ToImmutable();
    }
}

/// <summary>Renderer-neutral dialog message union folded by <see cref="DialogReducer" />.</summary>
public abstract record DialogMsg
{
    public sealed record Alert(string Title, string Message, string OkLabel = "OK") : DialogMsg;

    public sealed record Confirm(string Title, string Message, string OkLabel = "OK", string CancelLabel = "Cancel") : DialogMsg;

    public sealed record Prompt(string Title, string Message, string DefaultValue = "", string OkLabel = "OK", string CancelLabel = "Cancel") : DialogMsg;

    public sealed record Select(string Title, string Message, ImmutableArray<string> Options, int SelectedIndex = 0, string OkLabel = "OK", string CancelLabel = "Cancel") : DialogMsg;

    public sealed record Radio(string Title, string Message, ImmutableArray<string> Options, int SelectedIndex = 0, string OkLabel = "OK", string CancelLabel = "Cancel") : DialogMsg;

    public sealed record Multiline(string Title, string Message, string DefaultValue = "", string OkLabel = "OK", string CancelLabel = "Cancel") : DialogMsg;

    public sealed record Approval(string? ToolName, string? Detail, string? DiffText, string? FilePath, int SelectedIndex = 0, string OkLabel = "Confirm", string CancelLabel = "Cancel") : DialogMsg;

    public sealed record Dismiss : DialogMsg;

    public sealed record CycleFocus(bool Forward) : DialogMsg;

    public sealed record AppendInput(string Text) : DialogMsg;

    public sealed record BackspaceInput : DialogMsg;

    public sealed record MoveSelection(int Delta) : DialogMsg;

    public sealed record MoveSelectionTo(int Index) : DialogMsg;

    public sealed record EditorInsertText(string Text) : DialogMsg;

    public sealed record EditorInsertChar(char Character) : DialogMsg;

    public sealed record EditorInsertNewline : DialogMsg;

    public sealed record EditorBackspace : DialogMsg;

    public sealed record EditorDeleteForward : DialogMsg;

    public sealed record EditorMoveLeft : DialogMsg;

    public sealed record EditorMoveRight : DialogMsg;

    public sealed record EditorMoveUp : DialogMsg;

    public sealed record EditorMoveDown : DialogMsg;

    public sealed record EditorMoveToLineStart : DialogMsg;

    public sealed record EditorMoveToLineEnd : DialogMsg;

    public sealed record Replace(DialogUiState State) : DialogMsg;
}

/// <summary>Pure fold for <see cref="DialogUiState" />.</summary>
public static class DialogReducer
{
    public static DialogUiState Reduce(DialogUiState state, DialogMsg msg)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(msg);

        return msg switch
        {
            DialogMsg.Alert m => DialogUiState.CreateAlert(m.Title, m.Message, m.OkLabel),
            DialogMsg.Confirm m => DialogUiState.CreateConfirm(m.Title, m.Message, m.OkLabel, m.CancelLabel),
            DialogMsg.Prompt m => DialogUiState.CreatePrompt(m.Title, m.Message, m.DefaultValue, m.OkLabel, m.CancelLabel),
            DialogMsg.Select m => DialogUiState.CreateSelect(m.Title, m.Message, m.Options, m.SelectedIndex, m.OkLabel, m.CancelLabel),
            DialogMsg.Radio m => DialogUiState.CreateRadio(m.Title, m.Message, m.Options, m.SelectedIndex, m.OkLabel, m.CancelLabel),
            DialogMsg.Multiline m => DialogUiState.CreateMultiline(m.Title, m.Message, m.DefaultValue, m.OkLabel, m.CancelLabel),
            DialogMsg.Approval m => DialogUiState.CreateApproval(m.ToolName, m.Detail, m.DiffText, m.FilePath, m.SelectedIndex, m.OkLabel, m.CancelLabel),
            DialogMsg.Dismiss => state.Dismiss(),
            DialogMsg.CycleFocus m => state.CycleFocus(m.Forward),
            DialogMsg.AppendInput m => state.AppendInput(m.Text),
            DialogMsg.BackspaceInput => state.BackspaceInput(),
            DialogMsg.MoveSelection m => state.MoveSelection(m.Delta),
            DialogMsg.MoveSelectionTo m => state.MoveSelectionTo(m.Index),
            DialogMsg.EditorInsertText m => state.WithEditor(state.Editor.InsertText(m.Text)),
            DialogMsg.EditorInsertChar m => state.WithEditor(state.Editor.InsertChar(m.Character)),
            DialogMsg.EditorInsertNewline => state.WithEditor(state.Editor.InsertNewline()),
            DialogMsg.EditorBackspace => state.WithEditor(state.Editor.Backspace()),
            DialogMsg.EditorDeleteForward => state.WithEditor(state.Editor.DeleteForward()),
            DialogMsg.EditorMoveLeft => state.WithEditor(state.Editor.MoveLeft()),
            DialogMsg.EditorMoveRight => state.WithEditor(state.Editor.MoveRight()),
            DialogMsg.EditorMoveUp => state.WithEditor(state.Editor.MoveUp()),
            DialogMsg.EditorMoveDown => state.WithEditor(state.Editor.MoveDown()),
            DialogMsg.EditorMoveToLineStart => state.WithEditor(state.Editor.MoveToLineStart()),
            DialogMsg.EditorMoveToLineEnd => state.WithEditor(state.Editor.MoveToLineEnd()),
            DialogMsg.Replace m => m.State,
            _ => state,
        };
    }
}
