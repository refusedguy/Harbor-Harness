namespace Harbor.Ipc.Transport;
using System.Net;
using System.Net.Sockets;

/// <summary>
///     Client-side TCP transport: opens an outbound connection to a
///     networked Harbor daemon (host:port). The RPC layer performs the
///     PSK handshake immediately after the stream is open when a key is
///     configured — the transport itself carries no credentials.
/// </summary>
public sealed class TcpClientTransport : IIpcClientTransport
{
    private readonly ILogger _logger;
    private readonly string _host;
    private readonly int _port;
    private bool _disposed;
    private Stream? _stream;

    /// <summary>Construct a client transport targeting <paramref name="host"/>:<paramref name="port"/>.</summary>
    public TcpClientTransport(string host, int port, ILogger logger)
    {
        _host = host;
        _port = port;
        _logger = logger;
        Endpoint = $"{host}:{port}";
    }

    /// <inheritdoc />
    public string Endpoint { get; }

    /// <inheritdoc />
    public bool IsBound => _stream is not null && _stream.CanRead && _stream.CanWrite;

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, true)) return;
        await DisconnectAsync().ConfigureAwait(false);
    }

    /// <summary>
    ///     Open a connection to the daemon. Idempotent — returns the
    ///     existing stream if already connected and healthy.
    /// </summary>
    public async Task<Stream> ConnectAsync(CancellationToken ct = default)
    {
        if (_stream is not null && _stream.CanRead && _stream.CanWrite)
        {
            return _stream;
        }

        Stream? stale = _stream;
        _stream = null;
        if (stale is not null)
        {
            try { await stale.DisposeAsync().ConfigureAwait(false); }
            catch (Exception ex) { TcpClientTransportLog.SuppressDisconnectError(_logger, ex); }
        }

        Socket socket = await ConnectSocketAsync(ct).ConfigureAwait(false);
        Stream stream;
        try
        {
            stream = new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        _stream = stream;
        TcpClientTransportLog.ConnectedTo(_logger, Endpoint);
        return stream;
    }

    private async Task<Socket> ConnectSocketAsync(CancellationToken ct)
    {
        string literalHost = _host.Length > 2 && _host[0] == '[' && _host[^1] == ']'
            ? _host[1..^1]
            : _host;
        if (IPAddress.TryParse(literalHost, out IPAddress? parsed))
        {
            return await ConnectAddressAsync(parsed!, ct).ConfigureAwait(false);
        }

        IPAddress[] addresses;
        try
        {
            addresses = await Dns.GetHostAddressesAsync(_host, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            throw new IOException($"Cannot resolve TCP IPC host '{_host}'.", ex);
        }

        if (addresses.Length == 0)
        {
            throw new IOException($"Cannot resolve TCP IPC host '{_host}': DNS returned no addresses.");
        }

        var ordered = new List<IPAddress>(addresses.Length);
        foreach (IPAddress address in addresses)
        {
            if (address.AddressFamily == AddressFamily.InterNetwork) ordered.Add(address);
        }
        foreach (IPAddress address in addresses)
        {
            if (address.AddressFamily != AddressFamily.InterNetwork) ordered.Add(address);
        }

        Exception? lastError = null;
        foreach (IPAddress address in ordered)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, _port), ct).ConfigureAwait(false);
                return socket;
            }
            catch (SocketException ex)
            {
                socket.Dispose();
                lastError = ex;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw new IOException($"Cannot connect to TCP IPC host '{_host}:{_port}'.", lastError);
    }

    private async Task<Socket> ConnectAddressAsync(IPAddress address, CancellationToken ct)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, _port), ct).ConfigureAwait(false);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>Close the current connection; the next ConnectAsync dials afresh.</summary>
    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        if (_stream is null) return;
        try { await _stream.DisposeAsync().ConfigureAwait(false); }
        catch (Exception ex) { TcpClientTransportLog.SuppressDisconnectError(_logger, ex); }
        _stream = null;
    }
}

/// <summary>
///     SG5: BCL <c>[LoggerMessage]</c> delegates for <see cref="TcpClientTransport" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class TcpClientTransportLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Connected to {Endpoint}")]
    public static partial void ConnectedTo(ILogger logger, string endpoint);

    [LoggerMessage(EventId = 2, Level = LogLevel.Debug, Message = "Suppress disconnect error")]
    public static partial void SuppressDisconnectError(ILogger logger, Exception ex);
}
