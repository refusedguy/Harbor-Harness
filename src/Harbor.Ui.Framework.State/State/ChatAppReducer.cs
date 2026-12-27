using System.Collections.Immutable;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
namespace Harbor.Ui.Framework.State;

/// <summary>
///     Harbor chat extension: <c>AgentEvent → UiState</c> plus the
///     <see cref="ChatAppMsg" /> arms. Exposed to <see cref="AppReducer" /> (the
///     generic half) through <see cref="ChatAppReducerPlugin" />, so the generic
///     reducer is never forked to host the chat domain (#33/T4, #364).
/// </summary>
/// <remarks>
///     <para>
///         This is the only place that knows about agents, transcripts, streaming
///         and costs. It folds into <see cref="UiState.Chat" />; the few generic
///         writes it performs (pinning scroll on run start, resetting the input
///         box on submit) go through <see cref="UiState.Ui" /> explicitly.
///     </para>
///     <para>
///         <b>#653 — costs are folded, never computed.</b> The totals come from
///         the core, in <see cref="SessionStatsEvent" />; nothing in this reducer
///         turns tokens into money. The hand-rolled "$3/M in, $15/M out" formula
///         it used to carry charged a free model for 61.6k tokens — see
///         <c>tests/Harbor.Architecture.Tests/CostPricedInCoreRules.cs</c>.
///     </para>
///     <para>
///         Must never call into <c>IAgent</c> or perform I/O — side-effects are the
///         responsibility of <see cref="IEffectRunner<TuiEffect>" /> (see
///         <see cref="ClassifySubmit" />).
///     </para>
/// </remarks>
public static class ChatAppReducer
{
    // ── extension surface (IReducerPlugin<UiState, AppMsg, TuiEffect> hook lives in ChatAppReducerPlugin) ──

    /// <summary>
    ///     Whether a prompt run is in flight. Queried by <see cref="AppReducer" />
    ///     so the generic input gate never has to know what "running" means.
    /// </summary>
    public static bool IsBusy(UiState state) => state.Chat.IsAgentRunning;

    // ── markup message dispatch (#2621) ──────────────────────────────────────
    //
    // The screenshot-markup arms were the largest single block in the god
    // switch (18 consecutive cases). They are one self-contained group (#400):
    // every one folds through WithMarkup over Chat.Markup, and none touch
    // TabStrip, the transcript or agent state. Moving them into a table keyed
    // by the concrete message type keeps ReduceMessage about the remaining
    // domains without changing a single public signature: the forwarders
    // further down still resolve for every existing call site and test.
    private static readonly IReadOnlyDictionary<Type, Func<UiState, AppMsg, ReduceResult<UiState, TuiEffect>?>> MarkupDispatch =
        new Dictionary<Type, Func<UiState, AppMsg, ReduceResult<UiState, TuiEffect>?>>
        {
            [typeof(ChatAppMsg.OpenMarkup)] = Handler<ChatAppMsg.OpenMarkup>(static (s, m) => TuiEffects.NoOp(s with
            {
                Chat = s.Chat with
                {
                    Markup = MarkupOverlayState.Open(
                        m.SourcePath, m.SourceName, m.SourceWidth, m.SourceHeight, m.ScrollOffset)
                }
            })),
            [typeof(ChatAppMsg.CloseMarkup)] = static (s, _) => TuiEffects.NoOp(s with
            {
                Chat = s.Chat with { Markup = MarkupOverlayState.Closed },
                // Restore contract: closing the overlay returns the feed to
                // the scroll the open snapshotted (clamped to the live range).
                Ui = s.Ui.SetScroll(s.Chat.Markup.SavedScrollOffset)
            }),
            [typeof(ChatAppMsg.MarkupSelectTool)] = Handler<ChatAppMsg.MarkupSelectTool>(static (s, m) =>
                WithMarkup(s, x => x with { ActiveTool = m.Tool, Error = string.Empty })),
            [typeof(ChatAppMsg.MarkupMoveCursor)] = Handler<ChatAppMsg.MarkupMoveCursor>(static (s, m) =>
                WithMarkup(s, x => x with { Cursor = x.Cursor.Shift(m.Dx, m.Dy) })),
            [typeof(ChatAppMsg.MarkupPlace)] = static (s, _) => WithMarkup(s, PlaceAtCursor),
            [typeof(ChatAppMsg.MarkupSetPendingText)] = Handler<ChatAppMsg.MarkupSetPendingText>(static (s, m) =>
                WithMarkup(s, x => x with
                {
                    PendingText = m.Text.Length <= MarkupOverlayState.MaxPendingTextLength
                        ? m.Text
                        : m.Text[..MarkupOverlayState.MaxPendingTextLength]
                })),
            [typeof(ChatAppMsg.MarkupNudge)] = Handler<ChatAppMsg.MarkupNudge>(static (s, m) =>
                WithMarkup(s, x => x with { Model = x.Model.MoveSelected(m.Dx, m.Dy), Error = string.Empty })),
            [typeof(ChatAppMsg.MarkupResize)] = Handler<ChatAppMsg.MarkupResize>(static (s, m) =>
                WithMarkup(s, x => x with { Model = x.Model.ResizeSelected(m.Dx, m.Dy), Error = string.Empty })),
            [typeof(ChatAppMsg.MarkupSelectNext)] = static (s, _) =>
                WithMarkup(s, x => x with { Model = x.Model.SelectNext() }),
            [typeof(ChatAppMsg.MarkupSelectAt)] = Handler<ChatAppMsg.MarkupSelectAt>(static (s, m) =>
                WithMarkup(s, x => SelectAtPoint(x, NormalizedPoint.Create(m.X, m.Y)))),
            [typeof(ChatAppMsg.MarkupPressAt)] = Handler<ChatAppMsg.MarkupPressAt>(static (s, m) =>
                WithMarkup(s, x => PressAtPoint(x, NormalizedPoint.Create(m.X, m.Y)))),
            [typeof(ChatAppMsg.MarkupDragTo)] = Handler<ChatAppMsg.MarkupDragTo>(static (s, m) =>
                WithMarkup(s, x => DragToPoint(x, NormalizedPoint.Create(m.X, m.Y)))),
            [typeof(ChatAppMsg.MarkupReleaseAt)] = Handler<ChatAppMsg.MarkupReleaseAt>(static (s, m) =>
                WithMarkup(s, x => ReleaseAtPoint(x, NormalizedPoint.Create(m.X, m.Y)))),
            [typeof(ChatAppMsg.MarkupDeleteSelected)] = static (s, _) =>
                WithMarkup(s, x => x with { Model = x.Model.Delete(), Error = string.Empty }),
            [typeof(ChatAppMsg.MarkupUndo)] = static (s, _) =>
                WithMarkup(s, x => x with { Model = x.Model.UndoFrame() }),
            [typeof(ChatAppMsg.MarkupRedo)] = static (s, _) =>
                WithMarkup(s, x => x with { Model = x.Model.RedoFrame() }),
            [typeof(ChatAppMsg.MarkupSaved)] = Handler<ChatAppMsg.MarkupSaved>(static (s, m) =>
                WithMarkup(s, x => x with { SavedPath = m.Path ?? string.Empty, Error = string.Empty })),
            [typeof(ChatAppMsg.MarkupFailed)] = Handler<ChatAppMsg.MarkupFailed>(static (s, m) =>
                WithMarkup(s, x => x with
                {
                    Error = string.IsNullOrWhiteSpace(m.Error) ? "Save failed." : m.Error
                })),
        };

    /// <summary>Adapt a typed markup fold to the table's erased handler shape.</summary>
    private static Func<UiState, AppMsg, ReduceResult<UiState, TuiEffect>?> Handler<TMsg>(Func<UiState, TMsg, ReduceResult<UiState, TuiEffect>?> fold)
        where TMsg : AppMsg => (s, m) => fold(s, (TMsg)m);

    /// <summary>
    ///     Claim the chat-owned arms. Returns <see langword="null" /> for every
    ///     message this reducer does not own so the generic pass runs.
    /// </summary>
    public static ReduceResult<UiState, TuiEffect>? ReduceMessage(UiState state, AppMsg msg) =>
        TryMarkup(state, msg) ?? ReduceCore(state, msg);

    /// <summary>
    ///     Markup messages are claimed by the dispatch table above, not by the
    ///     switch below (#2621). The `is ChatAppMsg` guard keeps the generic
    ///     message path free of a dictionary lookup.
    /// </summary>
    private static ReduceResult<UiState, TuiEffect>? TryMarkup(UiState state, AppMsg msg) =>
        msg is ChatAppMsg && MarkupDispatch.TryGetValue(msg.GetType(), out var markup)
            ? markup(state, msg)
            : null;

    /// <summary>
    ///     The remaining chat-owned arms, after the markup group has been
    ///     claimed by <see cref="MarkupDispatch" /> (#2621).
    /// </summary>
    private static ReduceResult<UiState, TuiEffect>? ReduceCore(UiState state, AppMsg msg) => msg switch
    {
        ChatAppMsg.Agent a => new ReduceResult<UiState, TuiEffect>(Reduce(state, a.Event), new TuiEffect.None()),
        ChatAppMsg.AgentStarted => new ReduceResult<UiState, TuiEffect>(state with
        {
            Chat = state.Chat with
            {
                Status = "running",
                IsAgentRunning = true,
                SessionStatus = SessionStatus.Working
            }
        }, new TuiEffect.None()),
        ChatAppMsg.AgentEnded ae => OnAgentEnded(state, ae),
        ChatAppMsg.StatusChanged sc => TuiEffects.NoOp(state with
        {
            Chat = state.Chat with
            {
                Status = sc.Status,
                SessionStatus = HostClosedRun(state.Chat, sc.Status)
            }
        }),
        ChatAppMsg.ConfigureRuntime cr => TuiEffects.NoOp(state with
        {
            Chat = state.Chat with { Model = cr.Model, Provider = cr.Provider, AgentName = cr.AgentName }
        }),
        ChatAppMsg.AppendLine al => TuiEffects.NoOp(state.AddLine(al.Role, al.Text, al.ToolCallId)),
        ChatAppMsg.PrependLines pl => TuiEffects.NoOp(state with
        {
            Chat = state.Chat with { Lines = pl.Lines.AddRange(state.Chat.Lines) }
        }),
        ChatAppMsg.HydrateSession h => TuiEffects.NoOp(HydrateSession(state, h)),
        ChatAppMsg.SyncSessions ss => TuiEffects.NoOp(state with
        {
            Chat = state.Chat with { Sessions = ss.Sessions, ActiveSessionId = ss.ActiveSessionId }
        }),
        // Replaces the snapshot outright — see ChatAppMsg.SyncDiagnostics.
        ChatAppMsg.SyncDiagnostics sd => TuiEffects.NoOp(state with
        {
            Chat = state.Chat with { Diagnostics = sd.Diagnostics }
        }),
        ChatAppMsg.OpenTab ot => OpenTab(state, ot.Tab),
        ChatAppMsg.ActivateTab at => ActivateTab(state, at.SessionId),
        ChatAppMsg.CloseTab ct => CloseTab(state, ct.SessionId),
        ChatAppMsg.CloseOtherTabs co => CloseOtherTabs(state, co.Keep),
        ChatAppMsg.CloseTabsToRight ctr => CloseTabsToRight(state, ctr.From),
        ChatAppMsg.CloseAllTabs => CloseAllTabs(state),
        ChatAppMsg.PinTab pt => TuiEffects.NoOp(PinTab(state, pt.SessionId, pt.Pinned)),
        ChatAppMsg.ReorderTab ro => TuiEffects.NoOp(ReorderTab(state, ro.SessionId, ro.ToIndex)),
        ChatAppMsg.CycleNextTab => CycleNextTab(state),
        ChatAppMsg.CyclePreviousTab => CyclePreviousTab(state),
        ChatAppMsg.ReopenTab => ReopenTab(state),
        ChatAppMsg.CycleNextUnreadTab => CycleUnreadTab(state, forward: true),
        ChatAppMsg.CyclePreviousUnreadTab => CycleUnreadTab(state, forward: false),
        ChatAppMsg.ActivateTabSlot s => ActivateTabSlot(state, s.Slot),
        ChatAppMsg.MarkTabUnread m => TuiEffects.NoOp(MarkTabUnread(state, m.SessionId, m.IsError)),
        ChatAppMsg.MarkTabRead m => TuiEffects.NoOp(MarkTabRead(state, m.SessionId)),
        ChatAppMsg.HydrateTabStrip ht => HydrateTabStrip(state, ht),

        // Inline question form (#2627): the reducer owns every answer byte.
        ChatAppMsg.QuestionFormChanged qf => TuiEffects.NoOp(state with
        {
            Chat = state.Chat with { QuestionForm = qf.State }
        }),
        ChatAppMsg.QuestionSubmit qs => TuiEffects.NoOp(state with
        {
            Chat = state.Chat with { QuestionForm = state.Chat.QuestionForm.Submit(qs.Answers) }
        }),

        // A clear-screen must not close the user's tabs — the strip is workspace
        // chrome, not transcript (#388), and UiState.ClearTranscript already
        // honours that for the key path.
        //
        // AppMsg.Reset needs the same rule, and it needs it HERE rather than in
        // After: the message documents itself as the clear-screen arm ("reset to
        // a fresh empty state, e.g. clear-screen") and the Avalonia host's Ctrl+L
        // dispatches exactly it, but the generic arm rebuilds a bare UiState and
        // the After hook only ever sees that already-reset state — never the one
        // that still held the tabs. Phase 1 is the last point where they are
        // reachable, so the chat half re-attaches them itself.
        //
        // ONLY the strip is carried over. Everything else must still reset, or
        // \"reset to a fresh empty state\" stops being true: the transcript, the
        // session chrome and the agent binding are all part of what a clear
        // is meant to drop.
        AppMsg.Reset => TuiEffects.NoOp(
            new UiState { Chat = ChatDomainState.Empty with { TabStrip = state.Chat.TabStrip } }),

        AppMsg.KeyInput k => OnKeyInput(state, k),
        _ => null
    };

    /// <summary>
    ///     Fold chat bookkeeping on top of a transition the generic reducer
    ///     already applied. Only <see cref="AppMsg.ScrollResetToTail" /> needs it:
    ///     the renderer emits that message on the rising edge of a run, so the
    ///     store must snapshot <see cref="ChatDomainState.WasRunning" /> to keep
    ///     the <c>IsAgentRunning &amp;&amp; !WasRunning</c> invariant intact.
    /// </summary>
    public static UiState After(UiState state, AppMsg msg) => msg switch
    {
        // Snapshot, don't force: fabricating WasRunning=true breaks the
        // rising-edge invariant (IsRunning && !WasRunning) that tells
        // renderers a run just started (e.g. to snap to tail).
        AppMsg.ScrollResetToTail => state with { Chat = state.Chat with { WasRunning = state.Chat.IsAgentRunning } },
        _ => state
    };

    /// <summary>
    ///     The composed entry point: generic arms plus the Harbor chat extension.
    ///     This is what <see cref="UiStore.Dispatch" /> calls; a non-chat host can
    ///     call <see cref="AppReducer.Update" /> without the extension instead.
    /// </summary>
    public static ReduceResult<UiState, TuiEffect> Update(UiState state, AppMsg msg) =>
        AppReducer.Update(state, msg, ChatAppReducerPlugin.Instance);

    /// <summary>Create the Harbor store wired to the composed reducer.</summary>
    public static UiStore<UiState, AppMsg, TuiEffect> CreateStore(UiState? initial = null) =>
        new UiStore<UiState, AppMsg, TuiEffect>(UiReducerAdapter.Instance, initial ?? new UiState());

    private sealed class UiReducerAdapter : IUiReducer<UiState, AppMsg, TuiEffect>
    {
        public static readonly UiReducerAdapter Instance = new();

        public ReduceResult<UiState, TuiEffect> Reduce(UiState state, AppMsg msg) =>
            ChatAppReducer.Update(state, msg);
    }

    // ── agent-event fold (lives in AgentReducer, #95) ──────────────────────────
    //
    // Thin forwarders: the transitions live in AgentReducer as pure folds over
    // Chat. These stay so every existing call site, test and doc reference keeps
    // resolving with identical behaviour.

    /// <summary>Agent-event transition — implemented in <see cref="AgentReducer" />.</summary>
    public static UiState Reduce(UiState state, AgentEvent @event) =>
        AgentReducer.Reduce(state, @event);

    private static ReduceResult<UiState, TuiEffect> OnAgentEnded(UiState state, ChatAppMsg.AgentEnded msg) =>
        AgentReducer.OnAgentEnded(state, msg);

    private static UiState FlushPending(UiState state) =>
        AgentReducer.FlushPending(state);

    private static SessionStatus HostClosedRun(ChatDomainState chat, string? reportedStatus) =>
        AgentReducer.HostClosedRun(chat, reportedStatus);

    // ── session hydration (lives in SessionReducer, #95) ───────────────────
    //
    // Thin forwarder: the transition lives in SessionReducer as a pure fold
    // over Chat. This stays so every existing call site, test and doc reference
    // keeps resolving with identical behaviour.

    /// <summary>Session hydration — implemented in <see cref="SessionReducer" />.</summary>
    private static UiState HydrateSession(UiState state, ChatAppMsg.HydrateSession h) =>
        SessionReducer.HydrateSession(state, h);

    // ── chat-owned key arms ────────────────────────────────────────────────

    /// <summary>
    ///     The chat half of key handling. Returns <see langword="null" /> for
    ///     every action the generic reducer owns (scroll, focus, input editing,
    ///     panel keys) so <see cref="AppReducer" /> handles it.
    /// </summary>
    private static ReduceResult<UiState, TuiEffect>? OnKeyInput(UiState state, AppMsg.KeyInput k)
    {
        // Both passes consult the same table (#2622). Generic-owned and
        // unmapped actions return null so AppReducer's phase 2 can fold them.
        KeyActionRegistry.Entry? entry = KeyActionRegistry.Find(k.Action);
        return entry is { Owner: KeyActionRegistry.Domain.Chat } chat
            ? chat.Fold(state, k, IsBusy(state))
            : null;
    }

    /// <summary>
    ///     Classify a submitted (already consumed) input line into the effect that
    ///     should run. Single source of truth shared by the reducer and the effect
    ///     host so exit words, slash commands, and prompts behave identically wherever
    ///     a line is submitted.
    /// </summary>
    internal static ReduceResult<UiState, TuiEffect> ClassifySubmit(UiState state, string submitted)
    {
        string trimmed = submitted.Trim();
        if (ChatCommands.ExitWords.Contains(trimmed))
            return new ReduceResult<UiState, TuiEffect>(state, new TuiEffect.QuitApp());

        if (trimmed.StartsWith('/'))
            return new ReduceResult<UiState, TuiEffect>(state, new TuiEffect.RunSlash(trimmed));

        return new ReduceResult<UiState, TuiEffect>(
            state.AddLine(ChatRole.User, submitted),
            new TuiEffect.PromptAgent(submitted));
    }

    /// <summary>
    ///     Start an abort: emit a plain system note and the host effect that cancels
    ///     the running agent. Partially streamed text is folded into the transcript
    ///     first (same as <see cref="AgentReducer.OnMessageEnd" />) so the abort does not eat
    ///     already-received content; only then are the buffers cleared. Colour is
    ///     the renderer's responsibility (driven by <see cref="ChatRole" />), so the
    ///     text here is markup-free.
    /// </summary>
    internal static ReduceResult<UiState, TuiEffect> TransitionAbort(UiState state)
    {
        var next = FlushPending(state);
        if (!string.IsNullOrEmpty(next.Chat.Active.ThinkBuffer))
            next = next.AddLine(ChatRole.Thinking, next.Chat.Active.ThinkBuffer.Trim());
        if (!string.IsNullOrEmpty(next.Chat.Active.TextBuffer))
            next = next.AddLine(ChatRole.Assistant, next.Chat.Active.TextBuffer.Trim());
        // Two steps on purpose: folding the abort note into the transcript and
        // then clearing the buffers must not drop the note added a line above
        // (a single `x.AddLine(..) with { Chat = x.Chat with { .. } }` would
        // overwrite the fresh transcript with the pre-abort one).
        next = next.AddLine(ChatRole.System, "Aborted.");
        return new ReduceResult<UiState, TuiEffect>(
            next with { Chat = next.Chat with { IsStreaming = false, Active = ActiveMessage.Empty } },
            new TuiEffect.AbortAgent());
    }

    // ── tab-strip transitions (#388/#390/#1173) ─────────────────────────────
    //
    // Thin forwarders: the transitions live in TabStripReducer (#95) as
    // pure folds over Chat.TabStrip. These stay so every existing call
    // site, test and doc reference keeps resolving with identical behaviour.

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<UiState, TuiEffect> OpenTab(UiState state, SessionTab tab) =>
        TabStripReducer.OpenTab(state, tab);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<UiState, TuiEffect> ActivateTab(UiState state, SessionId sessionId) =>
        TabStripReducer.ActivateTab(state, sessionId);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<UiState, TuiEffect> CloseTab(UiState state, SessionId sessionId) =>
        TabStripReducer.CloseTab(state, sessionId);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<UiState, TuiEffect> CloseOtherTabs(UiState state, SessionId keep) =>
        TabStripReducer.CloseOtherTabs(state, keep);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<UiState, TuiEffect> CloseTabsToRight(UiState state, SessionId from) =>
        TabStripReducer.CloseTabsToRight(state, from);

    /// <summary>Close every open tab and release panels only those tabs owned.</summary>
    public static ReduceResult<UiState, TuiEffect> CloseAllTabs(UiState state) =>
        TabStripReducer.CloseAllTabs(state);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static UiState PinTab(UiState state, SessionId sessionId, bool pinned) =>
        TabStripReducer.PinTab(state, sessionId, pinned);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static UiState ReorderTab(UiState state, SessionId sessionId, int toIndex) =>
        TabStripReducer.ReorderTab(state, sessionId, toIndex);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<UiState, TuiEffect> CycleNextTab(UiState state) =>
        TabStripReducer.CycleNextTab(state);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<UiState, TuiEffect> CyclePreviousTab(UiState state) =>
        TabStripReducer.CyclePreviousTab(state);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ImmutableArray<ClosedTab> PushClosed(ImmutableArray<ClosedTab> stack, SessionTab tab, int index) =>
        TabStripReducer.PushClosed(stack, tab, index);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ImmutableArray<ClosedTab> PruneClosed(ImmutableArray<ClosedTab> stack, SessionId sessionId) =>
        TabStripReducer.PruneClosed(stack, sessionId);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<UiState, TuiEffect> ReopenTab(UiState state) =>
        TabStripReducer.ReopenTab(state);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<UiState, TuiEffect> CycleUnreadTab(UiState state, bool forward) =>
        TabStripReducer.CycleUnreadTab(state, forward);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<UiState, TuiEffect> ActivateTabSlot(UiState state, int slot) =>
        TabStripReducer.ActivateTabSlot(state, slot);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<UiState, TuiEffect> ActivateSlotFromKey(UiState state, UiKey key) =>
        TabStripReducer.ActivateSlotFromKey(state, key);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static UiState MarkTabUnread(UiState state, SessionId sessionId, bool isError) =>
        TabStripReducer.MarkTabUnread(state, sessionId, isError);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static UiState MarkTabRead(UiState state, SessionId sessionId) =>
        TabStripReducer.MarkTabRead(state, sessionId);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<UiState, TuiEffect> NextTabFromKey(UiState state) =>
        TabStripReducer.NextTabFromKey(state);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<UiState, TuiEffect> PreviousTabFromKey(UiState state) =>
        TabStripReducer.PreviousTabFromKey(state);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<UiState, TuiEffect> CloseFocusedTab(UiState state) =>
        TabStripReducer.CloseFocusedTab(state);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<UiState, TuiEffect> RequestOpenTab(UiState state) =>
        TabStripReducer.RequestOpenTab(state);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<UiState, TuiEffect> MoveFocusedTab(UiState state, int delta) =>
        TabStripReducer.MoveFocusedTab(state, delta);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<UiState, TuiEffect> HydrateTabStrip(UiState state, ChatAppMsg.HydrateTabStrip h) =>
        TabStripReducer.HydrateTabStrip(state, h);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static SessionId? TabNeighbourAfterClose(ImmutableArray<SessionTab> remaining, int removedIndex) =>
        TabStripReducer.TabNeighbourAfterClose(remaining, removedIndex);

    // ── screenshot-markup overlay (lives in MarkupReducer, #95) ─────────────
    //
    // Thin forwarders: the transitions live in MarkupReducer as pure folds
    // over Chat.Markup. These stay so every existing call site, test and doc
    // reference keeps resolving with identical behaviour.

    private static ReduceResult<UiState, TuiEffect> WithMarkup(UiState state, Func<MarkupOverlayState, MarkupOverlayState> fold) =>
        MarkupReducer.WithMarkup(state, fold);

    private static MarkupOverlayState PlaceAtCursor(MarkupOverlayState markup) =>
        MarkupReducer.PlaceAtCursor(markup);

    private static MarkupOverlayState SelectAtPoint(MarkupOverlayState markup, NormalizedPoint point) =>
        MarkupReducer.SelectAtPoint(markup, point);

    private static MarkupOverlayState PressAtPoint(MarkupOverlayState markup, NormalizedPoint point) =>
        MarkupReducer.PressAtPoint(markup, point);

    private static MarkupOverlayState DragToPoint(MarkupOverlayState markup, NormalizedPoint point) =>
        MarkupReducer.DragToPoint(markup, point);

    private static MarkupOverlayState ReleaseAtPoint(MarkupOverlayState markup, NormalizedPoint point) =>
        MarkupReducer.ReleaseAtPoint(markup, point);
}

/// <summary>
///     <see cref="IReducerPlugin<UiState, AppMsg, TuiEffect>" /> adapter over the stateless
///     <see cref="ChatAppReducer" /> statics. This is the object
///     <see cref="AppReducer.Update" /> consults, so a host can add its own
///     <see cref="IReducerPlugin<UiState, AppMsg, TuiEffect>" /> without forking the generic reducer
///     (#33/T4, #364).
/// </summary>
public sealed class ChatAppReducerPlugin : IReducerPlugin<UiState, AppMsg, TuiEffect>
{
    /// <summary>The single shared instance (the adapter holds no state).</summary>
    public static readonly ChatAppReducerPlugin Instance = new();

    private ChatAppReducerPlugin()
    {
    }

    /// <inheritdoc />
    public ReduceResult<UiState, TuiEffect>? Reduce(UiState state, AppMsg msg) => ChatAppReducer.ReduceMessage(state, msg);

    /// <inheritdoc />
    public bool IsBusy(UiState state) => ChatAppReducer.IsBusy(state);

    /// <inheritdoc />
    public UiState After(UiState state, AppMsg msg) => ChatAppReducer.After(state, msg);
}
