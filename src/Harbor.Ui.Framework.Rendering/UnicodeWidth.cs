using System.Text;

namespace Harbor.Ui.Framework.Rendering;

/// <summary>
/// Display-width lookup for terminal cells. Delegates the per-rune width
/// table to <see cref="Harbor.Abstractions.Extensions.UnicodeDisplayWidth"/>,
/// the canonical owner (issue #2646), while keeping this type's public surface
/// and its per-thread run cache and lookup tracking.
///
/// The CellForge engine carries its own independent copy
/// (<c>Harbor.Tui.CellForge.Rendering.UnicodeWidth</c>) because that assembly
/// is a BCL-only leaf; tests/Harbor.Ui.Framework.Tests/UnicodeDisplayWidthParityTests.cs
/// pins all three implementations to the same answers.
/// </summary>
public static class UnicodeWidth
{
    /// <summary>Display width in terminal cells: 0 (combining/format/control), 1 or 2.</summary>
    public static int Width(Rune r) => Harbor.Abstractions.Extensions.UnicodeDisplayWidth.Width(r);

    /// <summary>Sum of display widths of every rune in the span.</summary>
    public static int Width(ReadOnlySpan<char> text) =>
        Harbor.Abstractions.Extensions.UnicodeDisplayWidth.Width(text);

    /// <summary>
    /// True when terminals disagree on how many columns <paramref name="symbol"/>
    /// occupies (R1 steal, epic #1155: ratatui <c>has_uncertain_width</c> port).
    /// The known case is emoji presentation sequences carrying VS16 (U+FE0F):
    /// width tables report 2, but some terminals draw 1. The diff cannot assume
    /// either, so uncertain output must clear reserved columns before painting
    /// and must never let cursor elision inherit the advance (see
    /// <c>AnsiWriter.WriteText</c>). VS16 itself is BMP, so a char scan is exact.
    /// </summary>
    public static bool HasUncertainWidth(ReadOnlySpan<char> symbol)
    {
        foreach (char c in symbol)
        {
            if (c == '\uFE0F')
            {
                return true;
            }
        }

        return false;
    }

    // ── Per-run width cache (ENG5, issue #276; per-thread since #487) ───
    //
    // Status rows and markdown lines re-measure the same run texts every
    // frame, and runs are immutable strings, so widths memoize exactly: a tiny
    // direct-mapped table (256 slots, hash-indexed, collision = evict, never
    // grows) keyed by reference-then-value equality. Hits allocate nothing,
    // misses measure once and store. Bounded by construction — at most 256
    // retained strings per measuring thread, no eviction bookkeeping.
    //
    // The table is [ThreadStatic] on purpose. It used to be process-global
    // behind a `lock`, with the O(L) rune decode INSIDE the critical section:
    // every width measurement serialised the in-process renderer, the IPC
    // client and any plugin renderer against each other, and
    // StatusBarLayout.Fit — which re-summed the whole row once per dropped
    // victim — re-took that lock O(n²) times per painted status frame. The
    // lock was strictly wider than the work it protected, and it was on a
    // per-frame path taken while tokens stream. A thread owns its slots
    // outright, so a lookup is a plain array read: no monitor, no contention,
    // no shared write. What is traded for it is one decode per distinct run
    // per thread instead of per process — a handful at startup, and 4 KB of
    // table per thread that ever measures text.

    private const int WidthCacheSize = 256;

    [ThreadStatic]
    private static WidthCacheEntry[]? t_widthCache;

    [ThreadStatic]
    private static bool t_trackLookups;

    [ThreadStatic]
    private static long t_widthLookups;

    private struct WidthCacheEntry
    {
        public string? Text;
        public int CellWidth;
    }

    /// <summary>
    /// Display width of a text run with per-run memoization. Same result as
    /// <c>Width(ReadOnlySpan)</c>; use for immutable run texts
    /// that are measured repeatedly (status segments, markdown spans).
    /// Lock-free since #487: the table belongs to the calling thread.
    /// </summary>
    public static int WidthCached(string text)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(text);
        if (t_trackLookups)
        {
            t_widthLookups++;
        }

        WidthCacheEntry[] cache = t_widthCache ??= new WidthCacheEntry[WidthCacheSize];
        int index = (text.GetHashCode() & int.MaxValue) & (WidthCacheSize - 1);
        ref WidthCacheEntry slot = ref cache[index];
        if (slot.Text is not null
            && (ReferenceEquals(slot.Text, text) || slot.Text.Equals(text, StringComparison.Ordinal)))
        {
            return slot.CellWidth;
        }

        int cellWidth = Width(text.AsSpan());
        cache[index] = new WidthCacheEntry { Text = text, CellWidth = cellWidth };
        return cellWidth;
    }

    /// <summary>
    /// Starts counting <see cref="WidthCached"/> calls on the calling thread,
    /// discarding anything it had counted so far. Pair with
    /// <see cref="EndWidthLookupTracking"/>, which returns the number of calls
    /// made in between — that number needs no baseline arithmetic, so there is
    /// nothing here to subtract from it later.
    /// </summary>
    /// <remarks>
    /// Counting is opt-in so the render path does not pay for it: the only cost
    /// when tracking is off is one thread-static bool read, against a base
    /// pointer the method has already loaded for the cache table itself.
    /// Thread-local for a second reason — a counter shared between the TUnit
    /// workers would make the number depend on whatever else happened to be
    /// running, which is the same "wall clock in a parallel test host" trap as a
    /// stopwatch. What is tracked here is a property of the algorithm (#487: one
    /// width lookup per segment, whatever the outcome), so a test can assert it
    /// exactly on any machine.
    /// </remarks>
    public static void BeginWidthLookupTracking()
    {
        t_widthLookups = 0;
        t_trackLookups = true;
    }

    /// <summary>
    /// Stops counting on the calling thread and returns the number of
    /// <see cref="WidthCached"/> calls it made since
    /// <see cref="BeginWidthLookupTracking"/>.
    /// </summary>
    public static long EndWidthLookupTracking()
    {
        t_trackLookups = false;
        return t_widthLookups;
    }
}
