using System.Collections.Immutable;
using Harbor.Abstractions.Speech;
using Harbor.Ui.App.State;

namespace Harbor.Ui.App.Composer;

/// <summary>
///     Renderer-neutral composer controller (ADR-088 S7). Owns the efficient
///     <see cref="PromptBuffer"/> editing engine and the speech backend session
///     lifetime, folds every semantic transition into the shared
///     <see cref="HarborUiStore"/> through <see cref="HarborAppMsg.Composer"/>
///     and <see cref="ComposerReducer"/>, and keeps the buffer snapshot in the
///     store slice. Renderers read the buffer/props and forward semantic
///     operations/keys; no state is owned by the CellForge adapter anymore.
/// </summary>
public sealed class ComposerStateController
{
    private readonly HarborUiStore _store;
    private readonly ISpeechToText _speechToText;
    private CancellationTokenSource? _dictationCts;
    private Task? _dictationTask;

    /// <summary>Construct over a shared store (or a private one when null) and a speech backend.</summary>
    public ComposerStateController(HarborUiStore? store = null, ISpeechToText? speechToText = null)
    {
        _store = store ?? HarborAppReducer.CreateStore();
        _speechToText = speechToText ?? new OfflineSpeechToText();
    }

    /// <summary>The store that owns the composer slice.</summary>
    public HarborUiStore Store => _store;

    /// <summary>Live zero-allocation prompt editing engine.</summary>
    public PromptBuffer Buffer { get; } = new();

    /// <summary>Current composer slice projected from the shared store.</summary>
    public ComposerUiState State => _store.State.Composer;

    /// <summary>The backend driving dictation (host can report availability).</summary>
    public ISpeechToText SpeechToText => _speechToText;

    /// <summary>Monotonic edit revision (typing-feedback window source).</summary>
    public long Revision => State.Revision;

    /// <summary>Readline-style submitted-prompt history rail.</summary>
    public PromptHistoryState History => State.History;

    /// <summary>Whether a history-recall walk is in flight.</summary>
    public bool IsRecalling => State.IsRecalling;

    /// <summary>Number of prompts waiting for the agent to idle.</summary>
    public int QueuedCount => State.QueuedCount;

    /// <summary>Oldest-first snapshot of waiting prompts (reference-stable between mutations).</summary>
    public IReadOnlyList<string> QueuedPrompts => State.QueuedPrompts;

    /// <summary>Dictation status/voice indicator state.</summary>
    public DictationUiState Dictation => State.Dictation;

    /// <summary>Refusal reason from the last dictation start attempt; null on success.</summary>
    public string? DictationRejection => State.DictationRejection;

    /// <summary>Whether the agent is running.</summary>
    public bool IsBusy => State.IsBusy;

    /// <summary>Whether the composer is disabled.</summary>
    public bool IsDisabled => State.IsDisabled;

    /// <summary>Dock-counter line for the prompt rail; null when the queue is empty.</summary>
    public string? QueuedCounterText() => State.QueuedCounterText();

    /// <summary>Push a composer message through the shared store.</summary>
    public HarborEffect Dispatch(ComposerMsg message) =>
        _store.Dispatch(new HarborAppMsg.Composer(message));

    /// <summary>Mirror the live buffer text/cursor into the store snapshot (edit revision bumps).</summary>
    public void SyncDraftFromBuffer() =>
        _ = Dispatch(new ComposerMsg.DraftChanged(Buffer.SnapshotText(), Buffer.Cursor));

    /// <summary>Apply the store snapshot draft/cursor back to the live buffer.</summary>
    public void SyncBufferFromState()
    {
        ComposerUiState state = State;
        if (!Buffer.IsEquivalentTo(state.Draft))
        {
            Buffer.Clear();
            if (state.Draft.Length != 0)
            {
                _ = Buffer.InsertText(state.Draft);
            }
        }

        _ = Buffer.MoveTo(Math.Clamp(state.Cursor, 0, Buffer.Length));
    }

    /// <summary>Insert text at the caret and mirror the snapshot (paste/host insertion).</summary>
    public void InsertText(string text)
    {
        _ = Buffer.InsertText(text);
        SyncDraftFromBuffer();
    }

    /// <summary>Clear the live draft and mirror the snapshot (session switch).</summary>
    public void ClearDraft()
    {
        Buffer.Clear();
        SyncDraftFromBuffer();
    }

    /// <summary>Take the submitted text (clearing the buffer) and mirror the cleared snapshot.</summary>
    public string TakeText()
    {
        string text = Buffer.TakeText();
        SyncDraftFromBuffer();
        return text;
    }

    /// <summary>Record a store-submitted line into the MRU rail.</summary>
    public void PushSubmitted(string entry) =>
        _ = Dispatch(new ComposerMsg.HistoryPush(entry));

    /// <summary>Drop every history entry and any in-flight walk.</summary>
    public void ClearHistory() =>
        _ = Dispatch(new ComposerMsg.HistoryClear());

    /// <summary>Replace the history rail with session history (oldest-first).</summary>
    public void SyncHistory(IEnumerable<string> entriesOldestFirst)
    {
        ArgumentNullException.ThrowIfNull(entriesOldestFirst);
        ImmutableArray<string> entries = [.. entriesOldestFirst];
        _ = Dispatch(new ComposerMsg.HistorySync(entries));
    }

    /// <summary>Walk back one history entry and apply it to the buffer; false at boundary.</summary>
    public bool TryRecallPrevious(string currentDraft, out string entry)
    {
        ComposerUiState before = State;
        _ = Dispatch(new ComposerMsg.HistoryRecallPrevious(currentDraft));
        if (ReferenceEquals(State, before))
        {
            entry = string.Empty;
            return false;
        }

        entry = State.Draft;
        SyncBufferFromState();
        return true;
    }

    /// <summary>Walk forward one history entry (or restore the saved draft); false when idle.</summary>
    public bool TryRecallNext(out string entry)
    {
        ComposerUiState before = State;
        _ = Dispatch(new ComposerMsg.HistoryRecallNext());
        if (ReferenceEquals(State, before))
        {
            entry = string.Empty;
            return false;
        }

        entry = State.Draft;
        SyncBufferFromState();
        return true;
    }

    /// <summary>Returns an undo/cancel payload to the composer at the caret.</summary>
    public void RestoreToComposer(string text)
    {
        _ = Buffer.InsertText(text);
        SyncDraftFromBuffer();
    }

    /// <summary>Replaces a char range in the draft and bumps the edit revision (picker commits).</summary>
    public EditOutcome ReplaceBufferRange(int start, int count, string replacement)
    {
        EditOutcome outcome = Buffer.ReplaceRange(start, count, replacement);
        if (outcome.Kind != EditOutcomeKind.Unchanged)
        {
            SyncDraftFromBuffer();
        }

        return outcome;
    }

    /// <summary>Queues a busy-time submit: trims, drops empties.</summary>
    public void EnqueueQueued(string text) =>
        _ = Dispatch(new ComposerMsg.QueueEnqueue(text));

    /// <summary>FIFO take for the idle drain; false when the queue is empty.</summary>
    public bool TryDequeueQueued(out string text)
    {
        IReadOnlyList<string> prompts = State.QueuedPrompts;
        if (prompts.Count == 0)
        {
            text = string.Empty;
            return false;
        }

        text = prompts[0];
        _ = Dispatch(new ComposerMsg.QueueDequeue());
        return true;
    }

    /// <summary>Undo: drops the newest queued prompt and returns its text.</summary>
    public bool TryUndoQueued(out string text)
    {
        IReadOnlyList<string> prompts = State.QueuedPrompts;
        if (prompts.Count == 0)
        {
            text = string.Empty;
            return false;
        }

        text = prompts[^1];
        _ = Dispatch(new ComposerMsg.QueueUndoNewest());
        return true;
    }

    /// <summary>Removes one queued prompt by oldest-first index; false out of range.</summary>
    public bool TryRemoveQueuedAt(int index, out string text)
    {
        IReadOnlyList<string> prompts = State.QueuedPrompts;
        if ((uint)index >= (uint)prompts.Count)
        {
            text = string.Empty;
            return false;
        }

        text = prompts[index];
        _ = Dispatch(new ComposerMsg.QueueRemoveAt(index));
        return true;
    }

    /// <summary>Drops every waiting prompt.</summary>
    public void ClearQueued() =>
        _ = Dispatch(new ComposerMsg.QueueClear());

    /// <summary>Abort path: drops the queue and returns the newest payload; false when empty.</summary>
    public bool ClearQueuedReturningLast(out string? last)
    {
        IReadOnlyList<string> prompts = State.QueuedPrompts;
        if (prompts.Count == 0)
        {
            last = null;
            return false;
        }

        last = prompts[^1];
        _ = Dispatch(new ComposerMsg.QueueClear());
        return true;
    }

    /// <summary>Vim layer enabled flag.</summary>
    public bool VimEnabled => State.Vim.Enabled;

    /// <summary>Vim NORMAL mode flag (only meaningful while enabled).</summary>
    public bool VimNormalMode => State.Vim.NormalMode;

    /// <summary>Enable or disable the vim layer; disabling resets NORMAL mode.</summary>
    public void SetVimEnabled(bool enabled) =>
        _ = Dispatch(new ComposerMsg.VimSetEnabled(enabled));

    /// <summary>Enter or leave NORMAL mode while vim is enabled.</summary>
    public void SetVimNormalMode(bool normalMode) =>
        _ = Dispatch(new ComposerMsg.VimSetNormal(normalMode));

    /// <summary>Reset vim to insert semantics without changing Enabled.</summary>
    public void ResetVim() =>
        _ = Dispatch(new ComposerMsg.VimReset());

    /// <summary>Update busy indicator state.</summary>
    public void SetBusy(bool isBusy) =>
        _ = Dispatch(new ComposerMsg.BusyChanged(isBusy));

    /// <summary>Update disabled indicator state.</summary>
    public void SetDisabled(bool isDisabled) =>
        _ = Dispatch(new ComposerMsg.DisabledChanged(isDisabled));

    /// <summary>
    /// Ctrl+D entry point: starts a session while idle, stops the running one
    /// otherwise. Returns true when the session changed state, false when the
    /// start was refused (see <see cref="DictationRejection"/>).
    /// </summary>
    public async Task<bool> ToggleDictationAsync(bool agentStreaming, CancellationToken callerToken = default)
    {
        if (!State.Dictation.IsActive)
        {
            await RetireSessionAsync().ConfigureAwait(false);
        }

        HarborEffect effect = Dispatch(new ComposerMsg.DictationToggleRequested(
            agentStreaming,
            Buffer.SnapshotText()));

        if (effect is HarborEffect.StartDictation)
        {
            SyncBufferFromState();
            _dictationCts = CancellationTokenSource.CreateLinkedTokenSource(callerToken);
            _dictationTask = RunSessionAsync(_dictationCts.Token);
            return true;
        }

        if (effect is HarborEffect.StopDictation)
        {
            await RetireSessionAsync().ConfigureAwait(false);
            if (State.Dictation.IsActive)
            {
                _ = Dispatch(new ComposerMsg.DictationCancel());
                SyncBufferFromState();
            }

            return true;
        }

        return false;
    }

    /// <summary>
    /// Cancel: drop the in-flight partial and restore the exact pre-dictation
    /// text. The state is cancelled before the backend is signalled, so a final
    /// delivered during shutdown is ignored rather than committed.
    /// </summary>
    public async Task CancelDictationAsync()
    {
        if (!State.Dictation.IsActive && State.Dictation.Status != DictationStatus.Error)
        {
            return;
        }

        _ = Dispatch(new ComposerMsg.DictationCancel());
        SyncBufferFromState();
        await RetireSessionAsync().ConfigureAwait(false);
    }

    private async Task RetireSessionAsync()
    {
        CancellationTokenSource? cts = _dictationCts;
        if (cts is null)
        {
            return;
        }

        Task? task = _dictationTask;
        _dictationCts = null;
        _dictationTask = null;
        cts.Cancel();
        if (task is not null)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // A backend ending on its cancellation token is normal.
            }
        }

        cts.Dispose();
    }

    private async Task RunSessionAsync(CancellationToken ct)
    {
        try
        {
            await _speechToText.StartAsync(OnDictationPartial, OnDictationFinal, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Stop / cancel asked for this; the buffer decides commit vs restore.
        }
        catch (Exception ex)
        {
            _ = Dispatch(new ComposerMsg.DictationFail(ex.Message));
            SyncBufferFromState();
        }
    }

    private void OnDictationPartial(string transcript)
    {
        _ = Dispatch(new ComposerMsg.DictationPartial(transcript));
        SyncBufferFromState();
    }

    private void OnDictationFinal(string transcript)
    {
        _ = Dispatch(new ComposerMsg.DictationFinal(transcript));
        SyncBufferFromState();
    }
}
