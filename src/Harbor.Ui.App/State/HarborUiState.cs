// #33/T4 (#364): the flat forwarding surface is gone. Readers go through the
// two typed parts — `Ui` for generic terminal state, `Chat` for the Harbor
// domain — so there is exactly one way to reach each value.
using System.Collections.Immutable;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Ui.App.Auth;
using Harbor.Ui.App.ModelPicker;
using Harbor.Ui.App.Composer;
using Harbor.Ui.App.Onboarding;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.Palette;
using Harbor.Ui.App.Shell;
using Harbor.Ui.App.Streaming;
using Harbor.Ui.App.Welcome;
using Harbor.Ui.Framework.State;
namespace Harbor.Ui.App.State;

/// <summary>
///     Currently-streaming assistant message. Mutable deltas are folded into
///     <see cref="ChatDomainState.Active" /> on <see cref="MessageEndEvent" />.
/// </summary>
public sealed record ActiveMessage(
    string TextBuffer,
    string ThinkBuffer)
{
    public static readonly ActiveMessage Empty = new(string.Empty, string.Empty);
}

/// <summary>
///     Running cost/token accounting for the session status line. The cost
///     figures are copied from the core's <c>SessionStatsEvent</c> — the UI
///     framework displays them and never forms one (#653); the context figure is
///     the per-request one the core publishes on every step (#651).
/// </summary>
/// <param name="TokensIn">
///     <b>Paid</b> — the cumulative billable input tokens, i.e. the sum of every
///     request's non-cached input. This is what an uncached provider bills (it
///     re-reads the whole prompt every turn), so on turn N it is roughly N × the
///     context, and it is not what a person means by "how full is my context".
///     The status cell shows <paramref name="ContextTokens" /> instead; the
///     per-turn bar chart and the token-breakdown panel report the bill and keep
///     this one (#651).
/// </param>
/// <param name="TokensOut">Cumulative output tokens — never re-read, so a real total.</param>
/// <param name="CostUsd">
///     Cumulative cost in USD as the core priced it, or a lower bound when
///     <paramref name="IsCostUnpriced" /> is <see langword="true" />.
/// </param>
/// <param name="IsCostUnpriced">
///     The core could NOT price the session — the model publishes no rate table,
///     so <paramref name="CostUsd" /> is a floor. The cost cell then renders as
///     an em dash, because a zero there reads as "free" and is false for a paid
///     provider whose catalogue entry carries no rates.
///     <para>
///         <b>Polarity is deliberate and load-bearing:</b> the flag is
///         "unpriced", never "priced", because a struct's zero value is
///         <c>default(CostSnapshot)</c> — the value every state that never
///         mentions a cost carries (<c>ChatDomainState.Empty</c>, a fresh
///         <c>HarborUiState</c>, a test's hand-built state). A positive flag would make
///         "no data at all" render as "price unknown" on every screen in the
///         product, which is how the first version of #653 turned a status line
///         into "—" in the golden frames. Zero must mean "renders exactly as it
///         did before the flag existed".
///     </para>
/// </param>
/// <param name="ContextTokens">
///     <b>Occupied</b> — the prompt tokens of the request the provider last
///     accepted, i.e. the context this session currently occupies. It is the
///     figure the ctx bar has read since #630, and the one a person means by
///     "how full is my context"; the paid sum is a bill, not a window. Stays 0
///     until this process has seen a request: a message history records tokens,
///     never the size of a request, so a restored session cannot reconstruct it
///     — and <see cref="ContextUsage.DisplayedInputTokens" /> degrades to
///     <paramref name="TokensIn" /> rather than claiming an empty context.
/// </param>
/// <param name="TokensCacheRead">Cumulative prompt tokens served from the provider cache.</param>
/// <param name="TokensCacheWrite">Cumulative prompt tokens written to the provider cache.</param>
public readonly record struct CostSnapshot(
    long TokensIn,
    long TokensOut,
    decimal CostUsd,
    bool IsCostUnpriced = false,
    long ContextTokens = 0,
    long TokensCacheRead = 0,
    long TokensCacheWrite = 0)
{
    /// <summary>Total prompt tokens across the session: billable input plus cache read and write.</summary>
    public long TotalPromptTokens => TokensIn + TokensCacheRead + TokensCacheWrite;

    /// <summary>
    ///     Share of prompt tokens served from cache (0..1); 0 when no prompt
    ///     tokens have been recorded yet.
    /// </summary>
    public double CacheHitRate =>
        TotalPromptTokens <= 0 ? 0d : (double)TokensCacheRead / TotalPromptTokens;
}

/// <summary>
///     Renderer-agnostic, immutable UI snapshot. The single source of truth that
///     every interactive renderer projects from. Produced only by
///     <see cref="HarborAppReducer" /> (generic half) and <see cref="HarborChatReducer" />
///     (Harbor extension) — never mutated inside a renderer.
/// </summary>
/// <remarks>
///     <para>
///         Composed of three typed parts: the generic framework shell
///         (<see cref="Ui" />), the Harbor workspace/prompt slice
///         (<see cref="Workspace" />) and the Harbor chat domain
///         (<see cref="Chat" />), so the framework core stays shippable without
///         Harbor or AI concerns. There is no flat forwarding surface: read
///         <c>Workspace.Input</c> / <c>Ui.ScrollOffset</c> / <c>Chat.Cost</c>
///         directly.
///     </para>
///     <para>
///         Designed for NativeAOT and zero-reflection: all members are value types
///         or <see cref="ImmutableArray{T}" /> (no <see cref="List{T}" />, no
///         reflection-based binding). Renderers read it on each frame and build
///         their framework-specific widgets from it.
///     </para>
/// </remarks>
public sealed record HarborUiState
{
    /// <summary>Generic framework shell state (input text, focus, panel layout/runtime state, scroll, quit).</summary>
    public FrameworkUiState Ui { get; init; } = FrameworkUiState.Empty;

    /// <summary>Harbor workspace slice (prompt/focus, panel-local cursors/dirs/trees, PR comments).</summary>
    public HarborWorkspaceState Workspace { get; init; } = HarborWorkspaceState.Empty;

    /// <summary>Harbor chat-domain state (transcript, streaming, agent, costs, sessions).</summary>
    public ChatDomainState Chat { get; init; } = ChatDomainState.Empty;

    /// <summary>Provider auth modal state (masked only; raw key lives in the host buffer).</summary>
    public ProviderAuthUiState ProviderAuth { get; init; } = ProviderAuthUiState.Empty;

    /// <summary>First-run onboarding flow state (masked key length only).</summary>
    public OnboardingUiState Onboarding { get; init; } = OnboardingUiState.Empty;

    /// <summary>Unified model-picker state (open/filter/selection/rail/loading phases).</summary>
    public ModelPickerUiState ModelPicker { get; init; } = ModelPickerUiState.Empty;

    /// <summary>Composer/prompt state slice (draft snapshot, history, queue, vim, dictation).</summary>
    public ComposerUiState Composer { get; init; } = ComposerUiState.Empty;

    /// <summary>Shell chrome state (sidebar mode/collapse/focus/search/selection/hints and geometry inputs).</summary>
    public ShellUiState Shell { get; init; } = ShellUiState.Empty;

    /// <summary>Approval gates, pending queue, reject reasons, always patterns and stage machines.</summary>
    public ApprovalUiState Approval { get; init; } = ApprovalUiState.Empty;

    /// <summary>Modal dialog form state (kind, fields, focus, selection, approval data).</summary>
    public DialogUiState Dialog { get; init; } = DialogUiState.Hidden;

    /// <summary>Remote approval/question interaction requests and reply phases.</summary>
    public InteractionUiState Interaction { get; init; } = InteractionUiState.Empty;

    /// <summary>Welcome state (resolved scene, backdrop/effects/transition, splash lifecycle and first-run history).</summary>
    public WelcomeUiState Welcome { get; init; } = WelcomeUiState.Empty;
    /// <summary>Command-palette state (frames/query/filter/rows/selection/pending actions).</summary>
    public CommandPaletteUiState CommandPalette { get; init; } = CommandPaletteUiState.Empty;

    /// <summary>Streaming state slice (live tool/task cards, read groups, sub-agent runs, adaptation state).</summary>
    public StreamingUiState Streaming { get; init; } = StreamingUiState.Empty;
    /// <summary>Grouped overlay-side slices kept under one reference to keep the hot root copy small.</summary>
    public OverlaySlicesState OverlaySlices { get; init; } = OverlaySlicesState.Empty;

    /// <summary>Semantic overlay stack (active ids, deterministic order, focus).</summary>
    public OverlayUiState Overlays => OverlaySlices.Overlays;

    /// <summary>Transient toast queue (active strip, pending backlog, lifetime tick).</summary>
    public ToastUiState Toasts => OverlaySlices.Toasts;

    /// <summary>Context-window breakdown modal state and snapshot.</summary>
    public ContextBreakdownUiState ContextBreakdown => OverlaySlices.ContextBreakdown;

    /// <summary>Fullscreen image viewer open/zoom state.</summary>
    public ImageViewerUiState ImageViewer => OverlaySlices.ImageViewer;

    /// <summary>At-mention file picker state (query, results, selection/scroll).</summary>
    public FilePickerUiState FilePicker => OverlaySlices.FilePicker;

    /// <summary>Setup-guide checklist visibility and model state.</summary>
    public SetupChecklistUiState SetupChecklist => OverlaySlices.SetupChecklist;

    /// <summary>Which-key help overlay state (shown, context, leader rows, pending chord).</summary>
    public WhichKeyUiState WhichKey => OverlaySlices.WhichKey;

    /// <summary>Builtin panel view state (filters, detail panes, scroll offsets, expansion flags).</summary>
    public PanelsUiState Panels { get; init; } = PanelsUiState.Empty;

    /// <summary>
    ///     Append a line to the transcript, returning a new immutable snapshot.
    ///     Avoids allocating an intermediate list.
    /// </summary>
    public HarborUiState AddLine(ChatRole role, string text, string? toolCallId = null) =>
        this with { Chat = Chat.AddLine(role, text, toolCallId) };

    /// <summary>
    ///     Record a tool invocation in the structured slice the UI reads (#680),
    ///     beside the display line the transcript draws.
    /// </summary>
    public HarborUiState PutToolCall(ToolCallSnapshot call) => this with { Chat = Chat.PutToolCall(call) };

    /// <summary>
    ///     Close an in-flight call with its result (#680). Returns <c>this</c> when
    ///     the id is unknown, matching <see cref="SetLine" />: the store treats a
    ///     returned reference as a no-op, so a no-op must not look like a change.
    /// </summary>
    public HarborUiState CompleteToolCall(string toolCallId, ToolCallState status, string resultPreview)
    {
        var chat = Chat.CompleteToolCall(toolCallId, status, resultPreview);
        return ReferenceEquals(chat, Chat) ? this : this with { Chat = chat };
    }

    /// <summary>Replace a line at the given index (used only for in-place edits if needed).</summary>
    public HarborUiState SetLine(int index, ChatRole role, string text)
    {
        var next = Chat.SetLine(index, role, text);
        return ReferenceEquals(next, Chat) ? this : this with { Chat = next };
    }

    /// <summary>Return a snapshot with the editable input model replaced.</summary>
    public HarborUiState SetInput(InputModel input) => this with { Workspace = Workspace.SetInput(input) };

    /// <summary>Return a snapshot with the keyboard focus replaced.</summary>
    public HarborUiState SetFocus(FocusMode focus) => this with { Workspace = Workspace.SetFocus(focus) };

    /// <summary>
    ///     Return a snapshot with the transcript, live message, input, and scroll
    ///     state cleared. Session chrome (model/provider/agent/cost/status) is
    ///     preserved so a clear-screen does not wipe the active session identity.
    /// </summary>
    public HarborUiState ClearTranscript()
    {
        var chat = Chat;
        return this with
        {
            Chat = ChatDomainState.Empty with
            {
                Status = chat.IsAgentRunning ? "running" : "idle",
                Cost = chat.Cost,
                Model = chat.Model,
                Provider = chat.Provider,
                AgentName = chat.AgentName,
                IsAgentRunning = chat.IsAgentRunning,
                WasRunning = chat.WasRunning,
                // A clear-screen drops what was said, not what happened to the
                // run: the status the reducer decided survives it (#687).
                SessionStatus = chat.SessionStatus,
                Sessions = chat.Sessions,
                ActiveSessionId = chat.ActiveSessionId,
                IsLoading = chat.IsLoading,
                // Diagnostics are workspace chrome, not transcript: a
                // clear-screen drops what was said, not what is broken (#674).
                Diagnostics = chat.Diagnostics,
                // The open tabs are workspace chrome, not transcript: a
                // clear-screen must not close them (#388).
                TabStrip = chat.TabStrip,
                // The question form is transcript state: clear-screen drops it
                // with the lines (#2627).
                QuestionForm = QuestionFormState.Empty
            },
            Ui = Ui with
            {
                ScrollOffset = 0,
                TotalLines = 0,
                ViewportLines = 0
            },
            Workspace = Workspace with
            {
                Input = InputModel.Empty
            }
        };
    }

    /// <summary>Return a snapshot with the history scroll offset clamped to valid range.</summary>
    public HarborUiState SetScroll(int offset)
    {
        var next = Ui.SetScroll(offset);
        return ReferenceEquals(next, Ui) ? this : this with { Ui = next };
    }
}
