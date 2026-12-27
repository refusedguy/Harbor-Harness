using System.Collections.Immutable;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;

namespace Harbor.Ui.App.Composer;

/// <summary>Vim editing-layer flags for the composer (key routing stays in the TUI adapter).</summary>
public readonly record struct ComposerVimState(bool Enabled, bool NormalMode)
{
    /// <summary>Disabled, insert semantics.</summary>
    public static readonly ComposerVimState Default = new(false, false);
}

/// <summary>
///     Immutable composer/prompt state slice (ADR-088 S7). It owns the
///     readline history rail and walk, the busy-time prompt queue, vim mode
///     flags, dictation status/voice indicator state, edit revision and the
///     draft snapshot (mirrored with the efficient
///     <see cref="PromptBuffer"/> engine owned by <see cref="ComposerStateController"/>).
///     All transitions are pure through <see cref="ComposerReducer"/>.
/// </summary>
public sealed record ComposerUiState
{
    /// <summary>The shared empty composer slice.</summary>
    public static readonly ComposerUiState Empty = new();

    /// <summary>Draft text snapshot (the live editing engine is <see cref="PromptBuffer"/>).</summary>
    public string Draft { get; init; } = string.Empty;

    /// <summary>UTF-16 caret offset into <see cref="Draft"/>.</summary>
    public int Cursor { get; init; }

    /// <summary>Monotonic edit revision (typing-feedback window source).</summary>
    public long Revision { get; init; }

    /// <summary>Readline-style submitted-prompt history rail and walk state.</summary>
    public PromptHistoryState History { get; init; } = PromptHistoryState.Empty;

    /// <summary>Waiting prompts, oldest-first; reference-stable until a queue mutation.</summary>
    public IReadOnlyList<string> QueuedPrompts { get; init; } = Array.Empty<string>();

    /// <summary>Vim editing-layer flags.</summary>
    public ComposerVimState Vim { get; init; } = ComposerVimState.Default;

    /// <summary>Dictation/voice session state (indicator source).</summary>
    public DictationUiState Dictation { get; init; } = DictationUiState.Empty;

    /// <summary>Refusal reason from the last dictation start attempt; null on success.</summary>
    public string? DictationRejection { get; init; }

    /// <summary>Whether the agent is streaming/running (composer busy indicator).</summary>
    public bool IsBusy { get; init; }

    /// <summary>Whether the composer is disabled by the host.</summary>
    public bool IsDisabled { get; init; }

    /// <summary>Whether the draft is empty.</summary>
    public bool IsEmpty => Draft.Length == 0;

    /// <summary>Whether a history-recall walk is in flight.</summary>
    public bool IsRecalling => History.IsWalking;

    /// <summary>Number of prompts waiting for the agent to idle.</summary>
    public int QueuedCount => QueuedPrompts.Count;

    /// <summary>Dock-counter line for the prompt rail; null when the queue is empty.</summary>
    public string? QueuedCounterText() =>
        QueuedPrompts.Count > 0 ? $"⏳ {QueuedPrompts.Count} queued" : null;
}

/// <summary>Pure composer slice messages; every field is immutable data.</summary>
public abstract record ComposerMsg
{
    /// <summary>The live buffer changed (edit or caret move).</summary>
    public sealed record DraftChanged(string Text, int Cursor) : ComposerMsg;

    /// <summary>Replace the draft and pin the caret to the end (restore/recall/dictation).</summary>
    public sealed record DraftRestored(string Text) : ComposerMsg;

    /// <summary>Clear the draft (Ctrl+C), optionally resetting the history walk.</summary>
    public sealed record DraftCleared(bool ResetHistory) : ComposerMsg;

    /// <summary>Record a submitted prompt into the MRU history rail.</summary>
    public sealed record HistoryPush(string Entry) : ComposerMsg;

    /// <summary>Drop every history entry and any in-flight walk.</summary>
    public sealed record HistoryClear : ComposerMsg;

    /// <summary>Replace the history rail with session history (oldest-first).</summary>
    public sealed record HistorySync(ImmutableArray<string> Entries) : ComposerMsg;

    /// <summary>Walk back one history entry (or stay unchanged at a boundary).</summary>
    public sealed record HistoryRecallPrevious(string CurrentDraft) : ComposerMsg;

    /// <summary>Walk forward one history entry, restoring the saved draft at the end.</summary>
    public sealed record HistoryRecallNext : ComposerMsg;

    /// <summary>Queue a busy-time submit; trims and drops empty text.</summary>
    public sealed record QueueEnqueue(string Text) : ComposerMsg;

    /// <summary>Take the oldest queued prompt.</summary>
    public sealed record QueueDequeue : ComposerMsg;

    /// <summary>Drop the newest queued prompt (undo).</summary>
    public sealed record QueueUndoNewest : ComposerMsg;

    /// <summary>Remove one queued prompt by oldest-first index.</summary>
    public sealed record QueueRemoveAt(int Index) : ComposerMsg;

    /// <summary>Drop every waiting prompt.</summary>
    public sealed record QueueClear : ComposerMsg;

    /// <summary>Enable or disable the vim layer; disabling resets NORMAL mode.</summary>
    public sealed record VimSetEnabled(bool Enabled) : ComposerMsg;

    /// <summary>Enter or leave NORMAL mode while vim is enabled.</summary>
    public sealed record VimSetNormal(bool NormalMode) : ComposerMsg;

    /// <summary>Reset the vim layer to insert semantics without changing Enabled.</summary>
    public sealed record VimReset : ComposerMsg;

    /// <summary>
    /// Ctrl+D request: starts a session or stops the active one. The reducer
    /// classifies it into a <see cref="HarborEffect"/> (start, stop, or refusal).
    /// </summary>
    public sealed record DictationToggleRequested(bool AgentStreaming, string Baseline) : ComposerMsg;

    /// <summary>A replacement partial transcript arrived.</summary>
    public sealed record DictationPartial(string Transcript) : ComposerMsg;

    /// <summary>The final transcript arrived (commits at most once).</summary>
    public sealed record DictationFinal(string Transcript) : ComposerMsg;

    /// <summary>Cancel without committing and restore the baseline.</summary>
    public sealed record DictationCancel : ComposerMsg;

    /// <summary>The backend failed; show the error and restore the baseline.</summary>
    public sealed record DictationFail(string Error) : ComposerMsg;

    /// <summary>Agent run state changed (busy/disabled indicator).</summary>
    public sealed record BusyChanged(bool IsBusy) : ComposerMsg;

    /// <summary>Host enabled/disabled the composer.</summary>
    public sealed record DisabledChanged(bool IsDisabled) : ComposerMsg;
}

/// <summary>Pure reducer for <see cref="ComposerUiState"/>.</summary>
public static class ComposerReducer
{
    private static ReduceResult<ComposerUiState, HarborEffect> NoOp(ComposerUiState state) =>
        new(state, HarborEffect.NoneInstance);

    public static ReduceResult<ComposerUiState, HarborEffect> Reduce(ComposerUiState state, ComposerMsg msg) => msg switch
    {
        ComposerMsg.DraftChanged m => NoOp(state with
        {
            Draft = m.Text,
            Cursor = Math.Clamp(m.Cursor, 0, m.Text.Length),
            Revision = state.Revision + 1,
        }),
        ComposerMsg.DraftRestored m => NoOp(state with
        {
            Draft = m.Text,
            Cursor = m.Text.Length,
            Revision = state.Revision + 1,
        }),
        ComposerMsg.DraftCleared m => NoOp(state with
        {
            Draft = string.Empty,
            Cursor = 0,
            Revision = state.Revision + 1,
            History = m.ResetHistory ? state.History.Reset() : state.History,
        }),
        ComposerMsg.HistoryPush m => PushHistory(state, m.Entry),
        ComposerMsg.HistoryClear => ClearHistory(state),
        ComposerMsg.HistorySync m => NoOp(state with
        {
            History = PromptHistoryState.FromOldestFirst(m.Entries)
        }),
        ComposerMsg.HistoryRecallPrevious m => RecallPrevious(state, m.CurrentDraft),
        ComposerMsg.HistoryRecallNext => RecallNext(state),
        ComposerMsg.QueueEnqueue m => Enqueue(state, m.Text),
        ComposerMsg.QueueDequeue => Dequeue(state),
        ComposerMsg.QueueUndoNewest => UndoNewest(state),
        ComposerMsg.QueueRemoveAt m => RemoveAt(state, m.Index),
        ComposerMsg.QueueClear => state.QueuedPrompts.Count == 0
            ? NoOp(state)
            : NoOp(state with { QueuedPrompts = Array.Empty<string>() }),
        ComposerMsg.VimSetEnabled m => SetVimEnabled(state, m.Enabled),
        ComposerMsg.VimSetNormal m => SetVimNormal(state, m.NormalMode),
        ComposerMsg.VimReset => state.Vim.NormalMode
            ? NoOp(state with { Vim = state.Vim with { NormalMode = false } })
            : NoOp(state),
        ComposerMsg.BusyChanged m => state.IsBusy == m.IsBusy
            ? NoOp(state)
            : NoOp(state with { IsBusy = m.IsBusy }),
        ComposerMsg.DisabledChanged m => state.IsDisabled == m.IsDisabled
            ? NoOp(state)
            : NoOp(state with { IsDisabled = m.IsDisabled }),
        ComposerMsg.DictationToggleRequested m => ToggleDictation(state, m.AgentStreaming, m.Baseline),
        ComposerMsg.DictationPartial m => ApplyDictation(state, state.Dictation.AcceptPartial(m.Transcript)),
        ComposerMsg.DictationFinal m => ApplyDictation(state, state.Dictation.AcceptFinal(m.Transcript)),
        ComposerMsg.DictationCancel => ApplyDictation(state, state.Dictation.Cancel()),
        ComposerMsg.DictationFail m => ApplyDictation(state, state.Dictation.Fail(m.Error)),
        _ => NoOp(state),
    };

    private static ReduceResult<ComposerUiState, HarborEffect> PushHistory(ComposerUiState state, string entry)
    {
        PromptHistoryState next = state.History.Push(entry);
        return Equals(next, state.History) ? NoOp(state) : NoOp(state with { History = next });
    }

    private static ReduceResult<ComposerUiState, HarborEffect> ClearHistory(ComposerUiState state)
    {
        PromptHistoryState next = state.History.Clear();
        return Equals(next, state.History) ? NoOp(state) : NoOp(state with { History = next });
    }

    private static ReduceResult<ComposerUiState, HarborEffect> RecallPrevious(ComposerUiState state, string currentDraft)
    {
        if (!state.History.TryRecallPrevious(currentDraft, out PromptHistoryState nextHistory, out string entry))
        {
            return NoOp(state);
        }

        return NoOp(state with
        {
            History = nextHistory,
            Draft = entry,
            Cursor = entry.Length,
            Revision = state.Revision + 1,
        });
    }

    private static ReduceResult<ComposerUiState, HarborEffect> RecallNext(ComposerUiState state)
    {
        if (!state.History.TryRecallNext(out PromptHistoryState nextHistory, out string entry))
        {
            return NoOp(state);
        }

        return NoOp(state with
        {
            History = nextHistory,
            Draft = entry,
            Cursor = entry.Length,
            Revision = state.Revision + 1,
        });
    }

    private static ReduceResult<ComposerUiState, HarborEffect> Enqueue(ComposerUiState state, string text)
    {
        string trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return NoOp(state);
        }

        int count = state.QueuedPrompts.Count;
        var next = new string[count + 1];
        for (int i = 0; i < count; i++)
        {
            next[i] = state.QueuedPrompts[i];
        }

        next[count] = trimmed;
        return NoOp(state with { QueuedPrompts = next });
    }

    private static ReduceResult<ComposerUiState, HarborEffect> Dequeue(ComposerUiState state)
    {
        int count = state.QueuedPrompts.Count;
        if (count == 0)
        {
            return NoOp(state);
        }

        if (count == 1)
        {
            return NoOp(state with { QueuedPrompts = Array.Empty<string>() });
        }

        var next = new string[count - 1];
        for (int i = 1; i < count; i++)
        {
            next[i - 1] = state.QueuedPrompts[i];
        }

        return NoOp(state with { QueuedPrompts = next });
    }

    private static ReduceResult<ComposerUiState, HarborEffect> UndoNewest(ComposerUiState state)
    {
        int count = state.QueuedPrompts.Count;
        if (count == 0)
        {
            return NoOp(state);
        }

        if (count == 1)
        {
            return NoOp(state with { QueuedPrompts = Array.Empty<string>() });
        }

        var next = new string[count - 1];
        for (int i = 0; i < count - 1; i++)
        {
            next[i] = state.QueuedPrompts[i];
        }

        return NoOp(state with { QueuedPrompts = next });
    }

    private static ReduceResult<ComposerUiState, HarborEffect> RemoveAt(ComposerUiState state, int index)
    {
        int count = state.QueuedPrompts.Count;
        if ((uint)index >= (uint)count)
        {
            return NoOp(state);
        }

        if (count == 1)
        {
            return NoOp(state with { QueuedPrompts = Array.Empty<string>() });
        }

        var next = new string[count - 1];
        for (int i = 0, j = 0; i < count; i++)
        {
            if (i == index)
            {
                continue;
            }

            next[j++] = state.QueuedPrompts[i];
        }

        return NoOp(state with { QueuedPrompts = next });
    }

    private static ReduceResult<ComposerUiState, HarborEffect> SetVimEnabled(ComposerUiState state, bool enabled)
    {
        ComposerVimState next = enabled ? state.Vim with { Enabled = true } : ComposerVimState.Default;
        return next == state.Vim ? NoOp(state) : NoOp(state with { Vim = next });
    }

    private static ReduceResult<ComposerUiState, HarborEffect> SetVimNormal(ComposerUiState state, bool normalMode)
    {
        bool nextNormal = normalMode && state.Vim.Enabled;
        return state.Vim.NormalMode == nextNormal
            ? NoOp(state)
            : NoOp(state with { Vim = state.Vim with { NormalMode = nextNormal } });
    }

    private static ReduceResult<ComposerUiState, HarborEffect> ToggleDictation(
        ComposerUiState state, bool agentStreaming, string baseline)
    {
        if (state.Dictation.IsActive)
        {
            ComposerUiState cleared = state.DictationRejection is null
                ? state
                : state with { DictationRejection = null };
            return new ReduceResult<ComposerUiState, HarborEffect>(
                cleared,
                new HarborEffect.StopDictation());
        }

        if (!state.Dictation.TryStart(baseline, agentStreaming, out DictationUiState next, out string? rejection))
        {
            return state.DictationRejection == rejection
                ? NoOp(state)
                : NoOp(state with { DictationRejection = rejection });
        }

        return new ReduceResult<ComposerUiState, HarborEffect>(
            state with
            {
                Dictation = next,
                DictationRejection = null,
                Draft = next.Text,
                Cursor = next.Text.Length,
                Revision = state.Revision + 1,
            },
            new HarborEffect.StartDictation());
    }

    private static ReduceResult<ComposerUiState, HarborEffect> ApplyDictation(
        ComposerUiState state, DictationUiState next)
    {
        if (ReferenceEquals(next, state.Dictation))
        {
            return NoOp(state);
        }

        return NoOp(state with
        {
            Dictation = next,
            Draft = next.Text,
            Cursor = next.Text.Length,
            Revision = state.Revision + 1,
        });
    }
}
