using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Harbor.Ipc.Ide;

/// <summary>
///     A single bridge request handler. Returns the JSON payload for the
///     <c>result</c> member (pre-serialized through <see cref="IdeJsonContext" />)
///     or <see langword="null"/> for an empty result. Typed failures throw
///     <see cref="IdeRpcException" />; any other exception becomes
///     code <see cref="IdeRpcException.HandlerError" />.
/// </summary>
public delegate Task<JsonElement?> IdeRequestHandler(
    string method,
    JsonElement? parameters,
    CancellationToken requestCt);

/// <summary>Tunables for <see cref="IdeJsonRpcServer" />.</summary>
public sealed record IdeJsonRpcServerOptions
{
    /// <summary>
    ///     Per-request cancellation budget — every request gets its own CTS
    ///     linked to the server lifetime and cancelled when this expires.
    /// </summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromMinutes(2);
}

/// <summary>
///     JSON-RPC 2.0 framing server over newline-delimited JSON (NDJSON) —
///     one object per line on the editor-facing stdio streams of the
///     <c>harbor ide</c> bridge.
/// </summary>
/// <remarks>
///     <para>
///         <b>Concurrency:</b> the read loop never awaits a handler — each
///         request is dispatched concurrently and its response (or error)
///         written under the write lock when it completes, so a slow
///         <c>inject_prompt</c> never blocks the editor's next request.
///     </para>
///     <para>
///         <b>Per-request CTS:</b> each dispatched request runs under a CTS
///         linked to the server lifetime and cancelled on
///         <see cref="IdeJsonRpcServerOptions.RequestTimeout" /> expiry —
///         the bridge never leaves a handler running unbounded.
///     </para>
///     <para>
///         <b>Framing:</b> envelopes are <c>{"jsonrpc":"2.0","id":…,"method":…, "params":…}</c>.
///         Objects without an <c>id</c> are notifications from the editor and
///         are acknowledged by silence. Responses embed the handler's
///         pre-serialized payload via <c>WriteRawValue</c> — no re-serialization
///         or reflection (§PERF-002).
///     </para>
/// </remarks>
public sealed class IdeJsonRpcServer : IAsyncDisposable
{
    private readonly IdeRequestHandler _handler;
    private readonly ILogger _logger;
    private readonly IdeJsonRpcServerOptions _options;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly TextWriter _writer;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _inFlight = [];
    private readonly Lock _inFlightLock = new();
    private int _disposed;

    /// <summary>
    ///     Construct a bridge server over the editor-facing streams.
    ///     The writer is flushed after every line (stdio requires it —
    ///     editors read incrementally).
    /// </summary>
    public IdeJsonRpcServer(
        TextReader input,
        TextWriter output,
        IdeRequestHandler handler,
        ILogger logger,
        IdeJsonRpcServerOptions? options = null)
    {
        Input = input;
        _writer = output;
        _handler = handler;
        _logger = logger;
        _options = options ?? new IdeJsonRpcServerOptions();
    }

    /// <summary>The editor-facing input stream (stdin of the bridge process).</summary>
    public TextReader Input { get; }

    /// <summary>Raised when the editor closes stdin (EOF) — the bridge host uses it to shut down.</summary>
    public event EventHandler StdioClosed = delegate { };

    /// <summary>
    ///     Serve requests until the editor closes stdin or the server is
    ///     cancelled/disposed. Returns when the read loop ends; in-flight
    ///     requests are cancelled by <see cref="DisposeAsync" />.
    /// </summary>
    public async Task RunAsync(CancellationToken serverCt)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, serverCt);
        while (!linked.IsCancellationRequested)
        {
            string? line;
            try
            {
                line = await Input.ReadLineAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                IdeJsonRpcServerLog.StdinReadFailed(_logger, ex);
                break;
            }

            if (line is null)
            {
                IdeJsonRpcServerLog.StdinClosedByEditor(_logger);
                StdioClosed.Invoke(this, EventArgs.Empty);
                break;
            }

            if (string.IsNullOrWhiteSpace(line)) continue;

            await HandleLine(line, linked.Token).ConfigureAwait(false);
        }
    }

    /// <summary>
    ///     Push a server→editor notification (e.g. <c>stream</c> deltas).
    ///     Serialized against responses via the write lock so lines never
    ///     interleave.
    /// </summary>
    public async Task WriteNotificationAsync(string method, JsonElement? payload, CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        var buffer = new ArrayBufferWriter<byte>(256);
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("jsonrpc", "2.0");
            json.WritePropertyName("method");
            json.WriteStringValue(method);
            if (payload is { ValueKind: not (JsonValueKind.Undefined or JsonValueKind.Null) } p)
            {
                json.WritePropertyName("params");
                json.WriteRawValue(p.GetRawText(), skipInputValidation: false);
            }
            json.WriteEndObject();
        }

        string line = Encoding.UTF8.GetString(buffer.WrittenSpan);
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _writer.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
            await _writer.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        await _cts.CancelAsync().ConfigureAwait(false);

        // Short grace window: in-flight handlers observe the cancel and
        // DisposeAsync never hangs on a stuck handler.
        Task[] tasks;
        lock (_inFlightLock)
        {
            tasks = [.. _inFlight];
            _inFlight.Clear();
        }

        if (tasks.Length > 0)
        {
            try
            {
                await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                IdeJsonRpcServerLog.InFlightRequestsDidNotDrain(_logger, ex);
            }
        }

        _cts.Dispose();
        _writeLock.Dispose();
    }

    // ── Request routing ────────────────────────────────────────────────────

    private async Task HandleLine(string line, CancellationToken serverCt)
    {
        // #180: scan the envelope with Utf8JsonReader over pooled UTF-8 bytes
        // first. Notifications (no id) and non-object frames resolve without
        // ever materializing a JsonDocument; only addressed requests (and
        // malformed lines, which need the original error text) take the DOM
        // path below — unchanged.
        switch (ScanEnvelope(line))
        {
            case EnvelopeScan.NotObject:
                await WriteErrorAsync(default, IdeRpcException.InvalidRequest, "Request must be a JSON object.")
                    .ConfigureAwait(false);
                return;
            case EnvelopeScan.Notification:
                IdeJsonRpcServerLog.IgnoredEditorNotification(_logger);
                return;
            case EnvelopeScan.Request:
            case EnvelopeScan.Malformed:
                break;
        }

        // Same DOM as JsonDocument.Parse, but through the source-generated
        // JsonElement info (PERF-002): the element is self-contained, so the
        // request does not pin a document that had to be disposed. Malformed
        // lines still throw JsonException — answered with the same null-id
        // invalid_request error below.
        JsonElement root;
        try
        {
            root = JsonSerializer.Deserialize(line, IdeJsonContext.Default.JsonElement);
        }
        catch (JsonException ex)
        {
            IdeJsonRpcServerLog.ReceivedMalformedJsonLine(_logger, ex);
            // No id available — respond with a null id so the editor's
            // demux surfaces the parse failure instead of hanging.
            await WriteErrorAsync(default, IdeRpcException.InvalidRequest, ex.Message).ConfigureAwait(false);
            return;
        }

        if (root.ValueKind != JsonValueKind.Object)
        {
            await WriteErrorAsync(default, IdeRpcException.InvalidRequest, "Request must be a JSON object.")
                .ConfigureAwait(false);
            return;
        }

        // Notifications (no id) from the editor are accepted and ignored.
        if (!root.TryGetProperty("id", out JsonElement id))
        {
            IdeJsonRpcServerLog.IgnoredEditorNotification(_logger);
            return;
        }

        if (!root.TryGetProperty("method", out JsonElement methodEl) || methodEl.ValueKind != JsonValueKind.String)
        {
            await WriteErrorAsync(id, IdeRpcException.InvalidRequest, "Missing string 'method'.")
                .ConfigureAwait(false);
            return;
        }

        string method = methodEl.GetString()!;
        JsonElement? parameters = root.TryGetProperty("params", out JsonElement p) ? p : null;

        // Dispatch is fire-and-forget: the source-generated JsonElement is
        // self-contained (no document lifetime behind it), so the dispatched
        // work owns its data without a defensive clone.
        Dispatch(method, parameters, id, serverCt);
    }

    // ── Envelope pre-scan (#180) ─────────────────────────────────────────

    private enum EnvelopeScan : byte
    {
        Request,
        Notification,
        NotObject,
        Malformed
    }

    /// <summary>
    /// Classify one NDJSON line by its top-level envelope without building a
    /// DOM: objects carrying an <c>"id"</c> are requests, objects without one
    /// are editor notifications, non-objects are protocol errors, and
    /// malformed bytes defer to the DOM path (which owns the error text).
    /// Presence (not value) of <c>"id"</c> decides — mirroring
    /// <c>TryGetProperty("id")</c>, which succeeds even for null ids.
    /// </summary>
    private static EnvelopeScan ScanEnvelope(string line)
    {
        int byteCount = Encoding.UTF8.GetByteCount(line);
        byte[] rented = ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            Encoding.UTF8.GetBytes(line, rented);
            var reader = new Utf8JsonReader(rented.AsSpan(0, byteCount));
            try
            {
                if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                    return EnvelopeScan.NotObject;

                bool hasId = false;
                bool closed = false;
                while (reader.Read())
                {
                    if (reader.TokenType == JsonTokenType.EndObject)
                    {
                        closed = true;
                        break;
                    }

                    if (reader.TokenType != JsonTokenType.PropertyName)
                        continue;
                    bool isId = reader.ValueSpan.SequenceEqual("id"u8);
                    if (!reader.Read())
                        return EnvelopeScan.Malformed; // truncated frame
                    if (isId)
                        hasId = true;
                    reader.Skip();
                }

                // An unclosed object is truncated input, not a notification —
                // defer to the DOM path so it errors exactly as before.
                if (!closed)
                    return EnvelopeScan.Malformed;
                return hasId ? EnvelopeScan.Request : EnvelopeScan.Notification;
            }
            catch (Exception)
            {
                // Best-effort fast path: anything the scanner does not
                // understand defers to the DOM path, which owns the verdict.
                return EnvelopeScan.Malformed;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private void Dispatch(string method, JsonElement? parameters, JsonElement id, CancellationToken serverCt)
    {
        var requestCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, serverCt);
        requestCts.CancelAfter(_options.RequestTimeout);

        var task = Task.Run(async () =>
        {
            bool abandoned = false;
            try
            {
                Task<JsonElement?> handlerTask = _handler(method, parameters, requestCts.Token);

                // Race the handler against the per-request budget — a handler
                // that ignores its token (e.g. blocked on the host) still gets
                // its timeout response instead of leaving the editor hanging.
                Task completed = await Task.WhenAny(
                    handlerTask,
                    Task.Delay(_options.RequestTimeout, CancellationToken.None)).ConfigureAwait(false);
                if (completed != handlerTask)
                {
                    // The abandoned handler keeps running under requestCts, so its
                    // token must stay usable until that handler ends. Transfer CTS
                    // ownership to the observer (which disposes after awaiting the
                    // handler) and skip disposal below. The observer also logs a
                    // late fault instead of losing it (§FP-003).
                    abandoned = true;
                    _ = ObserveAbandonedAsync(handlerTask, requestCts);
                    await WriteErrorAsync(
                        id, -32002, $"Request '{method}' timed out after {_options.RequestTimeout.TotalSeconds:F0}s.")
                        .ConfigureAwait(false);
                    return;
                }

                JsonElement? result = await handlerTask.ConfigureAwait(false);
                await WriteResultAsync(id, result, requestCts.Token).ConfigureAwait(false);
            }
            catch (IdeRpcException ex)
            {
                await WriteErrorAsync(id, ex.Code, ex.Message).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Server shutdown — the editor will see the closed stdio.
            }
            catch (Exception ex)
            {
                IdeJsonRpcServerLog.HandlerFailed(_logger, ex, method);
                await WriteErrorAsync(
                    id, IdeRpcException.HandlerError, "IDE bridge request handler failed.").ConfigureAwait(false);
            }
            finally
            {
                // Dispose on every path this task owns the CTS (including a
                // fault thrown by a catch block). On the timeout path ownership
                // moved to ObserveAbandonedAsync, which waits for the handler.
                if (!abandoned) requestCts.Dispose();
            }
        });

        lock (_inFlightLock)
        {
            _inFlight.RemoveAll(static t => t.IsCompleted);
            _inFlight.Add(task);
        }
    }

    private async Task ObserveAbandonedAsync(Task<JsonElement?> handler, CancellationTokenSource requestCts)
    {
        try
        {
            await handler.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected once the server shuts down.
        }
        catch (Exception ex)
        {
            IdeJsonRpcServerLog.AbandonedHandlerFaulted(_logger, ex);
        }
        finally
        {
            // The handler's token had to stay valid while it ran; release the
            // CTS and its CancelAfter registration once it is done.
            requestCts.Dispose();
        }
    }

    // ── Response writing ───────────────────────────────────────────────────

    private async Task WriteResultAsync(JsonElement id, JsonElement? result, CancellationToken ct)
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        var buffer = new ArrayBufferWriter<byte>(256);
        using (var json = new Utf8JsonWriter(buffer))
        {
            WriteEnvelopePrefix(json, id);
            json.WritePropertyName("result");
            if (result is { ValueKind: not JsonValueKind.Undefined } r)
            {
                json.WriteRawValue(r.GetRawText(), skipInputValidation: false);
            }
            else
            {
                json.WriteNullValue();
            }
            json.WriteEndObject();
        }

        await WriteLineAsync(buffer, ct).ConfigureAwait(false);
    }

    private async Task WriteErrorAsync(JsonElement id, int code, string message)
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        var buffer = new ArrayBufferWriter<byte>(256);
        using (var json = new Utf8JsonWriter(buffer))
        {
            WriteEnvelopePrefix(json, id);
            // WriteStartObject(name) emits the property name AND the object start —
            // a preceding WritePropertyName("error") would be a protocol error.
            json.WriteStartObject("error");
            json.WriteNumber("code", code);
            json.WriteString("message", message);
            json.WriteEndObject();
            json.WriteEndObject();
        }

        await WriteLineAsync(buffer, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    ///     Writes <c>{"jsonrpc":"2.0","id":…}</c> — the envelope prefix. The
    ///     caller writes its own member (<c>result</c> / <c>error</c>) next;
    ///     do not pass a member name here — it must be written together with
    ///     its value (<c>WriteStartObject(name)</c>, <c>WritePropertyName</c>…).
    /// </summary>
    private static void WriteEnvelopePrefix(Utf8JsonWriter json, JsonElement id)
    {
        json.WriteStartObject();
        json.WriteString("jsonrpc", "2.0");
        json.WritePropertyName("id");
        if (id.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Object or JsonValueKind.Array)
        {
            // Malformed/absent id — echo JSON null so the envelope stays valid.
            json.WriteNullValue();
        }
        else
        {
            json.WriteRawValue(id.GetRawText(), skipInputValidation: false);
        }
    }

    private async Task WriteLineAsync(ArrayBufferWriter<byte> buffer, CancellationToken ct)
    {
        string line = Encoding.UTF8.GetString(buffer.WrittenSpan);
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _writer.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
            await _writer.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }
}

/// <summary>
///     SG5: BCL <c>[LoggerMessage]</c> delegates for <see cref="IdeJsonRpcServer" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class IdeJsonRpcServerLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "IDE bridge stdin read failed — closing")]
    public static partial void StdinReadFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 2, Level = LogLevel.Debug, Message = "IDE bridge stdin closed by editor (EOF)")]
    public static partial void StdinClosedByEditor(ILogger logger);

    [LoggerMessage(EventId = 3, Level = LogLevel.Debug, Message = "IDE bridge in-flight requests did not drain within the grace window")]
    public static partial void InFlightRequestsDidNotDrain(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 4, Level = LogLevel.Debug, Message = "IDE bridge ignored editor notification")]
    public static partial void IgnoredEditorNotification(ILogger logger);

    [LoggerMessage(EventId = 5, Level = LogLevel.Debug, Message = "IDE bridge received malformed JSON line")]
    public static partial void ReceivedMalformedJsonLine(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 6, Level = LogLevel.Error, Message = "IDE bridge handler '{Method}' failed")]
    public static partial void HandlerFailed(ILogger logger, Exception ex, string method);

    [LoggerMessage(EventId = 7, Level = LogLevel.Debug, Message = "IDE bridge abandoned handler faulted after its response was already sent")]
    public static partial void AbandonedHandlerFaulted(ILogger logger, Exception ex);
}
