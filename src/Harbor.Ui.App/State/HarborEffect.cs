using Harbor.Abstractions.Models.Identifiers;
using Harbor.Ipc;

using Harbor.Ui.Framework.State;
namespace Harbor.Ui.App.State;

/// <summary>
///     Declarative UI-driven side-effect. Renderers never call <c>IAgent</c>
///     directly; instead they emit effects that the host executes. This keeps the
///     renderer decoupled from the Application layer (per the decoupling contract).
/// </summary>
public abstract record HarborEffect
{
    /// <summary>No-op effect (identity).</summary>
    public sealed record None : HarborEffect;

    /// <summary>Shared no-op instance for reducers that return no host effect.</summary>
    public static readonly HarborEffect NoneInstance = new None();

    /// <summary>Submit a user prompt to the agent.</summary>
    /// <param name="Text">The raw prompt text.</param>
    public sealed record PromptAgent(string Text) : HarborEffect;

    /// <summary>Invoke a slash command handler with the raw <c>/command</c> text.</summary>
    /// <param name="Command">The full slash command (including the leading slash).</param>
    public sealed record RunSlash(string Command) : HarborEffect;

    /// <summary>Cancel the running agent and wait for idle.</summary>
    public sealed record AbortAgent : HarborEffect;

    /// <summary>Leave the interactive loop.</summary>
    public sealed record QuitApp : HarborEffect;

    /// <summary>
    ///     Make a session the active one — the tab-strip's "activate" contract
    ///     (#388). The host routes it to the existing session-switch path
    ///     (<c>ISessionManager.OpenSessionAsync</c>); the reducer itself never
    ///     resolves DI, it only asks (see <see cref="HarborChatReducer.ActivateTab" />).
    ///     Pure state-only hosts that never switch sessions may ignore it.
    /// </summary>
    /// <param name="SessionId">The session the host must open.</param>
    public sealed record ActivateSession(SessionId SessionId) : HarborEffect;

    /// <summary>
    ///     Ask the host to open or switch a session — the tab-strip's "open tab"
    ///     contract (#389, raised by <see cref="ChatAction.OpenTab" />).
    ///     Deliberately argument-free: <i>which</i> session to open is a picker
    ///     decision the reducer cannot make, so it only asks and the host answers
    ///     with its own switch UI. Hosts with no picker wired may ignore it —
    ///     same contract as <see cref="ActivateSession" />.
    /// </summary>
    public sealed record RequestOpenSession : HarborEffect;

    /// <summary>
    ///     Start one dictation session for the composer (ADR-088 S7). Emitted by
    ///     <see cref="Harbor.Ui.App.Composer.ComposerReducer"/> when the state
    ///     transitions idle -> listening; the host/controller owns the speech
    ///     backend and a host without dictation wiring ignores it.
    /// </summary>
    public sealed record StartDictation : HarborEffect;

    /// <summary>
    ///     Stop the active dictation session (ADR-088 S7); the backend may still
    ///     deliver a final transcript that <see cref="Harbor.Ui.App.Composer.ComposerReducer"/>
    ///     commits once.
    /// </summary>
    public sealed record StopDictation : HarborEffect;

    /// <summary>Reply to one pending remote approval request through the interaction role.</summary>
    public sealed record RespondApproval(ApprovalReply Reply) : HarborEffect;

    /// <summary>Reply to one pending remote question batch through the interaction role.</summary>
    public sealed record RespondQuestion(QuestionReply Reply) : HarborEffect;
}

/// <summary>Harbor reducer helpers that pair a state with the no-op effect.</summary>
public static class HarborEffects
{
    /// <summary>A transition that only changes state (no host effect).</summary>
    public static ReduceResult<HarborUiState, HarborEffect> NoOp(HarborUiState state) =>
        new ReduceResult<HarborUiState, HarborEffect>(state, HarborEffect.NoneInstance);
}
