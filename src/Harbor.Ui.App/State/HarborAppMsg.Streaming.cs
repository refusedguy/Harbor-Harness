using Harbor.Ui.App.Streaming;

namespace Harbor.Ui.App.State;

/// <summary>
///     Streaming slice of the message union (ADR-088 S14). The message wraps a
///     <see cref="StreamingMsg" /> folded by <see cref="StreamingReducer" /> into
///     <see cref="HarborUiState.Streaming" />.
/// </summary>
public abstract partial record HarborAppMsg
{
    /// <summary>Fold one renderer-neutral streaming message into the shared store.</summary>
    /// <param name="Message">The streaming message.</param>
    public sealed record Streaming(StreamingMsg Message) : HarborAppMsg;
}
