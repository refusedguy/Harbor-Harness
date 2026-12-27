using Harbor.Ui.App.Welcome;

namespace Harbor.Ui.App.State;

/// <summary>
///     Welcome-slice part of the message union (ADR-088 S12). The message wraps
///     a <see cref="WelcomeMsg" /> folded by <see cref="WelcomeReducer" /> into
///     <see cref="HarborUiState.Welcome" />.
/// </summary>
public abstract partial record HarborAppMsg
{
    /// <summary>Fold one renderer-neutral welcome message into the shared store.</summary>
    /// <param name="Message">The welcome message.</param>
    public sealed record Welcome(WelcomeMsg Message) : HarborAppMsg;
}
