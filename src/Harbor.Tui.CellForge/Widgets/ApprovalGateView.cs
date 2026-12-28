using System.Text;
using Harbor.Tui.CellForge.Layout;
using Harbor.Ui.App.State;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Interactive permission card in the chat timeline: shows which tool wants
/// approval, what it targets, and the key bindings. Painted as a pending gate;
/// after a decision the hint row is replaced with a colored stamp so the
/// history keeps an audit trail (height stays identical — layout never jumps).
/// State lives in the renderer-neutral <see cref="ApprovalGateState" /> slice
/// (ADR-088 S8); this widget is a layout/paint/hit/key adapter over it.
/// </summary>
public sealed class ApprovalGateView : IChatBlock, IFocusTarget
{
    private readonly ApprovalComponent _component = new();
    private readonly ApprovalStyleResolver _styleResolver = new();
    private CellLayout<ApprovalAction>? _paintedLayout;
    private Rect _paintedRect;

    internal int LayoutBuildsForTests => _component.LayoutBuilds;

    private readonly Func<ApprovalGateState>? _getState;
    private readonly Action<ApprovalGateState>? _setState;
    private ApprovalGateState _local;

    private ApprovalGateState Current => _getState?.Invoke() ?? _local;

    /// <summary>Stable router id — unique per gate instance, suffixed with the tool name.</summary>
    public string Id => Current.Id;

    public void OnFocusChanged(bool focused)
    {
        ApprovalGateState current = Current;
        if (current.IsPending && current.Focused != focused)
        {
            Commit(current.WithFocused(focused));
        }
    }

    /// <summary>Standalone gate: the widget owns a private state snapshot.</summary>
    public ApprovalGateView(string toolName, string detail, string? invocationId = null, int generation = 1)
        : this(ApprovalGateFactory.Create(toolName, detail, invocationId, generation), null, null)
    {
    }

    /// <summary>
    ///     Store/controller-backed gate: <paramref name="getState" /> reads the
    ///     current slice snapshot and <paramref name="setState" /> publishes every
    ///     transition to the controller.
    /// </summary>
    public ApprovalGateView(
        ApprovalGateState initialState,
        Func<ApprovalGateState>? getState,
        Action<ApprovalGateState>? setState)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(initialState);
        _local = initialState;
        _getState = getState;
        _setState = setState;
    }

    private void Commit(ApprovalGateState next)
    {
        if (_setState is not null)
        {
            _setState(next);
        }
        else
        {
            _local = next;
        }
    }

    public string Kind => "approval";

    public bool IsStreamContinuation => false;

    public int BudgetBytes
    {
        get
        {
            ApprovalGateState state = Current;
            return 128 + ((state.ToolName.Length + state.Detail.Length) * 2);
        }
    }

    /// <summary>Tool requesting approval (header line and audit stamp).</summary>
    public string ToolName => Current.ToolName;

    public bool IsPending => Current.IsPending;

    public ApprovalChoice Decision => Current.Decision;

    /// <summary>Reason attached to a deny decision (empty for a plain deny).</summary>
    public string RejectReason => Current.RejectReason;

    /// <summary>True while the inline one-line deny-reason input owns the keyboard.</summary>
    public bool IsEditingReason => Current.EditingReason;

    /// <summary>
    ///     PR4 identity binding carried from the <c>PermissionRequest</c>: the
    ///     tool-call id this gate asks approval for. <see langword="null" />
    ///     marks a legacy gate (e.g. a mid-execution <c>ToolContext.Ask</c>)
    ///     that resolves via the gate-only path.
    /// </summary>
    public string? InvocationId => Current.InvocationId;

    /// <summary>PR4 1-based approval attempt; meaningful only when <see cref="InvocationId" /> is set.</summary>
    public int Generation => Current.Generation;

    /// <summary>
    /// Frame tick the pending-state warn glow started from, or -1 when no
    /// pulse is active. Drives a silent soft blink of the header toward
    /// <see cref="ChatPalette.Warning" /> — pure function of (birth, now).
    /// </summary>
    public long PulseBirthTick { get; private set; } = -1;

    private long _pulseBirthMs = -1;

    /// <summary>Wall-clock birth of the warn pulse (-1 when not armed).</summary>
    internal long PulseBirthMs => _pulseBirthMs;

    private bool HasPulse => PulseBirthTick >= 0 || _pulseBirthMs >= 0;

    /// <summary>Starts the warn-glow pulse (first call wins); cleared on decision.</summary>
    public void BeginWarnPulse(long birthTick)
    {
        if (!HasPulse && IsPending)
        {
            PulseBirthTick = birthTick;
            _pulseBirthMs = PanelFx.TicksToMs(birthTick);
        }
    }

    /// <summary>Starts the warn-glow pulse on the wall-clock timeline (first call wins).</summary>
    internal void BeginWarnPulseMs(long birthMs)
    {
        if (!HasPulse && IsPending)
        {
            PulseBirthTick = 0;
            _pulseBirthMs = birthMs;
        }
    }

    /// <summary>
    /// Raised exactly once, on the render/input thread that called
    /// <see cref="HandleKey" />, when a decision is recorded. Hosts use it
    /// to wake awaiting prompt continuations (e.g. the permission asker).
    /// </summary>
    public event EventHandler? DecisionRecorded;

    private void ClearPulse()
    {
        PulseBirthTick = -1;
        _pulseBirthMs = -1;
    }

    /// <summary>
    /// Record a decision programmatically — the click-to-decide and host-side
    /// path (<see cref="HandleKey" /> funnels through here too). Returns false
    /// when the gate is already resolved; a decision is one-shot by contract.
    /// </summary>
    public bool TryDecide(ApprovalChoice choice) => TryDecideCore(choice, null);

    /// <summary>Denies the gate with a user-supplied reason (one-shot).</summary>
    public bool TryDenyWithReason(string? reason) => TryDecideCore(ApprovalChoice.Deny, reason);

    private bool TryDecideCore(ApprovalChoice choice, string? reason)
    {
        ApprovalGateState current = Current;
        if (!current.IsPending || choice == ApprovalChoice.None)
        {
            return false;
        }

        ApprovalGateState next = current.Decide(choice, reason);
        Commit(next);
        ClearPulse();
        DecisionRecorded?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Enters the inline deny-reason input (one line on the hint row).</summary>
    public bool BeginReasonEntry()
    {
        ApprovalGateState current = Current;
        if (!current.IsPending || current.EditingReason)
        {
            return false;
        }

        Commit(current.BeginReasonEntry());
        return true;
    }

    public IReadOnlyList<string> WrappedDetail(int width)
    {
        CellLayout<ApprovalAction> layout = LayoutFor(width);
        var lines = new List<string>(Math.Max(0, layout.Height - 2));
        for (int i = 0; i < layout.Spans.Count; i++)
        {
            CellTextSpan span = layout.Spans[i];
            if (span.X == ApprovalComponent.LeftPad && span.Y >= 1 && span.Y < layout.Height - 1)
            {
                lines.Add(span.Text);
            }
        }

        return lines;
    }

    /// <summary>
    /// Height: header row + wrapped detail rows + hint/stamp row — identical
    /// pending and resolved so a repaint never shifts timeline slots.
    /// </summary>
    public BlockMeasure Measure(int width) => BlockMeasure.Exact(LayoutFor(width).Height);

    /// <summary>Off-screen height estimate: layout-derived and width-keyed (#481).</summary>
    public int CheapEstimate(int width) => LayoutFor(width).Height;

    public void Paint(in BlockPaintContext ctx)
    {
        int inner = Math.Max(0, ctx.Rect.Width - ApprovalComponent.LeftPad);
        if (inner == 0 || ctx.Rect.Height <= 0)
        {
            return;
        }

        ApprovalGateState state = Current;
        bool pending = state.IsPending;
        if (!pending)
        {
            ClearPulse();
        }

        CellLayout<ApprovalAction> layout = _component.Layout(new ApprovalProps(state), ctx.Rect.Width);
        _paintedLayout = layout;
        _paintedRect = ctx.Rect;

        long nowMs = PanelFx.ResolveNowMs(ctx.NowMs, ctx.Tick);
        long birthMs = _pulseBirthMs >= 0 ? _pulseBirthMs : PanelFx.TicksToMs(PulseBirthTick);
        _styleResolver.Set(pending, birthMs, nowMs);
        layout.Paint(ctx.Buffer, ctx.Rect, _styleResolver);
    }

    public string RawText()
    {
        ApprovalGateState state = Current;
        var sb = new System.Text.StringBuilder(ApprovalComponent.HeaderLabel.Length + state.ToolName.Length + state.Detail.Length + 32);
        sb.Append(ApprovalComponent.HeaderLabel).Append(" · ").AppendLine(state.ToolName);
        if (state.Detail.Length > 0)
        {
            sb.AppendLine(state.Detail);
        }

        sb.Append(!state.IsPending
            ? state.Decision switch
            {
                ApprovalChoice.Approve => "approved",
                ApprovalChoice.Deny => state.RejectReason.Length > 0 ? "denied: " + state.RejectReason : "denied",
                _ => "approved (always)",
            }
            : state.EditingReason ? "deny reason: " + state.ReasonInput : ApprovalComponent.HintLine);
        return sb.ToString();
    }

    /// <summary>
    /// Route one key event. Handles press/repeat only and only while pending:
    /// y/Enter approve, n/Escape deny, a always-allow, e enters deny-reason
    /// entry. Bindings are case-folded and modifier-exact; reason entry types
    /// text until Enter submits or Escape cancels.
    /// </summary>
    public bool HandleKey(in KeyEvent key)
    {
        ApprovalGateState state = Current;
        if (!state.IsPending || (key.EventType != KeyEventType.Press && key.EventType != KeyEventType.Repeat))
        {
            return false;
        }

        if (state.EditingReason)
        {
            return HandleReasonKey(key);
        }

        if (!key.Modifiers.IsUnmodified())
        {
            return false;
        }

        KeyEvent matchKey = key.Key == KeyCode.Char
            ? KeyEvent.Char(Rune.ToUpperInvariant(key.Character))
            : key;

        return ApprovalComponent.PendingKeys.TryMatch(matchKey, out ApprovalAction action) && ApplyAction(action);
    }

    private bool ApplyAction(ApprovalAction action) => action switch
    {
        ApprovalAction.Approve => TryDecide(ApprovalChoice.Approve),
        ApprovalAction.Deny => TryDecide(ApprovalChoice.Deny),
        ApprovalAction.AlwaysAllow => TryDecide(ApprovalChoice.AlwaysAllow),
        ApprovalAction.BeginDenyReason => BeginReasonEntry(),
        _ => false,
    };

    private bool HandleReasonKey(in KeyEvent key)
    {
        ApprovalGateState state = Current;
        if (ApprovalComponent.ReasonKeys.TryMatch(key, out ApprovalAction action))
        {
            switch (action)
            {
                case ApprovalAction.CancelReason:
                    Commit(state.CancelReasonEntry());
                    return true;

                case ApprovalAction.SubmitReason:
                    return TryDenyWithReason(state.ReasonInput);

                case ApprovalAction.BackspaceReason:
                    if (state.ReasonInput.Length > 0)
                    {
                        Commit(state.BackspaceReason());
                    }

                    return true;
            }
        }

        if (key.Key == KeyCode.Char
            && (key.Modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Meta)) == 0
            && !char.IsControl((char)key.Character.Value))
        {
            Commit(state.AppendReason(key.Character.ToString()));
        }

        return true;
    }

    private CellLayout<ApprovalAction> LayoutFor(int width) =>
        _component.Layout(new ApprovalProps(Current), Math.Max(8, width));

    private bool TryHitAction(int col, int row, out ApprovalAction action)
    {
        action = default;
        if (_paintedLayout is not { } layout)
        {
            return false;
        }

        return layout.TryHit(col - _paintedRect.X, row - _paintedRect.Y, out action);
    }

    /// <summary>
    /// Maps a mouse click to an approval choice through the layout's hit
    /// regions: only the hint-row button zones of a PENDING gate respond.
    /// </summary>
    public ApprovalChoice? TryHitDecision(int col, int row)
    {
        if (!Current.IsPending || !TryHitAction(col, row, out ApprovalAction action))
        {
            return null;
        }

        return action switch
        {
            ApprovalAction.Approve => ApprovalChoice.Approve,
            ApprovalAction.Deny => ApprovalChoice.Deny,
            ApprovalAction.AlwaysAllow => ApprovalChoice.AlwaysAllow,
            _ => null,
        };
    }

    /// <summary>True when the click lands on the <c>[e] deny with reason</c> zone.</summary>
    public bool TryHitDenyReason(int col, int row)
    {
        if (!Current.IsPending || !TryHitAction(col, row, out ApprovalAction action))
        {
            return false;
        }

        return action == ApprovalAction.BeginDenyReason;
    }
}
