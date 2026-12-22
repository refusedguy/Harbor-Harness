using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace Harbor.Logging;

/// <summary>Thin JSONL flight recorder for the four coarse <c>Harbor</c> activity spans.</summary>
public sealed class TraceRecorder : IDisposable
{
    public const string SourceName = "Harbor";
    /// <summary>Opt-in debug capture switch; truthy values are <c>1</c>, <c>true</c>, <c>yes</c> and <c>on</c>.</summary>
    public const string DebugEnvironmentVariable = "HARBOR_DEBUG";
    /// <summary>Activity source name for opt-in debug events; listened to only when <c>HARBOR_DEBUG</c> is on.</summary>
    public const string DebugSourceName = "Harbor.Debug";
    public const string TracesDirectoryName = "traces";
    public const string VerboseEnvironmentVariable = "HARBOR_TRACE_VERBOSE";
    public const string HarborHomeVariable = "HARBOR_HOME";

    private static readonly Meter RecorderMeter = new(SourceName);
    private static readonly Counter<long> RecordedCounter = RecorderMeter.CreateCounter<long>("trace.recorded");
    private static readonly Counter<long> DroppedCounter = RecorderMeter.CreateCounter<long>("trace.dropped");
    private static readonly Counter<long> ErrorsCounter = RecorderMeter.CreateCounter<long>("trace.errors");

    private readonly Channel<(string, byte[])> _channel;
    private readonly Task _consumer;
    private readonly ActivityListener? _listener;
    private readonly bool _verbose;
    private readonly bool _debug;
    private readonly Func<string, Stream>? _openStream;
    private readonly string _tracesDirectory;
    private int _dropped, _written, _errors;
    private bool _disabled, _disposed;

    /// <summary>Resolve <c>&lt;harbor-home&gt;/traces</c>, honoring <c>HARBOR_HOME</c>.</summary>
    public static string ResolveTracesDirectory(string? harborHome = null) =>
        Path.Combine(ResolveHarborHome(harborHome), TracesDirectoryName);

    /// <summary>Start recording; never throws, an unwritable directory leaves it inert.</summary>
    public static TraceRecorder Start(string? harborHome = null, int capacity = 256) =>
        new(ResolveTracesDirectory(harborHome), capacity, openStream: null, verbose: ReadVerboseFlag(), debug: ReadDebugFlag());

    /// <summary>Sanitize a session id into a safe single-file-name component.</summary>
    public static string SanitizeSessionId(string? sessionId)
    {
        if (sessionId is null || string.IsNullOrWhiteSpace(sessionId)) return "default";
        int length = Math.Min(sessionId.Length, 128);
        var builder = new StringBuilder(length);
        foreach (char c in sessionId.AsSpan(0, length))
            builder.Append(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_');
        string sanitized = builder.ToString().Trim('.');
        return sanitized.Length == 0 ? "default" : sanitized;
    }

    internal TraceRecorder(string tracesDirectory, int capacity, Func<string, Stream>? openStream = null, bool verbose = false, bool debug = false)
    {
        _tracesDirectory = tracesDirectory;
        _verbose = verbose;
        _debug = debug;
        _openStream = openStream;
        // TryWrite only: a full queue drops and counts instead of blocking the agent.
        _channel = Channel.CreateBounded<(string, byte[])>(new BoundedChannelOptions(Math.Max(1, capacity))
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
        });
        try
        {
            Directory.CreateDirectory(tracesDirectory);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            _disabled = true;
            _channel.Writer.TryComplete();
            _consumer = Task.CompletedTask;
            return;
        }

        _consumer = Task.Run(ConsumeAsync);
        if (_debug)
        {
            try
            {
                IReadOnlyList<StartupDebug.Phase> phases = StartupDebug.Drain(out double totalMs);
                if (phases.Count > 0)
                {
                    Enqueue("startup", BuildStartupRecord(phases, totalMs));
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
            {
                Interlocked.Increment(ref _errors);
                ErrorsCounter.Add(1);
            }
        }

        var listener = new ActivityListener
        {
            ShouldListenTo = source => string.Equals(source.Name, SourceName, StringComparison.Ordinal)
                || (_debug && string.Equals(source.Name, DebugSourceName, StringComparison.Ordinal)),
            Sample = SampleAllData,
            ActivityStopped = OnActivityStopped,
        };
        _listener = listener;
        ActivitySource.AddActivityListener(listener);
    }

    internal int DroppedCount => Volatile.Read(ref _dropped);
    internal int WrittenCount => Volatile.Read(ref _written);
    internal bool IsDisabled => Volatile.Read(ref _disabled);

    /// <summary>Stop listening, drain queued records and release files.</summary>
    public void Dispose()
    {
        if (Volatile.Read(ref _disposed)) return;
        Volatile.Write(ref _disposed, true);
        _listener?.Dispose();
        _channel.Writer.TryComplete();
        if (_consumer.IsCompleted) return;
        try { _consumer.Wait(TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { /* ConsumeAsync absorbs its own failures. */ }
    }

    private static string ResolveHarborHome(string? harborHome)
    {
        if (harborHome is { Length: > 0 }) return harborHome;
        if (Environment.GetEnvironmentVariable(HarborHomeVariable) is { Length: > 0 } custom) return custom;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".harbor");
    }

    private static bool ReadVerboseFlag() =>
        IsEnabledValue(Environment.GetEnvironmentVariable(VerboseEnvironmentVariable));

    private static bool ReadDebugFlag() =>
        IsEnabledValue(Environment.GetEnvironmentVariable(DebugEnvironmentVariable));

    internal static bool IsEnabledValue(string? value) =>
        value is "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value, "on", StringComparison.OrdinalIgnoreCase);

    private static ActivitySamplingResult SampleAllData(ref ActivityCreationOptions<ActivityContext> _) =>
        ActivitySamplingResult.AllDataAndRecorded;

    private async Task ConsumeAsync()
    {
        var streams = new Dictionary<string, Stream>(StringComparer.Ordinal);
        try
        {
            await foreach (var item in _channel.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                if (Volatile.Read(ref _disabled)) break;
                string sessionId = item.Item1;
                byte[] line = item.Item2;
                try
                {
                    Stream stream = GetStream(streams, sessionId);
                    await stream.WriteAsync(line.AsMemory(), CancellationToken.None).ConfigureAwait(false);
                    await stream.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                    Interlocked.Increment(ref _written);
                    RecordedCounter.Add(1);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
                {
                    Interlocked.Increment(ref _errors);
                    ErrorsCounter.Add(1);
                    Disable(streams);
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            Interlocked.Increment(ref _errors);
            ErrorsCounter.Add(1);
            Disable(streams);
        }
        finally
        {
            foreach (Stream stream in streams.Values)
            {
                try { stream.Dispose(); }
                catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException) { Interlocked.Increment(ref _errors); }
            }
        }
    }

    private Stream GetStream(Dictionary<string, Stream> streams, string sessionId)
    {
        if (streams.TryGetValue(sessionId, out Stream? existing)) return existing;
        string path = Path.Combine(_tracesDirectory, sessionId + ".jsonl");
        Stream stream = _openStream is null
            ? new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true)
            : _openStream(path);
        streams[sessionId] = stream;
        return stream;
    }

    private void Disable(Dictionary<string, Stream> streams)
    {
        Volatile.Write(ref _disabled, true);
        foreach (Stream stream in streams.Values)
        {
            try { stream.Dispose(); }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException) { Interlocked.Increment(ref _errors); }
        }
        streams.Clear();
        _channel.Writer.TryComplete();
    }

    private void OnActivityStopped(Activity activity)
    {
        if (Volatile.Read(ref _disposed) || Volatile.Read(ref _disabled)) return;
        try
        {
            if (string.Equals(activity.Source.Name, DebugSourceName, StringComparison.Ordinal))
            {
                if (!_debug) return;
                string debugKind = activity.OperationName;
                if (debugKind.Length == 0) return;
                string debugSession = SanitizeSessionId(TagText(activity, "session.id"));
                Enqueue(debugSession, BuildDebugRecord(activity, debugKind, debugSession));
                return;
            }

            string kind;
            string operation = activity.OperationName;
            if (string.Equals(operation, "Tool.Repair", StringComparison.Ordinal))
            {
                kind = "repair";
            }
            else
            {
                kind = operation switch
                {
                    "Turn" => "turn", "LLM.Call" => "llm", "Tool.Execute" => "tool", "Permission.Check" => "permission",
                    _ => string.Empty,
                };
            }
            if (kind.Length == 0) return;
            string sessionId = SanitizeSessionId(TagText(activity, "session.id"));
            Enqueue(sessionId, BuildRecord(activity, kind, sessionId));
            if (_debug && kind == "llm")
            {
                Enqueue(sessionId, BuildProviderDebugRecord(activity, sessionId));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            Interlocked.Increment(ref _errors);
            ErrorsCounter.Add(1);
        }
    }

    private void Enqueue(string sessionId, byte[] line)
    {
        if (!_channel.Writer.TryWrite((sessionId, line)))
        {
            Interlocked.Increment(ref _dropped);
            DroppedCounter.Add(1);
        }
    }

    private byte[] BuildRecord(Activity activity, string kind, string sessionId)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("ts", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            writer.WriteString("kind", kind);
            writer.WriteString("session_id", sessionId);
            WriteLinkage(writer, activity);
            WriteDouble(writer, "duration_ms", Math.Round(activity.Duration.TotalMilliseconds, 3));
            string? error = null;
            if (kind == "turn")
            {
                WriteLong(writer, "turn_id", TagLong(activity, "turn.id"));
                WriteText(writer, "model", TagText(activity, "gen_ai.request.model") ?? TagText(activity, "model"));
                WriteText(writer, "stop_reason", TagText(activity, "turn.stop_reason"));
                WriteLong(writer, "tokens_in", TagLong(activity, "tokens.in"));
                WriteLong(writer, "tokens_out", TagLong(activity, "tokens.out"));
                WriteLong(writer, "tokens_cache_read", TagLong(activity, "tokens.cache_read"));
                WriteLong(writer, "tokens_cache_write", TagLong(activity, "tokens.cache_write"));
                WriteLong(writer, "tokens_reasoning", TagLong(activity, "tokens.reasoning"));
                WriteDouble(writer, "cost_usd", TagDouble(activity, "turn.cost_usd"));
                WriteContextFields(writer, activity);
                error = TagText(activity, "error") ?? StatusError(activity);
            }
            else if (kind == "llm")
            {
                WriteText(writer, "provider", TagText(activity, "gen_ai.provider.name"));
                WriteText(writer, "model", TagText(activity, "gen_ai.request.model"));
                WriteLong(writer, "tokens_in", TagLong(activity, "gen_ai.prompt.tokens"));
                WriteLong(writer, "tokens_out", TagLong(activity, "gen_ai.completion.tokens"));
                WriteLong(writer, "tokens_cache_read", TagLong(activity, "gen_ai.cache_read.tokens"));
                WriteLong(writer, "tokens_cache_write", TagLong(activity, "gen_ai.cache_write.tokens"));
                WriteLong(writer, "tokens_reasoning", TagLong(activity, "gen_ai.reasoning.tokens"));
                WriteDouble(writer, "cost_usd", TagDouble(activity, "llm.cost_usd"));
                WriteDouble(writer, "ttft_ms", TagDouble(activity, "llm.ttft_ms"));
                WriteLong(writer, "retries", TagLong(activity, "llm.retries"));
                long? status = TagLong(activity, "http.status_code");
                WriteLong(writer, "http_status", status);
                WriteSafeText(writer, "error_kind", TagText(activity, "llm.error_kind"));
                WriteContextFields(writer, activity);
                error = TagText(activity, "error") ?? StatusError(activity);
                if (error is null && status.HasValue && status.Value >= 400) error = "HTTP " + status.Value.ToString(CultureInfo.InvariantCulture);
            }
            else if (kind == "tool")
            {
                WriteText(writer, "name", TagText(activity, "gen_ai.tool.name"));
                object? rawArgs = activity.GetTagItem("tool.args");
                WriteText(writer, "args", rawArgs is null ? null : TraceRedaction.FormatArgs(rawArgs));
                WriteText(writer, "outcome", TagText(activity, "tool.outcome"));
                WriteText(writer, "raw_outcome", TagText(activity, "tool.raw_outcome"));
                if (_debug)
                {
                    WriteSafeText(writer, "call_id", TagText(activity, "gen_ai.tool.call.id"));
                    WriteLong(writer, "exit_code", TagLong(activity, "tool.exit_code"));
                    WriteSafeText(writer, "error_code", TagText(activity, "tool.error_code"));
                }
                error = TagText(activity, "tool.error") ?? TagText(activity, "error") ?? StatusError(activity);
            }
            else if (kind == "repair")
            {
                WriteText(writer, "name", TagText(activity, "gen_ai.tool.name"));
                WriteSafeText(writer, "method", TagText(activity, "repair.method"));
                WriteSafeText(writer, "phase", TagText(activity, "repair.phase"));
                WriteSafeText(writer, "status", TagText(activity, "repair.status"));
                WriteSafeText(writer, "detail", TagText(activity, "repair.detail"));
                WriteSafeText(writer, "execution_success", TagText(activity, "repair.execution_success"));
                error = TagText(activity, "error") ?? StatusError(activity);
            }
            else if (kind == "permission")
            {
                WriteText(writer, "name", TagText(activity, "permission.tool"));
                WriteText(writer, "decision", TagText(activity, "permission.decision"));
                WriteText(writer, "policy", TagText(activity, "permission.policy"));
                error = TagText(activity, "error") ?? StatusError(activity);
            }

            WriteSafeText(writer, "error", error);
            if (_verbose) WriteDetails(writer, activity);
            writer.WriteEndObject();
            writer.Flush();
        }
        return FinishLine(buffer);
    }

    private byte[] BuildProviderDebugRecord(Activity activity, string sessionId)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("ts", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            writer.WriteString("kind", "provider");
            writer.WriteString("session_id", sessionId);
            WriteLinkage(writer, activity);
            WriteDouble(writer, "duration_ms", Math.Round(activity.Duration.TotalMilliseconds, 3));
            WriteSafeText(writer, "op", "call");
            WriteSafeText(writer, "provider", TagText(activity, "gen_ai.provider.name"));
            WriteSafeText(writer, "model", TagText(activity, "gen_ai.request.model") ?? TagText(activity, "model"));
            long? status = TagLong(activity, "http.status_code");
            WriteLong(writer, "http_status", status);
            WriteDouble(writer, "ttft_ms", TagDouble(activity, "llm.ttft_ms"));
            long? tokensIn = TagLong(activity, "gen_ai.prompt.tokens");
            long? cacheRead = TagLong(activity, "gen_ai.cache_read.tokens");
            WriteLong(writer, "tokens_in", tokensIn);
            WriteLong(writer, "tokens_out", TagLong(activity, "gen_ai.completion.tokens"));
            WriteLong(writer, "tokens_cache_read", cacheRead);
            WriteLong(writer, "tokens_cache_write", TagLong(activity, "gen_ai.cache_write.tokens"));
            WriteCacheHit(writer, tokensIn, cacheRead);
            WriteLong(writer, "retries", TagLong(activity, "llm.retries"));
            WriteSafeText(writer, "error_kind", TagText(activity, "llm.error_kind"));
            string? error = TagText(activity, "error") ?? StatusError(activity);
            if (error is null && status.HasValue && status.Value >= 400)
            {
                error = "HTTP " + status.Value.ToString(CultureInfo.InvariantCulture);
            }
            WriteSafeText(writer, "error", error);
            writer.WriteEndObject();
            writer.Flush();
        }
        return FinishLine(buffer);
    }

    private static byte[] BuildDebugRecord(Activity activity, string kind, string sessionId)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("ts", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            writer.WriteString("kind", kind);
            writer.WriteString("session_id", sessionId);
            WriteLinkage(writer, activity);
            WriteDouble(writer, "duration_ms", Math.Round(activity.Duration.TotalMilliseconds, 3));
            if (kind == "ipc")
            {
                WriteSafeText(writer, "op", TagText(activity, "ipc.op"));
                WriteSafeText(writer, "side", TagText(activity, "ipc.side"));
                WriteSafeText(writer, "request_type", TagText(activity, "ipc.request_type"));
                WriteSafeText(writer, "response_type", TagText(activity, "ipc.response_type"));
                WriteLong(writer, "attempt", TagLong(activity, "ipc.attempt"));
                WriteDouble(writer, "delay_ms", TagDouble(activity, "ipc.delay_ms"));
            }
            else if (kind == "provider")
            {
                WriteSafeText(writer, "op", TagText(activity, "provider.op") ?? "retry");
                WriteSafeText(writer, "provider", TagText(activity, "gen_ai.provider.name"));
                WriteSafeText(writer, "model", TagText(activity, "gen_ai.request.model"));
                WriteLong(writer, "attempt", TagLong(activity, "provider.attempt"));
                WriteSafeText(writer, "error_kind", TagText(activity, "provider.error_kind"));
                WriteDouble(writer, "retry_after_ms", TagDouble(activity, "provider.retry_after_ms"));
            }
            else if (kind == "lsp")
            {
                WriteSafeText(writer, "op", TagText(activity, "lsp.op"));
                WriteSafeText(writer, "file", TagText(activity, "lsp.file"));
                WriteSafeText(writer, "server", TagText(activity, "lsp.server"));
                WriteLong(writer, "diagnostic_count", TagLong(activity, "lsp.diagnostic_count"));
                WriteLong(writer, "timed_out", TagLong(activity, "lsp.timed_out"));
            }
            else if (kind == "compaction")
            {
                WriteSafeText(writer, "op", TagText(activity, "compaction.op"));
                WriteSafeText(writer, "trigger", TagText(activity, "compaction.trigger"));
                WriteSafeText(writer, "retry_kind", TagText(activity, "compaction.retry_kind"));
                WriteLong(writer, "estimate_tokens", TagLong(activity, "compaction.estimate_tokens"));
                WriteLong(writer, "actual_tokens", TagLong(activity, "compaction.actual_tokens"));
                WriteLong(writer, "savings", TagLong(activity, "compaction.savings"));
                WriteLong(writer, "pruned_messages", TagLong(activity, "compaction.pruned_messages"));
                WriteLong(writer, "retries", TagLong(activity, "compaction.retries"));
                WriteLong(writer, "attempt", TagLong(activity, "compaction.attempt"));
            }
            else if (kind == "memory")
            {
                WriteLong(writer, "turn_id", TagLong(activity, "turn.id"));
                WriteLong(writer, "heap_bytes", TagLong(activity, "heap_bytes"));
                WriteLong(writer, "working_set_bytes", TagLong(activity, "working_set_bytes"));
                WriteLong(writer, "threads", TagLong(activity, "threads"));
            }

            WriteSafeText(writer, "error", TagText(activity, "error") ?? StatusError(activity));
            writer.WriteEndObject();
            writer.Flush();
        }
        return FinishLine(buffer);
    }

    private static byte[] BuildStartupRecord(IReadOnlyList<StartupDebug.Phase> phases, double totalMs)
    {
        long heapBytes = 0;
        long workingSetBytes = 0;
        long threads = 0;
        try
        {
            heapBytes = GC.GetTotalMemory(forceFullCollection: false);
            using Process process = Process.GetCurrentProcess();
            workingSetBytes = process.WorkingSet64;
            threads = process.Threads.Count;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            // Snapshot metrics are best-effort; the phase summary still lands.
        }

        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("ts", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            writer.WriteString("kind", "startup");
            writer.WriteString("session_id", "startup");
            writer.WriteStartArray("phases");
            foreach (StartupDebug.Phase phase in phases)
            {
                writer.WriteStartObject();
                writer.WriteString("name", phase.Name);
                writer.WriteNumber("ms", phase.Milliseconds);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            WriteDouble(writer, "total_ms", Math.Round(totalMs, 3));
            WriteLong(writer, "heap_bytes", heapBytes);
            WriteLong(writer, "working_set_bytes", workingSetBytes);
            WriteLong(writer, "threads", threads);
            writer.WriteEndObject();
            writer.Flush();
        }
        return FinishLine(buffer);
    }

    private static byte[] FinishLine(ArrayBufferWriter<byte> buffer)
    {
        byte[] line = new byte[buffer.WrittenCount + 1];
        buffer.WrittenSpan.CopyTo(line);
        line[^1] = (byte)'\n';
        return line;
    }

    private static void WriteCacheHit(Utf8JsonWriter writer, long? tokensIn, long? cacheRead)
    {
        if (cacheRead is not { } cached) return;
        long input = Math.Max(0, tokensIn ?? 0);
        long total = input + Math.Max(0, cached);
        if (total <= 0) return;
        WriteDouble(writer, "cache_hit_pct", Math.Round(cached * 100.0 / total, 3));
    }

    private static void WriteDetails(Utf8JsonWriter writer, Activity activity)
    {
        writer.WriteStartObject("details");
        foreach (KeyValuePair<string, object?> tag in activity.TagObjects)
        {
            if (tag.Key == "tool.args") continue;
            if (TraceRedaction.RedactValue(tag.Key, tag.Value) is { } value) writer.WriteString(tag.Key, value);
        }
        writer.WriteEndObject();
    }

    private static string? StatusError(Activity activity) => activity.Status == ActivityStatusCode.Error ? activity.StatusDescription : null;

    private static string? TagText(Activity activity, string key)
    {
        object? value = activity.GetTagItem(key);
        return value switch
        {
            null => null,
            string text => text,
            JsonElement element => element.ValueKind == JsonValueKind.String ? element.GetString() : element.GetRawText(),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture),
        };
    }

    private static long? TagLong(Activity activity, string key)
    {
        object? value = activity.GetTagItem(key);
        return value switch
        {
            int number => number, long number => number,
            string text when long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed) => parsed,
            _ => null,
        };
    }

    private static double? TagDouble(Activity activity, string key)
    {
        object? value = activity.GetTagItem(key);
        return value switch
        {
            double number => number, float number => number, int number => number, long number => number,
            decimal number => (double)number,
            string text when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) => parsed,
            _ => null,
        };
    }

    private static void WriteText(Utf8JsonWriter writer, string name, string? value) { if (value is not null) writer.WriteString(name, value); }
    private static void WriteSafeText(Utf8JsonWriter writer, string name, string? value) { if (value is not null) writer.WriteString(name, TraceRedaction.RedactText(value)); }

    private static void WriteContextFields(Utf8JsonWriter writer, Activity activity)
    {
        WriteLong(writer, "system_prompt_chars", TagLong(activity, "context.system_prompt_chars"));
        WriteLong(writer, "system_prompt_tokens_estimated", TagLong(activity, "context.system_prompt_tokens_estimated"));
        WriteLong(writer, "tool_definition_count", TagLong(activity, "context.tool_definition_count"));
        WriteLong(writer, "tool_definition_bytes", TagLong(activity, "context.tool_definition_bytes"));
        WriteLong(writer, "tool_definition_tokens_estimated", TagLong(activity, "context.tool_definition_tokens_estimated"));
        WriteLong(writer, "skill_catalog_count", TagLong(activity, "context.skill_catalog_count"));
        WriteLong(writer, "skill_catalog_chars", TagLong(activity, "context.skill_catalog_chars"));
        WriteLong(writer, "skill_catalog_tokens_estimated", TagLong(activity, "context.skill_catalog_tokens_estimated"));
        WriteLong(writer, "project_context_tokens_estimated", TagLong(activity, "context.project_context_tokens_estimated"));
        WriteLong(writer, "message_history_tokens_estimated", TagLong(activity, "context.message_history_tokens_estimated"));
        WriteLong(writer, "provider_input_tokens_actual", TagLong(activity, "context.provider_input_tokens_actual"));
        WriteLong(writer, "context_window", TagLong(activity, "context.context_window"));
        WriteLong(writer, "reserved_output_tokens", TagLong(activity, "context.reserved_output_tokens"));
        WriteLong(writer, "estimated_remaining_budget", TagLong(activity, "context.estimated_remaining_budget"));
    }

    private static void WriteLinkage(Utf8JsonWriter writer, Activity activity)
    {
        WriteText(writer, "parent_session_id", SanitizeLinkage(AncestorTagText(activity, "parent_session_id")));
        WriteText(writer, "subagent_id", SanitizeLinkage(AncestorTagText(activity, "subagent_id")));
    }

    private static string? SanitizeLinkage(string? value) =>
        string.IsNullOrEmpty(value) ? null : SanitizeSessionId(value);

    private static string? AncestorTagText(Activity activity, string key)
    {
        int depth = 0;
        for (Activity? current = activity; current is not null && depth < 32; current = current.Parent, depth++)
        {
            string? value = TagText(current, key);
            if (!string.IsNullOrEmpty(value))
                return value;
        }

        return null;
    }
    private static void WriteLong(Utf8JsonWriter writer, string name, long? value) { if (value.HasValue) writer.WriteNumber(name, value.Value); }
    private static void WriteDouble(Utf8JsonWriter writer, string name, double? value) { if (value is { } number && double.IsFinite(number)) writer.WriteNumber(name, number); }
}
