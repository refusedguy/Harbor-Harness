using System.Collections.Frozen;
using System.Text;
using Harbor.Abstractions.Speech;
using Harbor.Ui.App.Composer;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Rendering.Input;
using Engine = Harbor.Tui.CellForge.Input;

namespace Harbor.Tui.CellForge.Rendering;

/// <summary>What the composer did with the key.</summary>
public enum ComposerAction : byte
{
    /// <summary>Key ignored / not handled.</summary>
    Ignored = 0,

    /// <summary>Buffer or caret changed — repaint the prompt.</summary>
    Edited = 1,

    /// <summary>Enter without modifiers — submit requested.</summary>
    Submitted = 2,

    /// <summary>Ctrl+C on empty buffer — abort signal (caller quits/cancels).</summary>
    Aborted = 3,

    /// <summary>Ctrl+D — start or stop dictation (host runs the async toggle).</summary>
    DictationToggle = 4,
}

/// <summary>
///     TUI adapter for the inline composer (ADR-088 S7). State ownership moved
///     to <see cref="ComposerStateController"/> / <see cref="ComposerUiState"/>
///     in <c>Harbor.Ui.App</c>; this class only translates decoded key events
///     into semantic edits/history/vim actions, reads props for painting and
///     forwards host actions. Key table + kitty-modifier aware Enter split stay
///     here as input translation; buffer, history, queue, vim and dictation
///     state live in the shared store slice.
/// </summary>
public sealed class ComposerController
{
    private readonly ComposerStateController _state;

    /// <summary>Live prompt editing engine (app-owned; read by TUI painters).</summary>
    public PromptBuffer Buffer => _state.Buffer;

    /// <summary>App-owned composer state controller (shared store + buffer + dictation).</summary>
    internal ComposerStateController StateController => _state;

    /// <summary>Readline-style submitted-prompt history rail.</summary>
    public PromptHistoryState History => _state.History;

    /// <summary>Monotonic edit revision (typing-feedback window source).</summary>
    public long Revision => _state.Revision;

    /// <summary>Number of prompts waiting for the agent to idle (dock-counter source).</summary>
    public int QueuedCount => _state.QueuedCount;

    /// <summary>Oldest-first snapshot of the waiting prompts (queue-dialog source).</summary>
    public IReadOnlyList<string> QueuedPrompts => _state.QueuedPrompts;

    /// <summary>Dock-counter line for the prompt rail; null when the queue is empty.</summary>
    public string? QueuedCounterText() => _state.QueuedCounterText();

    /// <summary>Live transcript/dictation state; status chrome reads <see cref="DictationUiState.StatusLabel"/>.</summary>
    public DictationUiState Dictation => _state.Dictation;

    /// <summary>The backend driving dictation. Exposed so the host can report "offline".</summary>
    public ISpeechToText SpeechToText => _state.SpeechToText;

    /// <summary>Refusal reason from the last <see cref="ToggleDictationAsync"/> start attempt; null on success.</summary>
    public string? DictationRejection => _state.DictationRejection;

    /// <summary>
    ///     Gesture→opaque-action-id table for the composer's key families (#3621).
    ///     Chords are data here; <see cref="ComposerAction"/> stays the host contract
    ///     and the buffer methods stay the effects.
    /// </summary>
    private readonly Engine.KeyContext _composerKeyContext = BuildKeyContext();

    /// <summary>
    ///     The composer's key context. Bindings are data, so a host may rebind or
    ///     unbind a gesture; the action ids stay opaque to the engine primitive.
    /// </summary>
    public Engine.KeyContext ComposerKeyContext => _composerKeyContext;

    /// <summary>Composer with the offline (no-audio) dictation placeholder.</summary>
    public ComposerController() : this(new OfflineSpeechToText())
    {
    }

    /// <summary>Composer with an injected recognition backend.</summary>
    public ComposerController(ISpeechToText speechToText)
        : this(store: null, speechToText ?? throw new ArgumentNullException(nameof(speechToText)))
    {
    }

    /// <summary>Composer wired to a shared store (S7: host/composition root) and an optional backend.</summary>
    public ComposerController(HarborUiStore? store, ISpeechToText? speechToText = null)
    {
        _state = new ComposerStateController(store, speechToText);
    }

    /// <summary>Whether a history-recall walk is in flight (Up without the final Down yet).</summary>
    public bool IsRecalling => _state.IsRecalling;

    /// <summary>Vim editing layer enabled flag.</summary>
    public bool VimEnabled => _state.VimEnabled;

    /// <summary>Vim NORMAL mode active.</summary>
    public bool VimNormalMode => _state.VimNormalMode;

    /// <summary>Records a store-submitted line into the MRU rail.</summary>
    public void PushSubmitted(string entry) => _state.PushSubmitted(entry);

    /// <summary>Drops every history entry and any in-flight walk.</summary>
    public void ClearHistory() => _state.ClearHistory();

    /// <summary>Replaces the history rail with session history (oldest-first).</summary>
    public void SyncHistory(IEnumerable<string> entriesOldestFirst) => _state.SyncHistory(entriesOldestFirst);

    /// <summary>Queues a busy-time submit: trims, drops empties, keeps every deliberate submit.</summary>
    public void EnqueueQueued(string text) => _state.EnqueueQueued(text);

    /// <summary>FIFO take for the idle drain; false when the queue is empty.</summary>
    public bool TryDequeueQueued(out string text) => _state.TryDequeueQueued(out text);

    /// <summary>Undo: drops the NEWEST queued prompt and hands its text back.</summary>
    public bool TryUndoQueued(out string text) => _state.TryUndoQueued(out text);

    /// <summary>Removes one queued prompt by oldest-first index; false out of range.</summary>
    public bool TryRemoveQueuedAt(int index, out string text) => _state.TryRemoveQueuedAt(index, out text);

    /// <summary>Drops every waiting prompt (session switch: the queue never survives it).</summary>
    public void ClearQueued() => _state.ClearQueued();

    /// <summary>Abort path: drops the queue but hands the newest payload back instead of losing it.</summary>
    public bool ClearQueuedReturningLast(out string? last) => _state.ClearQueuedReturningLast(out last);

    /// <summary>Returns an undo/cancel payload to the composer (caret lands at the end).</summary>
    public void RestoreToComposer(string text) => _state.RestoreToComposer(text);

    /// <summary>Replaces a char range in the draft and bumps the edit revision (picker commits).</summary>
    public EditOutcome ReplaceBufferRange(int start, int count, string replacement) =>
        _state.ReplaceBufferRange(start, count, replacement);

    /// <summary>Insert text at the caret and mirror the composer state snapshot (paste).</summary>
    public void InsertText(string text) => _state.InsertText(text);

    /// <summary>Clear the draft and mirror the composer state snapshot (session switch/clear).</summary>
    public void ClearDraft() => _state.ClearDraft();

    /// <summary>Take the submitted text (clearing the buffer) and mirror the cleared snapshot.</summary>
    public string TakeText() => _state.TakeText();

    /// <summary>Mirror direct buffer mutations into the composer state snapshot.</summary>
    public void SyncDraft() => _state.SyncDraftFromBuffer();

    /// <summary>Enable or disable the vim editing layer (disabling resets NORMAL mode).</summary>
    public void SetVimEnabled(bool enabled) => _state.SetVimEnabled(enabled);

    /// <summary>Enter or leave vim NORMAL mode while enabled.</summary>
    public void SetVimNormalMode(bool normalMode) => _state.SetVimNormalMode(normalMode);

    /// <summary>Reset vim to insert semantics without changing Enabled.</summary>
    public void ResetVim() => _state.ResetVim();

    /// <summary>Update busy/disabled indicator state in the composer slice.</summary>
    public void SetBusy(bool isBusy) => _state.SetBusy(isBusy);

    /// <summary>Update disabled indicator state in the composer slice.</summary>
    public void SetDisabled(bool isDisabled) => _state.SetDisabled(isDisabled);

    /// <summary>
    ///     Records the current buffer snapshot into the composer slice and
    ///     returns <see cref="ComposerAction.Edited"/> so key handlers share one
    ///     edit-revision path.
    /// </summary>
    public ComposerAction NotifyEdited()
    {
        _state.SyncDraftFromBuffer();
        return ComposerAction.Edited;
    }

    /// <summary>Routes one decoded key event. Pure state machine over the buffer.</summary>
    public ComposerAction HandleKey(in KeyEvent key) => HandleKeyCore(ToEngineKey(key));

    /// <summary>Routes one decoded engine key event (same behavior as the UI-framework overload).</summary>
    public ComposerAction HandleKey(in Engine.KeyEvent key) => HandleKeyCore(key);

    private ComposerAction HandleKeyCore(in Engine.KeyEvent key)
    {
        if (key.EventType != Engine.KeyEventType.Press && key.EventType != Engine.KeyEventType.Repeat)
        {
            return ComposerAction.Ignored;
        }

        // Ctrl+D is a command chord, not text: exact Ctrl, press-only so a held key
        // cannot toggle twice. The host performs the async toggle; the state machine
        // only names the gesture.
        if (key.EventType == Engine.KeyEventType.Press
            && key.Key == Engine.KeyCode.Char
            && (key.Character.Value == 'd' || key.Character.Value == 'D')
            && key.Modifiers == Engine.KeyModifiers.Ctrl)
        {
            return ComposerAction.DictationToggle;
        }

        // Enter split is handled by EnterPolicy (#359 kitty-disambiguate) and stays here.
        if (key.Key == Engine.KeyCode.Enter)
        {
            return HandleEnter((KeyModifiers)(byte)key.Modifiers);
        }

        // Plain text insertion: AcceptsTypedChar split stays in the controller.
        if (key.Key == Engine.KeyCode.Char && Engine.KeyModifierGate.AcceptsTypedChar(key.Modifiers))
        {
            _ = Buffer.Insert(key.Character);
            return NotifyEdited();
        }

        // Gesture→opaque action id for char-chords, edit-chords and history keys.
        if (!_composerKeyContext.TryMatch(key, out var hit))
        {
            return ComposerAction.Ignored;
        }

        // A no-action binding deliberately swallows the gesture; an action id the
        // host does not implement is the same outcome, not a fall-through.
        return hit.ActionId is { } actionId && ComposerActions.TryGetValue(actionId, out var run)
            ? run(this)
            : ComposerAction.Ignored;
    }

    private static Engine.KeyEvent ToEngineKey(in KeyEvent key) =>
        new((Engine.KeyCode)(byte)key.Key, key.Character, (Engine.KeyModifiers)(byte)key.Modifiers,
            (Engine.KeyEventType)(byte)key.EventType, key.IsKittyEncoded, key.Codepoint);

    /// <summary>Action-id dispatch for <see cref="_composerKeyContext"/>.</summary>
    private static readonly FrozenDictionary<string, Func<ComposerController, ComposerAction>> ComposerActions =
        new Dictionary<string, Func<ComposerController, ComposerAction>>(StringComparer.Ordinal)
        {
            // Char chords
            ["char.ctrl-c"] = static c => c.Buffer.IsEmpty ? ComposerAction.Aborted : c.ClearAll(),
            ["char.ctrl-u"] = static c => { _ = c.Buffer.DeleteToLineStart(); return c.NotifyEdited(); },
            ["char.ctrl-w"] = static c => { _ = c.Buffer.DeleteWordBackward(); return c.NotifyEdited(); },
            ["char.ctrl-a"] = static c => { _ = c.Buffer.MoveToLineStart(); return c.NotifyEdited(); },
            ["char.ctrl-e"] = static c => { _ = c.Buffer.MoveToLineEnd(); return c.NotifyEdited(); },
            ["char.ctrl-z"] = static c => c.Buffer.Undo().Kind == EditOutcomeKind.Unchanged
                ? ComposerAction.Ignored
                : c.NotifyEdited(),
            ["char.ctrl-shift-z"] = static c => c.Buffer.Redo().Kind == EditOutcomeKind.Unchanged
                ? ComposerAction.Ignored
                : c.NotifyEdited(),
            ["char.ctrl-k"] = static c => { _ = c.Buffer.DeleteToLineEnd(); return c.NotifyEdited(); },
            ["char.ctrl-y"] = static c => c.Yank(),
            ["char.meta-b"] = static c => { _ = c.Buffer.MoveWordLeft(); return c.NotifyEdited(); },
            ["char.meta-f"] = static c => { _ = c.Buffer.MoveWordRight(); return c.NotifyEdited(); },
            ["char.meta-d"] = static c => { _ = c.Buffer.DeleteWordForward(); return c.NotifyEdited(); },
            ["char.meta-s"] = static c => { _ = MarkdownEditOps.ToggleWrap(c.Buffer, "**"); return c.NotifyEdited(); },
            ["char.meta-i"] = static c => { _ = MarkdownEditOps.ToggleWrap(c.Buffer, "*"); return c.NotifyEdited(); },
            ["char.meta-c"] = static c => { _ = MarkdownEditOps.ToggleWrap(c.Buffer, "`"); return c.NotifyEdited(); },
            ["char.meta-h"] = static c => { _ = MarkdownEditOps.ToggleHeading(c.Buffer); return c.NotifyEdited(); },
            ["char.meta-l"] = static c => { _ = MarkdownEditOps.ToggleListItem(c.Buffer); return c.NotifyEdited(); },

            // Edit chords
            ["edit.word-left"] = static c => { _ = c.Buffer.MoveWordLeft(); return c.NotifyEdited(); },
            ["edit.word-right"] = static c => { _ = c.Buffer.MoveWordRight(); return c.NotifyEdited(); },
            ["edit.backspace"] = static c => { _ = c.Buffer.Backspace(); return c.NotifyEdited(); },
            ["edit.delete"] = static c => { _ = c.Buffer.DeleteForward(); return c.NotifyEdited(); },
            ["edit.left"] = static c => { _ = c.Buffer.MoveLeft(); return c.NotifyEdited(); },
            ["edit.right"] = static c => { _ = c.Buffer.MoveRight(); return c.NotifyEdited(); },
            ["edit.home"] = static c => { _ = c.Buffer.MoveToLineStart(); return c.NotifyEdited(); },
            ["edit.end"] = static c => { _ = c.Buffer.MoveToLineEnd(); return c.NotifyEdited(); },

            // History
            ["history.up"] = static c => c.HandleHistoryUp(),
            ["history.down"] = static c => c.HandleHistoryDown(),
        }.ToFrozenDictionary(StringComparer.Ordinal);

    private ComposerAction Yank()
    {
        if (Buffer.LastKill is not { Length: > 0 } kill)
        {
            return ComposerAction.Ignored;
        }

        _ = Buffer.InsertText(kill);
        return NotifyEdited();
    }

    private ComposerAction HandleHistoryUp()
    {
        // CF-B-005: on the first line + available history recall instead of
        // caret movement; the in-flight draft is saved on this first Up and the
        // app history rail owns the walk.
        if (Buffer.LineIndexOf(Buffer.Cursor) == 0
            && _state.TryRecallPrevious(Buffer.SnapshotText(), out _))
        {
            return ComposerAction.Edited;
        }

        _ = Buffer.MoveUp();
        return NotifyEdited();
    }

    private ComposerAction HandleHistoryDown()
    {
        // CF-B-005: the final step restores the saved draft exactly once
        // (readline), then the walk ends and Down is plain caret movement again.
        if (Buffer.LineIndexOf(Buffer.Cursor) == Buffer.LineCount - 1
            && _state.TryRecallNext(out _))
        {
            return ComposerAction.Edited;
        }

        _ = Buffer.MoveDown();
        return NotifyEdited();
    }

    /// <summary>Enter split, executed from the shared decision (#359, #33/T2).</summary>
    private ComposerAction HandleEnter(KeyModifiers mods)
    {
        return EnterPolicy.Resolve(
            (mods & KeyModifiers.Ctrl) != 0,
            (mods & KeyModifiers.Shift) != 0,
            (mods & KeyModifiers.Alt) != 0,
            (mods & KeyModifiers.Meta) != 0) switch
        {
            EnterDecision.InsertNewline => InsertNewline(),
            EnterDecision.Submit => SubmitDraft(),
            _ => ComposerAction.Ignored,
        };
    }

    private ComposerAction InsertNewline()
    {
        _ = Buffer.Insert(new Rune('\n'));
        return NotifyEdited();
    }

    private ComposerAction SubmitDraft()
    {
        if (TryBackslashContinuation())
        {
            return NotifyEdited();
        }

        _state.PushSubmitted(Buffer.SnapshotText());
        return ComposerAction.Submitted;
    }

    /// <summary>
    ///     Readline-style line continuation: a trailing backslash consumed by
    ///     plain Enter turns into a newline instead of submitting the draft.
    /// </summary>
    private bool TryBackslashContinuation()
    {
        if (Buffer.Cursor != Buffer.Length)
        {
            return false;
        }

        if (!Buffer.SnapshotText().EndsWith('\\'))
        {
            return false;
        }

        _ = Buffer.Backspace();
        _ = Buffer.Insert(new Rune('\n'));
        return true;
    }

    private ComposerAction ClearAll()
    {
        Buffer.Clear();
        _ = _state.Dispatch(new ComposerMsg.DraftCleared(ResetHistory: true));
        return ComposerAction.Edited;
    }

    /// <summary>Builds the composer gesture→action-id context (#3621).</summary>
    private static Engine.KeyContext BuildKeyContext()
    {
        var keys = new Engine.KeyContext("composer");

        // ── Char chords ─────────────────────────────────────────────────────
        BindChar(keys, 'c', Engine.KeyModifiers.Ctrl, "char.ctrl-c");
        BindChar(keys, 'u', Engine.KeyModifiers.Ctrl, "char.ctrl-u");
        BindChar(keys, 'w', Engine.KeyModifiers.Ctrl, "char.ctrl-w");
        BindChar(keys, 'a', Engine.KeyModifiers.Ctrl, "char.ctrl-a");
        BindChar(keys, 'e', Engine.KeyModifiers.Ctrl, "char.ctrl-e");
        BindChar(keys, 'z', Engine.KeyModifiers.Ctrl, "char.ctrl-z");
        // Kitty CSI-u reports the shifted codepoint; legacy terminals cannot express C-S-z distinctly.
        BindChar(keys, 'Z', Engine.KeyModifiers.Ctrl | Engine.KeyModifiers.Shift, "char.ctrl-shift-z");
        BindChar(keys, 'k', Engine.KeyModifiers.Ctrl, "char.ctrl-k");
        BindChar(keys, 'y', Engine.KeyModifiers.Ctrl, "char.ctrl-y");
        // Ctrl+R recalls the previous submitted prompt (readline history alias).
        BindChar(keys, 'r', Engine.KeyModifiers.Ctrl, "history.up");

        // Alt/Meta word + markdown chords.
        BindCharAltOrMeta(keys, 'b', "char.meta-b");
        BindCharAltOrMeta(keys, 'f', "char.meta-f");
        BindCharAltOrMeta(keys, 'd', "char.meta-d");
        BindCharAltOrMeta(keys, 's', "char.meta-s");
        BindCharAltOrMeta(keys, 'i', "char.meta-i");
        BindCharAltOrMeta(keys, 'c', "char.meta-c");
        BindCharAltOrMeta(keys, 'h', "char.meta-h");
        BindCharAltOrMeta(keys, 'l', "char.meta-l");

        // ── Edit chords ─────────────────────────────────────────────────────
        BindWordJump(keys, Engine.KeyCode.Left, "edit.word-left");
        BindWordJump(keys, Engine.KeyCode.Right, "edit.word-right");

        // Backspace is text-editing, not a chord: Shift is a case-shaper and stays admitted.
        BindKey(keys, Engine.KeyCode.Backspace, Engine.KeyModifiers.None, "edit.backspace");
        BindKey(keys, Engine.KeyCode.Backspace, Engine.KeyModifiers.Shift, "edit.backspace");

        // Delete/Home/End are unmodified commands.
        BindKey(keys, Engine.KeyCode.Delete, Engine.KeyModifiers.None, "edit.delete");
        BindKey(keys, Engine.KeyCode.Home, Engine.KeyModifiers.None, "edit.home");
        BindKey(keys, Engine.KeyCode.End, Engine.KeyModifiers.None, "edit.end");

        // Plain arrows move by rune; Shift and Alt are gestures AT THIS SITE.
        BindPlainArrow(keys, Engine.KeyCode.Left, "edit.left");
        BindPlainArrow(keys, Engine.KeyCode.Right, "edit.right");

        // ── History ─────────────────────────────────────────────────────────
        BindKey(keys, Engine.KeyCode.Up, Engine.KeyModifiers.None, "history.up");
        BindKey(keys, Engine.KeyCode.Down, Engine.KeyModifiers.None, "history.down");

        return keys;
    }

    private static void BindChar(Engine.KeyContext keys, char c, Engine.KeyModifiers mods, string actionId) =>
        keys.Bind(Engine.KeyGesture.ForChar(c, mods), actionId);

    private static void BindKey(Engine.KeyContext keys, Engine.KeyCode key, Engine.KeyModifiers mods, string actionId) =>
        keys.Bind(Engine.KeyGesture.ForKey(key, mods), actionId);

    private static void BindCharAltOrMeta(Engine.KeyContext keys, char c, string actionId)
    {
        BindChar(keys, c, Engine.KeyModifiers.Alt, actionId);
        BindChar(keys, c, Engine.KeyModifiers.Meta, actionId);
    }

    private static void BindWordJump(Engine.KeyContext keys, Engine.KeyCode key, string actionId)
    {
        BindKey(keys, key, Engine.KeyModifiers.Ctrl, actionId);
        BindKey(keys, key, Engine.KeyModifiers.Meta, actionId);
        BindKey(keys, key, Engine.KeyModifiers.Ctrl | Engine.KeyModifiers.Meta, actionId);
    }

    private static void BindPlainArrow(Engine.KeyContext keys, Engine.KeyCode key, string actionId)
    {
        BindKey(keys, key, Engine.KeyModifiers.None, actionId);
        BindKey(keys, key, Engine.KeyModifiers.Shift, actionId);
        BindKey(keys, key, Engine.KeyModifiers.Alt, actionId);
        BindKey(keys, key, Engine.KeyModifiers.Shift | Engine.KeyModifiers.Alt, actionId);
    }

    // ── Dictation session (#2541, state in ComposerStateController/S7) ──────

    /// <summary>
    /// Ctrl+D entry point: starts a session while idle, stops the running one
    /// otherwise. Returns true when the session changed state, false when the
    /// start was refused (see <see cref="DictationRejection"/>).
    /// </summary>
    public Task<bool> ToggleDictationAsync(bool agentStreaming, CancellationToken callerToken = default) =>
        _state.ToggleDictationAsync(agentStreaming, callerToken);

    /// <summary>Cancel: drop the in-flight partial and restore the exact pre-dictation text.</summary>
    public Task CancelDictationAsync() => _state.CancelDictationAsync();
}
