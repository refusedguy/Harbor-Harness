namespace Harbor.Ipc;

/// <summary>Connection lifecycle phase exposed by <see cref="IHarborConnection" />.</summary>
public enum ConnectionPhase
{
    /// <summary>No connection is open.</summary>
    Disconnected = 0,

    /// <summary>The first connect attempt is in flight.</summary>
    Connecting = 1,

    /// <summary>The connection is open and the handshake completed.</summary>
    Connected = 2,

    /// <summary>A reconnect attempt is scheduled or waiting for its backoff.</summary>
    Reconnecting = 3,

    /// <summary>The last attempt failed and no retry is scheduled.</summary>
    Failed = 4,
}

/// <summary>
///     Connection/reconnect snapshot. <c>Sequence</c> is the last event
///     envelope sequence the client processed, when the transport tracks it.
/// </summary>
public sealed record ConnectionStatus(
    ConnectionPhase Phase,
    int Attempt = 0,
    DateTimeOffset? RetryAt = null,
    ulong? Sequence = null)
{
    /// <summary>Disconnected before any connect attempt.</summary>
    public static ConnectionStatus Disconnected { get; } = new(ConnectionPhase.Disconnected);

    /// <summary>A connect attempt is in progress.</summary>
    public static ConnectionStatus Connecting { get; } = new(ConnectionPhase.Connecting);

    /// <summary>Connected and ready for requests.</summary>
    public static ConnectionStatus Connected { get; } = new(ConnectionPhase.Connected);

    /// <summary>True while the connection is open.</summary>
    public bool IsConnected => Phase == ConnectionPhase.Connected;

    /// <summary>True while waiting to reconnect.</summary>
    public bool IsReconnecting => Phase == ConnectionPhase.Reconnecting;
}

/// <summary>Event payload for <see cref="IHarborConnection.ConnectionStateChanged" />.</summary>
public sealed class ConnectionStatusChangedEventArgs(ConnectionStatus status) : EventArgs
{
    /// <summary>The new connection status.</summary>
    public ConnectionStatus Status { get; } = status;
}
