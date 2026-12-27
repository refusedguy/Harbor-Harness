namespace Harbor.Ui.App.State;

public abstract partial record HarborAppMsg
{
    /// <summary>Remote interaction slice transition folded by <see cref="InteractionReducer" />.</summary>
    public sealed record Interaction(InteractionMsg Message) : HarborAppMsg;
}
