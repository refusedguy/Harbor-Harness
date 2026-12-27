using Harbor.Ipc.Protocol;

namespace Harbor.Ipc;

/// <summary>
///     Connection role: transport lifecycle, handshake, and reconnect status.
/// </summary>
public interface IHarborConnection
{
    /// <summary>True when the client is connected to a backing service.</summary>
    bool IsConnected { get; }

    /// <summary>Current connection/reconnect state.</summary>
    ConnectionStatus ConnectionState => ConnectionStatus.Disconnected;

    /// <summary>Raised when <see cref="ConnectionState" /> changes.</summary>
    event EventHandler<ConnectionStatusChangedEventArgs>? ConnectionStateChanged
    {
        add { }
        remove { }
    }

    /// <summary>Daemon handshake received on connect, or null for in-process clients.</summary>
    DaemonHandshakeInfo? Handshake => null;

    /// <summary>Last event sequence processed by this connection, when tracked.</summary>
    ulong? LastSequence => null;

    /// <summary>Establish the connection. No-op for in-process clients.</summary>
    Task ConnectAsync(CancellationToken ct = default);

    /// <summary>
    ///     Establish the connection with retries. The default performs a single
    ///     connect; a reconnecting decorator overrides it with a retry ladder.
    /// </summary>
    Task ConnectWithRetryAsync(CancellationToken ct = default) => ConnectAsync(ct);

    /// <summary>Close the connection. No-op for in-process clients.</summary>
    Task DisconnectAsync(CancellationToken ct = default);
}
