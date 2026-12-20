using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Ipc;
using Harbor.Ipc.Protocol;
using Harbor.Logging;
using Harbor.Registries.Events;
using Harbor.Storage.Jsonl;
using Harbor.TestKit;
using Harbor.Tui.AnsiPlain;
using Harbor.Ui.Framework.State;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.LoadTests;

/// <summary>One stress scenario's JSONL metric record.</summary>
public sealed record StressScenarioResult(
    string Scenario,
    int Iterations,
    double DurationMs,
    long AllocatedBytes,
    string Status,
    string? Error,
    ProcessMetricsSnapshot Metrics);

/// <summary>
///     Deterministic, lightweight stress/soak harness. Each scenario runs a
///     fixed amount of real product-path work and reports one machine-readable
///     JSONL metric record (duration, allocated bytes, RSS/GC/OS metrics when
///     available). No time budget is asserted here; CI tests only pin shape and
///     correctness so shared-runner noise never turns a stress run red.
/// </summary>
public static class StressHarness
{
    /// <summary>Canonical scenario names in execution order.</summary>
    public static readonly string[] AllScenarios =
    [
        "streaming-bursts",
        "frame-ticks-render",
        "event-bus-bursts",
        "ipc-reconnect",
        "storage-appends-reads",
    ];

    /// <summary>Run one named scenario or <c>all</c>.</summary>
    public static async Task<IReadOnlyList<StressScenarioResult>> RunAsync(
        string scenario, int iterations, CancellationToken ct = default)
    {
        string normalized = (scenario ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized == "all")
        {
            var all = new List<StressScenarioResult>(AllScenarios.Length);
            foreach (string name in AllScenarios)
            {
                all.Add(await RunOneAsync(name, iterations, ct).ConfigureAwait(false));
            }

            return all;
        }

        if (Array.IndexOf(AllScenarios, normalized) < 0)
        {
            throw new ArgumentException(
                $"unknown stress scenario '{scenario}' (expected all or {string.Join(", ", AllScenarios)})",
                nameof(scenario));
        }

        return [await RunOneAsync(normalized, iterations, ct).ConfigureAwait(false)];
    }

    /// <summary>Serialize one metric record as a single JSON object line.</summary>
    public static string FormatJsonl(StressScenarioResult result)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("schema", "harbor.stress.metrics/1");
            writer.WriteString("ts", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            writer.WriteString("scenario", result.Scenario);
            writer.WriteNumber("iterations", result.Iterations);
            writer.WriteNumber("duration_ms", Math.Round(result.DurationMs, 3));
            writer.WriteNumber("allocated_bytes", result.AllocatedBytes);
            writer.WriteString("status", result.Status);
            if (result.Error is not null) writer.WriteString("error", result.Error);
            WriteNullable(writer, "heap_bytes", result.Metrics.HeapBytes);
            WriteNullable(writer, "rss_bytes", result.Metrics.WorkingSetBytes);
            WriteNullable(writer, "peak_rss_bytes", result.Metrics.PeakWorkingSetBytes);
            WriteNullable(writer, "gc_allocated_bytes", result.Metrics.GcAllocatedBytes);
            WriteNullable(writer, "gc_pause_ms", result.Metrics.GcPauseMilliseconds);
            WriteNullable(writer, "gc_gen0_collections", result.Metrics.GcGen0Collections);
            WriteNullable(writer, "gc_gen1_collections", result.Metrics.GcGen1Collections);
            WriteNullable(writer, "gc_gen2_collections", result.Metrics.GcGen2Collections);
            WriteNullable(writer, "io_read_bytes", result.Metrics.IoReadBytes);
            WriteNullable(writer, "io_write_bytes", result.Metrics.IoWriteBytes);
            WriteNullable(writer, "io_rchar_bytes", result.Metrics.IoRcharBytes);
            WriteNullable(writer, "io_wchar_bytes", result.Metrics.IoWcharBytes);
            WriteNullable(writer, "cgroup_memory_current_bytes", result.Metrics.CgroupMemoryCurrentBytes);
            WriteNullable(writer, "cgroup_memory_peak_bytes", result.Metrics.CgroupMemoryPeakBytes);
            writer.WriteEndObject();
            writer.Flush();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static async Task<StressScenarioResult> RunOneAsync(
        string scenario, int iterations, CancellationToken ct)
    {
        int count = Math.Max(1, iterations);
        long beforeAllocated = GC.GetTotalAllocatedBytes(precise: true);
        long started = Stopwatch.GetTimestamp();
        string status = "ok";
        string? error = null;
        try
        {
            await ExecuteAsync(scenario, count, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            status = "error";
            error = ex.GetType().Name + ": " + ex.Message;
        }

        long elapsed = Stopwatch.GetTimestamp() - started;
        long allocated = GC.GetTotalAllocatedBytes(precise: true) - beforeAllocated;
        ProcessMetricsSnapshot metrics = ProcessMetrics.Capture();
        return new StressScenarioResult(
            scenario,
            count,
            elapsed * 1000.0 / Stopwatch.Frequency,
            Math.Max(0, allocated),
            status,
            error,
            metrics);
    }

    private static Task ExecuteAsync(string scenario, int iterations, CancellationToken ct) =>
        scenario switch
        {
            "streaming-bursts" => StreamingBurstsAsync(iterations, ct),
            "frame-ticks-render" => FrameTicksRenderAsync(iterations, ct),
            "event-bus-bursts" => EventBusBurstsAsync(iterations, ct),
            "ipc-reconnect" => IpcReconnectAsync(iterations, ct),
            "storage-appends-reads" => StorageAppendsReadsAsync(iterations, ct),
            _ => throw new ArgumentException($"unknown stress scenario '{scenario}'", nameof(scenario)),
        };

    private static Task StreamingBurstsAsync(int iterations, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var store = new UiStore();
        var partial = AssistantMessage.Empty("stress-session", "stress-model");
        MessageStartEvent start = TestEvents.MessageStart(partial);
        MessageUpdateEvent delta = TestEvents.TextDeltaUpdate("t", "stress token ", partial);
        MessageEndEvent end = TestEvents.MessageEnd(partial);
        for (int i = 0; i < iterations; i++)
        {
            if (i % 32 == 0) store.Dispatch(new ChatAppMsg.Agent(start));
            store.Dispatch(new ChatAppMsg.Agent(delta));
            if (i % 32 == 31) store.Dispatch(new ChatAppMsg.Agent(end));
        }

        if (store.State.Revision <= 0)
        {
            throw new InvalidOperationException("streaming burst produced no UI state transition");
        }

        return Task.CompletedTask;
    }

    private static async Task FrameTicksRenderAsync(int iterations, CancellationToken ct)
    {
        using var renderer = new PlainTuiRenderer(TextWriter.Null);
        Result init = await renderer.InitializeAsync(ct).ConfigureAwait(false);
        if (init.IsFailure) throw new InvalidOperationException("renderer init failed: " + init.Error);

        var partial = AssistantMessage.Empty("stress-session", "stress-model");
        await renderer.RenderAsync(TestEvents.MessageStart(partial), ct).ConfigureAwait(false);
        MessageUpdateEvent delta = TestEvents.TextDeltaUpdate("t", "stress token ", partial);
        for (int i = 0; i < iterations; i++)
        {
            await renderer.RenderAsync(delta, ct).ConfigureAwait(false);
        }

        await renderer.RenderAsync(TestEvents.MessageEnd(partial), ct).ConfigureAwait(false);
    }

    private static async Task EventBusBurstsAsync(int iterations, CancellationToken ct)
    {
        var bus = new InMemoryEventBus();
        int received = 0;
        using IDisposable subscription = bus.Subscribe((AgentEvent _, CancellationToken _) =>
        {
            Interlocked.Increment(ref received);
            return ValueTask.CompletedTask;
        });
        TurnStartEvent evt = TestEvents.TurnStart(1, "stress-session");
        for (int i = 0; i < iterations; i++)
        {
            ct.ThrowIfCancellationRequested();
            await bus.PublishAsync(evt, ct).ConfigureAwait(false);
        }

        if (received != iterations)
        {
            throw new InvalidOperationException($"event bus delivered {received} of {iterations} events");
        }
    }

    private static async Task IpcReconnectAsync(int iterations, CancellationToken ct)
    {
        int dials = 0;
        await using var wrapper = new ReconnectableRpcClient(
            _ =>
            {
                Interlocked.Increment(ref dials);
                return Task.FromResult<IIpcClientTransport>(new StressTransport());
            },
            _ => new StressRpcClient(),
            NullLogger.Instance);

        for (int i = 0; i < iterations; i++)
        {
            ct.ThrowIfCancellationRequested();
            await wrapper.ConnectAsync(ct).ConfigureAwait(false);
            await wrapper.CutCurrentConnectionForTestAsync().ConfigureAwait(false);
        }

        await wrapper.ConnectAsync(ct).ConfigureAwait(false);
        int expected = iterations + 1;
        if (dials != expected)
        {
            throw new InvalidOperationException($"IPC reconnect dialed {dials} times, expected {expected}");
        }
    }

    private static async Task StorageAppendsReadsAsync(int iterations, CancellationToken ct)
    {
        string root = Path.Combine(Path.GetTempPath(), "harbor-stress-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new JsonlSessionStore(root, NullLogger<JsonlSessionStore>.Instance);
            Result<Session> created = await store.CreateAsync(
                "/tmp", "code", "mock", "stress-model", ct).ConfigureAwait(false);
            if (created.IsFailure) throw new InvalidOperationException("create failed: " + created.Error);
            string sessionId = created.Value.Id;
            DateTimeOffset now = DateTimeOffset.UtcNow;
            for (int i = 0; i < iterations; i++)
            {
                ct.ThrowIfCancellationRequested();
                UserMessage user = TestMessages.User(
                    $"stress prompt {i}", sessionId: sessionId, createdAt: now.AddMilliseconds(i), model: "stress-model");
                AssistantMessage assistant = TestMessages.Assistant(
                    $"stress answer {i}", sessionId: sessionId, createdAt: now.AddMilliseconds(i + 1), model: "stress-model");
                Result userResult = await store.AppendMessageAsync(sessionId, user, ct).ConfigureAwait(false);
                if (userResult.IsFailure) throw new InvalidOperationException("append user failed: " + userResult.Error);
                Result assistantResult = await store.AppendMessageAsync(sessionId, assistant, ct).ConfigureAwait(false);
                if (assistantResult.IsFailure) throw new InvalidOperationException("append assistant failed: " + assistantResult.Error);
            }

            Result<IReadOnlyList<AgentMessage>> read = await store.GetMessagesAsync(sessionId, ct).ConfigureAwait(false);
            if (read.IsFailure) throw new InvalidOperationException("read failed: " + read.Error);
            int expected = iterations * 2;
            if (read.Value.Count != expected)
            {
                throw new InvalidOperationException($"storage read returned {read.Value.Count} messages, expected {expected}");
            }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void WriteNullable(Utf8JsonWriter writer, string name, long? value)
    {
        if (value is { } number) writer.WriteNumber(name, number);
    }

    private static void WriteNullable(Utf8JsonWriter writer, string name, double? value)
    {
        if (value is { } number && double.IsFinite(number)) writer.WriteNumber(name, Math.Round(number, 3));
    }

    private sealed class StressTransport : IIpcClientTransport
    {
        public string Endpoint => "stress://ipc";
        public bool IsBound => false;
        public Task<Stream> ConnectAsync(CancellationToken ct = default) => Task.FromResult<Stream>(Stream.Null);
        public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StressRpcClient : IRpcClient
    {
        private readonly Channel<EventFrame> _frames = Channel.CreateUnbounded<EventFrame>();

        public ChannelReader<EventFrame> EventFrames => _frames.Reader;

        public event EventHandler ConnectionLost
        {
            add { }
            remove { }
        }

        public Task ConnectAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        public Task<HarborResponse> SendAsync(HarborRequest request, CancellationToken ct = default) =>
            Task.FromResult<HarborResponse>(new ErrorResponse { Message = "stress harness never sends" });

        public ValueTask DisposeAsync()
        {
            _frames.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }
}
