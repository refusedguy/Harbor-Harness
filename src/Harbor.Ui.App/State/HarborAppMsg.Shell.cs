using Harbor.Ui.App.Shell;

namespace Harbor.Ui.App.State;

/// <summary>
///     Shell-chrome slice of the message union (ADR-088 S9). The message wraps a
///     <see cref="ShellMsg" /> folded by <see cref="ShellReducer" /> into
///     <see cref="HarborUiState.Shell" />.
/// </summary>
public abstract partial record HarborAppMsg
{
    /// <summary>Fold one renderer-neutral shell-chrome message into the shared store.</summary>
    /// <param name="Message">The shell-chrome message.</param>
    public sealed record Shell(ShellMsg Message) : HarborAppMsg;
}
