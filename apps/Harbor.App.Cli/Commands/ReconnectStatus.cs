namespace Harbor.App.Cli.Commands;

internal enum ReconnectPhase : byte
{
    Connected = 0,
    Reconnecting = 1,
}

internal readonly record struct ReconnectStatus(ReconnectPhase Phase, int Attempt, long RetryAtMs)
{
    public static ReconnectStatus Connected { get; } = new(ReconnectPhase.Connected, 0, 0);

    public bool IsReconnecting => Phase == ReconnectPhase.Reconnecting;

    public int SecondsRemaining(long nowMs) =>
        Phase == ReconnectPhase.Reconnecting && RetryAtMs > nowMs
            ? (int)Math.Ceiling((RetryAtMs - nowMs) / 1000.0)
            : 0;
}
