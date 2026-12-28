using System.Text;
using Harbor.Tui.CellForge.Layout;
using Harbor.Ui.App.State;

namespace Harbor.Tui.CellForge.Widgets;

internal enum ApprovalAction : byte
{
    None = 0,
    Approve,
    Deny,
    AlwaysAllow,
    BeginDenyReason,
    SubmitReason,
    CancelReason,
    BackspaceReason,
}

internal readonly record struct ApprovalProps(ApprovalGateState State);

/// <summary>Layout function for the approval gate: one layout for measure, paint and hits.</summary>
internal sealed class ApprovalComponent : CellComponent<ApprovalProps, ApprovalAction>
{
    internal const string HeaderLabel = "⚠ permission required";
    internal const int LeftPad = 2;
    internal const int RoleHeader = 1;
    internal const int RoleRail = 2;

    internal static readonly KeyBindings<ApprovalAction> PendingKeys = BuildPendingKeys();
    internal static readonly KeyBindings<ApprovalAction> ReasonKeys = BuildReasonKeys();

    internal static string HintLine => PendingKeys.HintLine();

    private static KeyBindings<ApprovalAction> BuildPendingKeys()
    {
        var keys = new KeyBindings<ApprovalAction>();
        keys.Bind(KeyGesture.ForChar('Y'), ApprovalAction.Approve, "y", "approve");
        keys.Bind(KeyGesture.ForChar('N'), ApprovalAction.Deny, "n", "deny");
        keys.Bind(KeyGesture.ForChar('A'), ApprovalAction.AlwaysAllow, "a", "always allow");
        keys.Bind(KeyGesture.ForChar('E'), ApprovalAction.BeginDenyReason, "e", "deny with reason");
        keys.Bind(KeyGesture.ForKey(KeyCode.Enter), ApprovalAction.Approve);
        keys.Bind(KeyGesture.ForKey(KeyCode.Escape), ApprovalAction.Deny);
        return keys;
    }

    private static KeyBindings<ApprovalAction> BuildReasonKeys()
    {
        var keys = new KeyBindings<ApprovalAction>();
        keys.Bind(KeyGesture.ForKey(KeyCode.Escape), ApprovalAction.CancelReason);
        keys.Bind(KeyGesture.ForKey(KeyCode.Enter), ApprovalAction.SubmitReason);
        keys.Bind(KeyGesture.ForKey(KeyCode.Backspace), ApprovalAction.BackspaceReason);
        return keys;
    }

    public override CellLayout<ApprovalAction> Build(in ApprovalProps props, int width)
    {
        ApprovalGateState state = props.State;
        int w = Math.Max(1, width);
        var card = new CellCard<ApprovalAction>(w);
        bool pending = state.IsPending;

        string header = (state.Focused && pending ? "▸" : string.Empty) + HeaderLabel + " · " + state.ToolName;
        CellStyle headerStyle = pending
            ? new CellStyle(ChatPalette.Warning, attrs: StyleAttr.Bold)
            : ChatPalette.Dim;
        card.Text(header, headerStyle, styleRole: RoleHeader);
        card.Wrapped(state.Detail, Math.Max(4, w - (LeftPad * 2)), ChatPalette.ToolArgs, x: LeftPad);

        if (pending)
        {
            if (state.EditingReason)
            {
                int row = card.Height;
                card.Input("deny reason: ", state.ReasonInput, new CellStyle(ChatPalette.Warning));
                card.Hit(0, row, w, 1, ApprovalAction.BeginDenyReason);
            }
            else
            {
                card.ButtonRow(PendingKeys.HintButtons(), ChatPalette.Dim);
            }

            if (w >= 2)
            {
                card.Rail(new Rune('▎'), headerStyle, card.Height, w - 1, styleRole: RoleRail);
            }

            return card.Build();
        }

        (string stamp, CellStyle style) = state.Decision switch
        {
            ApprovalChoice.Approve => ("✓ approved", ChatPalette.ToolOk),
            ApprovalChoice.Deny => (state.RejectReason.Length > 0 ? "✗ denied · " + state.RejectReason : "✗ denied", ChatPalette.ToolError),
            _ => ("✓ approved (always)", new CellStyle(ChatPalette.SystemToken)),
        };
        card.Text(stamp, style);
        if (w >= 2)
        {
            card.Rail(new Rune('▎'), style, card.Height, w - 1, styleRole: RoleRail);
        }

        return card.Build();
    }
}

/// <summary>Per-paint accent resolver for the time-driven warn pulse.</summary>
internal sealed class ApprovalStyleResolver : ICellStyleResolver
{
    private bool _pending;
    private long _birthMs;
    private long _nowMs;

    public void Set(bool pending, long birthMs, long nowMs)
    {
        _pending = pending;
        _birthMs = birthMs;
        _nowMs = nowMs;
    }

    public CellStyle Resolve(int styleRole, in CellStyle style)
    {
        if (!_pending || (styleRole != ApprovalComponent.RoleHeader && styleRole != ApprovalComponent.RoleRail))
        {
            return style;
        }

        return PanelFx.WarnToneMs(_birthMs, _nowMs);
    }
}
