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
    private readonly Func<string, Stream>? _openStream;
    private readonly string _tracesDirectory;
    private int _dropped, _written, _errors;
    private bool _disabled, _disposed;

    /// <summary>Resolve <c>&lt;harbor-home&gt;/traces</c>, honoring <c>HARBOR_HOME</c>.</summary>
    public static string ResolveTracesDirectory(string? harborHome = null) =>
        Path.Combine(ResolveHarborHome(harborHome), TracesDirectoryName);

    /// <summary>Start recording; never throws, an unwritable directory leaves it inert.</summary>
    public static TraceRecorder Start(string? harborHome = null, int capacity = 256) =>
        new(ResolveTracesDirectory(harborHome), capacity, openStream: null, ReadVerboseFlag());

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

    internal TraceRecorder(string tracesDirectory, int capacity, Func<string, Stream>? openStream = null, bool verbose = false)
    {
        _tracesDirectory = tracesDirectory;
        _verbose = verbose;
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
        var listener = new ActivityListener
        {
            ShouldListenTo = static source => string.Equals(source.Name, SourceName, StringComparison.Ordinal),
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

    private static bool ReadVerboseFlag()
    {
        string? value = Environment.GetEnvironmentVariable(VerboseEnvironmentVariable);
        return value is "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "on", StringComparison.OrdinalIgnoreCase);
    }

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
            string kind = activity.OperationName switch
            {
                "Turn" => "turn", "LLM.Call" => "llm", "Tool.Execute" => "tool", "Permission.Check" => "permission",
                _ => string.Empty,
            };
            if (kind.Length == 0) return;
            string sessionId = SanitizeSessionId(TagText(activity, "session.id"));
            if (!_channel.Writer.TryWrite((sessionId, BuildRecord(activity, kind, sessionId))))
            {
                Interlocked.Increment(ref _dropped);
                DroppedCounter.Add(1);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            Interlocked.Increment(ref _errors);
            ErrorsCounter.Add(1);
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
                error = TagText(activity, "error") ?? StatusError(activity);
                if (error is null && status.HasValue && status.Value >= 400) error = "HTTP " + status.Value.ToString(CultureInfo.InvariantCulture);
            }
            else if (kind == "tool")
            {
                WriteText(writer, "name", TagText(activity, "gen_ai.tool.name"));
                object? rawArgs = activity.GetTagItem("tool.args");
                WriteText(writer, "args", rawArgs is null ? null : TraceRedaction.FormatArgs(rawArgs));
                WriteText(writer, "outcome", TagText(activity, "tool.outcome"));
                error = TagText(activity, "tool.error") ?? TagText(activity, "error") ?? StatusError(activity);
            }
            else if (kind == "permission")
            {
                WriteText(writer, "name", TagText(activity, "permission.tool"));
                WriteText(writer, "decision", TagText(activity, "permission.decision"));
                WriteText(writer, "policy", TagText(activity, "permission.policy"));
                error = TagText(activity, "error") ?? StatusError(activity);
            }

            WriteText(writer, "error", error);
            if (_verbose) WriteDetails(writer, activity);
            writer.WriteEndObject();
            writer.Flush();
        }
        byte[] line = new byte[buffer.WrittenCount + 1];
        buffer.WrittenSpan.CopyTo(line);
        line[^1] = (byte)'\n';
        return line;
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
    private static void WriteLong(Utf8JsonWriter writer, string name, long? value) { if (value.HasValue) writer.WriteNumber(name, value.Value); }
    private static void WriteDouble(Utf8JsonWriter writer, string name, double? value) { if (value is { } number && double.IsFinite(number)) writer.WriteNumber(name, number); }
}
