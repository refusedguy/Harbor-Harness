namespace Harbor.Ui.App.State;

/// <summary>
///     Builtin panel view-state slice of the message union (ADR-088 S13). The
///     message wraps a <see cref="PanelsMsg" /> folded by
///     <see cref="PanelsReducer" /> into <see cref="HarborUiState.Panels" />.
/// </summary>
public abstract partial record HarborAppMsg
{
    /// <summary>Fold one builtin panel view-state message into the shared store.</summary>
    /// <param name="Message">The panel view-state message.</param>
    public sealed record Panels(PanelsMsg Message) : HarborAppMsg;
}
