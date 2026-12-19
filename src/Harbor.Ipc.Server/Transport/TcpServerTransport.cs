namespace Harbor.Ipc.Transport;
using System.Net;
using System.Net.Sockets;

/// <summary>
///     Server-side TCP transport: accepts inbound connections on a
///     host:port endpoint. Used for networked listeners (loopback, LAN,
///     tailscale0) — every such listener MUST be PSK-gated by the RPC
///     layer; the transport itself performs no authentication.
/// </summary>
/// <remarks>
///     <b>Bind exclusivity:</b> a plain socket bind (no SO_REUSEADDR) —
///     the OS refuses a second listener on the same endpoint, so one
///     daemon cannot silently steal another's port.
///     <para>
///         <b>Single-use:</b> a failed <see cref="BindAsync" /> leaves the
///         transport retryable; after a successful bind followed by
///         <see cref="UnbindAsync" /> the accept source and channel are retired,
///         so construct a new transport to bind again.
///     </para>
/// </remarks>
public sealed class TcpServerTransport : IIpcServerTransport
{
    private readonly Channel<Stream> _acceptChannel;
    private readonly CancellationTokenSource _cts = new();
    private readonly ILogger<TcpServerTransport> _logger;
    private readonly string _host;
    private readonly int _port;
    private Task? _acceptLoopTask;
    private bool _bound;
    private Socket? _listener;

    /// <summary>
    ///     Construct a server transport bound to <paramref name="host" />
    ///     (<c>0.0.0.0</c>, an interface IP, or any resolvable DNS name)
    ///     and <paramref name="port" />.
    /// </summary>
    public TcpServerTransport(string host, int port, ILogger<TcpServerTransport> logger)
    {
        _host = host;
        _port = port;
        _logger = logger;
        Endpoint = $"{host}:{port}";
        _acceptChannel = Channel.CreateUnbounded<Stream>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = true
        });
    }

    /// <inheritdoc />
    public string Endpoint { get; }

    /// <summary>The OS-assigned port actually bound (useful when constructed with port 0); null before bind.</summary>
    public int? BoundPort { get; private set; }

    /// <inheritdoc />
    public bool IsBound => Volatile.Read(ref _bound);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await UnbindAsync().ConfigureAwait(false);
        _cts.Dispose();
    }

    /// <summary>
    ///     Resolve, bind, and listen synchronously so bind failures surface
    ///     to the caller; then start the background accept loop.
    /// </summary>
    public async Task<ChannelReader<Stream>> BindAsync(CancellationToken ct = default)
    {
        if (Interlocked.Exchange(ref _bound, true))
        {
            throw new InvalidOperationException("Transport is already bound");
        }

        IPAddress address;
        try
        {
            address = await ResolveHostAsync(_host).ConfigureAwait(false);
        }
        catch
        {
            Volatile.Write(ref _bound, false);
            throw;
        }

        var endpoint = new IPEndPoint(address, _port);

        _listener = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            // Exclusive bind on purpose: a second daemon must not steal this
            // endpoint. No SO_REUSEADDR / REUSEPORT here.
            _listener.Bind(endpoint);
            _listener.Listen(16);
        }
        catch (SocketException ex)
        {
            await DisposeListenerAsync().ConfigureAwait(false);
            Volatile.Write(ref _bound, false);
            throw new IOException(
                $"Failed to bind TCP IPC endpoint {Endpoint}: {ex.SocketErrorCode}. " +
                "Another daemon may already own it.", ex);
        }
        catch
        {
            await DisposeListenerAsync().ConfigureAwait(false);
            Volatile.Write(ref _bound, false);
            throw;
        }

        _acceptLoopTask = AcceptLoopAsync(_cts.Token);
        BoundPort = ((IPEndPoint)_listener.LocalEndPoint!).Port;
        TcpServerTransportLog.ListeningOn(_logger, Endpoint);
        return _acceptChannel.Reader;
    }

    /// <summary>Stop accepting and close the listener.</summary>
    public async Task UnbindAsync(CancellationToken ct = default)
    {
        if (!Volatile.Read(ref _bound)) return;
        Volatile.Write(ref _bound, false);

        _cts.Cancel();
        _acceptChannel.Writer.TryComplete();

        if (_acceptLoopTask is not null)
        {
            try { await _acceptLoopTask.ConfigureAwait(false); }
            catch (OperationCanceledException) { /* expected on shutdown */ }
            catch (Exception ex) { TcpServerTransportLog.AcceptLoopEndedWithError(_logger, ex); }
        }

        await DisposeListenerAsync().ConfigureAwait(false);
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        int consecutiveFailures = 0;
        while (!ct.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await _listener!.AcceptAsync(ct).ConfigureAwait(false);
                consecutiveFailures = 0;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                consecutiveFailures++;
                TimeSpan delay = ServerPipeTransport.ComputeAcceptBackoff(consecutiveFailures);
                TcpServerTransportLog.AcceptBackoff(_logger, ex, consecutiveFailures, delay.TotalMilliseconds);
                try { await Task.Delay(delay, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                continue;
            }

            var stream = new NetworkStream(client, ownsSocket: true);
            await _acceptChannel.Writer.WriteAsync(stream, ct).ConfigureAwait(false);
        }
    }

    private async Task<IPAddress> ResolveHostAsync(string host)
    {
        string literal = host.Length > 2 && host[0] == '[' && host[^1] == ']'
            ? host[1..^1]
            : host;
        if (IPAddress.TryParse(literal, out IPAddress? parsed))
        {
            return parsed!;
        }

        IPAddress[] addresses;
        try
        {
            addresses = await Dns.GetHostAddressesAsync(host).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            throw new IOException($"Cannot resolve TCP IPC host '{host}'.", ex);
        }

        if (addresses.Length == 0)
        {
            throw new IOException($"Cannot resolve TCP IPC host '{host}': DNS returned no addresses.");
        }

        IPAddress? ipv4 = Array.Find(addresses, a => a.AddressFamily == AddressFamily.InterNetwork);
        return ipv4 ?? addresses[0];
    }

    private async Task DisposeListenerAsync()
    {
        if (_listener is null) return;
        try { _listener.Dispose(); }
        catch (Exception ex) { TcpServerTransportLog.SuppressListenerDisposeError(_logger, ex); }
        _listener = null;
        await Task.CompletedTask.ConfigureAwait(false);
    }
}

/// <summary>
///     SG5: BCL <c>[LoggerMessage]</c> delegates for <see cref="TcpServerTransport" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class TcpServerTransportLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "TCP transport listening on {Endpoint}")]
    public static partial void ListeningOn(ILogger logger, string endpoint);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Accept loop ended with error")]
    public static partial void AcceptLoopEndedWithError(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "AcceptAsync failed ({Count} consecutive); backing off {Delay}ms")]
    public static partial void AcceptBackoff(ILogger logger, Exception ex, int count, double delay);

    [LoggerMessage(EventId = 4, Level = LogLevel.Debug, Message = "Suppress listener dispose error")]
    public static partial void SuppressListenerDisposeError(ILogger logger, Exception ex);
}
