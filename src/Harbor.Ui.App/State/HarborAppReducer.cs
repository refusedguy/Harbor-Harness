using System.Collections.Immutable;
using Harbor.Ui.App.ModelPicker;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.Welcome;
using Harbor.Ui.App.Palette;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.Shell;
using Harbor.Ui.App.Streaming;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.State;
namespace Harbor.Ui.App.State;

/// <summary>
///     Generic, domain-free reducer: <c>(HarborUiState, HarborAppMsg) → ReduceResult</c>.
///     Panels, scroll, input editing, focus and quit all live here. The Harbor
///     chat half (<see cref="HarborChatReducer" />) plugs in through
///     <see cref="IReducerPlugin<HarborUiState, HarborAppMsg, HarborEffect>" />, so a non-chat host can use this class
///     alone.
/// </summary>
/// <remarks>
///     <para>
///         Must never call into <c>IAgent</c> or perform I/O — side-effects are the
///         responsibility of <see cref="IEffectRunner<HarborEffect>" />.
///     </para>
///     <para>
///         <b>Ordering.</b> <see cref="Update" /> runs the extension first, the
///         generic arms second, and the extension's <c>After</c> hook last. Reasons:
///         (1) the extension owns the <see cref="IReducerPlugin<HarborUiState, HarborAppMsg, HarborEffect>.IsBusy" /> input
///         gate, so it must see a key press before the generic pass decides to
///         accept it; (2) the extension returns <see langword="null" /> for anything
///         it does not own, so the generic arms stay deterministic and unshadowable
///         for a plain framework host; (3) running the domain first lets a domain arm
///         normalize state (e.g. pin scroll on run start) before the generic pass
///         observes it, and running <c>After</c> last lets it fold state that only
///         exists after the generic pass.
///     </para>
/// </remarks>
public static class HarborAppReducer
{
    /// <summary>Create the Harbor store wired to the composed reducer.</summary>
    public static HarborUiStore CreateStore(HarborUiState? initial = null) =>
        HarborUiStore.Create(initial);

    /// <summary>
    ///     The single update function for the interactive UI. Maps any
    ///     <see cref="HarborAppMsg" /> to the next immutable <see cref="HarborUiState" /> plus an
    ///     optional <see cref="HarborEffect" /> for the host to run.
    /// </summary>
    /// <param name="state">Current snapshot.</param>
    /// <param name="msg">The message to fold.</param>
    /// <param name="extension">Optional domain extension (see <see cref="IReducerPlugin<HarborUiState, HarborAppMsg, HarborEffect>" />).</param>
    public static ReduceResult<HarborUiState, HarborEffect> Update(HarborUiState state, HarborAppMsg msg, IReducerPlugin<HarborUiState, HarborAppMsg, HarborEffect>? extension = null)
    {
        // Phase 1 — the domain claims the message.
        if (extension is not null && extension.Reduce(state, msg) is { } claimed)
            return claimed;

        // Phase 2 — the framework's own arms.
        ReduceResult<HarborUiState, HarborEffect> result = ReduceGeneric(state, msg, extension?.IsBusy(state) ?? false);

        // Phase 3 — the domain folds its own state on top of the generic pass.
        if (extension is null || ReferenceEquals(result.State, state))
            return result;
        return new ReduceResult<HarborUiState, HarborEffect>(extension.After(result.State, msg), result.Effect);
    }

    /// <summary>
    ///     The framework-owned half: every generic <see cref="HarborAppMsg" /> arm.
    /// </summary>
    private static ReduceResult<HarborUiState, HarborEffect> ReduceGeneric(HarborUiState state, HarborAppMsg msg, bool busy) => msg switch
    {
        HarborAppMsg.InputText it => HarborEffects.NoOp(state.SetInput(state.Workspace.Input.SetText(it.Text))),
        HarborAppMsg.Quit => new ReduceResult<HarborUiState, HarborEffect>(state with { Ui = state.Ui with { ShouldQuit = true } }, new HarborEffect.None()),
        HarborAppMsg.Reset => new ReduceResult<HarborUiState, HarborEffect>(new HarborUiState(), new HarborEffect.None()),
        HarborAppMsg.KeyInput k => UpdateKey(state, k, busy),
        HarborAppMsg.Viewport v => HarborEffects.NoOp(state with { Ui = state.Ui.SetViewportLines(v.ViewportName, v.HistoryHeight) }),
        HarborAppMsg.HistoryMeasured t => HarborEffects.NoOp(state with { Ui = state.Ui.SetTotalLines(t.ViewportName, t.TotalLines) }),
        HarborAppMsg.TogglePanel tp => HarborEffects.NoOp(TogglePanel(state, tp.Id)),
        HarborAppMsg.FocusPanel fp => HarborEffects.NoOp(FocusPanel(state, fp.Id)),
        HarborAppMsg.CyclePanelFocus => HarborEffects.NoOp(CycleFocus(state)),
        HarborAppMsg.ResizePanel rp => HarborEffects.NoOp(ResizePanel(state, rp.Id, rp.Delta)),
        HarborAppMsg.ScrollResetToTail st => HarborEffects.NoOp(state with { Ui = state.Ui.ResetScrollToTail(st.ViewportName) }),
        HarborAppMsg.ScrollClamp sc => HarborEffects.NoOp(state with { Ui = state.Ui.ClampScroll(sc.ViewportName, sc.MaxScroll) }),
        HarborAppMsg.SeedPanels sp => HarborEffects.NoOp(SeedPanels(state, sp)),
        HarborAppMsg.SetPanelCursor pc => HarborEffects.NoOp(SetPanelCursor(state, pc.Id, pc.Cursor)),
        HarborAppMsg.SetPanelDirectory pd => HarborEffects.NoOp(SetPanelDirectory(state, pd.Id, pd.Directory)),
        HarborAppMsg.SetPrComments pc => HarborEffects.NoOp(state with
        {
            Workspace = state.Workspace.UpdatePanelField(
                u => u.PrComments, (u, map) => u with { PrComments = map }, pc.Id, pc.Cards)
        }),
        HarborAppMsg.SetFileTreePending ft => HarborEffects.NoOp(SetFileTree(
            state, ft.Id, PendingFileTree(state.Workspace, ft.Id, ft.Directory))),
        HarborAppMsg.SetFileTreeLoaded fl => HarborEffects.NoOp(SetFileTree(state, fl.Id, FileTreeSnapshot.Completed(
            fl.Directory,
            fl.Entries,
            fl.Truncated,
            fl.TotalCount))),
        HarborAppMsg.SetFileTreeFailed ff => HarborEffects.NoOp(SetFileTree(state, ff.Id, FileTreeSnapshot.Failed(ff.Directory, ff.Error))),
        HarborAppMsg.InvalidateFileTree inv => HarborEffects.NoOp(InvalidateFileTree(state, inv.Id)),
        HarborAppMsg.ToggleFileTreeExpansion ex => HarborEffects.NoOp(ToggleFileTreeExpansion(state, ex.Id, ex.Path)),
        HarborAppMsg.ModelPicker message => HarborEffects.NoOp(state with
        {
            ModelPicker = ModelPickerReducer.Reduce(state.ModelPicker, message.Message),
        }),
        HarborAppMsg.Shell message => HarborEffects.NoOp(state with
        {
            Shell = ShellReducer.Reduce(state.Shell, message.Message),
        }),
        HarborAppMsg.Approval message => HarborEffects.NoOp(state with
        {
            Approval = ApprovalReducer.Reduce(state.Approval, message.Message),
        }),
        HarborAppMsg.Dialog message => HarborEffects.NoOp(state with
        {
            Dialog = DialogReducer.Reduce(state.Dialog, message.Message),
        }),
        HarborAppMsg.Interaction message => ReduceInteraction(state, message.Message),
        HarborAppMsg.Welcome message => HarborEffects.NoOp(state with
        {
            Welcome = WelcomeReducer.Reduce(state.Welcome, message.Message),
        }),
        HarborAppMsg.CommandPalette message => HarborEffects.NoOp(state with
        {
            CommandPalette = CommandPaletteReducer.Reduce(state.CommandPalette, message.Message),
        }),
        HarborAppMsg.Streaming message => HarborEffects.NoOp(state with
        {
            Streaming = StreamingReducer.Reduce(state.Streaming, message.Message),
        }),
        HarborAppMsg.Overlay message => HarborEffects.NoOp(state with
        {
            OverlaySlices = state.OverlaySlices with { Overlays = OverlayReducer.Reduce(state.Overlays, message.Message) },
        }),
        HarborAppMsg.Toast message => HarborEffects.NoOp(state with
        {
            OverlaySlices = state.OverlaySlices with { Toasts = ToastReducer.Reduce(state.Toasts, message.Message) },
        }),
        HarborAppMsg.ContextBreakdown message => HarborEffects.NoOp(state with
        {
            OverlaySlices = state.OverlaySlices with { ContextBreakdown = ContextBreakdownReducer.Reduce(state.ContextBreakdown, message.Message) },
        }),
        HarborAppMsg.ImageViewer message => HarborEffects.NoOp(state with
        {
            OverlaySlices = state.OverlaySlices with { ImageViewer = ImageViewerReducer.Reduce(state.ImageViewer, message.Message) },
        }),
        HarborAppMsg.FilePicker message => HarborEffects.NoOp(state with
        {
            OverlaySlices = state.OverlaySlices with { FilePicker = FilePickerReducer.Reduce(state.FilePicker, message.Message) },
        }),
        HarborAppMsg.SetupChecklist message => HarborEffects.NoOp(state with
        {
            OverlaySlices = state.OverlaySlices with { SetupChecklist = SetupChecklistReducer.Reduce(state.SetupChecklist, message.Message) },
        }),
        HarborAppMsg.WhichKey message => HarborEffects.NoOp(state with
        {
            OverlaySlices = state.OverlaySlices with { WhichKey = WhichKeyReducer.Reduce(state.WhichKey, message.Message) },
        }),
        HarborAppMsg.Panels message => HarborEffects.NoOp(state with
        {
            Panels = PanelsReducer.Reduce(state.Panels, message.Message),
        }),
        _ => HarborEffects.NoOp(state)
    };

    // ── panel transitions (pure; no IPanelRegistry dependency) ────────────

    private static ReduceResult<HarborUiState, HarborEffect> ReduceInteraction(HarborUiState state, InteractionMsg message)
    {
        InteractionUiState next = InteractionReducer.Reduce(state.Interaction, message, out HarborEffect effect);
        if (ReferenceEquals(next, state.Interaction))
        {
            return new ReduceResult<HarborUiState, HarborEffect>(state, effect);
        }

        return new ReduceResult<HarborUiState, HarborEffect>(state with { Interaction = next }, effect);
    }

    /// <summary>
    ///     Seed the enabled panel snapshot, keeping focus only when the focused
    ///     panel is still seeded and still <see cref="TuiPanelState.Focused" />.
    /// </summary>
    public static HarborUiState SeedPanels(HarborUiState state, HarborAppMsg.SeedPanels msg)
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
                PanelOrder = msg.Ids,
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
    public static HarborUiState TogglePanel(HarborUiState state, string id)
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
            return state with
            {
                Ui = state.Ui with { PanelStates = closed, FocusedPanelId = focused }
            };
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
    public static HarborUiState FocusPanel(HarborUiState state, string? id)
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
    public static HarborUiState CycleFocus(HarborUiState state)
    {
        var visible = state.Ui.PanelOrder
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
    public static HarborUiState ResizePanel(HarborUiState state, string id, int delta)
    {
        var ui = state.Ui;
        if (string.IsNullOrEmpty(id) || !state.Ui.PanelStates.ContainsKey(id) || delta == 0)
            return state;
        int current = ui.PanelSizes.TryGetValue(id, out int s) ? s : 0;
        int next = Math.Clamp(current + delta, PanelRegistry.MinSize, PanelRegistry.MaxSize);
        return state with
        {
            Ui = ui with { PanelSizes = ui.PanelSizes.SetItem(id, next) }
        };
    }

    /// <summary>
    ///     Store a panel-local cursor keyed by panel id (#360). Pure: no I/O,
    ///     no clamping against content (the provider clamps for display and on
    ///     write using the live item count). Unknown/empty ids still record so
    ///     null-store-degraded providers converge on the next seeded frame.
    /// </summary>
    public static HarborUiState SetPanelCursor(HarborUiState state, string id, int cursor)
    {
        if (string.IsNullOrEmpty(id))
            return state;
        int next = Math.Max(0, cursor);
        var workspace = state.Workspace;
        if (workspace.PanelCursors.TryGetValue(id, out int current) && current == next)
            return state;
        return state with
        {
            Workspace = workspace.UpdatePanelField(
                u => u.PanelCursors, (u, map) => u with { PanelCursors = map }, id, next)
        };
    }

    /// <summary>
    ///     Store a panel-local directory keyed by panel id and reset its cursor
    ///     to 0 atomically (#360). The filesystem listing itself lives in
    ///     <see cref="HarborWorkspaceState.FileTrees" />, so this handler is still
    ///     pure — but note what it does NOT do: it does not clear the old
    ///     listing. A listing for a different directory is already inert, because
    ///     <see cref="HarborWorkspaceState.FileTreeFor" /> only answers for the
    ///     directory the view is pointed at. Clearing here instead would make
    ///     the panel flash "(loading)" on every navigation step, including
    ///     steps where a perfectly good listing is one keypress away in the
    ///     reducer's own history.
    /// </summary>
    public static HarborUiState SetPanelDirectory(HarborUiState state, string id, string directory)
    {
        if (string.IsNullOrEmpty(id))
            return state;
        string dir = directory ?? string.Empty;
        var workspace = state.Workspace;
        bool sameDir = workspace.PanelDirs.TryGetValue(id, out string? current) ? current == dir : dir == string.Empty;
        bool cursorZero = !workspace.PanelCursors.TryGetValue(id, out int cur) || cur == 0;
        if (sameDir && cursorZero)
            return state;
        var dirs = workspace.UpdatePanelField(
            u => u.PanelDirs, (u, map) => u with { PanelDirs = map }, id, dir);
        return state with
        {
            Workspace = dirs.UpdatePanelField(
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
    private static FileTreeSnapshot PendingFileTree(HarborWorkspaceState workspace, string id, string directory) =>
        workspace.FileTrees.TryGetValue(id, out FileTreeSnapshot? current)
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
    public static HarborUiState SetFileTree(HarborUiState state, string id, FileTreeSnapshot snapshot)
    {
        if (string.IsNullOrEmpty(id) || snapshot is null)
            return state;

        // A message carrying the empty "means CWD" marker has not been resolved
        // by its sender, and resolving it here would make the reducer's answer
        // depend on the process CWD — a fact the message itself does not carry.
        if (string.IsNullOrEmpty(snapshot.Directory))
            return state;

        var workspace = state.Workspace;
        if (!string.Equals(workspace.ResolvePanelDirectory(id), snapshot.Directory, StringComparison.Ordinal))
            return state;

        if (workspace.FileTrees.TryGetValue(id, out FileTreeSnapshot? current) && current == snapshot)
            return state;

        return state with
        {
            Workspace = workspace.UpdatePanelField(
                u => u.FileTrees, (u, map) => u with { FileTrees = map }, id, snapshot)
        };
    }

    /// <summary>
    ///     Drop the file-tree listing for <paramref name="id" /> so the next
    ///     demand re-loads it (#667) - the <c>r</c> key.
    /// </summary>
    /// <param name="state">Current snapshot.</param>
    /// <param name="id">The panel id owning the listing.</param>
    public static HarborUiState InvalidateFileTree(HarborUiState state, string id)
    {
        if (string.IsNullOrEmpty(id))
            return state;
        var workspace = state.Workspace;
        if (!workspace.FileTrees.ContainsKey(id))
            return state;

        // SetItem with FileTreeSnapshot.None rather than Remove: the panel's
        // demand check asks "is there a snapshot for my directory", and a MISSING
        // key and a present-but-empty snapshot are the same answer there. Keeping
        // the key means the invalidation is observable as a state change
        // (a revision bump, a repaint) instead of a no-op the store would drop.
        return state with
        {
            Workspace = workspace.UpdatePanelField(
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
    public static HarborUiState ToggleFileTreeExpansion(HarborUiState state, string id, string path)
    {
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(path))
            return state;

        var workspace = state.Workspace;
        ImmutableHashSet<string> current = workspace.PanelExpandedDirs.TryGetValue(id, out ImmutableHashSet<string>? set)
            ? set
            : ImmutableHashSet<string>.Empty;
        ImmutableHashSet<string> next = current.Contains(path) ? current.Remove(path) : current.Add(path);

        if (next.SetEquals(current))
            return state;

        return state with
        {
            Workspace = workspace.UpdatePanelField(
                u => u.PanelExpandedDirs, (u, map) => u with { PanelExpandedDirs = map }, id, next)
        };
    }

    // ── key input (generic actions only; chat actions are the extension's) ──

    /// <summary>
    ///     Generic key handling. While <paramref name="busy" /> is true only the
    ///     "safe while an operation is in flight" subset is accepted (scroll, focus,
    ///     panels); everything else is dropped so a running run is never disturbed.
    ///     Submit / abort / quit / clear are NOT handled here — they are chat
    ///     concerns and are claimed by <see cref="IReducerPlugin<HarborUiState, HarborAppMsg, HarborEffect>.Reduce" />.
    /// </summary>
    private static ReduceResult<HarborUiState, HarborEffect> UpdateKey(HarborUiState state, HarborAppMsg.KeyInput k, bool busy)
    {
        // One table for both passes (#2622). Chat-owned actions were already
        // claimed in phase 1, so they are no-ops here; unknown actions fall
        // through to the same no-op the old default arm produced.
        KeyActionRegistry.Entry? entry = KeyActionRegistry.Find(k.Action);
        if (entry is null || entry.Owner != KeyActionRegistry.Domain.Generic)
            return HarborEffects.NoOp(state);
        if (busy && !entry.AllowedWhileBusy)
            return HarborEffects.NoOp(state);
        return entry.Fold(state, k, busy) ?? HarborEffects.NoOp(state);
    }
}
