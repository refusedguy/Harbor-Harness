using System.Collections.Immutable;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.State;
namespace Harbor.Tui.CellForge;

/// <summary>
///     Single-slot memo for <see cref="SideBarProjection.ProjectFromStore"/>
///     (issue #466).
///     <para>
///         The projection walks <c>HarborUiState.Chat.Sessions</c> to find the active
///         session and then copies the whole list into a fresh array. Both are
///         pure functions of the sidebar inputs, and a text delta changes none
///         of them — yet the projection ran on every notification, so a
///         200-session store paid a 200-compare scan plus a 200-element array
///         copy per token. The cache answers from the previous instance while
///         the fingerprint matches.
///     </para>
///     <para>
///         The fingerprint is deliberately wider than (Sessions,
///         ActiveSessionId): the projected <see cref="SideBarState"/> also
///         carries model, token counts and cost, and those DO move on a
///         <c>StepFinishEvent</c>. Caching on the session pair alone would pin
///         a stale cost line. Since #674 the DIAGNOSTICS section counts the
///         core's language-server rows, so the fingerprint carries the
///         diagnostics snapshot too: without it the section would go on
///         reporting whatever it first counted, and a count that cannot change
///         is the same lie as a hardcoded zero wearing a live-looking shape.
///         The session list compares by reference — the
///         immutable array is never mutated in place, so a fresh instance can
///         only mean a change and the same instance proves there was none — and
///         the scalars compare by value. Anything less specific re-projects,
///         which is correct but slower; it can never skip a real change.
///     </para>
///     <para>
///         Not thread-safe by design — the frame that owns the sidebar also owns
///         this cache, so it is only ever touched from the render thread.
///     </para>
/// </summary>
public sealed class SideBarProjectionCache
{
    private bool _has;
    private ImmutableArray<SessionInfo> _sessions;
    private SessionId? _activeSessionId;
    private string? _model;
    private string? _agent;
    private ImmutableArray<ChatLine> _lines;
    private ImmutableArray<ToolCallSnapshot> _toolCalls;
    private CostSnapshot _cost;
    private ImmutableArray<DiagnosticIssue> _diagnostics;
    private SideBarState? _state;

    /// <summary>Projections actually computed (cache misses) since construction.</summary>
    public int MissCount { get; private set; }

    /// <summary>
    ///     Reference-equal-or-ordinal-equal, allocation-free. The store hands
    ///     out a fresh <see cref="SessionId" /> / model string whenever a
    ///     session sync re-seeds them, so reference identity alone would miss
    ///     on inputs the sidebar renders identically. Deliberately NOT
    ///     <see cref="SessionId" />'s structural <c>Equals</c>: the ValueObject
    ///     base walks a <c>yield</c> iterator, which would put two allocations
    ///     per comparison back on the per-frame path this cache exists to
    ///     protect. <see cref="SessionId" /> has exactly one equality component
    ///     (its string), so ordinal string equality is the same answer.
    /// </summary>
    internal static bool SameId(SessionId? a, SessionId? b) =>
        ReferenceEquals(a, b)
        || (a is not null && b is not null && string.Equals(a.Value, b.Value, StringComparison.Ordinal));

    /// <summary>Same contract as <see cref="SameId" />, for the model string.</summary>
    internal static bool SameText(string? a, string? b) =>
        ReferenceEquals(a, b) || string.Equals(a, b, StringComparison.Ordinal);

    /// <summary>
    ///     The cached projection when <paramref name="state" /> carries the same
    ///     sidebar inputs, otherwise <c>false</c>.
    /// </summary>
    public bool TryGet(HarborUiState state, out SideBarState projected)
    {
        if (_has
            && _sessions.Equals(state.Chat.Sessions)
            && SameId(_activeSessionId, state.Chat.ActiveSessionId)
            && SameText(_model, state.Chat.Model)
            && SameText(_agent, state.Chat.AgentName)
            && _lines.Equals(state.Chat.Lines)
            && _toolCalls.Equals(state.Chat.ToolCalls)
            && _cost == state.Chat.Cost
            && _diagnostics.Equals(state.Chat.Diagnostics))
        {
            projected = _state!;
            return true;
        }

        projected = SideBarState.Empty;
        return false;
    }

    /// <summary>Memoize <paramref name="projected" /> for <paramref name="state" />.</summary>
    public void Store(HarborUiState state, SideBarState projected)
    {
        _has = true;
        _sessions = state.Chat.Sessions;
        _activeSessionId = state.Chat.ActiveSessionId;
        _model = state.Chat.Model;
        _agent = state.Chat.AgentName;
        _lines = state.Chat.Lines;
        _toolCalls = state.Chat.ToolCalls;
        _cost = state.Chat.Cost;
        _diagnostics = state.Chat.Diagnostics;
        _state = projected;
        MissCount++;
    }
}
