namespace Harbor.Ui.App.Streaming;

/// <summary>
///     Messages folded into <see cref="StreamingUiState" /> by
///     <see cref="StreamingReducer" /> (ADR-088 S14). The controller publishes
///     immutable snapshots; semantic card/task/sub-agent transitions run over
///     the controller's streaming state.
/// </summary>
public abstract record StreamingMsg
{
    /// <summary>Replace the streaming snapshot (e.g. after a controller transition).</summary>
    /// <param name="State">The next immutable snapshot.</param>
    public sealed record Replace(StreamingUiState State) : StreamingMsg;

    /// <summary>Clear all streaming state (fresh session).</summary>
    public sealed record Reset : StreamingMsg;
}

/// <summary>Pure reducer for <see cref="StreamingUiState" />.</summary>
public static class StreamingReducer
{
    /// <summary>Fold one streaming message into the streaming slice.</summary>
    public static StreamingUiState Reduce(StreamingUiState state, StreamingMsg msg)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(msg);
        return msg switch
        {
            StreamingMsg.Replace replace => replace.State,
            StreamingMsg.Reset => StreamingUiState.Empty,
            _ => state,
        };
    }
}
