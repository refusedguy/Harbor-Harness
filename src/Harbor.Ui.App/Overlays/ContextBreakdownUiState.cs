namespace Harbor.Ui.App.Overlays;

/// <summary>Snapshot shown by the <c>/context</c> modal.</summary>
public sealed record ContextBreakdownData(
    int ContextTokensUsed = 0,
    int ContextWindow = 0,
    long TokensIn = 0,
    long TokensOut = 0,
    long CacheRead = 0,
    long CacheWrite = 0,
    decimal CostUsd = 0m,
    int MessageCount = 0,
    bool IsCostUnpriced = false);

/// <summary>
///     Renderer-neutral state for the context-window breakdown modal (ADR-088
///     S10): visibility plus the snapshot the host feeds from the live status.
/// </summary>
public sealed record ContextBreakdownUiState(bool Visible, ContextBreakdownData Data)
{
    /// <summary>Closed modal with the default empty snapshot.</summary>
    public static readonly ContextBreakdownUiState Empty = new(false, new ContextBreakdownData());
}

/// <summary>Messages folded into <see cref="ContextBreakdownUiState" />.</summary>
public abstract record ContextBreakdownMsg
{
    /// <summary>Show the modal with a fresh snapshot.</summary>
    public sealed record Show(ContextBreakdownData Data) : ContextBreakdownMsg;

    /// <summary>Hide the modal, keeping the last snapshot.</summary>
    public sealed record Hide : ContextBreakdownMsg;
}

/// <summary>Pure context-breakdown transitions.</summary>
public static class ContextBreakdownReducer
{
    /// <summary>Fold one context-breakdown message into the immutable state.</summary>
    public static ContextBreakdownUiState Reduce(ContextBreakdownUiState state, ContextBreakdownMsg message)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(message);
        return message switch
        {
            ContextBreakdownMsg.Show show => state with
            {
                Visible = true,
                Data = show.Data,
            },
            ContextBreakdownMsg.Hide => state.Visible ? state with { Visible = false } : state,
            _ => state,
        };
    }
}
