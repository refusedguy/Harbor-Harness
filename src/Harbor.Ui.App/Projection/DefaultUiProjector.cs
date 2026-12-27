using System.Collections.Immutable;
using Harbor.Abstractions.Models;

using Harbor.Ui.App.State;
namespace Harbor.Ui.App.Projection;

/// <summary>
///     Projects the immutable <see cref="HarborUiState" /> snapshot into a
///     renderer-agnostic <see cref="UiScreenModel" />.
/// </summary>
/// <remarks>
///     <para>
///         <b>B7perf — revision-based incremental projection:</b> projecting
///         5000 transcript rows from scratch costs ~21 ms; renderers call
///         <see cref="Project" /> every frame. The projector now caches the
///         last projection keyed by cheap revision signals:
///         <list type="bullet">
///             <item>
///                 Same <see cref="HarborUiState" /> instance (TEA reducers return
///                 the previous instance when nothing changed) → the cached
///                 <see cref="UiScreenModel" /> is returned as-is (zero work).
///             </item>
///             <item>
///                 History rows are cached against the
///                 <see cref="HarborUiState.Chat.Lines" /> backing-array reference
///                 (<c>ImmutableArray.Equals</c> is reference equality, and the
///                 arrays are immutable, so reference equality implies content
///                 equality). When the transcript grows by append, only the NEW
///                 suffix rows are re-projected (common-prefix scan) and spliced
///                 onto the cached prefix — copy-on-write of the row arrays.
///             </item>
///             <item>
///                 Streaming-tail lines (thinking/text) are rebuilt only when
///                 the corresponding buffer reference changes; otherwise the
///                 cached tail is spliced in. Pending (unflushed) deltas are
///                 deliberately NOT projected (bounded visibility lag) — see
///                 the Project method note on O(H·N).
///             </item>
///             <item>
///                 Header / status bar / input models are rebuilt only when one
///                 of their scalar inputs changes (reference-compared strings +
///                 value-compared scalars).
///             </item>
///         </list>
///         Per-row block ids preserve the historical
///         <c>Lines.IndexOf(line)</c> first-occurrence semantics via a
///         first-occurrence dictionary built once per transcript revision
///         (O(n) instead of the previous O(n²) scan). Lines carrying a
///         <c>ToolCallId</c> use it as the block id via
///         <see cref="Harbor.Ui.App.State.ToolCallKey"/> — the same key
///         the tool-card paths join on.
///     </para>
///     <para>
///         <b>Thread-safety (#605):</b> the projector holds one mutable field —
///         the projection cache — and it is <c>volatile</c>. Publication is
///         therefore safe: a caller either reads <see langword="null" /> or a
///         fully-initialised <see cref="ProjectionSnapshot" />, never a reference
///         whose members are still at their defaults. <see cref="CreateSnapshot" />
///         is the only construction site, and the snapshot is never changed
///         afterwards, so a shared instance cannot hand out a torn model. The
///         first-occurrence map is persistent
///         (<see cref="ImmutableDictionary{TKey,TValue}" />): an append derives a
///         NEW map by structural sharing and publishes it with the next snapshot,
///         leaving every earlier one unchanged. This is the same release/acquire
///         pair <c>UiStore._state</c> documents for exactly the same reason, and
///         it is what makes the desktop host's
///         <c>AddSingleton&lt;DefaultUiProjector&gt;</c> honest.
///     </para>
///     <para>
///         Sharing is <b>memory</b>-safe; it is not <b>free</b>. The cache is a
///         single-slot memo, so two callers projecting different states evict
///         one another (a lost cache update, never a wrong one), and the #94
///         stale-drop path means a caller may legitimately receive a screen
///         built from a newer revision than the state it passed — the same
///         result the single-caller path can already produce. The intended
///         usage is still one render loop per instance; a second one costs
///         projection throughput, not correctness.
///     </para>
///     <para>
///         The claim that "every built-in renderer already constructs its own
///         instance" was false for the only shipped DI host and has been
///         removed. Renderers that construct their own still may;
///         <c>DefaultUiProjector</c> no longer depends on it.
///     </para>
/// </remarks>
public sealed class DefaultUiProjector : IUiProjector
{
    // #605: the desktop host registers this type as a singleton
    // (apps/Harbor.App.Avalonia/Hosting/ServiceRegistration.cs), so Project
    // must be safe to call from more than one thread. `volatile` supplies the
    // release on the write below and the acquire on the read in Project, which
    // is what makes the `required` members of ProjectionSnapshot visible to a
    // second thread the moment it can see the reference. Without it, ECMA-335
    // permits observing the reference while the members are still default —
    // turning a cache miss into a NullReferenceException at the three reuse
    // sites below. Same rationale UiStore._state records at UiStore.cs:66-71.
    private volatile ProjectionSnapshot? _cache;

    /// <inheritdoc />
    public UiScreenModel Project(HarborUiState state, long revision = 0)
    {
        var cache = _cache;

        // Fast path: the reducer reuses the state instance when nothing
        // changed — return the previous projection untouched.
        if (cache is not null && ReferenceEquals(cache.State, state))
        {
            return cache.Screen;
        }

        // Stale-drop (#94): CAS success and Changed delivery are not atomic
        // across threads, so notifications can arrive out of order. A state
        // older than the last projected one reuses the cached screen instead
        // of rewinding visible output. Revision 0 = hand-built state
        // (tests/replays without a store): always project those.
        if (cache is not null && revision != 0 && cache.Revision > revision)
        {
            return cache.Screen;
        }

        // Streaming-tail buffers normalized: null when not streaming or empty
        // (null-safe like the original IsNullOrEmpty checks), so reference
        // equality fully identifies tail content. Only the synced prefix is
        // projected — unflushed pending deltas stay invisible until
        // ShouldFlush fires (bounded lag, max 2048 chars). Projecting pending
        // immediately would rebuild the tail AND recompose the whole
        // transcript (O(history)) on every delta — the O(H·N) the flush
        // policy exists to prevent (see StreamingFrequencyTests).
        string? thinkRaw = state.Chat.Active.ThinkBuffer;
        string? textRaw = state.Chat.Active.TextBuffer;
        string? thinkBuf = state.Chat.IsStreaming && !string.IsNullOrEmpty(thinkRaw) ? thinkRaw : null;
        string? textBuf = state.Chat.IsStreaming && !string.IsNullOrEmpty(textRaw) ? textRaw : null;

        ChromeModels chrome = ProjectChrome(state, cache);

        HistoryModels history = ProjectHistory(state, cache);

        TailModels tail = ProjectTail(state, cache, thinkBuf, textBuf);

        // ── Compose the transcript (copy-on-write: only changed frames copy) ──
        string? streamingBlockId = state.Chat.IsStreaming ? "streaming" : null;
        bool transcriptSame = history.Unchanged
            && tail.Unchanged
            && cache is not null;
        UiTranscriptModel transcript;
        if (transcriptSame)
        {
            transcript = cache!.Transcript;
        }
        else
        {
            IReadOnlyList<UiBlock> blocks = tail.Blocks.Length == 0
                ? history.Blocks
                : new ConcatListView<UiBlock>(history.Blocks, tail.Blocks);
            IReadOnlyList<UiRenderedLine> rendered = tail.Rendered.Length == 0
                ? history.Rendered
                : new ConcatListView<UiRenderedLine>(history.Rendered, tail.Rendered);

            transcript = new UiTranscriptModel(
                Blocks: blocks,
                RenderedLines: rendered,
                StreamingBlockId: streamingBlockId);
        }

        // ── Screen assembly ──
        UiScreenModel screen;
        if (transcriptSame && chrome.Unchanged)
        {
            // Nothing observable changed — reuse the entire screen record.
            screen = cache!.Screen;
        }
        else
        {
            screen = new UiScreenModel(
                Header: chrome.Header,
                Transcript: transcript,
                StatusBar: chrome.StatusBar,
                Input: chrome.Input,
                Focus: state.Workspace.Focus,
                StateRevision: ComputeRevision(state, revision));
        }

        _cache = CreateSnapshot(state, revision, screen, transcript, chrome, history, tail, thinkBuf, textBuf);

        return screen;
    }

    /// <summary>Projected chrome models plus whether the cached ones were reused.</summary>
    private readonly record struct ChromeModels(UiHeaderModel Header, UiStatusBarModel StatusBar, UiInputModel Input, bool Unchanged);

    /// <summary>Projected history rows plus whether the cached ones were reused.</summary>
    /// <remarks>
    ///     <see cref="FirstIndex" /> carries the first-occurrence map produced
    ///     for this projection so the next one can derive a new map from it by
    ///     structural sharing instead of rebuilding it (issue #1535). It is
    ///     immutable, so publishing it in a second cache cannot mutate the
    ///     first one.
    /// </remarks>
    private readonly record struct HistoryModels(
        IReadOnlyList<UiRenderedLine> Rendered,
        IReadOnlyList<UiBlock> Blocks,
        bool Unchanged,
        ImmutableDictionary<ChatLine, int>? FirstIndex);

    /// <summary>Projected streaming tail plus whether the cached one was reused.</summary>
    private readonly record struct TailModels(ImmutableArray<UiRenderedLine> Rendered, ImmutableArray<UiBlock> Blocks, bool Unchanged);

    /// <summary>Projects header / status bar / input, reusing cached models when the chrome fingerprint matches.</summary>
    private static ChromeModels ProjectChrome(HarborUiState state, ProjectionSnapshot? cache)
    {
        // ── Chrome fingerprint (header / status bar / input) ──
        bool chromeSame = cache is not null
            && ReferenceEquals(cache.Chrome.Model, state.Chat.Model)
            && ReferenceEquals(cache.Chrome.Provider, state.Chat.Provider)
            && ReferenceEquals(cache.Chrome.AgentName, state.Chat.AgentName)
            && ReferenceEquals(cache.Chrome.Status, state.Chat.Status)
            && ReferenceEquals(cache.Chrome.InputText, state.Workspace.Input.Text)
            && cache.Chrome.IsAgentRunning == state.Chat.IsAgentRunning
            && cache.Tail.IsStreaming == state.Chat.IsStreaming
            && cache.Chrome.ShouldQuit == state.Ui.ShouldQuit
            && cache.Chrome.Focus == state.Workspace.Focus
            && cache.Chrome.Cost == state.Chat.Cost
            && cache.Chrome.TotalLines == state.Ui.TotalLines
            && cache.Chrome.ViewportLines == state.Ui.ViewportLines
            && cache.Chrome.ScrollOffset == state.Ui.ScrollOffset;

        var header = chromeSame ? cache!.Chrome.Header : new UiHeaderModel(
            Model: state.Chat.Model,
            Provider: state.Chat.Provider,
            AgentName: state.Chat.AgentName,
            IsAgentRunning: state.Chat.IsAgentRunning,
            IsStreaming: state.Chat.IsStreaming,
            ShouldQuit: state.Ui.ShouldQuit,
            Cost: state.Chat.Cost,
            FooterText: ProjectFooter(state));

        var statusBar = chromeSame ? cache!.Chrome.StatusBar : ProjectStatusBar(state);

        var input = chromeSame ? cache!.Chrome.Input : new UiInputModel(
            Text: state.Workspace.Input.Text,
            Caret: state.Workspace.Input.Text.Length,
            IsEnabled: !state.Chat.IsAgentRunning,
            Placeholder: state.Chat.IsAgentRunning ? "Agent is running…" : "Type a message…");

        return new ChromeModels(header, statusBar, input, chromeSame);
    }

    /// <summary>Projects history rows, reusing the cached prefix on append-only transcript growth.</summary>
    private static HistoryModels ProjectHistory(HarborUiState state, ProjectionSnapshot? cache)
    {
        // ── History rows ──
        if (cache is not null && state.Chat.Lines.Equals(cache.History.Lines))
        {
            return new HistoryModels(
                cache.History.Rendered,
                cache.History.Blocks,
                Unchanged: true,
                FirstIndex: cache.FirstIndex.Map);
        }

        // Common-prefix scan: transcript updates are append-only in the
        // common case (MessageEnd folds the streaming message into the
        // tail of Lines), so the persistent row lists grow by a tail chunk
        // instead of copying the whole prefix per append.
        int commonPrefix = 0;
        if (cache is not null)
        {
            int limit = Math.Min(cache.History.Lines.Length, state.Chat.Lines.Length);
            while (commonPrefix < limit && cache.History.Lines[commonPrefix].Equals(state.Chat.Lines[commonPrefix]))
            {
                commonPrefix++;
            }
        }

        // Pure append (the MessageEnd fold): the map cached from the previous
        // projection already covers every line of the unchanged prefix, so it
        // only needs the appended lines added on a NEW map (issue #1535). A
        // full map stays for a changed prefix: entries left over from beyond
        // the common prefix would return stale first-occurrence indices once
        // the history is rewritten underneath them.
        bool appendOnly = cache is not null && commonPrefix == cache.History.Lines.Length;
        IReadOnlyList<UiRenderedLine> rendered = appendOnly ? cache!.History.Rendered : [];
        IReadOnlyList<UiBlock> blocks = appendOnly ? cache!.History.Blocks : [];

        // Copy-on-append: Add returns a new map sharing the old map's nodes, so
        // the map published in an earlier cache stays untouched. A full
        // Dictionary copy per append would stay correct but pays O(history)
        // allocations every fold, which the #1535 per-change budget rejects.
        // A persistent map keeps extension proportional to the appended lines.
        ImmutableDictionary<ChatLine, int> firstOccurrence;
        if (appendOnly && cache!.FirstIndex.Map is { } cachedFirstIndex)
        {
            firstOccurrence = cachedFirstIndex;
            for (int i = commonPrefix; i < state.Chat.Lines.Length; i++)
            {
                ChatLine line = state.Chat.Lines[i];

                // A missing key IS the first-occurrence answer: nothing in the
                // prefix or in the appended suffix so far maps this line. A
                // hit returns the stored index, which is what the full
                // rebuild's `firstIndex[line]` lookup returns.
                int firstIndex = firstOccurrence.TryGetValue(line, out int first) ? first : i;
                if (firstIndex == i)
                {
                    firstOccurrence = firstOccurrence.Add(line, i);
                }

                (rendered, blocks) = AppendHistoryLine(rendered, blocks, line, firstIndex);
            }
        }
        else
        {
            // First-occurrence map preserves the historical
            // `Lines.IndexOf(line)` BlockId semantics (first equal line wins)
            // at O(n) total instead of O(n²). The builder is used once here and
            // never published, so its mutation stays local to this call.
            var builder = ImmutableDictionary.CreateBuilder<ChatLine, int>();
            for (int i = 0; i < state.Chat.Lines.Length; i++)
            {
                ChatLine line = state.Chat.Lines[i];
                if (!builder.ContainsKey(line))
                {
                    builder.Add(line, i);
                }
            }

            firstOccurrence = builder.ToImmutable();

            for (int i = 0; i < state.Chat.Lines.Length; i++)
            {
                ChatLine line = state.Chat.Lines[i];
                (rendered, blocks) = AppendHistoryLine(rendered, blocks, line, firstOccurrence[line]);
            }
        }

        return new HistoryModels(rendered, blocks, Unchanged: false, FirstIndex: firstOccurrence);
    }

    private static (IReadOnlyList<UiRenderedLine> Rendered, IReadOnlyList<UiBlock> Blocks) AppendHistoryLine(
        IReadOnlyList<UiRenderedLine> rendered,
        IReadOnlyList<UiBlock> blocks,
        in ChatLine line,
        int firstIndex)
    {
        string id = ToolCallKey.TranscriptBlockId(line, firstIndex);
        var spans = ResolveSpans(line.Role, line.Text);

        rendered = AppendOnlyListView<UiRenderedLine>.Append(
            rendered,
            new UiRenderedLine(
                Id: id,
                Spans: spans,
                Kind: UiLineKind.Body,
                TimestampUtc: line.TimestampUtc));

        blocks = AppendOnlyListView<UiBlock>.Append(
            blocks,
            new UiMessageBlock(
                Id: id,
                Role: line.Role,
                Spans: spans,
                Phase: MessageRenderPhase.Complete));

        return (rendered, blocks);
    }

    /// <summary>
    /// Persistent chunked row list: appends clone only the active tail chunk
    /// and share every earlier chunk node, so an append-only transcript pays
    /// O(chunk) allocations per line instead of copying the whole history.
    /// </summary>
    private sealed class AppendOnlyListView<T> : IReadOnlyList<T>
    {
        private const int ChunkSize = 32;

        private readonly AppendOnlyListView<T>? _previous;
        private readonly T[] _chunk;
        private readonly int _count;
        private readonly int _total;

        private AppendOnlyListView(AppendOnlyListView<T>? previous, T[] chunk, int count, int total)
        {
            _previous = previous;
            _chunk = chunk;
            _count = count;
            _total = total;
        }

        public int Count => _total;

        public T this[int index]
        {
            get
            {
                if ((uint)index >= (uint)_total)
                {
                    throw new ArgumentOutOfRangeException(nameof(index));
                }

                int remaining = index;
                AppendOnlyListView<T>? node = this;
                while (node is not null)
                {
                    int before = node._total - node._count;
                    if (remaining >= before)
                    {
                        return node._chunk[remaining - before];
                    }

                    node = node._previous;
                }

                throw new ArgumentOutOfRangeException(nameof(index));
            }
        }

        public static IReadOnlyList<T> Append(IReadOnlyList<T> list, T item)
        {
            if (list.Count == 0)
            {
                var first = new T[ChunkSize];
                first[0] = item;
                return new AppendOnlyListView<T>(null, first, 1, 1);
            }

            if (list is AppendOnlyListView<T> persistent)
            {
                if (persistent._count < ChunkSize)
                {
                    var chunk = new T[ChunkSize];
                    Array.Copy(persistent._chunk, chunk, persistent._count);
                    chunk[persistent._count] = item;
                    return new AppendOnlyListView<T>(persistent._previous, chunk, persistent._count + 1, persistent._total + 1);
                }

                var next = new T[ChunkSize];
                next[0] = item;
                return new AppendOnlyListView<T>(persistent, next, 1, persistent._total + 1);
            }

            IReadOnlyList<T> result = [];
            for (int i = 0; i < list.Count; i++)
            {
                result = Append(result, list[i]);
            }

            return Append(result, item);
        }

        public IEnumerator<T> GetEnumerator()
        {
            var chunks = new List<AppendOnlyListView<T>>();
            for (AppendOnlyListView<T>? node = this; node is not null; node = node._previous)
            {
                chunks.Add(node);
            }

            for (int c = chunks.Count - 1; c >= 0; c--)
            {
                AppendOnlyListView<T> node = chunks[c];
                for (int i = 0; i < node._count; i++)
                {
                    yield return node._chunk[i];
                }
            }
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>Two-segment view: history list followed by the streaming tail, with no copy.</summary>
    private sealed class ConcatListView<T> : IReadOnlyList<T>
    {
        private readonly IReadOnlyList<T> _first;
        private readonly IReadOnlyList<T> _second;

        public ConcatListView(IReadOnlyList<T> first, IReadOnlyList<T> second)
        {
            _first = first;
            _second = second;
        }

        public int Count => _first.Count + _second.Count;

        public T this[int index]
        {
            get
            {
                if ((uint)index >= (uint)Count)
                {
                    throw new ArgumentOutOfRangeException(nameof(index));
                }

                return index < _first.Count ? _first[index] : _second[index - _first.Count];
            }
        }

        public IEnumerator<T> GetEnumerator()
        {
            for (int i = 0; i < _first.Count; i++)
            {
                yield return _first[i];
            }

            for (int i = 0; i < _second.Count; i++)
            {
                yield return _second[i];
            }
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>Projects the streaming tail, rebuilding only when a buffer reference changed.</summary>
    private static TailModels ProjectTail(HarborUiState state, ProjectionSnapshot? cache, string? thinkBuf, string? textBuf)
    {
        // ── Streaming tail (rebuilt only when a buffer reference changed) ──
        // Reference equality suffices: buffers are immutable strings replaced
        // wholesale on flush, so a changed reference IS changed content.
        bool tailSame = cache is not null
            && cache.Tail.IsStreaming == state.Chat.IsStreaming
            && ReferenceEquals(cache.Tail.ThinkBuf, thinkBuf)
            && ReferenceEquals(cache.Tail.TextBuf, textBuf);

        ImmutableArray<UiRenderedLine> tailRendered;
        ImmutableArray<UiBlock> tailBlocks;
        if (tailSame)
        {
            tailRendered = cache!.Tail.Rendered;
            tailBlocks = cache.Tail.Blocks;
        }
        else
        {
            // Deterministic tail timestamp (#94): stamping DateTime.UtcNow here
            // made identical states project different models, so tail
            // memoization never stabilized. Reuse the newest transcript line
            // timestamp (falling back to the cached tail stamp, then default)
            // — a pure function of the projected state.
            DateTime tailTimestamp = ResolveTailTimestamp(state, cache);
            var renderedBuilder = ImmutableArray.CreateBuilder<UiRenderedLine>(2);
            var blockBuilder = ImmutableArray.CreateBuilder<UiBlock>(2);

            if (thinkBuf is not null)
            {
                const string thinkId = "streaming-thinking";
                var thinkSpans = ResolveSpans(ChatRole.Thinking, thinkBuf);
                renderedBuilder.Add(new UiRenderedLine(
                    Id: thinkId,
                    Spans: thinkSpans,
                    Kind: UiLineKind.Thinking,
                    TimestampUtc: tailTimestamp));

                blockBuilder.Add(new UiMessageBlock(
                    Id: thinkId,
                    Role: ChatRole.Thinking,
                    Spans: thinkSpans,
                    Phase: MessageRenderPhase.Thinking));
            }

            if (textBuf is not null)
            {
                const string textId = "streaming-text";
                var textSpans = ResolveSpans(ChatRole.Assistant, textBuf);
                renderedBuilder.Add(new UiRenderedLine(
                    Id: textId,
                    Spans: textSpans,
                    Kind: UiLineKind.Body,
                    TimestampUtc: tailTimestamp));

                blockBuilder.Add(new UiMessageBlock(
                    Id: textId,
                    Role: ChatRole.Assistant,
                    Spans: textSpans,
                    Phase: MessageRenderPhase.Streaming));
            }

            // Capacity-sized builders may hold fewer items (e.g. thinking
            // without text); MoveToImmutable would throw — ToImmutable is
            // count-safe on this small streaming-tail path.
            tailRendered = renderedBuilder.ToImmutable();
            tailBlocks = blockBuilder.ToImmutable();
        }

        return new TailModels(tailRendered, tailBlocks, tailSame);
    }

    /// <summary>
    ///     Immutable snapshot of the last projection. <see cref="CreateSnapshot" /> is the
    ///     only construction site; the three fingerprint records group the keys by the
    ///     projector that reads them.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <see cref="FirstIndex" /> holds the persistent first-occurrence map, kept
    ///         apart from the snapshot because <see cref="ProjectHistory" /> replaces it by
    ///         structural sharing on a pure append (issue #1535). A changed prefix rebuilds
    ///         it. Every published map covers <see cref="HistoryFingerprint.Lines" /> exactly.
    ///     </para>
    ///     <para>
    ///         Every member is <see langword="required" />: the factory assigns all of them,
    ///         and a new construction site cannot forget one and still compile. Absence is
    ///         not a valid state here, so <c>Maybe&lt;T&gt;</c> would only move the null
    ///         somewhere else.
    ///     </para>
    ///     <para>
    ///         Every read is guarded by a <c>ReferenceEquals</c> or a fingerprint comparison
    ///         against the state being projected. Publication is the one remaining
    ///         assumption. #605 closed it by making the field <c>volatile</c>, so a second
    ///         thread that sees the reference sees the members too. Nothing in the snapshot
    ///         or the map changes after publication, so no lock is needed.
    ///     </para>
    /// </remarks>
    private sealed record ProjectionSnapshot
    {
        public required HarborUiState State { get; init; }
        public required long Revision { get; init; }
        public required UiScreenModel Screen { get; init; }
        public required UiTranscriptModel Transcript { get; init; }
        public required HistoryFingerprint History { get; init; }
        public required TailFingerprint Tail { get; init; }
        public required ChromeFingerprint Chrome { get; init; }
        public required FirstIndexHolder FirstIndex { get; init; }
    }

    /// <summary>History rows, keyed by the <see cref="HistoryFingerprint.Lines" /> backing-array reference.</summary>
    private readonly record struct HistoryFingerprint(
        ImmutableArray<ChatLine> Lines,
        IReadOnlyList<UiRenderedLine> Rendered,
        IReadOnlyList<UiBlock> Blocks);

    /// <summary>Streaming tail, keyed by the streaming flag and normalized buffer references.</summary>
    private readonly record struct TailFingerprint(
        bool IsStreaming,
        string? ThinkBuf,
        string? TextBuf,
        ImmutableArray<UiRenderedLine> Rendered,
        ImmutableArray<UiBlock> Blocks);

    /// <summary>Chrome inputs and the reusable chrome models.</summary>
    private readonly record struct ChromeFingerprint(
        string Model,
        string Provider,
        string AgentName,
        string Status,
        string? InputText,
        bool IsAgentRunning,
        bool ShouldQuit,
        FocusMode Focus,
        CostSnapshot Cost,
        int TotalLines,
        int ViewportLines,
        int ScrollOffset,
        UiHeaderModel Header,
        UiStatusBarModel StatusBar,
        UiInputModel Input);

    /// <summary>The persistent first-occurrence map, held apart from the immutable snapshot.</summary>
    private readonly record struct FirstIndexHolder
    {
        public required ImmutableDictionary<ChatLine, int>? Map { get; init; }
    }

    private static ProjectionSnapshot CreateSnapshot(
        HarborUiState state,
        long revision,
        UiScreenModel screen,
        UiTranscriptModel transcript,
        ChromeModels chrome,
        HistoryModels history,
        TailModels tail,
        string? thinkBuf,
        string? textBuf) =>
        new()
        {
            State = state,
            Revision = revision,
            Screen = screen,
            Transcript = transcript,
            History = new HistoryFingerprint(state.Chat.Lines, history.Rendered, history.Blocks),
            Tail = new TailFingerprint(state.Chat.IsStreaming, thinkBuf, textBuf, tail.Rendered, tail.Blocks),
            Chrome = new ChromeFingerprint(
                state.Chat.Model,
                state.Chat.Provider,
                state.Chat.AgentName,
                state.Chat.Status,
                state.Workspace.Input.Text,
                state.Chat.IsAgentRunning,
                state.Ui.ShouldQuit,
                state.Workspace.Focus,
                state.Chat.Cost,
                state.Ui.TotalLines,
                state.Ui.ViewportLines,
                state.Ui.ScrollOffset,
                chrome.Header,
                chrome.StatusBar,
                chrome.Input),
            FirstIndex = new FirstIndexHolder { Map = history.FirstIndex }
        };

    private static UiStatusBarModel ProjectStatusBar(HarborUiState state)
    {
        return StatusProjector.ProjectStatusBar(state);
    }

    private static string ProjectFooter(HarborUiState state)
    {
        return StatusProjector.ProjectFooter(state);
    }

    private static IReadOnlyList<StyledSpan> ResolveSpans(ChatRole role, string text) =>
        ImmutableArray.Create(
            new StyledSpan(text, null, null, false, false, false, false, SpanStyle(role)));

    /// <summary>
    ///     The projected-span vocabulary for a role (UiSpanStyle — a different
    ///     vocabulary from ChatRolePresentation's label/markdown/slot policy).
    ///     Every arm named, no wildcard (docs/PATTERNS.md §"Type unions"): a new
    ///     ChatRole falls out of the switch and hits the throw below, instead of
    ///     being projected as Default.
    /// </summary>
    private static UiSpanStyle SpanStyle(ChatRole role)
    {
        switch (role)
        {
            case ChatRole.User: return UiSpanStyle.RoleUser;
            case ChatRole.Assistant: return UiSpanStyle.RoleAssistant;
            case ChatRole.Thinking: return UiSpanStyle.Default;
            case ChatRole.Tool: return UiSpanStyle.Tool;
            case ChatRole.ToolResult: return UiSpanStyle.Default;
            case ChatRole.System: return UiSpanStyle.RoleSystem;
            case ChatRole.Error: return UiSpanStyle.Danger;
        }

        throw ChatRolePresentation.Unhandled(role);
    }

    private static DateTime ResolveTailTimestamp(HarborUiState state, ProjectionSnapshot? cache)
    {
        if (state.Chat.Lines.Length > 0)
        {
            DateTime lineTs = state.Chat.Lines[state.Chat.Lines.Length - 1].TimestampUtc;
            if (lineTs != default)
                return lineTs;
        }

        if (cache is not null)
        {
            foreach (var row in cache.Tail.Rendered)
            {
                if (row.TimestampUtc != default)
                    return row.TimestampUtc;
            }
        }

        return default;
    }

    private static UiRevisionFingerprint ComputeRevision(HarborUiState state, long revision)
    {
        // Store revision first (stale-drop ordering), then the visible text
        // lengths INCLUDING unflushed pending deltas (#94) so the fingerprint
        // moves as soon as newly arrived text becomes visible.
        // A value tuple avoids the per-token string allocation (#2634).
        int textLen = state.Chat.Active.TextBuffer.Length + state.Chat.PendingStreamText.Length;
        int thinkLen = state.Chat.Active.ThinkBuffer.Length + state.Chat.PendingStreamThink.Length;
        return new UiRevisionFingerprint(
            revision,
            state.Chat.Lines.Length,
            state.Chat.IsStreaming,
            textLen,
            thinkLen);
    }

    /// <summary>
    ///     Extract rendered lines from a <see cref="UiScreenModel" /> preserving
    ///     per-span styling (foreground, background, bold, italic, underline, dim,
    ///     and semantic <see cref="UiSpanStyle" />). All viewports consume this
    ///     instead of duplicating the span-to-text stripping logic.
    /// </summary>
    public static ImmutableArray<UiRenderedLine> ExtractRenderedLines(UiScreenModel screen)
    {
        return screen.Transcript.RenderedLines.ToImmutableArray();
    }
}
