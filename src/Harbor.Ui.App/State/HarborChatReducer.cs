using System.Collections.Immutable;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Ui.App.Auth;
using Harbor.Ui.App.Composer;
using Harbor.Ui.App.Onboarding;
using Harbor.Ui.Framework.State;
namespace Harbor.Ui.App.State;

/// <summary>
///     Harbor chat extension: <c>AgentEvent → HarborUiState</c> plus the
///     <see cref="HarborAppMsg" /> arms. Exposed to <see cref="HarborAppReducer" /> (the
///     generic half) through <see cref="HarborChatReducerPlugin" />, so the generic
///     reducer is never forked to host the chat domain (#33/T4, #364).
/// </summary>
/// <remarks>
///     <para>
///         This is the only place that knows about agents, transcripts, streaming
///         and costs. It folds into <see cref="HarborUiState.Chat" />; the few generic
///         writes it performs (pinning scroll on run start in
///         <see cref="HarborUiState.Ui" />, resetting the input box on submit in
///         <see cref="HarborUiState.Workspace" />) go through those slices explicitly.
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
///         responsibility of <see cref="IEffectRunner<HarborEffect>" /> (see
///         <see cref="ClassifySubmit" />).
///     </para>
/// </remarks>
public static class HarborChatReducer
{
    // ── extension surface (IReducerPlugin<HarborUiState, HarborAppMsg, HarborEffect> hook lives in HarborChatReducerPlugin) ──

    /// <summary>
    ///     Whether a prompt run is in flight. Queried by <see cref="HarborAppReducer" />
    ///     so the generic input gate never has to know what "running" means.
    /// </summary>
    public static bool IsBusy(HarborUiState state) => state.Chat.IsAgentRunning;

    // ── markup message dispatch (#2621) ──────────────────────────────────────
    //
    // The screenshot-markup arms were the largest single block in the god
    // switch (18 consecutive cases). They are one self-contained group (#400):
    // every one folds through WithMarkup over Chat.Markup, and none touch
    // TabStrip, the transcript or agent state. Moving them into a table keyed
    // by the concrete message type keeps ReduceMessage about the remaining
    // domains without changing a single public signature: the forwarders
    // further down still resolve for every existing call site and test.
    private static readonly IReadOnlyDictionary<Type, Func<HarborUiState, HarborAppMsg, ReduceResult<HarborUiState, HarborEffect>?>> MarkupDispatch =
        new Dictionary<Type, Func<HarborUiState, HarborAppMsg, ReduceResult<HarborUiState, HarborEffect>?>>
        {
            [typeof(HarborAppMsg.OpenMarkup)] = Handler<HarborAppMsg.OpenMarkup>(static (s, m) => HarborEffects.NoOp(s with
            {
                Chat = s.Chat with
                {
                    Markup = MarkupOverlayState.Open(
                        m.SourcePath, m.SourceName, m.SourceWidth, m.SourceHeight, m.ScrollOffset)
                }
            })),
            [typeof(HarborAppMsg.CloseMarkup)] = static (s, _) => HarborEffects.NoOp(s with
            {
                Chat = s.Chat with { Markup = MarkupOverlayState.Closed },
                // Restore contract: closing the overlay returns the feed to
                // the scroll the open snapshotted (clamped to the live range).
                Ui = s.Ui.SetScroll(s.Chat.Markup.SavedScrollOffset)
            }),
            [typeof(HarborAppMsg.MarkupSelectTool)] = Handler<HarborAppMsg.MarkupSelectTool>(static (s, m) =>
                WithMarkup(s, x => x with { ActiveTool = m.Tool, Error = string.Empty })),
            [typeof(HarborAppMsg.MarkupMoveCursor)] = Handler<HarborAppMsg.MarkupMoveCursor>(static (s, m) =>
                WithMarkup(s, x => x with { Cursor = x.Cursor.Shift(m.Dx, m.Dy) })),
            [typeof(HarborAppMsg.MarkupPlace)] = static (s, _) => WithMarkup(s, PlaceAtCursor),
            [typeof(HarborAppMsg.MarkupSetPendingText)] = Handler<HarborAppMsg.MarkupSetPendingText>(static (s, m) =>
                WithMarkup(s, x => x with
                {
                    PendingText = m.Text.Length <= MarkupOverlayState.MaxPendingTextLength
                        ? m.Text
                        : m.Text[..MarkupOverlayState.MaxPendingTextLength]
                })),
            [typeof(HarborAppMsg.MarkupNudge)] = Handler<HarborAppMsg.MarkupNudge>(static (s, m) =>
                WithMarkup(s, x => x with { Model = x.Model.MoveSelected(m.Dx, m.Dy), Error = string.Empty })),
            [typeof(HarborAppMsg.MarkupResize)] = Handler<HarborAppMsg.MarkupResize>(static (s, m) =>
                WithMarkup(s, x => x with { Model = x.Model.ResizeSelected(m.Dx, m.Dy), Error = string.Empty })),
            [typeof(HarborAppMsg.MarkupSelectNext)] = static (s, _) =>
                WithMarkup(s, x => x with { Model = x.Model.SelectNext() }),
            [typeof(HarborAppMsg.MarkupSelectAt)] = Handler<HarborAppMsg.MarkupSelectAt>(static (s, m) =>
                WithMarkup(s, x => SelectAtPoint(x, NormalizedPoint.Create(m.X, m.Y)))),
            [typeof(HarborAppMsg.MarkupPressAt)] = Handler<HarborAppMsg.MarkupPressAt>(static (s, m) =>
                WithMarkup(s, x => PressAtPoint(x, NormalizedPoint.Create(m.X, m.Y)))),
            [typeof(HarborAppMsg.MarkupDragTo)] = Handler<HarborAppMsg.MarkupDragTo>(static (s, m) =>
                WithMarkup(s, x => DragToPoint(x, NormalizedPoint.Create(m.X, m.Y)))),
            [typeof(HarborAppMsg.MarkupReleaseAt)] = Handler<HarborAppMsg.MarkupReleaseAt>(static (s, m) =>
                WithMarkup(s, x => ReleaseAtPoint(x, NormalizedPoint.Create(m.X, m.Y)))),
            [typeof(HarborAppMsg.MarkupDeleteSelected)] = static (s, _) =>
                WithMarkup(s, x => x with { Model = x.Model.Delete(), Error = string.Empty }),
            [typeof(HarborAppMsg.MarkupUndo)] = static (s, _) =>
                WithMarkup(s, x => x with { Model = x.Model.UndoFrame() }),
            [typeof(HarborAppMsg.MarkupRedo)] = static (s, _) =>
                WithMarkup(s, x => x with { Model = x.Model.RedoFrame() }),
            [typeof(HarborAppMsg.MarkupSaved)] = Handler<HarborAppMsg.MarkupSaved>(static (s, m) =>
                WithMarkup(s, x => x with { SavedPath = m.Path ?? string.Empty, Error = string.Empty })),
            [typeof(HarborAppMsg.MarkupFailed)] = Handler<HarborAppMsg.MarkupFailed>(static (s, m) =>
                WithMarkup(s, x => x with
                {
                    Error = string.IsNullOrWhiteSpace(m.Error) ? "Save failed." : m.Error
                })),
        };

    /// <summary>Adapt a typed markup fold to the table's erased handler shape.</summary>
    private static Func<HarborUiState, HarborAppMsg, ReduceResult<HarborUiState, HarborEffect>?> Handler<TMsg>(Func<HarborUiState, TMsg, ReduceResult<HarborUiState, HarborEffect>?> fold)
        where TMsg : HarborAppMsg => (s, m) => fold(s, (TMsg)m);

    /// <summary>
    ///     Claim the chat-owned arms. Returns <see langword="null" /> for every
    ///     message this reducer does not own so the generic pass runs.
    /// </summary>
    public static ReduceResult<HarborUiState, HarborEffect>? ReduceMessage(HarborUiState state, HarborAppMsg msg) =>
        TryMarkup(state, msg) ?? ReduceCore(state, msg);

    /// <summary>
    ///     Markup messages are claimed by the dispatch table above, not by the
    ///     switch below (#2621).
    /// </summary>
    private static ReduceResult<HarborUiState, HarborEffect>? TryMarkup(HarborUiState state, HarborAppMsg msg) =>
        MarkupDispatch.TryGetValue(msg.GetType(), out var markup)
            ? markup(state, msg)
            : null;

    /// <summary>
    ///     The remaining chat-owned arms, after the markup group has been
    ///     claimed by <see cref="MarkupDispatch" /> (#2621).
    /// </summary>
    private static ReduceResult<HarborUiState, HarborEffect>? ReduceCore(HarborUiState state, HarborAppMsg msg) => msg switch
    {
        HarborAppMsg.Agent a => new ReduceResult<HarborUiState, HarborEffect>(Reduce(state, a.Event), new HarborEffect.None()),
        HarborAppMsg.AgentStarted => new ReduceResult<HarborUiState, HarborEffect>(state with
        {
            Chat = state.Chat with
            {
                Status = "running",
                IsAgentRunning = true,
                SessionStatus = SessionStatus.Working
            }
        }, new HarborEffect.None()),
        HarborAppMsg.AgentEnded ae => OnAgentEnded(state, ae),
        HarborAppMsg.StatusChanged sc => HarborEffects.NoOp(state with
        {
            Chat = state.Chat with
            {
                Status = sc.Status,
                SessionStatus = HostClosedRun(state.Chat, sc.Status)
            }
        }),
        HarborAppMsg.ConfigureRuntime cr => HarborEffects.NoOp(state with
        {
            Chat = state.Chat with { Model = cr.Model, Provider = cr.Provider, AgentName = cr.AgentName }
        }),
        HarborAppMsg.AppendLine al => HarborEffects.NoOp(state.AddLine(al.Role, al.Text, al.ToolCallId)),
        HarborAppMsg.PrependLines pl => HarborEffects.NoOp(state with
        {
            Chat = state.Chat with { Lines = pl.Lines.AddRange(state.Chat.Lines) }
        }),
        HarborAppMsg.HydrateSession h => HarborEffects.NoOp(HydrateSession(state, h)),
        HarborAppMsg.SyncSessions ss => HarborEffects.NoOp(state with
        {
            Chat = state.Chat with { Sessions = ss.Sessions, ActiveSessionId = ss.ActiveSessionId }
        }),
        // Replaces the snapshot outright — see HarborAppMsg.SyncDiagnostics.
        HarborAppMsg.SyncDiagnostics sd => HarborEffects.NoOp(state with
        {
            Chat = state.Chat with { Diagnostics = sd.Diagnostics }
        }),
        HarborAppMsg.OpenTab ot => OpenTab(state, ot.Tab),
        HarborAppMsg.ActivateTab at => ActivateTab(state, at.SessionId),
        HarborAppMsg.CloseTab ct => CloseTab(state, ct.SessionId),
        HarborAppMsg.CloseOtherTabs co => CloseOtherTabs(state, co.Keep),
        HarborAppMsg.CloseTabsToRight ctr => CloseTabsToRight(state, ctr.From),
        HarborAppMsg.CloseAllTabs => CloseAllTabs(state),
        HarborAppMsg.PinTab pt => HarborEffects.NoOp(PinTab(state, pt.SessionId, pt.Pinned)),
        HarborAppMsg.ReorderTab ro => HarborEffects.NoOp(ReorderTab(state, ro.SessionId, ro.ToIndex)),
        HarborAppMsg.CycleNextTab => CycleNextTab(state),
        HarborAppMsg.CyclePreviousTab => CyclePreviousTab(state),
        HarborAppMsg.ReopenTab => ReopenTab(state),
        HarborAppMsg.CycleNextUnreadTab => CycleUnreadTab(state, forward: true),
        HarborAppMsg.CyclePreviousUnreadTab => CycleUnreadTab(state, forward: false),
        HarborAppMsg.ActivateTabSlot s => ActivateTabSlot(state, s.Slot),
        HarborAppMsg.MarkTabUnread m => HarborEffects.NoOp(MarkTabUnread(state, m.SessionId, m.IsError)),
        HarborAppMsg.MarkTabRead m => HarborEffects.NoOp(MarkTabRead(state, m.SessionId)),
        HarborAppMsg.HydrateTabStrip ht => HydrateTabStrip(state, ht),

        // Inline question form (#2627): the reducer owns every answer byte.
        HarborAppMsg.QuestionFormChanged qf => HarborEffects.NoOp(state with
        {
            Chat = state.Chat with { QuestionForm = qf.State }
        }),
        HarborAppMsg.QuestionSubmit qs => HarborEffects.NoOp(state with
        {
            Chat = state.Chat with { QuestionForm = state.Chat.QuestionForm.Submit(qs.Answers) }
        }),

        // A clear-screen must not close the user's tabs — the strip is workspace
        // chrome, not transcript (#388), and HarborUiState.ClearTranscript already
        // honours that for the key path.
        //
        // HarborAppMsg.Reset needs the same rule, and it needs it HERE rather than in
        // After: the message documents itself as the clear-screen arm ("reset to
        // a fresh empty state, e.g. clear-screen") and the Avalonia host's Ctrl+L
        // dispatches exactly it, but the generic arm rebuilds a bare HarborUiState and
        // the After hook only ever sees that already-reset state — never the one
        // that still held the tabs. Phase 1 is the last point where they are
        // reachable, so the chat half re-attaches them itself.
        //
        // ONLY the strip is carried over. Everything else must still reset, or
        // \"reset to a fresh empty state\" stops being true: the transcript, the
        // session chrome and the agent binding are all part of what a clear
        // is meant to drop.
        HarborAppMsg.Reset => HarborEffects.NoOp(
            new HarborUiState
            {
                Chat = ChatDomainState.Empty with { TabStrip = state.Chat.TabStrip },
                Shell = state.Shell,
                Welcome = state.Welcome,
            }),

        HarborAppMsg.KeyInput k => OnKeyInput(state, k),
        HarborAppMsg.ProviderAuth pa => HarborEffects.NoOp(state with
        {
            ProviderAuth = ProviderAuthReducer.Reduce(state.ProviderAuth, pa.Message)
        }),
        HarborAppMsg.Onboarding on => HarborEffects.NoOp(state with
        {
            Onboarding = OnboardingReducer.Reduce(state.Onboarding, on.Message)
        }),
        HarborAppMsg.Composer composer => ReduceComposer(state, composer.Message),
        _ => null
    };

    private static ReduceResult<HarborUiState, HarborEffect> ReduceComposer(HarborUiState state, ComposerMsg message)
    {
        ReduceResult<ComposerUiState, HarborEffect> reduced = ComposerReducer.Reduce(state.Composer, message);
        HarborUiState next = ReferenceEquals(reduced.State, state.Composer)
            ? state
            : state with { Composer = reduced.State };
        return new ReduceResult<HarborUiState, HarborEffect>(next, reduced.Effect);
    }

    /// <summary>
    ///     Fold chat bookkeeping on top of a transition the generic reducer
    ///     already applied. Only <see cref="HarborAppMsg.ScrollResetToTail" /> needs it:
    ///     the renderer emits that message on the rising edge of a run, so the
    ///     store must snapshot <see cref="ChatDomainState.WasRunning" /> to keep
    ///     the <c>IsAgentRunning &amp;&amp; !WasRunning</c> invariant intact.
    /// </summary>
    public static HarborUiState After(HarborUiState state, HarborAppMsg msg) => msg switch
    {
        // Snapshot, don't force: fabricating WasRunning=true breaks the
        // rising-edge invariant (IsRunning && !WasRunning) that tells
        // renderers a run just started (e.g. to snap to tail).
        HarborAppMsg.ScrollResetToTail => state with { Chat = state.Chat with { WasRunning = state.Chat.IsAgentRunning } },
        _ => state
    };

    /// <summary>
    ///     The composed entry point: generic arms plus the Harbor chat extension.
    ///     This is what <see cref="UiStore.Dispatch" /> calls; a non-chat host can
    ///     call <see cref="HarborAppReducer.Update" /> without the extension instead.
    /// </summary>
    public static ReduceResult<HarborUiState, HarborEffect> Update(HarborUiState state, HarborAppMsg msg) =>
        HarborAppReducer.Update(state, msg, HarborChatReducerPlugin.Instance);

    // ── agent-event fold (lives in AgentReducer, #95) ──────────────────────────
    //
    // Thin forwarders: the transitions live in AgentReducer as pure folds over
    // Chat. These stay so every existing call site, test and doc reference keeps
    // resolving with identical behaviour.

    /// <summary>Agent-event transition — implemented in <see cref="AgentReducer" />.</summary>
    public static HarborUiState Reduce(HarborUiState state, AgentEvent @event) =>
        AgentReducer.Reduce(state, @event);

    private static ReduceResult<HarborUiState, HarborEffect> OnAgentEnded(HarborUiState state, HarborAppMsg.AgentEnded msg) =>
        AgentReducer.OnAgentEnded(state, msg);

    private static HarborUiState FlushPending(HarborUiState state) =>
        AgentReducer.FlushPending(state);

    private static SessionStatus HostClosedRun(ChatDomainState chat, string? reportedStatus) =>
        AgentReducer.HostClosedRun(chat, reportedStatus);

    // ── session hydration (lives in SessionReducer, #95) ───────────────────
    //
    // Thin forwarder: the transition lives in SessionReducer as a pure fold
    // over Chat. This stays so every existing call site, test and doc reference
    // keeps resolving with identical behaviour.

    /// <summary>Session hydration — implemented in <see cref="SessionReducer" />.</summary>
    private static HarborUiState HydrateSession(HarborUiState state, HarborAppMsg.HydrateSession h) =>
        SessionReducer.HydrateSession(state, h);

    // ── chat-owned key arms ────────────────────────────────────────────────

    /// <summary>
    ///     The chat half of key handling. Returns <see langword="null" /> for
    ///     every action the generic reducer owns (scroll, focus, input editing,
    ///     panel keys) so <see cref="HarborAppReducer" /> handles it.
    /// </summary>
    private static ReduceResult<HarborUiState, HarborEffect>? OnKeyInput(HarborUiState state, HarborAppMsg.KeyInput k)
    {
        // Both passes consult the same table (#2622). Generic-owned and
        // unmapped actions return null so HarborAppReducer's phase 2 can fold them.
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
    internal static ReduceResult<HarborUiState, HarborEffect> ClassifySubmit(HarborUiState state, string submitted)
    {
        string trimmed = submitted.Trim();
        if (ChatCommands.ExitWords.Contains(trimmed))
            return new ReduceResult<HarborUiState, HarborEffect>(state, new HarborEffect.QuitApp());

        if (trimmed.StartsWith('/'))
            return new ReduceResult<HarborUiState, HarborEffect>(state, new HarborEffect.RunSlash(trimmed));

        return new ReduceResult<HarborUiState, HarborEffect>(
            state.AddLine(ChatRole.User, submitted),
            new HarborEffect.PromptAgent(submitted));
    }

    /// <summary>
    ///     Start an abort: emit a plain system note and the host effect that cancels
    ///     the running agent. Partially streamed text is folded into the transcript
    ///     first (same as <see cref="AgentReducer.OnMessageEnd" />) so the abort does not eat
    ///     already-received content; only then are the buffers cleared. Colour is
    ///     the renderer's responsibility (driven by <see cref="ChatRole" />), so the
    ///     text here is markup-free.
    /// </summary>
    internal static ReduceResult<HarborUiState, HarborEffect> TransitionAbort(HarborUiState state)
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
        return new ReduceResult<HarborUiState, HarborEffect>(
            next with { Chat = next.Chat with { IsStreaming = false, Active = ActiveMessage.Empty } },
            new HarborEffect.AbortAgent());
    }

    // ── tab-strip transitions (#388/#390/#1173) ─────────────────────────────
    //
    // Thin forwarders: the transitions live in TabStripReducer (#95) as
    // pure folds over Chat.TabStrip. These stay so every existing call
    // site, test and doc reference keeps resolving with identical behaviour.

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<HarborUiState, HarborEffect> OpenTab(HarborUiState state, SessionTab tab) =>
        TabStripReducer.OpenTab(state, tab);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<HarborUiState, HarborEffect> ActivateTab(HarborUiState state, SessionId sessionId) =>
        TabStripReducer.ActivateTab(state, sessionId);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<HarborUiState, HarborEffect> CloseTab(HarborUiState state, SessionId sessionId) =>
        TabStripReducer.CloseTab(state, sessionId);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<HarborUiState, HarborEffect> CloseOtherTabs(HarborUiState state, SessionId keep) =>
        TabStripReducer.CloseOtherTabs(state, keep);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<HarborUiState, HarborEffect> CloseTabsToRight(HarborUiState state, SessionId from) =>
        TabStripReducer.CloseTabsToRight(state, from);

    /// <summary>Close every open tab and release panels only those tabs owned.</summary>
    public static ReduceResult<HarborUiState, HarborEffect> CloseAllTabs(HarborUiState state) =>
        TabStripReducer.CloseAllTabs(state);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static HarborUiState PinTab(HarborUiState state, SessionId sessionId, bool pinned) =>
        TabStripReducer.PinTab(state, sessionId, pinned);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static HarborUiState ReorderTab(HarborUiState state, SessionId sessionId, int toIndex) =>
        TabStripReducer.ReorderTab(state, sessionId, toIndex);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<HarborUiState, HarborEffect> CycleNextTab(HarborUiState state) =>
        TabStripReducer.CycleNextTab(state);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<HarborUiState, HarborEffect> CyclePreviousTab(HarborUiState state) =>
        TabStripReducer.CyclePreviousTab(state);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ImmutableArray<ClosedTab> PushClosed(ImmutableArray<ClosedTab> stack, SessionTab tab, int index) =>
        TabStripReducer.PushClosed(stack, tab, index);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ImmutableArray<ClosedTab> PruneClosed(ImmutableArray<ClosedTab> stack, SessionId sessionId) =>
        TabStripReducer.PruneClosed(stack, sessionId);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<HarborUiState, HarborEffect> ReopenTab(HarborUiState state) =>
        TabStripReducer.ReopenTab(state);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<HarborUiState, HarborEffect> CycleUnreadTab(HarborUiState state, bool forward) =>
        TabStripReducer.CycleUnreadTab(state, forward);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<HarborUiState, HarborEffect> ActivateTabSlot(HarborUiState state, int slot) =>
        TabStripReducer.ActivateTabSlot(state, slot);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<HarborUiState, HarborEffect> ActivateSlotFromKey(HarborUiState state, UiKey key) =>
        TabStripReducer.ActivateSlotFromKey(state, key);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static HarborUiState MarkTabUnread(HarborUiState state, SessionId sessionId, bool isError) =>
        TabStripReducer.MarkTabUnread(state, sessionId, isError);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static HarborUiState MarkTabRead(HarborUiState state, SessionId sessionId) =>
        TabStripReducer.MarkTabRead(state, sessionId);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<HarborUiState, HarborEffect> NextTabFromKey(HarborUiState state) =>
        TabStripReducer.NextTabFromKey(state);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<HarborUiState, HarborEffect> PreviousTabFromKey(HarborUiState state) =>
        TabStripReducer.PreviousTabFromKey(state);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<HarborUiState, HarborEffect> CloseFocusedTab(HarborUiState state) =>
        TabStripReducer.CloseFocusedTab(state);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<HarborUiState, HarborEffect> RequestOpenTab(HarborUiState state) =>
        TabStripReducer.RequestOpenTab(state);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<HarborUiState, HarborEffect> MoveFocusedTab(HarborUiState state, int delta) =>
        TabStripReducer.MoveFocusedTab(state, delta);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static ReduceResult<HarborUiState, HarborEffect> HydrateTabStrip(HarborUiState state, HarborAppMsg.HydrateTabStrip h) =>
        TabStripReducer.HydrateTabStrip(state, h);

    /// <summary>Tab-strip transition — implemented in <see cref="TabStripReducer" />.</summary>
    public static SessionId? TabNeighbourAfterClose(ImmutableArray<SessionTab> remaining, int removedIndex) =>
        TabStripReducer.TabNeighbourAfterClose(remaining, removedIndex);

    // ── screenshot-markup overlay (lives in MarkupReducer, #95) ─────────────
    //
    // Thin forwarders: the transitions live in MarkupReducer as pure folds
    // over Chat.Markup. These stay so every existing call site, test and doc
    // reference keeps resolving with identical behaviour.

    private static ReduceResult<HarborUiState, HarborEffect> WithMarkup(HarborUiState state, Func<MarkupOverlayState, MarkupOverlayState> fold) =>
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
///     <see cref="IReducerPlugin<HarborUiState, HarborAppMsg, HarborEffect>" /> adapter over the stateless
///     <see cref="HarborChatReducer" /> statics. This is the object
///     <see cref="HarborAppReducer.Update" /> consults, so a host can add its own
///     <see cref="IReducerPlugin<HarborUiState, HarborAppMsg, HarborEffect>" /> without forking the generic reducer
///     (#33/T4, #364).
/// </summary>
public sealed class HarborChatReducerPlugin : IReducerPlugin<HarborUiState, HarborAppMsg, HarborEffect>
{
    /// <summary>The single shared instance (the adapter holds no state).</summary>
    public static readonly HarborChatReducerPlugin Instance = new();

    private HarborChatReducerPlugin()
    {
    }

    /// <inheritdoc />
    public ReduceResult<HarborUiState, HarborEffect>? Reduce(HarborUiState state, HarborAppMsg msg) => HarborChatReducer.ReduceMessage(state, msg);

    /// <inheritdoc />
    public bool IsBusy(HarborUiState state) => HarborChatReducer.IsBusy(state);

    /// <inheritdoc />
    public HarborUiState After(HarborUiState state, HarborAppMsg msg) => HarborChatReducer.After(state, msg);
}
