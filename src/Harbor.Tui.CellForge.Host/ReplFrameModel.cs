using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
namespace Harbor.Tui.CellForge.Host;

/// <summary>
///     Owns the CellForge REPL's pure frame model state: the ENG7 gate
///     baseline (store revision, dirty sequence, geometry), the memoized
///     status snapshot, the context/cost snapshot sync and the changed-only
///     timeline geometry published to the TEA store. Paint, damage and cursor
///     orchestration stay on <see cref="ReplFrameRenderer"/>.
/// </summary>
internal sealed class ReplFrameModel(CellForgeReplRunner host)
{
    private long _lastStoreRevision = -1;
    private long _lastDirtySeq = -1;
    private int _lastCols = -1;
    private int _lastRows = -1;
    private HarborUiState? _lastStatusSnapshot;
    private int _lastStoreViewport = -1;
    private int _lastStoreTotal = -1;

    /// <summary>True when the store revision or paint dirty sequence moved since the last snapshot.</summary>
    internal bool IsModelVersionChanged(long storeRevision, long dirtySeq) =>
        storeRevision != _lastStoreRevision || dirtySeq != _lastDirtySeq;

    /// <summary>True when the viewport geometry moved since the last snapshot.</summary>
    internal bool IsGeometryChanged(int cols, int rows) =>
        cols != _lastCols || rows != _lastRows;

    /// <summary>Adopts the current model version as last-rendered (ENG7 gate baseline).</summary>
    internal void SnapshotFrameModel()
    {
        _lastStoreRevision = host._replStore.Revision;
        _lastDirtySeq = host._frameDirtySeq;
        _lastCols = host.ScreenSession.CurrentCols;
        _lastRows = host.ScreenSession.CurrentRows;
    }

    /// <summary>Drops the memoized status snapshot so the next frame rebuilds it.</summary>
    internal void InvalidateStatusSnapshot() => _lastStatusSnapshot = null;

    /// <summary>Resets the changed-only timeline geometry memo.</summary>
    internal void ResetTimelineGeometry()
    {
        _lastStoreViewport = -1;
        _lastStoreTotal = -1;
    }

    /// <summary>
    ///     Builds the status snapshot the footer projects from
    ///     (<see cref="Harbor.Ui.App.Projection.StatusProjector" />), reusing <paramref name="prev" />
    ///     when no projected input changed: the footer caches on reference
    ///     equality, so an identical instance is what makes quiet frames free.
    ///     Internal for the status-projection unit tests (InternalsVisibleTo).
    /// </summary>
    /// <param name="prev">Last projected snapshot (<c>null</c> on the first frame).</param>
    /// <param name="storeState">Live TEA store state: chrome, usage snapshot, scroll.</param>
    /// <param name="viewportLines">Rows the terminal can show.</param>
    /// <param name="totalLines">Measured timeline extent for the scroll range.</param>
    /// <remarks>
    ///     The store's <see cref="CostSnapshot" /> is the one usage stream for the
    ///     footer: tokens, cache read/write, cost and context all ride it, so the
    ///     local and IPC-attach paths paint the same numbers. Scroll likewise:
    ///     the store counts rows <em>lifted from the tail</em> (0 = live tail,
    ///     reset on every new message) while the projector reports the position
    ///     from the top of the range, so the offset is mapped here: the same
    ///     <c>ScrollY = max - offset</c> convention
    ///     <see cref="Harbor.Tui.CellForge.Widgets.VirtualizedChatTimeline" /> uses in
    ///     <c>ApplyStoreState</c>.
    /// </remarks>
    internal static HarborUiState BuildStatusSnapshot(
        HarborUiState? prev,
        HarborUiState storeState,
        int viewportLines,
        int totalLines)
    {
        var storeChat = storeState.Chat;

        // Same range the projector derives from the snapshot it is handed, so
        // the memo key and the painted text can never disagree.
        int maxScroll = Math.Max(0, totalLines - Math.Max(1, viewportLines));
        int scrollOffset = Math.Clamp(maxScroll - storeState.Ui.ScrollOffset, 0, maxScroll);

        if (prev is not null
            && prev.Chat.Status == storeChat.Status
            && prev.Chat.Model == storeChat.Model
            && prev.Chat.Provider == storeChat.Provider
            && prev.Chat.AgentName == storeChat.AgentName
            && prev.Chat.Cost == storeChat.Cost
            && prev.Ui.ScrollOffset == scrollOffset
            && prev.Ui.ViewportLines == viewportLines
            && prev.Ui.TotalLines == totalLines)
        {
            return prev;
        }

        return new HarborUiState
        {
            Chat = new ChatDomainState
            {
                Status = storeChat.Status,
                Model = storeChat.Model,
                Provider = storeChat.Provider,
                AgentName = storeChat.AgentName,
                Cost = storeChat.Cost,
            },
            Ui = new FrameworkUiState
            {
                ScrollOffset = scrollOffset,
                ViewportLines = viewportLines,
                TotalLines = totalLines
            }
        };
    }

    /// <summary>Projects and memoizes the status snapshot for the current store state.</summary>
    internal HarborUiState ProjectStatusSnapshot(HarborUiState storeState, int viewportLines, int totalLines)
    {
        HarborUiState snapshot = BuildStatusSnapshot(_lastStatusSnapshot, storeState, viewportLines, totalLines);
        _lastStatusSnapshot = snapshot;
        return snapshot;
    }

    /// <summary>
    ///     Pushes the store's context occupancy onto the status view model when
    ///     the context window is known. Tokens are the occupied prompt tokens
    ///     from <see cref="CostSnapshot.ContextTokens" />, clamped to int.
    /// </summary>
    internal void SyncStatusContext()
    {
        CostSnapshot storeCost = host._replStore.State.Chat.Cost;
        int contextWindow = host._status.ContextWindow > 0
            ? host._status.ContextWindow
            : host.Screen.Sidebar?.State.ContextWindow ?? 0;
        if (contextWindow > 0)
        {
            int tokens = (int)Math.Min(storeCost.ContextTokens, int.MaxValue);
            if (tokens > 0
                || host._status.ContextTokensUsed is null
                || host._status.ContextWindow != contextWindow)
            {
                host._status.SetContext(tokens, contextWindow);
            }
        }
    }

    /// <summary>Publishes measured timeline geometry to the TEA store only when it changed.</summary>
    internal void PublishTimelineGeometry(int frameTotal, int viewportLines)
    {
        if (frameTotal != _lastStoreTotal || viewportLines != _lastStoreViewport)
        {
            _lastStoreTotal = frameTotal;
            _lastStoreViewport = viewportLines;
            foreach (HarborAppMsg msg in host._timeline.MeasureMsgs(viewportLines))
            {
                _ = host._replStore.Dispatch(msg);
            }
        }
    }
}
