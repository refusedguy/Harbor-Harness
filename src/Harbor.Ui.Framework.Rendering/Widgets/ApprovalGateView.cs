using System.Text;
using Harbor.Ui.Framework.Rendering.Input;
using Harbor.Ui.Framework.Rendering;

namespace Harbor.Ui.Framework.Rendering.Widgets;

/// <summary>User decision produced by an <see cref="ApprovalGateView" /> gate.</summary>
public enum ApprovalChoice : byte
{
    /// <summary>Still waiting.</summary>
    None = 0,
    Approve,
    Deny,
    /// <summary>Approve AND remember for this run (host decides the scope).</summary>
    AlwaysAllow,
}

/// <summary>
/// Interactive permission card in the chat timeline: shows which tool wants
/// approval, what it targets, and the key bindings. Painted as a pending gate;
/// after a decision the hint row is replaced with a colored stamp so the
/// history keeps an audit trail (height stays identical — layout never jumps).
/// Blocks stay paint-only in this renderer, so decisions are made by the host
/// frame loop calling <see cref="HandleKey" /> first while the gate is focused.
/// Implements <see cref="IFocusTarget" /> so the host <c>FocusRouter</c> can
/// traverse it via Tab and hosts render a visible keyboard-focus rail.
/// </summary>
public sealed class ApprovalGateView : IChatBlock, IFocusTarget
{
    private const string HeaderLabel = "⚠ permission required";
    private const string HintLine = "[y] approve   [n] deny   [a] always allow   [e] deny with reason";
    private const int LeftPad = 2;

    // #3432: opaque action ids, owned here. The KeyContext never names a
    // decision. It only maps a gesture to one of these strings.
    private const string ActionApprove = "approve";
    private const string ActionDeny = "deny";
    private const string ActionAlways = "always";
    private const string ActionDenyWithReason = "deny-with-reason";

    private readonly string _detailText;
    private List<string> _wrapped = [];
    private int _wrappedWidth = -1;
    private (int Start, int End)[]? _hintSpans;

    private bool _focused;
    private bool _editingReason;
    private string _reasonInput = string.Empty;

    // #3432: the gate's five gestures live in one declarative context. Uppercase
    // runes keep the y/n/a bindings case-insensitive (the old switch upper-cased
    // the pressed rune before deciding). Render-thread owned, like the primitive.
    private readonly KeyContext _approvalContext = BuildApprovalContext();

    private static KeyContext BuildApprovalContext()
    {
        var ctx = new KeyContext("approval");
        ctx.Bind(KeyGesture.ForChar('Y'), ActionApprove);
        ctx.Bind(KeyGesture.ForChar('N'), ActionDeny);
        ctx.Bind(KeyGesture.ForChar('A'), ActionAlways);
        ctx.Bind(KeyGesture.ForChar('E'), ActionDenyWithReason);
        ctx.Bind(KeyGesture.ForKey(KeyCode.Enter), ActionApprove);
        ctx.Bind(KeyGesture.ForKey(KeyCode.Escape), ActionDeny);
        return ctx;
    }

    // Instance-unique id source: tool names collide when two prompts for the
    // same tool queue up (hotfix — router ids must not overwrite each other).
    private static long _nextId;
    private readonly long _id = Interlocked.Increment(ref _nextId);

    /// <summary>Stable router id — unique per gate instance, suffixed with the tool name.</summary>
    public string Id => $"approval:{_id}:{ToolName}";

    public void OnFocusChanged(bool focused) => _focused = focused;

    /// <summary>
    /// Screen-space clip rect from the most recent <see cref="Paint" /> pass.
    /// Lets hosts hit-test mouse clicks against the card without a layout pass;
    /// harmless staleness until the next frame.
    /// </summary>
    internal Rect? LastPaintRect { get; private set; }

    public ApprovalGateView(string toolName, string detail, string? invocationId = null, int generation = 1)
    {
        ToolName = SafeTool(toolName);
        _detailText = Harbor.Abstractions.Extensions.TerminalTextSanitizer.Sanitize(detail).Trim();
        Decision = ApprovalChoice.None;
        InvocationId = invocationId;
        Generation = generation;
    }

    public string Kind => "approval";

    public bool IsStreamContinuation => false;

    public int BudgetBytes => 128 + ((ToolName.Length + _detailText.Length) * 2);

    /// <summary>Tool requesting approval (header line and audit stamp).</summary>
    public string ToolName { get; }

    public bool IsPending => Decision == ApprovalChoice.None;

    public ApprovalChoice Decision { get; private set; }

    /// <summary>Reason attached to a deny decision (empty for a plain deny).</summary>
    public string RejectReason { get; private set; } = string.Empty;

    /// <summary>True while the inline one-line deny-reason input owns the keyboard.</summary>
    public bool IsEditingReason => _editingReason;

    /// <summary>
    ///     PR4 identity binding carried from the <c>PermissionRequest</c>: the
    ///     tool-call id this gate asks approval for. <see langword="null" />
    ///     marks a legacy gate (e.g. a mid-execution <c>ToolContext.Ask</c>)
    ///     that resolves via the gate-only path.
    /// </summary>
    public string? InvocationId { get; }

    /// <summary>PR4 1-based approval attempt; meaningful only when <see cref="InvocationId" /> is set.</summary>
    public int Generation { get; }

    /// <summary>
    /// Frame tick the pending-state warn glow started from, or -1 when no
    /// pulse is active. Drives a silent soft blink of the header toward
    /// <see cref="ChatPalette.Warning" /> — pure function of (birth, now).
    /// </summary>
    public long PulseBirthTick { get; private set; } = -1;

    private long _pulseBirthMs = -1;

    /// <summary>Wall-clock birth of the warn pulse (-1 when not armed).</summary>
    internal long PulseBirthMs => _pulseBirthMs;

    /// <summary>True while a pending gate carries an armed warn-glow pulse.</summary>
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

    private void Decide(ApprovalChoice choice, string? reason = null)
    {
        Decision = choice;
        if (choice == ApprovalChoice.Deny && !string.IsNullOrWhiteSpace(reason))
        {
            RejectReason = reason.Trim();
        }

        _editingReason = false;
        _reasonInput = string.Empty;
        PulseBirthTick = -1; // gate is stamped — glow off
        _pulseBirthMs = -1;
        DecisionRecorded?.Invoke(this, EventArgs.Empty);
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
        if (!IsPending || choice == ApprovalChoice.None)
        {
            return false;
        }

        Decide(choice, reason);
        return true;
    }

    /// <summary>Enters the inline deny-reason input (one line on the hint row).</summary>
    public bool BeginReasonEntry()
    {
        if (!IsPending || _editingReason)
        {
            return false;
        }

        _editingReason = true;
        _reasonInput = string.Empty;
        return true;
    }

    public IReadOnlyList<string> WrappedDetail(int width)
    {
        EnsureWrapped(Math.Max(8, width));
        return _wrapped;
    }

    /// <summary>
    /// Height: header row + wrapped detail rows + hint/stamp row — identical
    /// pending and resolved so a repaint never shifts timeline slots.
    /// </summary>
    public BlockMeasure Measure(int width)
    {
        int w = Math.Max(8, width);
        EnsureWrapped(w);
        return BlockMeasure.Exact(_wrapped.Count + 2);
    }

    /// <summary>
    /// Off-screen height estimate for the timeline layout cache. Must agree with
    /// <see cref="Measure"/> at the same width, so the wrap cache is refreshed
    /// through <see cref="EnsureWrapped"/> first (#481): reading <c>_wrapped</c>
    /// bare returned the previous width's line count after a resize, which made
    /// the cached slot height disagree with the painted body and overlap rows.
    /// </summary>
    public int CheapEstimate(int width)
    {
        int w = Math.Max(8, width);
        EnsureWrapped(w);
        return Math.Max(3, _wrapped.Count + 2);
    }

    public void Paint(in BlockPaintContext ctx)
    {
        var buffer = ctx.Buffer;
        int inner = Math.Max(0, ctx.Rect.Width - LeftPad);
        if (inner == 0 || ctx.Rect.Height <= 0)
        {
            return;
        }

        // Registered for click-to-decide hit-testing (mouse routing is host-side).
        LastPaintRect = ctx.Rect;

        // Header — warning accent until decided, dim once stamped. While the
        // pulse is active, glow amount oscillates the accent between full
        // warning and a dimmed blend (HDS warn-glow), a pure function of time.
        // The tone formula lives in PanelFx.WarnToneMs — shared with the
        // post-render glow ledger so the bloom targets exactly this accent.
        long nowMs = PanelFx.ResolveNowMs(ctx.NowMs, ctx.Tick);
        CellStyle headerStyle = IsPending
            ? PanelFx.WarnToneMs(_pulseBirthMs >= 0 ? _pulseBirthMs : PanelFx.TicksToMs(PulseBirthTick), nowMs)
            : ChatPalette.Dim;

        // Keyboard-focus rail (HDS §Accessibility): accent caret in column 0
        // while this gate is the routed target — visible without a mouse.
        string focusRail = _focused && IsPending ? "▸" : string.Empty;
        buffer.SetText(ctx.Rect.X, ctx.Rect.Y,
            Harbor.Abstractions.Extensions.StringTruncation.Truncate(focusRail + HeaderLabel + " · " + ToolName, ctx.Rect.Width, string.Empty), headerStyle);

        // Detail body, wrapped to the clip rect, plain tool-args tone.
        EnsureWrapped(inner);
        for (int i = 0; i < _wrapped.Count && 1 + i < ctx.Rect.Height; i++)
        {
            buffer.SetText(ctx.Rect.X + LeftPad, ctx.Rect.Y + 1 + i, _wrapped[i], ChatPalette.ToolArgs);
        }

        // Hints while pending, decision stamp after — same slot either way.
        int lastRow = ctx.Rect.Y + _wrapped.Count + 1;
        if (!ctx.Rect.Contains(ctx.Rect.X, lastRow))
        {
            return;
        }

        if (IsPending)
        {
            string hint = _editingReason
                ? "deny reason: " + _reasonInput + "_"
                : HintLine;
            CellStyle hintStyle = _editingReason ? new CellStyle(ChatPalette.Warning) : ChatPalette.Dim;
            buffer.SetText(ctx.Rect.X, lastRow, Harbor.Abstractions.Extensions.StringTruncation.Truncate(hint, ctx.Rect.Width, string.Empty), hintStyle);
            PaintRail(buffer, ctx.Rect, _wrapped.Count + 2, headerStyle);
            return;
        }

        (string stamp, CellStyle style) = Decision switch
        {
            ApprovalChoice.Approve => ("✓ approved", ChatPalette.ToolOk),
            ApprovalChoice.Deny => (RejectReason.Length > 0 ? "✗ denied · " + RejectReason : "✗ denied", ChatPalette.ToolError),
            _ => ("✓ approved (always)", new CellStyle(ChatPalette.SystemToken)),
        };
        buffer.SetText(ctx.Rect.X, lastRow, Harbor.Abstractions.Extensions.StringTruncation.Truncate(stamp, ctx.Rect.Width, string.Empty), style);
        PaintRail(buffer, ctx.Rect, _wrapped.Count + 2, style);
    }

    /// <summary>Warning/decision rail on the card's right edge — same height, no layout growth.</summary>
    private static void PaintRail(ScreenBuffer buffer, Rect rect, int rows, CellStyle style)
    {
        if (rect.Width < 2 || rows <= 0)
        {
            return;
        }

        int x = rect.Right - 1;
        int limit = Math.Min(rows, rect.Height);
        var rail = new Rune('▎');
        for (int y = 0; y < limit; y++)
        {
            buffer.SetRune(x, rect.Y + y, rail, in style);
        }
    }

    public string RawText()
    {
        var sb = new System.Text.StringBuilder(HeaderLabel.Length + ToolName.Length + _detailText.Length + 32);
        sb.Append(HeaderLabel).Append(" · ").AppendLine(ToolName);
        if (_detailText.Length > 0)
        {
            sb.AppendLine(_detailText);
        }

        sb.Append(IsPending
            ? (_editingReason ? "deny reason: " + _reasonInput : HintLine)
            : Decision switch
            {
                ApprovalChoice.Approve => "approved",
                ApprovalChoice.Deny => RejectReason.Length > 0 ? "denied: " + RejectReason : "denied",
                _ => "approved (always)",
            });
        return sb.ToString();
    }

    /// <summary>
    /// Route one key event. Handles press/repeat only, no modifiers, and only
    /// while pending: y/Enter approve, n/Escape deny, a always-allow. The
    /// gesture-to-decision map lives in the gate's <c>approval</c> KeyContext;
    /// this method only matches, translates the opaque action id and records the
    /// one-shot decision. Returns true when the key was consumed (the caller
    /// suppresses composer routing).
    /// </summary>
    public bool HandleKey(in KeyEvent key)
    {
        if (!IsPending || (key.EventType != KeyEventType.Press && key.EventType != KeyEventType.Repeat))
        {
            return false;
        }

        if (_editingReason)
        {
            return HandleReasonKey(key);
        }

        if (!key.Modifiers.IsUnmodified())
        {
            return false;
        }

        // Bindings are case-exact; normalize the printable rune so the five
        // gestures keep the old case-insensitive y/n/a behavior.
        KeyEvent matchKey = key.Key == KeyCode.Char
            ? KeyEvent.Char(Rune.ToUpperInvariant(key.Character))
            : key;

        if (!_approvalContext.TryMatch(matchKey, out var hit) || hit.IsNoAction)
        {
            return false;
        }

        if (hit.ActionId == ActionDenyWithReason)
        {
            return BeginReasonEntry();
        }

        ApprovalChoice choice = hit.ActionId switch
        {
            ActionApprove => ApprovalChoice.Approve,
            ActionDeny => ApprovalChoice.Deny,
            ActionAlways => ApprovalChoice.AlwaysAllow,
            _ => ApprovalChoice.None,
        };

        return choice != ApprovalChoice.None && TryDecide(choice);
    }

    private bool HandleReasonKey(in KeyEvent key)
    {
        switch (key.Key)
        {
            case KeyCode.Escape:
                _editingReason = false;
                _reasonInput = string.Empty;
                return true;

            case KeyCode.Enter:
                return TryDenyWithReason(_reasonInput);

            case KeyCode.Backspace:
                if (_reasonInput.Length > 0)
                {
                    _reasonInput = _reasonInput[..^1];
                }

                return true;

            default:
                if (key.Key == KeyCode.Char
                    && (key.Modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Meta)) == 0
                    && !char.IsControl((char)key.Character.Value))
                {
                    _reasonInput += key.Character.ToString();
                }

                return true;
        }
    }

    /// <summary>
    /// Maps a mouse click to an approval choice: only the hint-row button
    /// spans of a PENDING gate respond, and only while its last painted rect
    /// is known. Returns null when the click lands outside any zone.
    /// </summary>
    public ApprovalChoice? TryHitDecision(int col, int row)
    {
        if (!IsPending || LastPaintRect is not { } rect)
        {
            return null;
        }

        int hintRow = rect.Y + _wrapped.Count + 1;
        if (row != hintRow || !rect.Contains(rect.X, hintRow))
        {
            return null;
        }

        int relCol = col - rect.X;
        EnsureHintSpans();
        var spans = _hintSpans!;
        for (int i = 0; i < 3 && i < spans.Length; i++)
        {
            if (relCol >= spans[i].Start && relCol < spans[i].End)
            {
                return (ApprovalChoice)(i + 1); // enum order: Approve, Deny, AlwaysAllow
            }
        }

        return null;
    }

    /// <summary>True when the click lands on the <c>[e] deny with reason</c> zone.</summary>
    public bool TryHitDenyReason(int col, int row)
    {
        if (!IsPending || LastPaintRect is not { } rect)
        {
            return false;
        }

        int hintRow = rect.Y + _wrapped.Count + 1;
        if (row != hintRow || !rect.Contains(rect.X, hintRow))
        {
            return false;
        }

        int relCol = col - rect.X;
        if (relCol < 0 || relCol >= rect.Width)
        {
            return false;
        }

        EnsureHintSpans();
        var spans = _hintSpans!;
        return _editingReason || (spans.Length > 3 && relCol >= spans[3].Start && relCol < spans[3].End);
    }

    /// <summary>
    /// Column spans of the "[y] …", "[n] …", "[a] …", "[e] …" zones inside
    /// <see cref="HintLine" /> — located by the bracket markers so label edits
    /// cannot desync the hit map. Zone i runs from its '[' to the next zone's
    /// '[' (the separating gap belongs to no button).
    /// </summary>
    private void EnsureHintSpans()
    {
        if (_hintSpans != null)
        {
            return;
        }

        var starts = new int[4];
        int found = 0;
        for (int i = 0; i < HintLine.Length && found < 4; i++)
        {
            if (HintLine[i] == '[')
            {
                starts[found++] = i;
            }
        }

        var spans = new (int Start, int End)[found];
        for (int i = 0; i < found; i++)
        {
            int nextStart = i + 1 < found ? starts[i + 1] : HintLine.Length;
            spans[i] = (starts[i], Math.Max(starts[i] + 1, nextStart));
        }

        _hintSpans = spans;
    }

    private void EnsureWrapped(int width)
    {
        if (_wrappedWidth == width)
        {
            return;
        }

        var lines = new List<string>(1);
        if (_detailText.Length > 0)
        {
            TextWrap.WrapTo(_detailText, Math.Max(4, width - LeftPad), lines);
        }

        _wrapped = lines;
        _wrappedWidth = width;
    }

    /// <summary>
    ///     Tool name for the header and audit stamp. #2678 item 100: the name
    ///     comes from the model, so strip control and bidi characters before
    ///     the terminal paints it. A name made only of controls becomes "?".
    /// </summary>
    private static string SafeTool(string? toolName)
    {
        string safe = Harbor.Abstractions.Extensions.TerminalTextSanitizer.SanitizeSingleLine(toolName);
        return safe.Length == 0 ? "?" : safe;
    }
}
