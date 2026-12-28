using System.Text;
using Harbor.Tui.CellForge.Layout;
using Harbor.Ui.App.State;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Inline question form in the chat timeline ([PRIM13], issue #309): a batch
/// of questions behind a tab strip (one tab per question), each with a
/// multiselect/single-select option list plus a free-text custom answer row.
/// Painted as a pending card; after submit the hint row is replaced with a
/// stamp so history keeps an audit trail (height stays identical — layout
/// never jumps on submit; switching tabs legitimately re-measures).
/// Blocks stay paint-only in this renderer, so answers are collected by the
/// host frame loop calling <see cref="HandleKey" /> first while the form is
/// focused. Every answer transition lands in a <see cref="QuestionFormState" />
/// snapshot: a host passes get/set delegates backed by
/// <c>HarborUiState.Chat.QuestionForm</c> and dispatches
/// <c>HarborAppMsg.QuestionFormChanged</c>, so one state always paints the same
/// card and replay/time-travel work (#2627). Without delegates the form keeps
/// a private snapshot so standalone callers and goldens behave identically.
/// Implements <see cref="IFocusTarget" /> so the host <c>FocusRouter</c> can
/// traverse it via Tab.
/// Scope: new widget only — no approval wiring, no diff viewer, no status.
/// </summary>
public sealed class QuestionFormView : IChatBlock, IFocusTarget
{
    private static long _nextId;
    private readonly long _id = Interlocked.Increment(ref _nextId);

    private readonly List<QuestionItem> _questions;
    private readonly Func<QuestionFormState> _getState;
    private readonly Action<QuestionFormState> _setState;
    private readonly QuestionFormComponent _component = new();

    internal int LayoutBuildsForTests => _component.LayoutBuilds;

    /// <summary>Stable router id — unique per form instance.</summary>
    public string Id => $"question:{_id}";

    public void OnFocusChanged(bool focused) => SetState(State.SetFocused(focused));

    /// <summary>
    ///     Standalone form: owns a private immutable snapshot. Use the overload
    ///     with state delegates when a store owns the answers.
    /// </summary>
    public QuestionFormView(IReadOnlyList<QuestionItem>? questions)
        : this(questions, null, null)
    {
    }

    /// <summary>
    ///     Store-backed form. <paramref name="getState" /> reads the current
    ///     answer snapshot; <paramref name="setState" /> publishes each transition.
    ///     Hosts fold the published snapshot into their store (TEA), so the
    ///     widget holds no mutable answer state of its own.
    /// </summary>
    public QuestionFormView(
        IReadOnlyList<QuestionItem>? questions,
        Func<QuestionFormState>? getState,
        Action<QuestionFormState>? setState)
    {
        _questions = questions is null ? [] : [.. questions];
        if (getState is null)
        {
            var local = QuestionFormState.Create(_questions.Count);
            _getState = () => local;
            _setState = next => local = next;
        }
        else
        {
            _getState = getState;
            _setState = setState ?? (_ => { });
        }
    }

    /// <summary>Current immutable answer snapshot (single source for paint + input).</summary>
    public QuestionFormState State => _getState();

    /// <summary>Apply a pure transition, publishing the new snapshot to the host.</summary>
    private void SetState(QuestionFormState next)
    {
        if (!ReferenceEquals(next, State))
        {
            _setState(next);
        }
    }

    public string Kind => "question";

    public bool IsStreamContinuation => false;

    public int BudgetBytes
    {
        get
        {
            int bytes = 128;
            for (int i = 0; i < _questions.Count; i++)
            {
                var q = _questions[i];
                bytes += (q.Title.Length + q.Prompt.Length) * 2;
                for (int j = 0; j < q.Options.Count; j++)
                {
                    bytes += q.Options[j].Label.Length * 2;
                }

                bytes += State.Questions[i].Custom.Length * 2;
            }

            return bytes;
        }
    }

    /// <summary>Questions in host order.</summary>
    public IReadOnlyList<QuestionItem> Questions => _questions;

    /// <summary>Number of questions (tabs).</summary>
    public int Count => _questions.Count;

    /// <summary>Active tab index (0 when empty).</summary>
    public int SelectedQuestion => _questions.Count == 0 ? 0 : Math.Clamp(State.SelectedQuestion, 0, _questions.Count - 1);

    /// <summary>True after <see cref="TrySubmit" /> — answers are frozen.</summary>
    public bool IsSubmitted => State.IsSubmitted;

    public bool IsPending => !State.IsSubmitted;

    /// <summary>Raised exactly once, on the render/input thread that submitted, when answers are recorded.</summary>
    public event EventHandler? Submitted;

    /// <summary>Cursor row of question <paramref name="questionIndex" /> (option rows, then the custom row).</summary>
    public int CursorAt(int questionIndex) => State.Questions[CheckedIndex(questionIndex)].Cursor;

    /// <summary>Selected option indices of question <paramref name="questionIndex" /> (ascending).</summary>
    public IReadOnlyList<int> SelectedOptions(int questionIndex)
    {
        var selected = State.Questions[CheckedIndex(questionIndex)].Selected;
        var sorted = new List<int>(selected.Length);
        for (int i = 0; i < selected.Length; i++)
        {
            sorted.Add(selected[i]);
        }

        sorted.Sort();
        return sorted;
    }

    /// <summary>Free-text custom answer of question <paramref name="questionIndex" />.</summary>
    public string CustomAnswer(int questionIndex) => State.Questions[CheckedIndex(questionIndex)].Custom;

    /// <summary>Snapshot of all answers (selected labels + custom text per question).</summary>
    public IReadOnlyList<QuestionAnswer> GetAnswers() => State.ToAnswers(_questions);

    /// <summary>Selects a tab (clamped). Returns true when the selection changed.</summary>
    public bool SelectQuestion(int index)
    {
        if (_questions.Count == 0 || State.IsSubmitted)
        {
            return false;
        }

        int next = Math.Clamp(index, 0, _questions.Count - 1);
        if (next == SelectedQuestion)
        {
            return false;
        }

        SetState(State.SelectQuestion(next, _questions.Count));
        return true;
    }

    /// <summary>Selects the next tab (wraps). Returns true when the selection changed.</summary>
    public bool NextQuestion()
    {
        if (_questions.Count <= 1 || State.IsSubmitted)
        {
            return false;
        }

        var next = State.NextQuestion(_questions.Count);
        if (ReferenceEquals(next, State))
        {
            return false;
        }

        SetState(next);
        return true;
    }

    /// <summary>Selects the previous tab (wraps). Returns true when the selection changed.</summary>
    public bool PrevQuestion()
    {
        if (_questions.Count <= 1 || State.IsSubmitted)
        {
            return false;
        }

        var next = State.PrevQuestion(_questions.Count);
        if (ReferenceEquals(next, State))
        {
            return false;
        }

        SetState(next);
        return true;
    }

    /// <summary>Moves the option cursor of the active question by a signed delta (clamped).</summary>
    public bool MoveCursor(int delta)
    {
        if (_questions.Count == 0 || State.IsSubmitted || delta == 0)
        {
            return false;
        }

        int q = SelectedQuestion;
        if (RowCount(q) == 0)
        {
            return false;
        }

        int cursorBefore = State.Questions[q].Cursor;
        SetState(State.MoveCursor(q, delta, _questions[q]));
        return State.Questions[q].Cursor != cursorBefore;
    }

    /// <summary>
    /// Toggles/selects the option under the active cursor: checkbox toggle in
    /// multiselect mode, exclusive select in single-select mode. No-op on the
    /// custom row (typing is the gesture there). Returns false when nothing changed.
    /// </summary>
    public bool ToggleAtCursor()
    {
        if (_questions.Count == 0 || State.IsSubmitted)
        {
            return false;
        }

        int q = SelectedQuestion;
        var item = _questions[q];
        int cursor = Math.Clamp(State.Questions[q].Cursor, 0, Math.Max(0, RowCount(q) - 1));
        if (cursor >= item.Options.Count)
        {
            return false; // custom row — no toggle semantic
        }

        SetState(State.ToggleAtCursor(q, item));
        return true;
    }

    /// <summary>Replaces the custom answer of question <paramref name="questionIndex" /> (prefill path).</summary>
    public bool SetCustomAnswer(int questionIndex, string? text)
    {
        if (State.IsSubmitted)
        {
            return false;
        }

        int q = CheckedIndex(questionIndex);
        if (!_questions[q].AllowCustom)
        {
            return false;
        }

        SetState(State.SetCustom(q, text));
        return true;
    }

    /// <summary>
    /// Records the answers — one-shot by contract (audit stamp). Returns false
    /// when already submitted or when the form holds no questions.
    /// </summary>
    public bool TrySubmit()
    {
        if (State.IsSubmitted || _questions.Count == 0)
        {
            return false;
        }

        SetState(State.Submit(State.ToAnswers(_questions)));
        Submitted?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// Height: header + tab strip (multi-question only) + wrapped prompt +
    /// option rows + custom row (when offered) + hint/stamp — identical pending
    /// and submitted so a repaint never shifts timeline slots.
    /// </summary>
    public BlockMeasure Measure(int width) => BlockMeasure.Exact(LayoutFor(width).Height);

    public int CheapEstimate(int width) => LayoutFor(width).Height;

    public void Paint(in BlockPaintContext ctx)
    {
        if (ctx.Rect.Width <= 0 || ctx.Rect.Height <= 0)
        {
            return;
        }

        LayoutFor(Math.Max(8, ctx.Rect.Width)).Paint(ctx.Buffer, ctx.Rect, ctx.SkipRows);
    }

    private CellLayout<QuestionAction> LayoutFor(int width) =>
        _component.Layout(new QuestionFormProps(_questions, State, SelectedQuestion), Math.Max(8, width));

    public string RawText()
    {
        if (_questions.Count == 0)
        {
            return "(empty)";
        }

        var sb = new System.Text.StringBuilder();
        sb.Append(QuestionFormComponent.HeaderLabel).Append(" · ").Append(_questions.Count).AppendLine(" question(s)");
        for (int i = 0; i < _questions.Count; i++)
        {
            var item = _questions[i];
            sb.Append(i == SelectedQuestion ? '▸' : ' ').Append(" Q").Append(i + 1).Append(": ").AppendLine(item.Title);
            if (item.Prompt.Length > 0)
            {
                sb.Append("  ").AppendLine(item.Prompt);
            }

            var state = State.Questions[i];
            for (int j = 0; j < item.Options.Count; j++)
            {
                _ = sb.Append("  ").Append(state.Selected.IndexOf(j) >= 0 ? "[x] " : "[ ] ").AppendLine(item.Options[j].Label);
            }

            if (item.AllowCustom)
            {
                _ = sb.Append("  custom: ").AppendLine(state.Custom);
            }
        }

        _ = sb.Append(State.IsSubmitted ? "submitted" : QuestionFormComponent.HintLine);
        return sb.ToString();
    }

    /// <summary>
    /// Route one key event. Handles press/repeat only and only while pending:
    /// Tab/Left/Right/digits switch tabs, Up/Down (j/k) move the
    /// option cursor, Space toggles (or types on the custom row), printable
    /// chars + Backspace edit the custom answer, Enter submits. Escape is NOT
    /// consumed (host-owned). Returns true when the key was consumed.
    /// <para>
    /// Modifiers: command keys and runes on the option rows take none, but a
    /// rune on the custom row is answer TEXT and takes <see cref="AcceptsTypedChar"/>
    /// — <c>Ctrl|Meta|Alt</c> refused, <c>Shift</c> allowed (#785).
    /// </para>
    /// </summary>
    public bool HandleKey(in KeyEvent key)
    {
        if (State.IsSubmitted || _questions.Count == 0
            || (key.EventType != KeyEventType.Press && key.EventType != KeyEventType.Repeat))
        {
            return false;
        }

        // Two gates, because this widget is two widgets (#785). The custom row
        // is a text buffer and takes the TYPING gate; every other key, and
        // runes on the option rows, are commands and take the strict one.
        if (key.Key != KeyCode.Char)
        {
            if (!key.Modifiers.IsUnmodified())
            {
                return false;
            }
        }
        else if (!AcceptsTypedChar(key))
        {
            return false;
        }

        if (key.Key == KeyCode.Char && OnCustomRow())
        {
            return HandleChar(key.Character);
        }

        if (QuestionFormComponent.Keys.TryMatch(key, out QuestionAction action))
        {
            return ApplyAction(action);
        }

        return key.Key switch
        {
            KeyCode.Backspace => BackspaceCustom(),
            KeyCode.Escape => false,
            KeyCode.Char => HandleChar(key.Character),
            _ => false,
        };
    }

    private bool ApplyAction(QuestionAction action) => action switch
    {
        QuestionAction.NextTab => NextQuestion(),
        QuestionAction.PrevTab => PrevQuestion(),
        QuestionAction.HomeTab => SelectQuestion(0),
        QuestionAction.EndTab => SelectQuestion(_questions.Count - 1),
        QuestionAction.MoveUp => MoveCursor(-1),
        QuestionAction.MoveDown => MoveCursor(1),
        QuestionAction.Toggle => ToggleAtCursor(),
        QuestionAction.Submit => TrySubmit(),
        _ => false,
    };

    /// <summary>
    /// The typing half of the modifier gate, and the reason this widget is not
    /// one of the <c>!= KeyModifiers.None</c> sites (#785).
    /// <para>
    /// On the custom row every printable rune is answer text, so the gate is
    /// the composer's (<c>ComposerController.cs:264</c>):
    /// <c>Ctrl|Meta|Alt</c> are command modifiers and are refused, while
    /// <c>Shift</c> is a case-shaper and passes — real encoders deliver a
    /// capital as the capital rune PLUS <c>Shift</c>, so refusing the modifier
    /// used to swallow the letter and left the answer untypable in capitals.
    /// </para>
    /// <para>
    /// Off the custom row the same rune is navigation (digits jump tabs,
    /// hjkl move, space toggles), so there the strict no-modifier gate still
    /// applies and nothing changes. That is the whole of the split: a buffer
    /// loses data when a rune is dropped, a command does not.
    /// </para>
    /// </summary>
    private bool AcceptsTypedChar(in KeyEvent key)
    {
        if (key.Modifiers.IsCommandModifier())
        {
            return false;
        }

        return OnCustomRow() || key.Modifiers.IsUnmodified();
    }

    private bool HandleChar(Rune c)
    {
        // Parked on the custom row, every printable rune (digits and hjkl
        // included) is answer text — tab digits and vim-nav stay dormant so
        // typing "hello 42" never switches tabs or moves the cursor.
        if (OnCustomRow())
        {
            if (c.Value is < 0x20 or 0x7F)
            {
                return false;
            }

            return AppendCustom(c.ToString());
        }

        // Digits jump to tabs 1..9 (the Tabs reason to exist); the active
        // question keeps Space-toggle for its own options.
        if (c.Value is >= '1' and <= '9')
        {
            int index = c.Value - '1';
            return index < _questions.Count && SelectQuestion(index);
        }

        int upper = Rune.ToUpperInvariant(c).Value;
        switch (upper)
        {
            case 'H':
                return PrevQuestion();
            case 'L':
                return NextQuestion();
            case 'J':
                return MoveCursor(1);
            case 'K':
                return MoveCursor(-1);
        }

        if (c.Value == ' ')
        {
            return ToggleAtCursor();
        }

        // Option rows never swallow typing (the composer keeps it).
        return false;
    }

    private bool OnCustomRow()
    {
        if (_questions.Count == 0)
        {
            return false;
        }

        int q = SelectedQuestion;
        var item = _questions[q];
        if (!item.AllowCustom)
        {
            return false;
        }

        return State.Questions[q].Cursor >= item.Options.Count;
    }

    private bool AppendCustom(string text)
    {
        if (_questions.Count == 0)
        {
            return false;
        }

        int q = SelectedQuestion;
        if (!_questions[q].AllowCustom)
        {
            return false;
        }

        SetState(State.AppendCustom(q, text));
        return true;
    }

    private bool BackspaceCustom()
    {
        if (!OnCustomRow())
        {
            return false;
        }

        int q = SelectedQuestion;
        if (State.Questions[q].Custom.Length == 0)
        {
            return false;
        }

        // Rune-aware delete is owned by the pure state transition (#2627).
        SetState(State.BackspaceCustom(q));
        return true;
    }

    private int CheckedIndex(int questionIndex)
    {
        if ((uint)questionIndex >= (uint)_questions.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(questionIndex));
        }

        return questionIndex;
    }

    private int RowCount(int q)
    {
        var item = _questions[q];
        return item.Options.Count + (item.AllowCustom ? 1 : 0);
    }
}
