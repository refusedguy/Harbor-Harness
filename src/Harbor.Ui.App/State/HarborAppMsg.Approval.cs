namespace Harbor.Ui.App.State;

public abstract partial record HarborAppMsg
{
    /// <summary>Approval-gate slice transition folded by <see cref="ApprovalReducer" />.</summary>
    public sealed record Approval(ApprovalMsg Message) : HarborAppMsg;
}
