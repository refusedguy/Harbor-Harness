namespace Harbor.Ipc.Transport;
using System.Runtime.Versioning;
/// <summary>
///     Server-side transport that accepts inbound connections over a Named
///     Pipe (Windows) or Unix Domain Socket (Linux/Mac). Each accepted
///     connection yields a <see cref="Stream" /> the RPC layer reads/writes.
/// </summary>
/// <remarks>
///     <para>
///         <b>Endpoint resolution:</b> on Windows the endpoint is the pipe
///         name (e.g. <c>harbor-ipc</c> → <c>\\.\pipe\harbor-ipc</c>); on
///         Unix it is a socket file path (e.g.
///         <c>/tmp/harbor-ipc.sock</c>). The same <c>pipeName</c> argument
///         works on both OSes — the transport picks the right mechanism.
///     </para>
    /// <para>
    ///         <b>Permissions:</b> on Unix the socket file is chmod'ed 0600
    ///         (owner-only) immediately after bind and before listen; a chmod
    ///         failure aborts the bind and unlinks the socket rather than serving
    ///         ungated. The brief bind-to-chmod window happens before listen, so
    ///         the path is visible in the shared temp directory but no client can
    ///         connect while it is unrestricted. On Windows the pipe is created
    ///         with <c>PipeOptions.None</c> (current-user-only ACL via the default
    ///         NamedPipeServerStream constructor).
    ///     </para>
    ///     <para>
    ///         <b>Stale endpoint policy:</b> a leftover socket file is deleted
    ///         only after a probe <c>connect()</c> proves no live listener is
    ///         serving it. A live peer makes <see cref="BindAsync" /> fail with
    ///         an explicit error instead of silently stealing the endpoint.
    ///     </para>
    ///     <para>
    ///         <b>Single-use:</b> a failed <see cref="BindAsync" /> (including a
    ///         chmod failure) leaves the transport retryable; after a successful
    ///         bind followed by <see cref="UnbindAsync" /> the accept source and
    ///         channel are retired, so construct a new transport to bind again.
    ///     </para>
/// </remarks>
public sealed class ServerPipeTransport : IIpcServerTransport
{
    private static Action<string, UnixFileMode>? s_setUnixFileMode = null;
    private readonly Channel<Stream> _acceptChannel;
    private readonly CancellationTokenSource _cts = new();
    private readonly ILogger<ServerPipeTransport> _logger;
    private Task? _acceptLoopTask;
    private bool _bound;
    private bool _disposed;
    private Socket? _unixSocket;

    /// <summary>
    ///     Construct a server transport. Call <see cref="BindAsync" /> to
    ///     start accepting connections.
    /// </summary>
    /// <param name="pipeName">Pipe name (Windows) or socket file basename (Unix).</param>
    /// <param name="logger">Logger.</param>
    public ServerPipeTransport(string pipeName, ILogger<ServerPipeTransport> logger)
    {
        _logger = logger;
        Endpoint = OperatingSystem.IsWindows()
            ? pipeName
            : Path.Combine(Path.GetTempPath(), pipeName + ".sock");
        _acceptChannel = Channel.CreateUnbounded<Stream>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = true
        });
    }

    /// <inheritdoc />
    public string Endpoint
    {
        get;
    }

    /// <inheritdoc />
    public bool IsBound => Volatile.Read(ref _bound);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await UnbindAsync().ConfigureAwait(false);
        _cts.Dispose();
        Volatile.Write(ref _disposed, true);
    }

    // Accept-failure backoff: repeated AcceptAsync errors (EMFILE/ENFILE fd
    // exhaustion, transient socket-state faults) must not spin the loop hot.
    // 100 ms doubling capped at 5 s; reset on every successful accept.
    private const int MaxAcceptBackoffMs = 5000;

    /// <summary>
    ///     Backoff delay for the Nth consecutive accept failure (1-based).
    ///     Pure function — exposed for tests.
    /// </summary>
    public static TimeSpan ComputeAcceptBackoff(int consecutiveFailures)
    {
        if (consecutiveFailures <= 1) return TimeSpan.FromMilliseconds(100);
        int shift = Math.Min(consecutiveFailures - 1, 6);
        return TimeSpan.FromMilliseconds(Math.Min(100 << shift, MaxAcceptBackoffMs));
    }

    /// <summary>
    ///     Bind the transport and begin accepting connections. Returns the
    ///     accept channel reader that the RPC layer awaits.
    /// </summary>
    /// <remarks>
    ///     On Unix, endpoint acquisition (stale-file probe, bind, 0600 mode,
    ///     listen) happens <b>synchronously</b> inside this call so a stolen/
    ///     busy endpoint surfaces as an exception to the caller instead of
    ///     failing silently inside the background accept loop.
    /// </remarks>
    public async Task<ChannelReader<Stream>> BindAsync(CancellationToken ct = default)
    {
        if (Interlocked.Exchange(ref _bound, true))
        {
            throw new InvalidOperationException("Transport is already bound");
        }

        try
        {
            if (!OperatingSystem.IsWindows())
            {
                await PrepareUnixEndpointAsync(ct).ConfigureAwait(false);
                _acceptLoopTask = AcceptOnlyUnixLoopAsync(_cts.Token);
            }
            else
            {
                _acceptLoopTask = AcceptLoopWindowsAsync(_cts.Token);
            }
        }
        catch
        {
            Volatile.Write(ref _bound, false);
            throw;
        }

        ServerPipeTransportLog.TransportBound(_logger, Endpoint);
        return _acceptChannel.Reader;
    }

    /// <summary>
    ///     Stop accepting, drain pending connections, and unbind the transport.
    /// </summary>
    public async Task UnbindAsync(CancellationToken ct = default)
    {
        if (!Volatile.Read(ref _bound)) return;
        Volatile.Write(ref _bound, false);

        _cts.Cancel();
        _acceptChannel.Writer.TryComplete();

        if (_acceptLoopTask is not null)
        {
            try { await _acceptLoopTask.ConfigureAwait(false); }
            catch (OperationCanceledException)
            { /* expected on shutdown */
            }
            catch (Exception ex) { ServerPipeTransportLog.AcceptLoopEndedWithError(_logger, ex); }
        }

        if (_unixSocket is not null)
        {
            try { _unixSocket.Dispose(); }
            catch (Exception disposeEx) { ServerPipeTransportLog.SuppressSocketDisposeError(_logger, disposeEx); }
            _unixSocket = null;
        }

        // Clean up the socket file on Unix.
        if (!OperatingSystem.IsWindows() && File.Exists(Endpoint))
        {
            try { File.Delete(Endpoint); }
            catch (Exception ex) { ServerPipeTransportLog.FailedToDeleteSocketFile(_logger, ex, Endpoint); }
        }
    }

    // ── Windows: NamedPipeServerStream accept loop ─────────────────────────

    private async Task AcceptLoopWindowsAsync(CancellationToken ct)
    {
        int consecutiveFailures = 0;
        while (!ct.IsCancellationRequested)
        {
            var server = new NamedPipeServerStream(
                Endpoint,
                PipeDirection.InOut,
                4,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous);

            try
            {
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                consecutiveFailures = 0;
            }
            catch (OperationCanceledException)
            {
                try { await server.DisposeAsync().ConfigureAwait(false); }
                catch (Exception disposeEx) { ServerPipeTransportLog.SuppressDisposeError(_logger, disposeEx); }
                return;
            }
            catch (Exception ex)
            {
                consecutiveFailures++;
                TimeSpan delay = ComputeAcceptBackoff(consecutiveFailures);
                ServerPipeTransportLog.WaitForConnectionBackoff(_logger, ex, consecutiveFailures, delay.TotalMilliseconds);
                try { await server.DisposeAsync().ConfigureAwait(false); }
                catch (Exception disposeEx) { ServerPipeTransportLog.SuppressDisposeError(_logger, disposeEx); }
                try { await Task.Delay(delay, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                continue;
            }

            // Hand off the connected stream and immediately create a new one
            // for the next client (Windows named pipes: one server stream per
            // concurrent client).
            await _acceptChannel.Writer.WriteAsync(server, ct).ConfigureAwait(false);
        }
    }

    // ── Unix: UnixDomainSocket accept loop ─────────────────────────────────

    /// <summary>
    ///     Synchronous endpoint acquisition for the Unix transport: stale
    ///     file handling, bind, owner-only mode, listen. Called from
    ///     <see cref="BindAsync" /> so failures surface to the caller.
    /// </summary>
    [UnsupportedOSPlatform("windows")]
    private async Task PrepareUnixEndpointAsync(CancellationToken ct)
    {
        await RemoveStaleSocketAsync(ct).ConfigureAwait(false);

        var endpoint = new UnixDomainSocketEndPoint(Endpoint);
        _unixSocket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        bool bound = false;
        try
        {
            // A bind failure (e.g. endpoint grabbed between the stale probe and
            // this call) propagates to the caller — the accept loop never starts.
            _unixSocket.Bind(endpoint);
            bound = true;

            // Owner-only access (0600): the socket file lives in a shared temp
            // directory and the RPC protocol has no per-user authentication —
            // file permissions are the isolation boundary. Restriction happens
            // before Listen; if it fails, refuse to serve rather than exposing
            // the socket. The brief window between Bind and this call exists
            // only before Listen, so no client can connect ungated, but the
            // path is briefly visible in the shared temp directory.
            RestrictUnixSocketFile();

            _unixSocket.Listen(16);
        }
        catch
        {
            CleanupFailedUnixBind(deleteSocketFile: bound);
            throw;
        }
    }

    [UnsupportedOSPlatform("windows")]
    private void RestrictUnixSocketFile()
    {
        try
        {
            Action<string, UnixFileMode> setter = s_setUnixFileMode ?? File.SetUnixFileMode;
            setter(Endpoint, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception ex)
        {
            ServerPipeTransportLog.FailedToRestrictSocketFileMode(_logger, ex, Endpoint);
            throw new IOException(
                $"Failed to restrict IPC socket '{Endpoint}' to owner-only permissions; refusing to serve: {ex.Message}",
                ex);
        }
    }

    private void CleanupFailedUnixBind(bool deleteSocketFile)
    {
        if (_unixSocket is not null)
        {
            try { _unixSocket.Dispose(); }
            catch (Exception ex) { ServerPipeTransportLog.SuppressSocketDisposeError(_logger, ex); }
            _unixSocket = null;
        }

        if (deleteSocketFile && File.Exists(Endpoint))
        {
            try { File.Delete(Endpoint); }
            catch (Exception ex) { ServerPipeTransportLog.FailedToDeleteSocketFile(_logger, ex, Endpoint); }
        }
    }

    private async Task AcceptOnlyUnixLoopAsync(CancellationToken ct)
    {
        int consecutiveFailures = 0;
        while (!ct.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await _unixSocket!.AcceptAsync(ct).ConfigureAwait(false);
                consecutiveFailures = 0;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                consecutiveFailures++;
                TimeSpan delay = ComputeAcceptBackoff(consecutiveFailures);
                ServerPipeTransportLog.AcceptBackoff(_logger, ex, consecutiveFailures, delay.TotalMilliseconds);
                try { await Task.Delay(delay, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                continue;
            }

            var stream = new NetworkStream(client, true);
            await _acceptChannel.Writer.WriteAsync(stream, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    ///     Handle a leftover socket file from a previous run. The file is
    ///     removed only when a probe <c>connect()</c> confirms nothing is
    ///     serving it; if a live listener answers the probe, binding would
    ///     silently steal its endpoint — refuse instead.
    /// </summary>
    private async Task RemoveStaleSocketAsync(CancellationToken ct)
    {
        if (!File.Exists(Endpoint)) return;

        if (await IsEndpointAliveAsync(ct).ConfigureAwait(false))
        {
            throw new IOException(
                $"IPC endpoint '{Endpoint}' is already served by another listener; refusing to steal it. " +
                "Stop the other instance or choose a different pipe name.");
        }

        try { File.Delete(Endpoint); }
        catch (Exception ex) { ServerPipeTransportLog.FailedToDeleteStaleSocketFile(_logger, ex, Endpoint); }
    }

    /// <summary>
    ///     Probe-connect to the existing socket file. A successful connect
    ///     proves a live listener; refusal/reset/timeout proves staleness.
    /// </summary>
    private async Task<bool> IsEndpointAliveAsync(CancellationToken ct)
    {
        using var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(1));
        try
        {
            await probe.ConnectAsync(new UnixDomainSocketEndPoint(Endpoint), timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Probe timeout: nothing answered in time — treat as dead.
            return false;
        }
        catch (Exception ex)
        {
            ServerPipeTransportLog.ProbeConnectStale(_logger, ex, Endpoint);
            return false;
        }
    }
}

/// <summary>
///     SG5: BCL <c>[LoggerMessage]</c> delegates for <see cref="ServerPipeTransport" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class ServerPipeTransportLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Transport bound to {Endpoint}")]
    public static partial void TransportBound(ILogger logger, string endpoint);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Accept loop ended with error")]
    public static partial void AcceptLoopEndedWithError(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 3, Level = LogLevel.Debug, Message = "Suppress socket dispose error")]
    public static partial void SuppressSocketDisposeError(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Failed to delete socket file {Path}")]
    public static partial void FailedToDeleteSocketFile(ILogger logger, Exception ex, string path);

    [LoggerMessage(EventId = 5, Level = LogLevel.Debug, Message = "Suppress dispose error")]
    public static partial void SuppressDisposeError(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "WaitForConnectionAsync failed ({Count} consecutive); backing off {Delay}ms")]
    public static partial void WaitForConnectionBackoff(ILogger logger, Exception ex, int count, double delay);

    [LoggerMessage(EventId = 7, Level = LogLevel.Warning, Message = "Failed to restrict socket file mode on {Endpoint}")]
    public static partial void FailedToRestrictSocketFileMode(ILogger logger, Exception ex, string endpoint);

    [LoggerMessage(EventId = 8, Level = LogLevel.Warning, Message = "AcceptAsync failed ({Count} consecutive); backing off {Delay}ms")]
    public static partial void AcceptBackoff(ILogger logger, Exception ex, int count, double delay);

    [LoggerMessage(EventId = 9, Level = LogLevel.Warning, Message = "Failed to delete stale socket file {Endpoint}")]
    public static partial void FailedToDeleteStaleSocketFile(ILogger logger, Exception ex, string endpoint);

    [LoggerMessage(EventId = 10, Level = LogLevel.Debug, Message = "Probe connect to {Endpoint} failed — socket file is stale")]
    public static partial void ProbeConnectStale(ILogger logger, Exception ex, string endpoint);
}
