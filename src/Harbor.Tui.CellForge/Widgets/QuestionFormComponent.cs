using Harbor.Tui.CellForge.Layout;
using Harbor.Ui.App.State;

namespace Harbor.Tui.CellForge.Widgets;

internal enum QuestionAction : byte
{
    None = 0,
    NextTab,
    PrevTab,
    HomeTab,
    EndTab,
    MoveUp,
    MoveDown,
    Toggle,
    Submit,
}

internal readonly record struct QuestionFormProps(
    IReadOnlyList<QuestionItem> Questions,
    QuestionFormState State,
    int Selected);

/// <summary>Pure layout for the inline question form: tabs, options, custom row and hint.</summary>
internal sealed class QuestionFormComponent : CellComponent<QuestionFormProps, QuestionAction>
{
    internal const string HeaderLabel = "? question";
    internal const int LeftPad = 2;

    internal static readonly KeyBindings<QuestionAction> Keys = BuildKeys();

    internal static string HintLine => Keys.HintLine(" · ");

    private static KeyBindings<QuestionAction> BuildKeys()
    {
        var keys = new KeyBindings<QuestionAction>();
        keys.Bind(KeyGesture.ForKey(KeyCode.Tab), QuestionAction.NextTab, "tab", "switch");
        keys.Bind(KeyGesture.ForKey(KeyCode.Left), QuestionAction.PrevTab);
        keys.Bind(KeyGesture.ForKey(KeyCode.Right), QuestionAction.NextTab);
        keys.Bind(KeyGesture.ForKey(KeyCode.Home), QuestionAction.HomeTab);
        keys.Bind(KeyGesture.ForKey(KeyCode.End), QuestionAction.EndTab);
        keys.Bind(KeyGesture.ForKey(KeyCode.Up), QuestionAction.MoveUp, "↑↓", "move");
        keys.Bind(KeyGesture.ForKey(KeyCode.Down), QuestionAction.MoveDown);
        keys.Bind(KeyGesture.ForChar(' '), QuestionAction.Toggle, "space", "toggle");
        keys.Hint("type for custom");
        keys.Bind(KeyGesture.ForKey(KeyCode.Enter), QuestionAction.Submit, "enter", "submit");
        return keys;
    }

    public override CellLayout<QuestionAction> Build(in QuestionFormProps props, int width)
    {
        int w = Math.Max(1, width);
        var card = new CellCard<QuestionAction>(w);
        if (props.Questions.Count == 0)
        {
            card.Text("(empty)", ChatPalette.Dim);
            return card.Build();
        }

        int q = Math.Clamp(props.Selected, 0, props.Questions.Count - 1);
        QuestionItem item = props.Questions[q];
        QuestionFormState state = props.State;
        QuestionAnswerState answer = state.Questions[q];

        CellStyle headerStyle = state.IsSubmitted
            ? ChatPalette.Dim
            : new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
        var promptStyle = new CellStyle(ChatPalette.Text);
        CellStyle optionStyle = ChatPalette.ToolArgs;
        var cursorStyle = new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
        CellStyle checkedStyle = ChatPalette.ToolOk;
        CellStyle hintStyle = ChatPalette.Dim;

        string focusRail = state.Focused && !state.IsSubmitted ? "▸" : string.Empty;
        card.Text(focusRail + HeaderLabel + $" · {q + 1}/{props.Questions.Count} · {item.Title}", headerStyle);

        if (props.Questions.Count > 1)
        {
            int stripRow = card.Height;
            IReadOnlyList<QuestionItem> questions = props.Questions;
            card.Custom(canvas => PaintStrip(canvas, stripRow, w, questions, q), rows: 1);
        }

        if (item.Prompt.Length > 0)
        {
            int wrap = Math.Max(4, Math.Max(8, w) - LeftPad);
            card.Wrapped(item.Prompt, wrap, promptStyle, x: LeftPad);
        }

        int cursor = answer.Cursor;
        for (int i = 0; i < item.Options.Count; i++)
        {
            QuestionOption opt = item.Options[i];
            string text = opt.Description is null ? opt.Label : $"{opt.Label} — {opt.Description}";
            string line = $"{(i == cursor ? "▸" : " ")} {(answer.Selected.IndexOf(i) >= 0 ? "[x]" : "[ ]")} {text}";
            if (i == cursor && !state.IsSubmitted)
            {
                int row = card.Height;
                string cursorLine = line;
                card.Custom(canvas => PaintOptionRow(canvas, row, w, cursorLine, cursorStyle, checkedStyle), rows: 1);
            }
            else
            {
                card.Text(line, i == cursor ? cursorStyle : optionStyle);
            }
        }

        if (item.AllowCustom)
        {
            bool customCursor = cursor >= item.Options.Count;
            string caret = state.IsSubmitted ? string.Empty : "▌";
            card.Text(
                $"{(customCursor ? "▸" : " ")} ✎ custom: {answer.Custom}{caret}",
                customCursor ? cursorStyle : optionStyle);
        }

        card.Text(
            state.IsSubmitted ? "✓ submitted" : HintLine,
            state.IsSubmitted ? ChatPalette.ToolOk : hintStyle);

        return card.Build();
    }

    private static void PaintStrip(
        CellCanvas canvas,
        int row,
        int width,
        IReadOnlyList<QuestionItem> questions,
        int selected)
    {
        var selectedStyle = new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
        CellStyle plainStyle = ChatPalette.ToolArgs;
        CellStyle dividerStyle = ChatPalette.Dim;

        int cx = 0;
        for (int i = 0; i < questions.Count && cx < width; i++)
        {
            if (i > 0)
            {
                int divLen = Math.Min(3, width - cx);
                if (divLen > 0)
                {
                    canvas.SetText(cx, row, " │ ".AsSpan(0, divLen).ToString(), dividerStyle);
                }

                cx += 3;
                if (cx >= width)
                {
                    break;
                }
            }

            string segment = i == selected
                ? $"[{i + 1} {questions[i].Title}]"
                : $"{i + 1} {questions[i].Title}";
            int avail = width - cx;
            if (avail <= 0)
            {
                break;
            }

            if (segment.Length > avail)
            {
                segment = segment[..avail];
            }

            canvas.SetText(cx, row, segment, i == selected ? selectedStyle : plainStyle);
            cx += segment.Length;
        }
    }

    private static void PaintOptionRow(
        CellCanvas canvas,
        int row,
        int width,
        string text,
        in CellStyle cursorStyle,
        in CellStyle checkedStyle)
    {
        canvas.SetText(0, row, text, cursorStyle);
        if (width > 0 && text.Length > 0)
        {
            canvas.SetText(0, row, text.AsSpan(0, 1).ToString(), cursorStyle);
        }

        int box = text.IndexOf('[');
        int boxLen = box < 0 ? 0 : Math.Min(3, Math.Min(text.Length - box, width - box));
        if (boxLen > 0)
        {
            canvas.SetText(box, row, text.Substring(box, boxLen), checkedStyle);
        }
    }
}
