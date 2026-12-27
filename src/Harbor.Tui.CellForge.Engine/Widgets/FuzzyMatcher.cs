// #1627 batch B (adapted): same body as the Chat leaf
// (Harbor.Tui.CellForge/Chat/Widgets/FuzzyMatcher.cs, now deleted) except the
// one `Ensure.NotNull(textOf)` alias hit — the engine is BCL-only (no
// Harbor.Extensions), and `Ensure.NotNull(value, name)` delegates to exactly
// `ArgumentNullException.ThrowIfNull(value, name)` with the caller-expression
// name, so the retype is behavior-identical.
namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Subsequence fuzzy scorer for the command palette (fzf-style, simplified).
/// Match = query characters appear in candidate in order. Score rewards
/// word-boundary and consecutive hits, penalizes sparse matches and length.
/// Steals three items from textual's <c>fuzzy.py</c> (<c>FuzzySearch</c>):
/// (query, candidate) LRU cache (4096), substring fast-path (×1.5, ×2.0 when
/// equal — skips the per-character scan), and first-letter bonus + group-count
/// scoring. Boundary/consecutive base was already here.
/// Cache lookups are lock-free and allocation-light (struct key, no boxing,
/// thread-local); scoring itself allocates nothing.
/// </summary>
public static class FuzzyMatcher
{
    /// <summary>No match sentinel — <see cref="Score" /> returns null.</summary>
    public const int MinScore = int.MinValue;

    /// <summary>Cache capacity — textual's <c>FuzzySearch</c> default (1024 * 4).</summary>
    private const int CacheCapacity = 4096;

    /// <summary>Substring fast-path boost — textual yields score * 1.5.</summary>
    private const double SubstringBoost = 1.5;

    /// <summary>Exact-match boost — textual yields score * 2.0.</summary>
    private const double ExactBoost = 2.0;

    /// <summary>
    /// Per matched word-start bonus — textual's <c>offset_count +
    /// |first_letters ∩ positions|</c>, scaled to our int range (boundary = 16).
    /// </summary>
    private const int FirstLetterBonus = 8;

    /// <summary>
    /// Contiguity bonus scale — textual multiplies by <c>1 + norm²</c> where
    /// <c>norm = (n - (groups-1)) / n</c>. Our base is a signed int (early-hit
    /// and length penalties can drive it negative), where a multiplier would
    /// invert ordering, so the same norm prices additively:
    /// <c>n * norm² * scale</c>. Contiguous (1 group) scores the full
    /// <c>n * scale</c>; fully scattered lands near zero.
    /// </summary>
    private const int GroupBonusScale = 4;

    private readonly record struct CacheKey(string Query, string Candidate);

    // The score cache used to be process-global behind one _sync, taken twice
    // per miss and once per hit on every Score call. The autocomplete filter,
    // FilterList, the command palette and the file picker all call Score for
    // every candidate on every keystroke, so typing in one palette serialised
    // against every other renderer in the process. Same fix as
    // UnicodeWidth.t_widthCache: the LRU is [ThreadStatic], so a thread owns
    // its slots outright — no monitor, no contention, no shared write. Score
    // is a pure function of (query, candidate), so a thread-local memo returns
    // exactly what the shared one did; only the (bounded) storage is per
    // thread. ClearCache is thread-local too — it can no longer drop another
    // renderer's entries.
    [ThreadStatic]
    private static LruCache? t_cache;

    private sealed class LruCache
    {
        private readonly Dictionary<CacheKey, LinkedListNode<(CacheKey Key, int? Value)>> _entries = new();
        private readonly LinkedList<(CacheKey Key, int? Value)> _lru = new();

        public int Count => _entries.Count;

        public void Clear()
        {
            _entries.Clear();
            _lru.Clear();
        }

        public bool TryGet(CacheKey key, out int? value)
        {
            if (_entries.TryGetValue(key, out var node))
            {
                _lru.Remove(node);
                _lru.AddLast(node);
                value = node.Value.Value;
                return true;
            }

            value = null;
            return false;
        }

        public void Add(CacheKey key, int? result)
        {
            LinkedListNode<(CacheKey Key, int? Value)> node = _lru.AddLast((key, result));
            _entries[key] = node;
            while (_entries.Count > CacheCapacity && _lru.First is not null)
            {
                _entries.Remove(_lru.First.Value.Key);
                _lru.RemoveFirst();
            }
        }
    }

    // A palette refilters on every keystroke. Filter used to allocate two
    // lists per call (the scored tuples and the materialized result) and
    // the autocomplete filter allocated a third (the mode-scoped copy) before even
    // reaching it. Both ranking buffers are [ThreadStatic]: a keystroke never
    // shares storage with another renderer's thread, and a result stays stable
    // until the next Filter call on this thread. Callers that keep a result
    // across refilters (CommandPaletteReducer, FilePickerView) copy it into their
    // own list; the cache above is thread-local for the same reason.
    private static class FilterScratch<T>
    {
        [ThreadStatic]
        public static List<(T Item, int Score)>? Ranked;

        [ThreadStatic]
        public static List<T>? Matches;
    }

    // Cached once per closed T instead of allocating a Comparison<T>-based
    // comparer on every Sort call (List<T>.Sort(Comparison<T>) wraps it).
    private sealed class RankedComparer<T> : IComparer<(T Item, int Score)>
    {
        public static readonly RankedComparer<T> Instance = new();

        public int Compare((T Item, int Score) x, (T Item, int Score) y) => y.Score.CompareTo(x.Score);
    }

    /// <summary>Number of cached (query, candidate) entries on this thread (≤ 4096).</summary>
    public static int CacheCount => t_cache?.Count ?? 0;

    /// <summary>Clears this thread's score cache — tests and benchmarks only.</summary>
    public static void ClearCache() => t_cache?.Clear();

    /// <summary>
    /// Scores <paramref name="candidate" /> against <paramref name="query" />.
    /// null = not a subsequence match; higher = better.
    /// Results (including misses) are cached per (query, candidate) per thread.
    /// </summary>
    public static int? Score(string query, string candidate)
    {
        if (string.IsNullOrEmpty(query))
        {
            return 0; // empty query — everything matches neutrally (prefix order preserved)
        }

        if (string.IsNullOrEmpty(candidate) || query.Length > candidate.Length)
        {
            return null;
        }

        var key = new CacheKey(query, candidate);
        LruCache cache = t_cache ??= new LruCache();
        if (cache.TryGet(key, out int? cached))
        {
            return cached;
        }

        int? result = ScoreCore(query, candidate);
        cache.Add(key, result);
        return result;
    }

    /// <summary>
    /// Writes the candidate positions matched by <paramref name="query" /> into
    /// <paramref name="indices" /> using the same leftmost, case-insensitive
    /// subsequence walk as <see cref="ScoreGreedy" />. This is the single
    /// match-position source used for highlighting — <see cref="FilterList{T}" />
    /// consumes it instead of growing a second scorer.
    /// </summary>
    /// <returns>
    /// The number of indices written when <paramref name="query" /> is a full
    /// subsequence of <paramref name="candidate" />, otherwise 0 (which also
    /// covers an empty query). Pass a span of at least <c>query.Length</c> to
    /// receive every position. Allocates nothing.
    /// </returns>
    public static int MatchIndices(string query, string candidate, Span<int> indices)
    {
        if (string.IsNullOrEmpty(query) || string.IsNullOrEmpty(candidate) || query.Length > candidate.Length)
        {
            return 0;
        }

        int qi = 0;
        int count = 0;
        for (int ci = 0; ci < candidate.Length && qi < query.Length; ci++)
        {
            if (char.ToLowerInvariant(candidate[ci]) == char.ToLowerInvariant(query[qi]))
            {
                if (count < indices.Length)
                {
                    indices[count] = ci;
                }

                count++;
                qi++;
            }
        }

        return qi == query.Length && indices.Length >= count ? count : 0;
    }

    /// <summary>
    /// Ranks <paramref name="candidates" /> by <paramref name="query" />:
    /// matching items first (best score first), non-matching dropped.
    /// Stable for equal scores — suggested order survives.
    /// Repeated filters with the same query hit the <see cref="Score" /> cache.
    /// </summary>
    /// <remarks>
    /// An empty query returns <paramref name="candidates" /> itself — no copy.
    /// A non-empty query scores into a <c>[ThreadStatic]</c> ranked buffer and
    /// materializes into a second thread-local buffer, so a keystroke allocates
    /// no lists. The returned list is valid until the next <c>Filter</c> call
    /// on this thread; callers that keep it across refilters must copy it.
    /// </remarks>
    public static IReadOnlyList<T> Filter<T>(string query, IReadOnlyList<T> candidates, Func<T, string> textOf) =>
        FilterCore<T, int>(query, candidates, textOf, state: 0, include: null);

    /// <summary>
    /// Same ranking, but only candidates accepted by <paramref name="include" />
    /// are scored. The predicate runs in the scoring pass, so a caller that
    /// narrows by a second axis (e.g. trigger mode) needs no intermediate list.
    /// <paramref name="state" /> is passed to the predicate instead of being
    /// captured, so the delegate can be static and allocation-free.
    /// </summary>
    /// <remarks>
    /// The included subset still comes from the thread-local result buffer,
    /// even for an empty query — unlike the predicate-free overload there is
    /// no source list to hand back unchanged.
    /// </remarks>
    internal static IReadOnlyList<T> Filter<T, TState>(
        string query,
        IReadOnlyList<T> candidates,
        Func<T, string> textOf,
        TState state,
        Func<T, TState, bool> include) =>
        FilterCore(query, candidates, textOf, state, include);

    private static IReadOnlyList<T> FilterCore<T, TState>(
        string query,
        IReadOnlyList<T> candidates,
        Func<T, string> textOf,
        TState state,
        Func<T, TState, bool>? include)
    {
        ArgumentNullException.ThrowIfNull(textOf);

        if (query.Length == 0)
        {
            if (include is null)
            {
                return candidates; // empty query: hand back the source, no copy, no sort
            }

            // With a predicate there is no single source list to return: keep
            // the original order (the old scoped-then-passthrough behavior).
            List<T> included = FilterScratch<T>.Matches ??= new(candidates.Count);
            included.Clear();
            for (int i = 0; i < candidates.Count; i++)
            {
                if (include(candidates[i], state))
                {
                    included.Add(candidates[i]);
                }
            }

            return included;
        }

        List<(T Item, int Score)> ranked = FilterScratch<T>.Ranked ??= new(candidates.Count);
        ranked.Clear();
        for (int i = 0; i < candidates.Count; i++)
        {
            T candidate = candidates[i];
            if (include is not null && !include(candidate, state))
            {
                continue;
            }

            int? score = Score(query, textOf(candidate));
            if (score.HasValue)
            {
                ranked.Add((candidate, score.Value - i)); // earlier entries win ties
            }
        }

        ranked.Sort(RankedComparer<T>.Instance);

        List<T> result = FilterScratch<T>.Matches ??= new(ranked.Count);
        result.Clear();
        for (int i = 0; i < ranked.Count; i++)
        {
            result.Add(ranked[i].Item);
        }

        return result;
    }

    private static int? ScoreCore(string query, string candidate)
    {
        // Substring fast-path (textual: `if query in candidate`): contiguous
        // offsets, no per-character scan, boosted score.
        int sub = candidate.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (sub >= 0)
        {
            return ScoreSubstring(query, candidate, sub);
        }

        return ScoreGreedy(query, candidate);
    }

    private static int ScoreSubstring(string query, string candidate, int start)
    {
        int score = 0;
        int firstLetters = 0;
        for (int k = 0; k < query.Length; k++)
        {
            int ci = start + k;
            // k == 0 mirrors the greedy loop's first-match boundary clause below.
            if (k == 0 || IsWordStart(candidate, ci))
            {
                score += 16;
            }

            if (IsWordStart(candidate, ci))
            {
                firstLetters++;
            }

            if (k > 0)
            {
                score += 12; // contiguous by construction — maximal streak
            }

            score -= ci; // early hits read as more relevant
        }

        score = Finish(score, query.Length, firstLetters, groups: 1, candidate.Length - query.Length);

        // Lengths equal + substring found ⇒ equal ignoring case (textual's ×2.0).
        double boost = query.Length == candidate.Length ? ExactBoost : SubstringBoost;
        return (int)Math.Round(score * boost, MidpointRounding.AwayFromZero);
    }

    private static int? ScoreGreedy(string query, string candidate)
    {
        int score = 0;
        int qi = 0;
        int prevMatch = -2;
        int matched = 0;
        int firstLetters = 0;
        int groups = 0;
        bool firstSegment = true;

        for (int ci = 0; ci < candidate.Length && qi < query.Length; ci++)
        {
            char cc = candidate[ci];
            char qc = query[qi];
            if (char.ToLowerInvariant(cc) != char.ToLowerInvariant(qc))
            {
                continue;
            }

            // Word-boundary bonus: string start, separator, or camelCase hump.
            // The first matched char always counts (preserves original ranking).
            bool boundary = prevMatch < 0 && firstSegment
                || IsWordStart(candidate, ci);
            if (boundary)
            {
                score += 16;
            }

            if (IsWordStart(candidate, ci))
            {
                firstLetters++;
            }

            // Consecutive-hit bonus (stronger the longer the streak).
            if (prevMatch == ci - 1)
            {
                score += 12;
            }

            // Group count (textual): a new run starts on every non-adjacent hit.
            if (prevMatch == ci - 1 && groups > 0)
            {
                // same run — group count unchanged
            }
            else
            {
                groups++;
            }

            if (prevMatch < 0)
            {
                firstSegment = false;
            }

            // Early hits read as more relevant.
            score -= ci;
            prevMatch = ci;
            qi++;
            matched++;
        }

        if (matched < query.Length)
        {
            return null; // not a full subsequence
        }

        return Finish(score, matched, firstLetters, groups, candidate.Length - query.Length);
    }

    private static int Finish(int score, int matched, int firstLetters, int groups, int lengthDelta)
    {
        score -= lengthDelta / 4; // mild length penalty
        score += firstLetters * FirstLetterBonus;
        double normalized = (matched - (groups - 1)) / (double)matched;
        score += (int)Math.Round(matched * normalized * normalized * GroupBonusScale, MidpointRounding.AwayFromZero);
        return score;
    }

    private static bool IsWordStart(string candidate, int index)
    {
        if (index == 0)
        {
            return true;
        }

        char prev = candidate[index - 1];
        if (IsSeparator(prev))
        {
            return true;
        }

        char cur = candidate[index];
        return char.IsUpper(cur) && !char.IsUpper(prev);
    }

    private static bool IsSeparator(char c) => c is ' ' or '-' or '_' or '/' or '.' or ':' or '>';
}
