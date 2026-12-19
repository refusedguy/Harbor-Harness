using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Harbor.Abstractions.Models;
using Harbor.Ipc.Ide;
using Harbor.TestKit;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;

namespace Harbor.Ipc.Tests;

/// <summary>
///     Tests for the <c>harbor ide</c> stdio bridge. Every test drives the
///     bridge through real NDJSON JSON-RPC traffic on a blocking in-memory
///     reader/writer pair — the same surface an external editor uses.
/// </summary>
public class IdeBridgeTests
{
    // ── Protocol semantics through the full NDJSON stack ───────────────────

    [Test]
    public async Task ListSessions_Returns_Serialized_Sessions()
    {
        Session session = Session.Create("/tmp/proj", "code", "kilocode", "kilocode/tencent/hy3:free");
        await using var harness = new IdeHarness(sessionId: "s1");
        harness.Client.Sessions = [session];

        JsonElement result = await harness.RequestAsync("list_sessions");

        await Assert.That(result.GetProperty("sessions").GetArrayLength()).IsEqualTo(1);
        JsonElement first = result.GetProperty("sessions")[0];
        await Assert.That(first.GetProperty("id").GetString()).IsEqualTo(session.Id);
        await Assert.That(first.GetProperty("agent").GetString()).IsEqualTo("code");
        await Assert.That(first.GetProperty("provider").GetString()).IsEqualTo("kilocode");
    }

    [Test]
    public async Task InjectPrompt_Accepts_Immediately_And_Runs_In_Background()
    {
        Session bound = Session.Create("/tmp/proj", "code", "anthropic", "claude");
        await using var harness = new IdeHarness(sessionId: bound.Id);

        JsonElement result = await harness.RequestAsync("inject_prompt",
            $$"""{"session_id":"{{bound.Id}}","prompt":"hello"}""");

        await Assert.That(result.GetProperty("accepted").GetBoolean()).IsTrue();
        await Assert.That(result.GetProperty("session_id").GetString()).IsEqualTo(bound.Id);

        await harness.Client.WaitPromptAsync(TimeSpan.FromSeconds(5));
        await Assert.That(harness.Client.Prompts[0]).IsEqualTo("hello");
    }

    [Test]
    public async Task InjectPrompt_Empty_Prompt_Is_InvalidParams()
    {
        await using var harness = new IdeHarness(sessionId: "s1");

        IdeRpcException ex = await Assert.That(async () =>
            await harness.RequestAsync("inject_prompt", """{"prompt":"  "}""")).Throws<IdeRpcException>();
        await Assert.That(ex.Code).IsEqualTo(IdeRpcException.InvalidParams);
    }

    [Test]
    public async Task InjectPrompt_Foreign_Session_Is_Rejected()
    {
        await using var harness = new IdeHarness(sessionId: "mine");

        IdeRpcException ex = await Assert.That(async () =>
            await harness.RequestAsync("inject_prompt", """{"session_id":"other","prompt":"hi"}"""))
            .Throws<IdeRpcException>();
        await Assert.That(ex.Code).IsEqualTo(IdeRpcException.InvalidParams);
        await Assert.That(harness.Client.Prompts).IsEmpty();
    }

    [Test]
    public async Task InjectPrompt_Missing_Params_Object_Is_InvalidParams()
    {
        await using var harness = new IdeHarness(sessionId: "s1");

        IdeRpcException ex = await Assert.That(async () =>
            await harness.RequestAsync("inject_prompt")).Throws<IdeRpcException>();
        await Assert.That(ex.Code).IsEqualTo(IdeRpcException.InvalidParams);
    }

    /// <summary>
    ///     The malformed-params answer is a wire contract, and #1849 changed the
    ///     exception behind it, not the answer: the bridge now keeps the
    ///     <c>JsonException</c> as the cause of the RPC error, and the editor
    ///     still reads the same code and the same message. This test pins that.
    /// </summary>
    [Test]
    public async Task InjectPrompt_Malformed_Params_Is_InvalidParams_And_Says_Why()
    {
        await using var harness = new IdeHarness(sessionId: "s1");

        // `prompt` is a number, so the params object does not deserialize: this
        // is the JsonException path in ParseInjectParams.
        IdeRpcException ex = await Assert.That(async () =>
            await harness.RequestAsync("inject_prompt", """{"prompt":123}""")).Throws<IdeRpcException>();

        await Assert.That(ex.Code).IsEqualTo(IdeRpcException.InvalidParams);
        await Assert.That(ex.Message).StartsWith("Malformed params:");
    }

    [Test]
    public async Task ReadStream_Pushes_Stream_Notifications()
    {
        await using var harness = new IdeHarness(sessionId: "s1");

        JsonElement result = await harness.RequestAsync("read_stream");
        await Assert.That(result.GetProperty("subscribed").GetBoolean()).IsTrue();
        await harness.Client.WaitForSubscriptionAsync(1, TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        AssistantMessage partial = AssistantMessage.Empty("s1", "m").AppendText("Hel");
        await harness.Client.PublishEventAsync(new HarborEvent.AgentStarted("s1"));
        await harness.Client.PublishEventAsync(new HarborEvent.MessageUpdate(partial, "Hel"));
        await harness.Client.PublishEventAsync(new HarborEvent.ToolStart("tc1", "read"));

        string agentStart = await harness.WaitOutputAsync("agent_start");
        await Assert.That(agentStart).Contains("\"method\":\"stream\"");
        string delta = await harness.WaitOutputAsync("message_delta");
        await Assert.That(delta).Contains("\"delta\":\"Hel\"");
        string toolStart = await harness.WaitOutputAsync("tool_start");
        await Assert.That(toolStart).Contains("\"tool_name\":\"read\"");
        await Assert.That(toolStart).Contains("\"tool_call_id\":\"tc1\"");
    }

    [Test]
    public async Task StopStream_Stops_Pushing()
    {
        await using var harness = new IdeHarness(sessionId: "s1");

        await harness.RequestAsync("read_stream");
        await harness.Client.WaitForSubscriptionAsync(1, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        JsonElement stopped = await harness.RequestAsync("stop_stream");
        await Assert.That(stopped.GetProperty("subscribed").GetBoolean()).IsFalse();

        await harness.Client.PublishEventAsync(new HarborEvent.AgentStarted("s1"));
        await Assert.That(async () =>
            await harness.WaitOutputAsync("agent_start", TimeSpan.FromMilliseconds(400))).Throws<TimeoutException>();
    }

    [Test]
    public async Task Abort_Forwards_To_Client()
    {
        await using var harness = new IdeHarness(sessionId: "s1");

        JsonElement result = await harness.RequestAsync("abort");

        await Assert.That(result.GetProperty("requested").GetBoolean()).IsTrue();
        await Assert.That(harness.Client.Aborted).IsTrue();
    }

    [Test]
    public async Task Unknown_Method_Is_MethodNotFound()
    {
        await using var harness = new IdeHarness(sessionId: "s1");

        IdeRpcException ex = await Assert.That(async () =>
            await harness.RequestAsync("does_not_exist")).Throws<IdeRpcException>();
        await Assert.That(ex.Code).IsEqualTo(IdeRpcException.MethodNotFound);
    }

    [Test]
    public async Task Malformed_Json_Responds_With_Null_Id_Error()
    {
        await using var harness = new IdeHarness(sessionId: "s1");

        harness.Input.PushLine("this is not json");

        string line = await harness.WaitOutputAsync("\"error\"", timeout: TimeSpan.FromSeconds(5));
        await Assert.That(line).Contains("\"id\":null");
    }

    [Test]
    public async Task NonObject_Json_Responds_With_InvalidRequest()
    {
        await using var harness = new IdeHarness(sessionId: "s1");

        harness.Input.PushLine("[1,2]");

        string line = await harness.WaitOutputAsync("\"error\"", timeout: TimeSpan.FromSeconds(5));
        await Assert.That(line).Contains("must be a JSON object");
    }

    [Test]
    public async Task Editor_Notifications_Are_Acknowledged_By_Silence()
    {
        await using var harness = new IdeHarness(sessionId: "s1");

        harness.Input.PushLine("""{"jsonrpc":"2.0","method":"editor_hello","params":{"x":1}}""");

        await Assert.That(async () =>
            await harness.WaitOutputAsync("editor_hello", TimeSpan.FromMilliseconds(400))).Throws<TimeoutException>();
    }

    [Test]
    public async Task Slow_Request_Does_Not_Block_Next_Request()
    {
        await using var harness = new IdeHarness(sessionId: "s1");
        harness.Client.GateListSessions();

        Task<JsonElement> slow = harness.RequestAsync("list_sessions");
        await harness.Client.WaitListSessionsStartedAsync(TimeSpan.FromSeconds(5));

        JsonElement fast = await harness.RequestAsync("abort");
        await Assert.That(fast.GetProperty("requested").GetBoolean()).IsTrue();

        harness.Client.ReleaseListSessions();
        JsonElement slowResult = await slow;
        await Assert.That(slowResult.GetProperty("sessions").GetArrayLength()).IsEqualTo(0);
    }

    [Test]
    public async Task Hung_Request_Times_Out_With_Error()
    {
        await using var harness = new IdeHarness(
            sessionId: "s1",
            options: new IdeSessionBridgeOptions { RequestTimeout = TimeSpan.FromMilliseconds(100) });
        harness.Client.GateListSessions();

        IdeRpcException ex = await Assert.That(async () => await harness.RequestAsync(
            "list_sessions", timeout: TimeSpan.FromSeconds(10))).Throws<IdeRpcException>();
        await Assert.That(ex.Code).IsEqualTo(-32002);

        harness.Client.ReleaseListSessions();
    }

    [Test]
    public async Task Abandoned_Handler_Fault_Is_Logged_After_Timeout_Response()
    {
        // #1099, second site: Dispatch abandons a handler that ignores its
        // timeout token and observes it via ObserveAbandonedAsync. The editor
        // already got its -32002 timeout error; a late fault must surface as
        // AbandonedHandlerFaulted (EventId 7), not die unobserved. Deleting
        // the `_ = ObserveAbandonedAsync(...)` detach removes the only
        // observer — this test then times out waiting for the log entry.
        var logger = new CapturingLogger();
        var gate = new TaskCompletionSource<JsonElement?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Task<JsonElement?> handler(string method, JsonElement? parameters, CancellationToken ct) => gate.Task;

        var input = new BlockingLineReader();
        var output = new SyncCapture();
        await using var server = new IdeJsonRpcServer(
            input, output, handler, logger,
            new IdeJsonRpcServerOptions { RequestTimeout = TimeSpan.FromMilliseconds(50) });
        Task serve = server.RunAsync(CancellationToken.None);

        try
        {
            input.PushLine("""{"jsonrpc":"2.0","id":1,"method":"slow"}""");

            // Non-vacuity anchor: the abandon path was actually taken — the
            // editor got the timeout error while the handler was still stuck.
            string timeoutLine = await WaitCaptureAsync(output, "\"id\":1", TimeSpan.FromSeconds(5));
            await Assert.That(timeoutLine).Contains("-32002");

            gate.TrySetException(new InvalidOperationException("late handler boom"));

            string logged = await WaitAbandonLogAsync(logger, 7, TimeSpan.FromSeconds(5));
            await Assert.That(logged).Contains("abandoned handler faulted");
        }
        finally
        {
            input.Close();
            await serve.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private static async Task<string> WaitCaptureAsync(
        SyncCapture output, string fragment, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            string[] lines = output.Snapshot().Split('\n');
            string? match = lines.FirstOrDefault(l => l.Contains(fragment, StringComparison.Ordinal));
            if (match is not null) return match.TrimEnd('\r');
            await Task.Delay(15).ConfigureAwait(false);
        }

        throw new TimeoutException($"No server line containing '{fragment}'. Captured: {output.Snapshot()}");
    }

    private static async Task<string> WaitAbandonLogAsync(
        CapturingLogger logger, int eventId, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            string messages = logger.MessagesFor(eventId);
            if (messages.Length > 0) return messages;
            await Task.Delay(15).ConfigureAwait(false);
        }

        throw new TimeoutException($"No log entry with EventId {eventId} was recorded.");
    }
    /// <summary>Lock-guarded writer: the server writes under its own semaphore
    /// while the test thread polls, so capture and snapshot share one lock.</summary>
    private sealed class SyncCapture : StringWriter
    {
        private readonly Lock _gate = new();

        public string Snapshot()
        {
            lock (_gate) return GetStringBuilder().ToString();
        }

        public override void Write(char value)
        {
            lock (_gate) base.Write(value);
        }

        public override void Write(string? value)
        {
            lock (_gate) base.Write(value);
        }

        public override Task WriteLineAsync(string? value)
        {
            lock (_gate) base.WriteLine(value);
            return Task.CompletedTask;
        }

        public override Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken ct = default)
        {
            lock (_gate)
            {
                base.Write(buffer.Span);
                base.WriteLine();
            }

            return Task.CompletedTask;
        }

        public override Task FlushAsync(CancellationToken ct = default) => Task.CompletedTask;

        public override Encoding Encoding => Encoding.UTF8;
    }

    [Test]
    public async Task Abort_Cancels_Inflight_Prompt_Run()
    {
        await using var harness = new IdeHarness(sessionId: "s1");
        harness.Client.GatePrompt();

        await harness.RequestAsync("inject_prompt", """{"prompt":"long running"}""");
        await harness.Client.WaitPromptAsync(TimeSpan.FromSeconds(5));

        JsonElement result = await harness.RequestAsync("abort");
        await Assert.That(result.GetProperty("requested").GetBoolean()).IsTrue();

        harness.Client.ReleasePrompt();
        await Assert.That(harness.Client.LastPromptAborted).IsTrue();
    }

    [Test]
    public async Task PumpDeath_PushesStreamClosed_AndReadStreamRestartsPump()
    {
        await using var harness = new IdeHarness(sessionId: "s1");

        JsonElement started = await harness.RequestAsync("read_stream");
        await Assert.That(started.GetProperty("subscribed").GetBoolean()).IsTrue();
        await harness.Client.WaitForSubscriptionAsync(1, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        await harness.Client.PublishEventAsync(new HarborEvent.AgentStarted("s1"));
        await harness.WaitOutputAsync("agent_start");

        harness.Client.FailEventStream(new InvalidOperationException("pump exploded"));

        string closed = await harness.WaitOutputAsync(
            "\"method\":\"stream_closed\"", TimeSpan.FromSeconds(5));
        await Assert.That(closed).Contains("stream_closed");

        // read_stream must not claim subscribed=true over a dead pump: it restarts one.
        JsonElement restarted = await harness.RequestAsync("read_stream");
        await Assert.That(restarted.GetProperty("subscribed").GetBoolean()).IsTrue();
        await harness.Client.WaitForSubscriptionAsync(2, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        await harness.Client.PublishEventAsync(new HarborEvent.TurnStart(77));
        string turn = await harness.WaitOutputAsync("\"turn\":77", TimeSpan.FromSeconds(5));
        await Assert.That(turn).Contains("\"kind\":\"turn_start\"");
    }

    [Test]
    public async Task EditorNotification_LogsClassificationOnly_NotRawLine()
    {
        var logger = new CapturingLogger();
        var input = new BlockingLineReader();
        var output = new SyncCapture();
        IdeRequestHandler handler = (_, _, _) => Task.FromResult<JsonElement?>(null);
        await using var server = new IdeJsonRpcServer(input, output, handler, logger);
        Task serve = server.RunAsync(CancellationToken.None);
        try
        {
            const string secret = "EDITOR_PROMPT_SECRET_123";
            string notification =
                "{\"jsonrpc\":\"2.0\",\"method\":\"editor_note\",\"params\":{\"text\":\"" + secret + "\"}}";
            input.PushLine(notification);

            string logged = await WaitAbandonLogAsync(logger, 4, TimeSpan.FromSeconds(5));
            await Assert.That(logged).Contains("ignored editor notification");
            await Assert.That(logged).DoesNotContain(secret);
            await Assert.That(logger.Contains(secret)).IsFalse();
        }
        finally
        {
            input.Close();
            await serve.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Test]
    public async Task HandlerThrows_ReturnsFixedClientError_AndLogsExceptionDetail()
    {
        var logger = new RecordingLogger<IdeJsonRpcServer>();
        var input = new BlockingLineReader();
        var output = new SyncCapture();
        const string secret = "HANDLER_SECRET_DETAIL_456";
        IdeRequestHandler handler = (_, _, _) =>
            throw new InvalidOperationException(secret);
        await using var server = new IdeJsonRpcServer(input, output, handler, logger);
        Task serve = server.RunAsync(CancellationToken.None);
        try
        {
            input.PushLine("""{"jsonrpc":"2.0","id":7,"method":"boom"}""");
            string line = await WaitCaptureAsync(output, "\"id\":7", TimeSpan.FromSeconds(5));
            using var doc = JsonDocument.Parse(line);
            JsonElement error = doc.RootElement.GetProperty("error");
            await Assert.That(error.GetProperty("code").GetInt32()).IsEqualTo(IdeRpcException.HandlerError);
            string message = error.GetProperty("message").GetString()!;
            await Assert.That(message).IsEqualTo("IDE bridge request handler failed.");
            await Assert.That(message).DoesNotContain(secret);
            await Assert.That(logger.HasExceptionContaining(secret)).IsTrue();
        }
        finally
        {
            input.Close();
            await serve.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Test]
    public async Task Closing_Stdio_Ends_The_Bridge()
    {
        await using var harness = new IdeHarness(sessionId: "s1");

        harness.Input.Close();
        await harness.ServeTask.WaitAsync(TimeSpan.FromSeconds(5));
    }

    // ── Harness ────────────────────────────────────────────────────────────

    /// <summary>
    ///     In-memory editor side of the bridge: pushes NDJSON requests into a
    ///     blocking reader and captures response/notification lines written by
    ///     the bridge.
    /// </summary>
    private sealed class BlockingLineReader : TextReader
    {
        private readonly Channel<string> _lines = Channel.CreateUnbounded<string>(
            new UnboundedChannelOptions { SingleReader = true });

        public void PushLine(string line) => _lines.Writer.TryWrite(line);

        public void Close() => _lines.Writer.TryComplete();

        public override async ValueTask<string?> ReadLineAsync(CancellationToken ct)
        {
            try
            {
                return await _lines.Reader.ReadAsync(ct).ConfigureAwait(false);
            }
            catch (ChannelClosedException)
            {
                return null; // EOF semantics
            }
        }

        public override int Read(char[] buffer, int index, int count) => throw new NotSupportedException();
    }

    /// <summary>Full editor-side harness around <see cref="IdeSessionBridge" />.</summary>
    private sealed class IdeHarness : IAsyncDisposable
    {
        private readonly Lock _outputLock = new();
        private readonly StringBuilder _output = new();
        private int _nextId;

        public IdeHarness(string? sessionId, IdeSessionBridgeOptions? options = null)
        {
            Input = new BlockingLineReader();
            Client = new StubHarborClient();
            Bridge = new IdeSessionBridge(Client, Input, new LockingWriter(this), sessionId, NullLogger.Instance, options);
            ServeTask = Task.Run(() => Bridge.RunAsync(CancellationToken.None));
        }

        public BlockingLineReader Input { get; }

        public StubHarborClient Client { get; }

        public IdeSessionBridge Bridge { get; }

        public Task ServeTask { get; }

        /// <summary>Sends a JSON-RPC request and awaits the matching response.</summary>
        public async Task<JsonElement> RequestAsync(string method, string? paramsJson = null, TimeSpan? timeout = null)
        {
            int id = Interlocked.Increment(ref _nextId);
            string paramsPart = paramsJson is null ? string.Empty : $",\"params\":{paramsJson}";
            Input.PushLine($$"""{"jsonrpc":"2.0","id":{{id}},"method":"{{method}}"{{paramsPart}}}""");

            string line = await WaitOutputAsync($"\"id\":{id}", timeout ?? TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.TryGetProperty("error", out JsonElement error))
            {
                throw new IdeRpcException(
                    error.GetProperty("code").GetInt32(),
                    error.GetProperty("message").GetString() ?? "bridge error");
            }

            return doc.RootElement.GetProperty("result").Clone();
        }

        /// <summary>Polls the captured output for the first line containing <paramref name="fragment" />.</summary>
        public async Task<string> WaitOutputAsync(string fragment, TimeSpan? timeout = null)
        {
            var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
            while (DateTime.UtcNow < deadline)
            {
                lock (_outputLock)
                {
                    string[] lines = _output.ToString().Split('\n');
                    string? match = lines.FirstOrDefault(l => l.Contains(fragment, StringComparison.Ordinal));
                    if (match is not null) return match.TrimEnd('\r');
                }

                await Task.Delay(15).ConfigureAwait(false);
            }

            lock (_outputLock)
            {
                throw new TimeoutException($"No output line containing '{fragment}'. Captured: {_output}");
            }
        }

        public async ValueTask DisposeAsync()
        {
            Input.Close();
            try
            {
                await ServeTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // Bridge is torn down by DisposeAsync below.
            }

            await Bridge.DisposeAsync().ConfigureAwait(false);
        }

        /// <summary>
        ///     Writer that records into the harness buffer. The bridge serializes
        ///     all writes under its own semaphore; locking here is belt and braces.
        /// </summary>
        private sealed class LockingWriter(IdeHarness owner) : StringWriter
        {
            public override void Write(char value)
            {
                lock (owner._outputLock) _ = owner._output.Append(value);
            }

            public override void Write(string? value)
            {
                lock (owner._outputLock) _ = owner._output.Append(value);
            }

            public override void Write(char[] buffer, int index, int count)
            {
                lock (owner._outputLock) _ = owner._output.Append(buffer, index, count);
            }

            public override async Task WriteAsync(string? value)
            {
                if (value is null) return;
                lock (owner._outputLock) _ = owner._output.Append(value);
                await Task.CompletedTask.ConfigureAwait(false);
            }

            public override async Task WriteLineAsync(string? value)
            {
                lock (owner._outputLock) _ = owner._output.Append(value).Append('\n');
                await Task.CompletedTask.ConfigureAwait(false);
            }

            public override async Task WriteAsync(ReadOnlyMemory<char> buffer, CancellationToken ct = default)
            {
                lock (owner._outputLock) _ = owner._output.Append(buffer.Span);
                await Task.CompletedTask.ConfigureAwait(false);
            }

            public override async Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken ct = default)
            {
                lock (owner._outputLock) _ = owner._output.Append(buffer.Span).Append('\n');
                await Task.CompletedTask.ConfigureAwait(false);
            }

            public override async Task FlushAsync(CancellationToken ct = default)
            {
                await Task.CompletedTask.ConfigureAwait(false);
            }

            public override Encoding Encoding => Encoding.UTF8;
        }
    }
}
