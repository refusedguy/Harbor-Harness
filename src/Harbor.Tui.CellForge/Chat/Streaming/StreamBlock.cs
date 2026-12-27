using Harbor.Abstractions.Models;
using Harbor.Tui.CellForge.Widgets;
using FrameworkStatusMappers = Harbor.Ui.App.ViewModels.StatusMappers;

using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
namespace Harbor.Tui.CellForge.Streaming;

/// <summary>
/// One streaming assistant message rendered inline: deltas accumulate in a
/// <see cref="ChunkedBuffer"/> (O(1) push, no string concatenation per token);
/// materialization into the synced text happens only when the shared
/// <see cref="StreamingSync"/> flush policy demands it. Completed lines move
/// into a paced reveal queue driven by <see cref="CommitTickPacer"/>.
/// </summary>
public sealed class StreamBlock
{
    private readonly CommitTickPacer _pacer = new();
    private readonly Queue<QueuedLine> _queue = new();
    private ChunkedBuffer _pending = ChunkedBuffer.Empty;
    private string _synced = string.Empty;
    private string _thinkBuffer = string.Empty;
    private long _nowMs;
    private int _scanFrom;

    // O10 #1179: thinking-stream clock (monotonic ms, same basis as
    // <see cref="Tick"/>). Stamped on the first thinking delta and on
    // <see cref="Complete"/> — the elapsed time feeds the collapsed
    // one-line summary + duration header (opencode ReasoningPart steal).
    private long? _thinkStartMs;
    private long? _thinkEndMs;

    /// <summary>Injects monotonic time for deterministic tests.</summary>
    public StreamBlock(long initialNowMs = 0) => _nowMs = initialNowMs;

    private readonly record struct QueuedLine(string Text, long EnqueuedAtMs, bool NewlineTerminated);

    /// <summary>Text materialized so far (revealed lines + partial tail).</summary>
    public string SyncedText => _synced;

    /// <summary>Thinking text accumulated so far (not yet revealed).</summary>
    public string ThinkBuffer => _thinkBuffer;

    /// <summary>True once any thinking delta arrived in this run.</summary>
    public bool HasThinking => _thinkBuffer.Length > 0;

    /// <summary>
    ///     True when the reasoning run finished (opencode reasoning
    ///     <c>time.completed</c> — transcript grouping folds a completed run
    ///     and shows a live one as a single collapsed line). Set by
    ///     <see cref="CompleteThinking"/> or, message end implying reasoning
    ///     end, by <see cref="Complete"/>.
    /// </summary>
    public bool ThinkingCompleted { get; private set; }

    /// <summary>
    ///     Collapsed live label for the reasoning run: <c>"Thinking…"</c>
    ///     while thinking streams, empty once it completes (the transcript
    ///     layer owns the finished text). Never null.
    /// </summary>
    public string LiveThinkingLabel() => HasThinking && !ThinkingCompleted ? "Thinking…" : string.Empty;

    /// <summary>
    /// O10 #1179: elapsed thinking time in ms (first thinking delta to
    /// <see cref="Complete"/>); 0 when no thinking streamed.
    /// </summary>
    public long ThinkDurationMs =>
        _thinkStartMs.HasValue && _thinkEndMs.HasValue
            ? Math.Max(0, _thinkEndMs.Value - _thinkStartMs.Value)
            : 0;

    /// <summary>O10 #1179: summary title for the collapsed one-line header.</summary>
    public string? ThinkTitle => ThinkingSummary.Summarize(_thinkBuffer).Title;

    /// <summary>
    /// O10 #1179: collapsed one-line summary + duration header (opencode
    /// ReasoningPart); streaming form before <see cref="Complete"/>, done
    /// form after.
    /// </summary>
    public string ThinkHeaderLine => ThinkingSummary.CollapsedHeader(
        _thinkBuffer, ThinkDurationText(), IsFinalized);

    /// <summary>Char cursor just past everything revealed (the partial-tail start).</summary>
    public int RevealedChars { get; private set; }

    public int PendingLength => _pending.Length;

    /// <summary>Lines already handed to the renderer via <see cref="Tick"/>.</summary>
    public int LinesConsumed { get; private set; }

    /// <summary>Lines queued but not yet revealed.</summary>
    public int QueuedDepth => _queue.Count;

    public bool IsFinalized { get; private set; }

    // ── Input side ─────────────────────────────────────────────────────────

    public void AppendDelta(string delta)
    {
        if (IsFinalized || string.IsNullOrEmpty(delta))
        {
            return;
        }

        _pending = _pending.Append(delta);
        if (StreamingSync.ShouldFlush(_synced.Length, _pending.Length))
        {
            MaterializePending();
        }
    }

    public void AppendThinking(string delta)
    {
        if (IsFinalized || string.IsNullOrEmpty(delta))
        {
            return;
        }

        _thinkStartMs ??= _nowMs;
        _thinkBuffer += delta;
        ThinkingCompleted = false;
    }

    /// <summary>Marks the reasoning run finished; the collapsed live label hides.</summary>
    public void CompleteThinking()
    {
        ThinkingCompleted = true;
    }

    /// <summary>Flushes everything still pending; no more deltas accepted.</summary>
    public void Complete()
    {
        _thinkEndMs = _nowMs;
        MaterializePending();

        // Everything after the last newline becomes a final unterminated line.
        while (_synced.IndexOf('\n', _scanFrom) is >= 0 and var idx)
        {
            _queue.Enqueue(new QueuedLine(_synced.Substring(_scanFrom, idx - _scanFrom), _nowMs, true));
            _scanFrom = idx + 1;
        }

        if (_scanFrom < _synced.Length)
        {
            _queue.Enqueue(new QueuedLine(_synced[_scanFrom..], _nowMs, false));
            _scanFrom = _synced.Length;
        }

        ThinkingCompleted = true;
        IsFinalized = true;
    }

    // ── Tick side ──────────────────────────────────────────────────────────

    /// <summary>Advances time and reveals queued lines according to the pacer
    /// plan (Single = one per tick, CatchUp = proportional ~1/8 batch,
    /// BatchAll = everything held on the finalized flush).</summary>
    public IReadOnlyList<string> Tick(long nowMs)
    {
        _nowMs = nowMs;

        // Newly completed lines join the queue with their arrival timestamp.
        while (_synced.IndexOf('\n', _scanFrom) is >= 0 and var idx)
        {
            _queue.Enqueue(new QueuedLine(_synced.Substring(_scanFrom, idx - _scanFrom), _nowMs, true));
            _scanFrom = idx + 1;
        }

        var revealed = new List<string>();
        if (_queue.Count > 0)
        {
            var oldest = _queue.Peek().EnqueuedAtMs;
            var snapshot = new QueueSnapshot(_queue.Count, TimeSpan.FromMilliseconds(nowMs - oldest));
            var plan = IsFinalized ? DrainPlanKind.BatchAll : _pacer.Decide(snapshot, nowMs);
            int take = CommitTickPacer.TakeCount(plan, _queue.Count);
            for (int i = 0; i < take; i++)
            {
                var line = _queue.Dequeue();
                LinesConsumed++;
                RevealedChars += line.Text.Length + (line.NewlineTerminated ? 1 : 0);
                revealed.Add(line.Text);
            }
        }

        return revealed;
    }

    /// <summary>The not-yet-revealed tail (empty once everything was revealed).</summary>
    public ReadOnlySpan<char> PartialTail()
    {
        int start = Math.Min(RevealedChars, _synced.Length);
        return _synced.AsSpan(start);
    }

    private void MaterializePending()
    {
        if (_pending.IsEmpty)
        {
            return;
        }

        _synced = StreamingSync.Concat(_synced, _pending);
        _pending = ChunkedBuffer.Empty;
    }

    /// <summary>
    /// Duration text for the collapsed header; null when unknown or
    /// sub-millisecond (DurationToText hides instantaneous spans).
    /// </summary>
    private string? ThinkDurationText()
    {
        if (ThinkDurationMs <= 0)
        {
            return null;
        }

        string text = FrameworkStatusMappers.DurationToText(TimeSpan.FromMilliseconds(ThinkDurationMs));
        return text.Length == 0 ? null : text;
    }
}
