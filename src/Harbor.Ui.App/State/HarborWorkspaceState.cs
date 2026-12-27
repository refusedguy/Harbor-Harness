using System.Collections.Immutable;
using Harbor.Ui.App.Panels;

namespace Harbor.Ui.App.State;

/// <summary>
///     Harbor workspace UI slice beside the generic <see cref="Harbor.Ui.Framework.State.FrameworkUiState"/>
///     shell and <see cref="ChatDomainState" />: the Harbor prompt/focus model,
///     panel runtime state, and panel-local workspace data (cursors, directories,
///     expanded tree nodes, file-tree snapshots and PR review comments). Generic
///     input/focus/scroll/panel-order/size/quit state stays in the framework shell.
/// </summary>
public sealed record HarborWorkspaceState
{
    /// <summary>Editable prompt state (text + history navigation).</summary>
    public InputModel Input { get; init; } = InputModel.Empty;

    /// <summary>Which region currently owns the keyboard (drives highlight + routing).</summary>
    public FocusMode Focus { get; init; } = FocusMode.Input;

    /// <summary>
    ///     Per-panel runtime state. Mirrors the <c>PanelRegistry</c>; updated by
    ///     <c>HarborAppReducer</c> on <c>TogglePanel</c> / <c>FocusPanel</c> /
    ///     <c>ResizePanel</c>. Renderers read this to decide which panels to render.
    /// </summary>
    public ImmutableDictionary<string, TuiPanelState> PanelStates { get; init; }
        = ImmutableDictionary<string, TuiPanelState>.Empty;

    /// <summary>
    ///     Per-panel cursor position keyed by panel id (#360). Owns the
    ///     diagnostics / file-tree selection so providers stay stateless across
    ///     frames; updated by <see cref="HarborAppReducer"/> on
    ///     <c>SetPanelCursor</c> / <c>SetPanelDirectory</c>. Missing key = 0.
    /// </summary>
    public ImmutableDictionary<string, int> PanelCursors { get; init; }
        = ImmutableDictionary<string, int>.Empty;

    /// <summary>
    ///     Per-panel directory keyed by panel id (#360). Owns the file-tree
    ///     current directory; the listing itself lives in
    ///     <see cref="FileTrees" />. Missing or empty key = the process working
    ///     directory - see <see cref="ResolvePanelDirectory" />, which is the
    ///     only place that rule is written down.
    /// </summary>
    public ImmutableDictionary<string, string> PanelDirs { get; init; }
        = ImmutableDictionary<string, string>.Empty;

    /// <summary>
    ///     Per-panel file-tree listing keyed by panel id (#667). This is where
    ///     the entries went when they stopped being a provider-local cache: the
    ///     panel reads them here and the <c>FileTreeLoader</c> writes them here,
    ///     so the render thread never has to touch the filesystem to have
    ///     something to draw. Written by <c>HarborAppMsg.SetFileTreePending</c> /
    ///     <c>SetFileTreeLoaded</c> / <c>SetFileTreeFailed</c>, cleared by
    ///     <c>HarborAppMsg.InvalidateFileTree</c>. Missing key = nothing loaded yet.
    /// </summary>
    public ImmutableDictionary<string, FileTreeSnapshot> FileTrees { get; init; }
        = ImmutableDictionary<string, FileTreeSnapshot>.Empty;

    /// <summary>
    ///     Per-panel set of expanded directory paths (#1487). A path in the set
    ///     has its loaded <see cref="FileTreeEntry.ChildEntries" /> shown in place;
    ///     a path outside it is collapsed. Missing key means nothing is expanded.
    ///     This lives in the store beside <see cref="PanelCursors" /> and
    ///     <see cref="PanelDirs" /> for the same reason: expansion is selection
    ///     state, so it must survive repaints and refreshes (FP-005/TEA, #360).
    /// </summary>
    public ImmutableDictionary<string, ImmutableHashSet<string>> PanelExpandedDirs { get; init; }
        = ImmutableDictionary<string, ImmutableHashSet<string>>.Empty;

    /// <summary>
    ///     Per-panel PR review comments (#1488), keyed by panel id. Hosts that
    ///     already have review data in the session put it here with
    ///     <c>HarborAppMsg.SetPrComments</c>; the cards panel reads it in <c>Build</c>
    ///     and performs no I/O. Missing key = empty state (honest placeholder).
    /// </summary>
    public ImmutableDictionary<string, ImmutableArray<PrCommentCard>> PrComments { get; init; }
        = ImmutableDictionary<string, ImmutableArray<PrCommentCard>>.Empty;

    /// <summary>The shared empty workspace slice.</summary>
    public static readonly HarborWorkspaceState Empty = new();

    /// <summary>Whether <paramref name="path" /> is expanded for <paramref name="id" />.</summary>
    /// <param name="id">The panel id.</param>
    /// <param name="path">The full path of the directory node.</param>
    public bool IsFileTreeNodeExpanded(string id, string path)
        => PanelExpandedDirs.TryGetValue(id, out ImmutableHashSet<string>? set) && set.Contains(path);

    /// <summary>
    ///     The concrete directory panel <paramref name="id" /> is pointed at: its
    ///     <see cref="PanelDirs" /> entry, or the process working directory when
    ///     the entry is missing or empty.
    /// </summary>
    /// <remarks>
    ///     Deliberately the ONLY place that rule exists (#667). Before the
    ///     file-tree listing moved into state, the panel and the loader each
    ///     carried their own copy of
    ///     <c>string.IsNullOrEmpty(stored) ? Environment.CurrentDirectory : stored</c>
    ///     and the reducer's staleness check compared against a third shape -
    ///     which is exactly the class of bug where the panel shows one directory
    ///     and the loader is loading another. One function, three callers, no
    ///     drift.
    /// </remarks>
    /// <param name="id">The panel id.</param>
    /// <returns>The resolved directory, never empty.</returns>
    public string ResolvePanelDirectory(string id)
        => PanelDirs.TryGetValue(id, out string? stored) && !string.IsNullOrEmpty(stored)
            ? stored
            : Environment.CurrentDirectory;

    /// <summary>
    ///     The listing for <paramref name="id" /> when it describes
    ///     <paramref name="directory" />, and <see cref="FileTreeSnapshot.None" />
    ///     otherwise. The directory check is what stops a late-arriving result
    ///     from painting a directory the user already navigated away from.
    /// </summary>
    /// <param name="id">The panel id.</param>
    /// <param name="directory">The directory the view is currently pointed at.</param>
    /// <returns>The matching snapshot, or the "nothing loaded" sentinel.</returns>
    public FileTreeSnapshot FileTreeFor(string id, string directory)
        => FileTrees.TryGetValue(id, out FileTreeSnapshot? snapshot) && snapshot.Covers(directory)
            ? snapshot
            : FileTreeSnapshot.None;

    /// <summary>The loaded comment cards for <paramref name="id" />, or an empty array.</summary>
    public ImmutableArray<PrCommentCard> PrCommentsFor(string id)
        => PrComments.TryGetValue(id, out var cards) ? cards : ImmutableArray<PrCommentCard>.Empty;

    /// <summary>Return a snapshot with the editable input model replaced.</summary>
    public HarborWorkspaceState SetInput(InputModel input) => this with { Input = input };

    /// <summary>Return a snapshot with the keyboard focus replaced.</summary>
    public HarborWorkspaceState SetFocus(FocusMode focus) => this with { Focus = focus };

    /// <summary>
    ///     Replace one entry of a panel-keyed immutable map. This is the single
    ///     generic form of the <c>Workspace with { Field = Field.SetItem(id, value) }</c>
    ///     pattern used by the panel arms in <see cref="HarborAppReducer"/>;
    ///     <paramref name="replace"/> writes the updated map back because C#
    ///     has no generic <c>with</c> expression.
    /// </summary>
    internal HarborWorkspaceState UpdatePanelField<T>(
        Func<HarborWorkspaceState, ImmutableDictionary<string, T>> field,
        Func<HarborWorkspaceState, ImmutableDictionary<string, T>, HarborWorkspaceState> replace,
        string id,
        T value)
        => replace(this, field(this).SetItem(id, value));
}
