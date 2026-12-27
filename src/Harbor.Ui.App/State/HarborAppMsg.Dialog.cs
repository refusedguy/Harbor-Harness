namespace Harbor.Ui.App.State;

public abstract partial record HarborAppMsg
{
    /// <summary>Dialog slice transition folded by <see cref="DialogReducer" />.</summary>
    public sealed record Dialog(DialogMsg Message) : HarborAppMsg;
}
