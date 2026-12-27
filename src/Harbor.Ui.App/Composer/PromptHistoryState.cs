using System.Collections.Immutable;

namespace Harbor.Ui.App.Composer;

/// <summary>
/// Bounded prompt-history state behind the composer (readline semantics):
/// Up walks backwards from the newest entry saving the in-flight draft,
/// Down walks forwards and finally restores that draft exactly once. The
/// composer decides WHEN to recall (first-line/last-line gates); this record
/// owns only the rail and the walk state, so single-line and multi-line
/// composers share identical semantics. ADR-088 S7 moved it into Harbor.Ui.App
/// as an immutable slice next to <see cref="ComposerUiState"/>.
/// </summary>
public sealed record PromptHistoryState
{
    /// <summary>
    /// MRU cap, carried over from the old <c>RecentItemsService</c> this rail used
    /// to name (<c>maxItems: 50</c>). That service was deleted in #535.
    /// In-memory only — no file persist.
    /// </summary>
    public const int DefaultCapacity = 50;

    /// <summary>The shared empty rail.</summary>
    public static readonly PromptHistoryState Empty = new();

    /// <summary>Entries oldest-first; the newest entry is the last one.</summary>
    public ImmutableArray<string> Entries { get; init; } = ImmutableArray<string>.Empty;

    /// <summary>Walk index into <see cref="Entries"/>; -1 means the live draft.</summary>
    public int Index { get; init; } = -1;

    /// <summary>Draft captured on the first Up stroke, restored by the final Down.</summary>
    public string? SavedDraft { get; init; }

    /// <summary>Maximum number of remembered entries.</summary>
    public int Capacity { get; init; } = DefaultCapacity;

    /// <summary>Number of remembered prompts.</summary>
    public int Count => Entries.Length;

    /// <summary>Whether a recall walk is in flight (an Up without the final Down yet).</summary>
    public bool IsWalking => Index != -1;

    /// <summary>Build the empty rail with the default capacity.</summary>
    public PromptHistoryState()
    {
        Capacity = DefaultCapacity;
    }

    /// <summary>Build the empty rail with the given capacity.</summary>
    public PromptHistoryState(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Capacity = capacity;
    }

    /// <summary>Build a rail populated oldest-first with the default capacity.</summary>
    public static PromptHistoryState FromOldestFirst(IEnumerable<string> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var builder = ImmutableArray.CreateBuilder<string>();
        foreach (string entry in entries)
        {
            string text = entry.Trim();
            if (text.Length == 0 || (builder.Count > 0 && builder[^1] == text))
            {
                continue;
            }

            builder.Add(text);
        }

        while (builder.Count > DefaultCapacity)
        {
            builder.RemoveAt(0);
        }

        return builder.Count == 0 ? Empty : new PromptHistoryState { Entries = builder.ToImmutable() };
    }

    /// <summary>
    /// Record a submitted prompt: whitespace trimmed, empties dropped,
    /// consecutive resubmits collapse to one slot. Any active recall walk
    /// resets to the live-draft state.
    /// </summary>
    public PromptHistoryState Push(string entry)
    {
        var reset = Reset();
        string text = entry.Trim();
        if (text.Length == 0 || (reset.Entries.Length > 0 && reset.Entries[^1] == text))
        {
            return reset;
        }

        var builder = reset.Entries.ToBuilder();
        builder.Add(text);
        while (builder.Count > Capacity)
        {
            builder.RemoveAt(0);
        }

        return reset with { Entries = builder.ToImmutable() };
    }

    /// <summary>
    /// Submit choke point for the composer: records a submitted prompt into
    /// history. Currently delegates to <see cref="Push"/>.
    /// </summary>
    public PromptHistoryState PushSubmitted(string entry) => Push(entry);

    /// <summary>
    /// Step one entry back from the current position. On the first call the
    /// supplied draft is captured for the final Down restoration. False at the
    /// oldest boundary — caller falls back to caret movement.
    /// </summary>
    public bool TryRecallPrevious(string currentDraft, out PromptHistoryState next, out string entry)
    {
        next = this;
        entry = string.Empty;
        if (Entries.IsEmpty)
        {
            return false;
        }

        if (Index == -1)
        {
            next = this with { SavedDraft = currentDraft, Index = Entries.Length - 1 };
            entry = Entries[^1];
            return true;
        }

        if (Index == 0)
        {
            return false;
        }

        int index = Index - 1;
        next = this with { Index = index };
        entry = Entries[index];
        return true;
    }

    /// <summary>
    /// Step one entry forward. When past the newest entry, restores the saved
    /// draft exactly once and ends the walk. False when not walking — caller
    /// falls back to caret movement.
    /// </summary>
    public bool TryRecallNext(out PromptHistoryState next, out string entry)
    {
        next = this;
        entry = string.Empty;
        if (Index == -1)
        {
            return false;
        }

        if (Index == Entries.Length - 1)
        {
            entry = SavedDraft ?? string.Empty;
            next = this with { Index = -1, SavedDraft = null };
            return true;
        }

        int index = Index + 1;
        next = this with { Index = index };
        entry = Entries[index];
        return true;
    }

    /// <summary>Abandon an in-flight walk without changing the remembered entries.</summary>
    public PromptHistoryState Reset() =>
        Index == -1 && SavedDraft is null ? this : this with { Index = -1, SavedDraft = null };

    /// <summary>Drop every entry and any in-flight walk.</summary>
    public PromptHistoryState Clear() =>
        Entries.IsEmpty && Index == -1 && SavedDraft is null
            ? this
            : this with { Entries = ImmutableArray<string>.Empty, Index = -1, SavedDraft = null };
}
