using System.Collections.Immutable;
using Harbor.Ui.Framework.Panels;
namespace Harbor.Ui.Framework.State;

/// <summary>
///     Generic, domain-free reducer: <c>(UiState, AppMsg) → ReduceResult</c>.
///     Panels, scroll, input editing, focus and quit all live here. The Harbor
///     chat half (<see cref="ChatAppReducer" />) plugs in through
///     <see cref="IReducerPlugin<UiState, AppMsg, TuiEffect>" />, so a non-chat host can use this class
///     alone.
/// </summary>
/// <remarks>
///     <para>
///         Must never call into <c>IAgent</c> or perform I/O — side-effects are the
///         responsibility of <see cref="IEffectRunner<TuiEffect>" />.
///     </para>
///     <para>
///         <b>Ordering.</b> <see cref="Update" /> runs the extension first, the
///         generic arms second, and the extension's <c>After</c> hook last. Reasons:
///         (1) the extension owns the <see cref="IReducerPlugin<UiState, AppMsg, TuiEffect>.IsBusy" /> input
///         gate, so it must see a key press before the generic pass decides to
///         accept it; (2) the extension returns <see langword="null" /> for anything
///         it does not own, so the generic arms stay deterministic and unshadowable
///         for a plain framework host; (3) running the domain first lets a domain arm
///         normalize state (e.g. pin scroll on run start) before the generic pass
///         observes it, and running <c>After</c> last lets it fold state that only
///         exists after the generic pass.
///     </para>
/// </remarks>
public static class AppReducer
{
    /// <summary>
    ///     The single update function for the interactive UI. Maps any
    ///     <see cref="AppMsg" /> to the next immutable <see cref="UiState" /> plus an
    ///     optional <see cref="TuiEffect" /> for the host to run.
    /// </summary>
    /// <param name="state">Current snapshot.</param>
    /// <param name="msg">The message to fold.</param>
    /// <param name="extension">Optional domain extension (see <see cref="IReducerPlugin<UiState, AppMsg, TuiEffect>" />).</param>
    public static ReduceResult<UiState, TuiEffect> Update(UiState state, AppMsg msg, IReducerPlugin<UiState, AppMsg, TuiEffect>? extension = null)
    {
        // Phase 1 — the domain claims the message.
        if (extension is not null && extension.Reduce(state, msg) is { } claimed)
            return claimed;

        // Phase 2 — the framework's own arms.
        ReduceResult<UiState, TuiEffect> result = ReduceGeneric(state, msg, extension?.IsBusy(state) ?? false);

        // Phase 3 — the domain folds its own state on top of the generic pass.
        if (extension is null || ReferenceEquals(result.State, state))
            return result;
        return new ReduceResult<UiState, TuiEffect>(extension.After(result.State, msg), result.Effect);
    }

    /// <summary>
    ///     The framework-owned half: every generic <see cref="AppMsg" /> arm.
    /// </summary>
    private static ReduceResult<UiState, TuiEffect> ReduceGeneric(UiState state, AppMsg msg, bool busy) => msg switch
    {
        AppMsg.InputText it => TuiEffects.NoOp(state.SetInput(state.Ui.Input.SetText(it.Text))),
        AppMsg.Quit => new ReduceResult<UiState, TuiEffect>(state with { Ui = state.Ui with { ShouldQuit = true } }, new TuiEffect.None()),
        AppMsg.Reset => new ReduceResult<UiState, TuiEffect>(new UiState(), new TuiEffect.None()),
        AppMsg.KeyInput k => UpdateKey(state, k, busy),
        AppMsg.Viewport v => TuiEffects.NoOp(state with { Ui = state.Ui.SetViewportLines(v.ViewportName, v.HistoryHeight) }),
        AppMsg.HistoryMeasured t => TuiEffects.NoOp(state with { Ui = state.Ui.SetTotalLines(t.ViewportName, t.TotalLines) }),
        AppMsg.TogglePanel tp => TuiEffects.NoOp(TogglePanel(state, tp.Id)),
        AppMsg.FocusPanel fp => TuiEffects.NoOp(FocusPanel(state, fp.Id)),
        AppMsg.CyclePanelFocus => TuiEffects.NoOp(CycleFocus(state)),
        AppMsg.ResizePanel rp => TuiEffects.NoOp(ResizePanel(state, rp.Id, rp.Delta)),
        AppMsg.ScrollResetToTail st => TuiEffects.NoOp(state with { Ui = state.Ui.ResetScrollToTail(st.ViewportName) }),
        AppMsg.ScrollClamp sc => TuiEffects.NoOp(state with { Ui = state.Ui.ClampScroll(sc.ViewportName, sc.MaxScroll) }),
        AppMsg.SeedPanels sp => TuiEffects.NoOp(SeedPanels(state, sp)),
        AppMsg.SetPanelCursor pc => TuiEffects.NoOp(SetPanelCursor(state, pc.Id, pc.Cursor)),
        AppMsg.SetPanelDirectory pd => TuiEffects.NoOp(SetPanelDirectory(state, pd.Id, pd.Directory)),
        AppMsg.SetPrComments pc => TuiEffects.NoOp(state with
        {
            Ui = state.Ui.UpdatePanelField(
                u => u.PrComments, (u, map) => u with { PrComments = map }, pc.Id, pc.Cards)
        }),
        AppMsg.SetFileTreePending ft => TuiEffects.NoOp(SetFileTree(
            state, ft.Id, PendingFileTree(state.Ui, ft.Id, ft.Directory))),
        AppMsg.SetFileTreeLoaded fl => TuiEffects.NoOp(SetFileTree(state, fl.Id, FileTreeSnapshot.Completed(
            fl.Directory,
            fl.Entries,
            fl.Truncated,
            fl.TotalCount))),
        AppMsg.SetFileTreeFailed ff => TuiEffects.NoOp(SetFileTree(state, ff.Id, FileTreeSnapshot.Failed(ff.Directory, ff.Error))),
        AppMsg.InvalidateFileTree inv => TuiEffects.NoOp(InvalidateFileTree(state, inv.Id)),
        AppMsg.ToggleFileTreeExpansion ex => TuiEffects.NoOp(ToggleFileTreeExpansion(state, ex.Id, ex.Path)),
        _ => TuiEffects.NoOp(state)
    };

    // ── panel transitions (pure; no IPanelRegistry dependency) ────────────

    /// <summary>
    ///     Seed the enabled panel snapshot, keeping focus only when the focused
    ///     panel is still seeded and still <see cref="TuiPanelState.Focused" />.
    /// </summary>
    public static UiState SeedPanels(UiState state, AppMsg.SeedPanels msg)
    {
        string? focused = state.Ui.FocusedPanelId;
        if (focused is { Length: > 0 }
            && (!msg.States.TryGetValue(focused, out TuiPanelState focusedState)
                || focusedState != TuiPanelState.Focused))
        {
            focused = null;
        }

        return state with
        {
            Ui = state.Ui with
            {
                RegisteredPanelIds = msg.Ids,
                PanelStates = msg.States,
                PanelSizes = msg.Sizes,
                FocusedPanelId = focused,
            }
        };
    }

    /// <summary>
    ///     Single-active-panel toggle. A non-hidden panel closes (clearing focus
    ///     when it owned it). A hidden panel opens as the sole active panel:
    ///     every other non-hidden panel is closed, and the new panel takes focus
    ///     when a panel previously owned it.
    /// </summary>
    public static UiState TogglePanel(UiState state, string id)
    {
        var panels = state.Ui.PanelStates;
        if (string.IsNullOrEmpty(id) || !panels.ContainsKey(id))
            return state;

        var current = panels[id];
        if (current != TuiPanelState.Hidden)
        {
            var closed = panels.SetItem(id, TuiPanelState.Hidden);
            string? focused = state.Ui.FocusedPanelId;
            if (focused == id)
                focused = null;
            return state with { Ui = state.Ui with { PanelStates = closed, FocusedPanelId = focused } };
        }

        bool hadFocusedPanel = state.Ui.FocusedPanelId is { Length: > 0 } focusedId
            && panels.TryGetValue(focusedId, out TuiPanelState focusedState)
            && focusedState == TuiPanelState.Focused;
        var opened = panels;
        foreach (var (panelId, panelState) in panels)
        {
            if (panelId != id && panelState != TuiPanelState.Hidden)
                opened = opened.SetItem(panelId, TuiPanelState.Hidden);
        }

        opened = opened.SetItem(id, hadFocusedPanel ? TuiPanelState.Focused : TuiPanelState.Visible);
        return state with
        {
            Ui = state.Ui with
            {
                PanelStates = opened,
                FocusedPanelId = hadFocusedPanel ? id : null,
            }
        };
    }

    /// <summary>
    ///     Focus a specific panel (or chat when <paramref name="id" /> is null).
    ///     Focusing a panel closes every other non-hidden panel so only the
    ///     painted winner reports open; focusing chat keeps the active panel
    ///     visible and only releases keyboard focus.
    /// </summary>
    public static UiState FocusPanel(UiState state, string? id)
    {
        var panels = state.Ui.PanelStates;
        if (id is null)
        {
            // Demote any Focused panel back to Visible.
            var states = panels;
            if (state.Ui.FocusedPanelId is { } prev && states.ContainsKey(prev))
                states = states.SetItem(prev, TuiPanelState.Visible);
            return state with { Ui = state.Ui with { PanelStates = states, FocusedPanelId = null } };
        }

        if (!panels.ContainsKey(id))
            return state;

        var next = panels;
        foreach (var (panelId, panelState) in panels)
        {
            if (panelId != id && panelState != TuiPanelState.Hidden)
                next = next.SetItem(panelId, TuiPanelState.Hidden);
        }

        next = next.SetItem(id, TuiPanelState.Focused);
        return state with { Ui = state.Ui with { PanelStates = next, FocusedPanelId = id } };
    }

    /// <summary>
    ///     Cycle focus among the painted panel candidates (non-hidden states) in
    ///     registration order. With the single-active model there is at most one
    ///     candidate: cycling focuses it, then returns focus to chat.
    /// </summary>
    public static UiState CycleFocus(UiState state)
    {
        var visible = state.Ui.RegisteredPanelIds
            .Where(id => state.Ui.PanelStates.TryGetValue(id, out var s) && s != TuiPanelState.Hidden)
            .ToList();
        if (visible.Count == 0)
            return state.Ui.FocusedPanelId is null ? state : FocusPanel(state, null);

        int idx = visible.IndexOf(state.Ui.FocusedPanelId ?? string.Empty);
        int nextIdx = idx < 0 ? 0 : (idx + 1) % visible.Count;
        if (idx >= 0 && nextIdx == 0)
            return FocusPanel(state, null);

        return FocusPanel(state, visible[nextIdx]);
    }

    /// <summary>Grow or shrink a panel by <paramref name="delta" />, clamped to [2..200].</summary>
    public static UiState ResizePanel(UiState state, string id, int delta)
    {
        var ui = state.Ui;
        if (string.IsNullOrEmpty(id) || !ui.PanelStates.ContainsKey(id) || delta == 0)
            return state;
        int current = ui.PanelSizes.TryGetValue(id, out int s) ? s : 0;
        int next = Math.Clamp(current + delta, PanelRegistry.MinSize, PanelRegistry.MaxSize);
        return state with
        {
            Ui = ui.UpdatePanelField(
                u => u.PanelSizes, (u, map) => u with { PanelSizes = map }, id, next)
        };
    }

    /// <summary>
    ///     Store a panel-local cursor keyed by panel id (#360). Pure: no I/O,
    ///     no clamping against content (the provider clamps for display and on
    ///     write using the live item count). Unknown/empty ids still record so
    ///     null-store-degraded providers converge on the next seeded frame.
    /// </summary>
    public static UiState SetPanelCursor(UiState state, string id, int cursor)
    {
        if (string.IsNullOrEmpty(id))
            return state;
        int next = Math.Max(0, cursor);
        var ui = state.Ui;
        if (ui.PanelCursors.TryGetValue(id, out int current) && current == next)
            return state;
        return state with
        {
            Ui = ui.UpdatePanelField(
                u => u.PanelCursors, (u, map) => u with { PanelCursors = map }, id, next)
        };
    }

    /// <summary>
    ///     Store a panel-local directory keyed by panel id and reset its cursor
    ///     to 0 atomically (#360). The filesystem listing itself lives in
    ///     <see cref="TerminalUiState.FileTrees" />, so this handler is still
    ///     pure — but note what it does NOT do: it does not clear the old
    ///     listing. A listing for a different directory is already inert, because
    ///     <see cref="TerminalUiState.FileTreeFor" /> only answers for the
    ///     directory the view is pointed at. Clearing here instead would make
    ///     the panel flash "(loading)" on every navigation step, including
    ///     steps where a perfectly good listing is one keypress away in the
    ///     reducer's own history.
    /// </summary>
    public static UiState SetPanelDirectory(UiState state, string id, string directory)
    {
        if (string.IsNullOrEmpty(id))
            return state;
        string dir = directory ?? string.Empty;
        var ui = state.Ui;
        bool sameDir = ui.PanelDirs.TryGetValue(id, out string? current) ? current == dir : dir == string.Empty;
        bool cursorZero = !ui.PanelCursors.TryGetValue(id, out int cur) || cur == 0;
        if (sameDir && cursorZero)
            return state;
        var dirs = ui.UpdatePanelField(
            u => u.PanelDirs, (u, map) => u with { PanelDirs = map }, id, dir);
        return state with
        {
            Ui = dirs.UpdatePanelField(
                u => u.PanelCursors, (u, map) => u with { PanelCursors = map }, id, 0)
        };
    }

    // ── file-tree transitions (#667) ───────────────────────────────────────
    //
    // Pure on purpose. The walk happens in `FileTreeLoader` behind the Domain
    // `IDirectoryLister` port; what lands here is a RESULT, addressed to the
    // directory it was produced for. The staleness guard below is the reducer's
    // contribution to the design: a load that finishes after the user has
    // already navigated must not repaint the tree, and "has the user navigated"
    // is exactly the kind of question only the state can answer.

    /// <summary>
    ///     A pending snapshot for <paramref name="directory"/>. A refresh or an
    ///     expansion reload keeps the already-loaded entries on screen with
    ///     <see cref="AsyncStatus.Refreshing"/> so the tree does not blink empty.
    /// </summary>
    private static FileTreeSnapshot PendingFileTree(TerminalUiState ui, string id, string directory) =>
        ui.FileTrees.TryGetValue(id, out FileTreeSnapshot? current)
        && current.Covers(directory)
        && current.Entries.Length > 0
            ? current with { Status = AsyncStatus.Refreshing, Error = null }
            : FileTreeSnapshot.Pending(directory);

    /// <summary>
    ///     Store a file-tree snapshot (#667), dropping any result whose directory
    ///     the panel is no longer pointed at.
    /// </summary>
    /// <param name="state">Current snapshot.</param>
    /// <param name="id">The panel id owning the listing.</param>
    /// <param name="snapshot">The snapshot to store.</param>
    /// <remarks>
    ///     The guard is not a micro-optimisation, it is the last line of defence
    ///     against a torn frame. The loader also checks, on its side, that it is
    ///     still the owner of the in-flight walk — but the loader is a
    ///     Presentation service outside the state machine and could be replaced,
    ///     re-implemented or bypassed. This check lives where the truth does.
    /// </remarks>
    public static UiState SetFileTree(UiState state, string id, FileTreeSnapshot snapshot)
    {
        if (string.IsNullOrEmpty(id) || snapshot is null)
            return state;

        // A message carrying the empty "means CWD" marker has not been resolved
        // by its sender, and resolving it here would make the reducer's answer
        // depend on the process CWD — a fact the message itself does not carry.
        if (string.IsNullOrEmpty(snapshot.Directory))
            return state;

        var ui = state.Ui;
        if (!string.Equals(ui.ResolvePanelDirectory(id), snapshot.Directory, StringComparison.Ordinal))
            return state;

        if (ui.FileTrees.TryGetValue(id, out FileTreeSnapshot? current) && current == snapshot)
            return state;

        return state with
        {
            Ui = ui.UpdatePanelField(
                u => u.FileTrees, (u, map) => u with { FileTrees = map }, id, snapshot)
        };
    }

    /// <summary>
    ///     Drop the file-tree listing for <paramref name="id" /> so the next
    ///     demand re-loads it (#667) - the <c>r</c> key.
    /// </summary>
    /// <param name="state">Current snapshot.</param>
    /// <param name="id">The panel id owning the listing.</param>
    public static UiState InvalidateFileTree(UiState state, string id)
    {
        if (string.IsNullOrEmpty(id))
            return state;
        var ui = state.Ui;
        if (!ui.FileTrees.ContainsKey(id))
            return state;

        // SetItem with FileTreeSnapshot.None rather than Remove: the panel's
        // demand check asks "is there a snapshot for my directory", and a MISSING
        // key and a present-but-empty snapshot are the same answer there. Keeping
        // the key means the invalidation is observable as a state change
        // (a revision bump, a repaint) instead of a no-op the store would drop.
        return state with
        {
            Ui = ui.UpdatePanelField(
                u => u.FileTrees, (u, map) => u with { FileTrees = map }, id, FileTreeSnapshot.None)
        };
    }

    /// <summary>
    ///     Toggle one directory node's in-place expansion (#1487). Independent of
    ///     <see cref="FileTrees" /> on purpose: <c>r</c> invalidates the listing
    ///     and loader re-fetches it, but which nodes the user opened is selection
    ///     state and must survive that reload unchanged.
    /// </summary>
    /// <param name="state">Current snapshot.</param>
    /// <param name="id">The panel id owning the tree.</param>
    /// <param name="path">The full path of the directory node.</param>
    public static UiState ToggleFileTreeExpansion(UiState state, string id, string path)
    {
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(path))
            return state;

        var ui = state.Ui;
        ImmutableHashSet<string> current = ui.PanelExpandedDirs.TryGetValue(id, out ImmutableHashSet<string>? set)
            ? set
            : ImmutableHashSet<string>.Empty;
        ImmutableHashSet<string> next = current.Contains(path) ? current.Remove(path) : current.Add(path);

        if (next.SetEquals(current))
            return state;

        return state with
        {
            Ui = ui.UpdatePanelField(
                u => u.PanelExpandedDirs, (u, map) => u with { PanelExpandedDirs = map }, id, next)
        };
    }

    // ── key input (generic actions only; chat actions are the extension's) ──

    /// <summary>
    ///     Generic key handling. While <paramref name="busy" /> is true only the
    ///     "safe while an operation is in flight" subset is accepted (scroll, focus,
    ///     panels); everything else is dropped so a running run is never disturbed.
    ///     Submit / abort / quit / clear are NOT handled here — they are chat
    ///     concerns and are claimed by <see cref="IReducerPlugin<UiState, AppMsg, TuiEffect>.Reduce" />.
    /// </summary>
    private static ReduceResult<UiState, TuiEffect> UpdateKey(UiState state, AppMsg.KeyInput k, bool busy)
    {
        // One table for both passes (#2622). Chat-owned actions were already
        // claimed in phase 1, so they are no-ops here; unknown actions fall
        // through to the same no-op the old default arm produced.
        KeyActionRegistry.Entry? entry = KeyActionRegistry.Find(k.Action);
        if (entry is null || entry.Owner != KeyActionRegistry.Domain.Generic)
            return TuiEffects.NoOp(state);
        if (busy && !entry.AllowedWhileBusy)
            return TuiEffects.NoOp(state);
        return entry.Fold(state, k, busy) ?? TuiEffects.NoOp(state);
    }
}
