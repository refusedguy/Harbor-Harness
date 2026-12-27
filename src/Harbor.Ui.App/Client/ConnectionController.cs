using Harbor.Ipc;

namespace Harbor.Ui.App.Client;

/// <summary>
///     Client-side connection/reconnect state: status snapshot, countdown banner
///     text and edge-triggered disconnect/restore notices drained by a renderer.
///     Subscribes to the client connection role so every transport shares one
///     state machine.
/// </summary>
public sealed class ConnectionController : IDisposable
{
    private readonly IHarborConnection _connection;
    private readonly Lock _gate = new();
    private ConnectionStatus _status;
    private bool _pendingDisconnectNotice;
    private bool _pendingReconnectNotice;
    private int _disposed;

    /// <summary>Construct over the connection role.</summary>
    public ConnectionController(IHarborConnection connection)
    {
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _status = connection.ConnectionState;
        _connection.ConnectionStateChanged += OnConnectionStateChanged;
    }

    /// <summary>Raised once per distinct connection status change.</summary>
    public event EventHandler? Changed;

    /// <summary>Current status snapshot.</summary>
    public ConnectionStatus Status
    {
        get
        {
            lock (_gate)
            {
                return _status;
            }
        }
    }

    /// <summary>Countdown banner while reconnecting, or null when live.</summary>
    public string? BannerText
    {
        get
        {
            ConnectionStatus status = Status;
            if (!status.IsReconnecting)
            {
                return null;
            }

            int seconds = status.RetryAt is { } retryAt
                ? Math.Max(0, (int)Math.Ceiling((retryAt - DateTimeOffset.UtcNow).TotalSeconds))
                : 0;
            return seconds > 0
                ? $"⚠ reconnecting in {seconds}s (attempt {status.Attempt})"
                : $"⚠ reconnecting… (attempt {status.Attempt})";
        }
    }

    /// <summary>Apply a new status snapshot and arm the matching edge notice.</summary>
    public void Apply(ConnectionStatus status)
    {
        bool changed;
        lock (_gate)
        {
            changed = _status != status;
            if (!changed)
            {
                return;
            }

            bool wasReconnecting = _status.IsReconnecting;
            _status = status;
            if (status.IsReconnecting)
            {
                if (!wasReconnecting)
                {
                    _pendingDisconnectNotice = true;
                }
            }
            else if (wasReconnecting)
            {
                _pendingReconnectNotice = true;
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Consume the one-shot disconnect notice, if armed.</summary>
    public bool TakeDisconnectNotice()
    {
        lock (_gate)
        {
            if (!_pendingDisconnectNotice)
            {
                return false;
            }

            _pendingDisconnectNotice = false;
            return true;
        }
    }

    /// <summary>Consume the one-shot reconnect notice, if armed.</summary>
    public bool TakeReconnectNotice()
    {
        lock (_gate)
        {
            if (!_pendingReconnectNotice)
            {
                return false;
            }

            _pendingReconnectNotice = false;
            return true;
        }
    }

    /// <summary>Open the connection once.</summary>
    public Task ConnectAsync(CancellationToken ct = default) => _connection.ConnectAsync(ct);

    /// <summary>Open the connection with the transport's retry ladder.</summary>
    public Task ConnectWithRetryAsync(CancellationToken ct = default) => _connection.ConnectWithRetryAsync(ct);

    /// <summary>Close the connection.</summary>
    public Task DisconnectAsync(CancellationToken ct = default) => _connection.DisconnectAsync(ct);

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _connection.ConnectionStateChanged -= OnConnectionStateChanged;
    }

    private void OnConnectionStateChanged(object? sender, ConnectionStatusChangedEventArgs e) =>
        Apply(e.Status);
}
