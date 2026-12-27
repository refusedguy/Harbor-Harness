using System.Collections.Immutable;

namespace Harbor.Ui.App.Palette;

/// <summary>
///     Renderer-neutral state of the command palette: visibility, frame stack,
///     query/filtering results, grouped rows, selection/scroll, launcher recents,
///     query history, invocation ranking, aliases, pending commit/input effects
///     and the transient viewport height. Stored in
///     <c>HarborUiState.CommandPalette</c> and folded only by
///     <see cref="CommandPaletteReducer" />.
/// </summary>
public sealed record CommandPaletteUiState
{
    /// <summary>Closed, empty palette snapshot.</summary>
    public static readonly CommandPaletteUiState Empty = new()
    {
        InvocationCounts = ImmutableDictionary<string, int>.Empty,
        Aliases = ImmutableDictionary<string, string>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase),
    };

    /// <summary>True while the palette is shown.</summary>
    public bool Visible { get; init; }

    /// <summary>True when the palette acts as the fast action launcher.</summary>
    public bool IsLauncher { get; init; }

    /// <summary>Frame stack, root first and active frame last.</summary>
    public ImmutableArray<CommandPaletteFrame> Frames { get; init; } = [];

    /// <summary>Current query text.</summary>
    public string Query { get; init; } = string.Empty;

    /// <summary>Current filtered and ranked result set.</summary>
    public ImmutableArray<CommandItem> Results { get; init; } = [];

    /// <summary>Flattened group headers and item rows painted by the view.</summary>
    public ImmutableArray<CommandPaletteRow> Rows { get; init; } = [];

    /// <summary>Flat-row indices of selectable items (headers excluded).</summary>
    internal ImmutableArray<int> SelectableIndices { get; init; } = [];

    /// <summary>Selected index into the selectable subset of the flat rows.</summary>
    public int SelectedIndex { get; init; }

    /// <summary>Top visual row of the scrolled viewport.</summary>
    public int ScrollOffset { get; init; }

    /// <summary>Last visible row height reported by the renderer (0 before first paint).</summary>
    public int ViewportHeight { get; init; }

    /// <summary>Largest legal scroll offset for the current rows and viewport height.</summary>
    public int ViewportMaxOffset => Math.Max(0, Rows.Length - Math.Max(0, ViewportHeight));

    /// <summary>Recently committed launcher items, most recent first (max five).</summary>
    public ImmutableArray<CommandItem> RecentItems { get; init; } = [];

    /// <summary>Committed queries, oldest first.</summary>
    public ImmutableArray<string> RecentQueries { get; init; } = [];

    /// <summary>Prefix-scoped history matches while Up/Down walks query history.</summary>
    public ImmutableArray<string> HistoryMatches { get; init; } = [];

    /// <summary>Typed query captured when history navigation began.</summary>
    public string HistoryTypedQuery { get; init; } = string.Empty;

    /// <summary>History match cursor; -1 when not navigating.</summary>
    public int HistoryCursor { get; init; } = -1;

    /// <summary>Per-row invocation counts keyed by group:title.</summary>
    public ImmutableDictionary<string, int> InvocationCounts { get; init; } = ImmutableDictionary<string, int>.Empty;

    /// <summary>Exact-query alias table (case-insensitive keys).</summary>
    public ImmutableDictionary<string, string> Aliases { get; init; } =
        ImmutableDictionary<string, string>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase);

    /// <summary>Last submitted input value.</summary>
    public string LastInputValue { get; init; } = string.Empty;

    /// <summary>Pending async item commit, cleared by hide/pop/push or when drained.</summary>
    public CommandPaletteCommitRequest? PendingCommit { get; init; }

    /// <summary>Pending async input submit, cleared by hide/pop/push or when drained.</summary>
    public CommandPaletteInputRequest? PendingInput { get; init; }

    /// <summary>Current breadcrumb from the active frame (empty for root).</summary>
    public string CurrentBreadcrumb => Frames.Length > 0 ? Frames[^1].Breadcrumb : string.Empty;

    /// <summary>True when the active frame asks for the compact anchored picker.</summary>
    public bool IsCompact => Frames.Length > 0 && Frames[^1].Compact;

    /// <summary>True when the active frame is an input frame.</summary>
    public bool IsInputFrame => Frames.Length > 0 && Frames[^1].IsInput;

    /// <summary>Placeholder painted by the active input frame.</summary>
    public string InputPlaceholder => Frames.Length > 0 ? Frames[^1].InputPlaceholder : string.Empty;

    /// <summary>Current frame stack depth.</summary>
    public int FrameDepth => Frames.Length;

    /// <summary>Number of selectable rows (group headers excluded).</summary>
    public int SelectableCount => SelectableIndices.Length;

    /// <summary>Visual flat-row index of selectable entry <paramref name="selectableIndex" />, or -1.</summary>
    public int VisualRowForSelectable(int selectableIndex) =>
        selectableIndex >= 0 && selectableIndex < SelectableIndices.Length ? SelectableIndices[selectableIndex] : -1;

    /// <summary>Invocation count for a palette row.</summary>
    public int InvocationCount(string group, string title) =>
        InvocationCounts.TryGetValue(Harbor.Ui.Framework.ViewModels.CommandPalettePolicies.RankKey(group, title), out int count)
            ? count
            : 0;

    /// <summary>Resolve exact-query aliases before fuzzy matching.</summary>
    public string ResolveQuery()
    {
        string q = Query.Trim().ToLowerInvariant();
        if (q.Length > 0 && Aliases.TryGetValue(q, out string? canonical))
        {
            q = canonical.Trim().ToLowerInvariant();
        }

        return q;
    }
}
