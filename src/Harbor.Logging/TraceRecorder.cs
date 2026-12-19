using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace Harbor.Logging;

/// <summary>
///     Thin flight recorder for session debugging. An <see cref="ActivityListener" />
///     on the <c>Harbor</c> source turns the four coarse semantic spans (turn,
///     LLM call, tool execution, permission decision) into JSONL lines under
///     <c>&lt;harbor-home&gt;/traces/&lt;session-id&gt;.jsonl</c>.
/// </summary>
/// <remarks>
///     <para>
///         The listener is fail-isolated and the writer is a single background
///         consumer over a small bounded channel. Callers never block: a full
///         channel drops the record and counts it. A failing sink disables the
///         recorder quietly; tracing can never crash or slow the agent.
///     </para>
///     <para>
///         Set <c>HARBOR_TRACE_VERBOSE=1</c> to attach the remaining span tags
///         to the same four event kinds. There is no per-token or per-frame
///         record.
///     </para>
/// </remarks>
public sealed class TraceRecorder : IDisposable
{
    /// <summary>The source name shared by Harbor's coarse activity instrumentation.</summary>
    public const string SourceName = "Harbor";

    /// <summary>Directory under the Harbor home that holds session trace files.</summary>
    public const string TracesDirectoryName = "traces";

    /// <summary>Environment variable that opts into verbose tag capture.</summary>
    public const string VerboseEnvironmentVariable = "HARBOR_TRACE_VERBOSE";

    /// <summary>Harbor home override, identical to <c>HarborPaths</c> semantics.</summary>
    public const string HarborHomeVariable = "HARBOR_HOME";

    private static readonly Meter RecorderMeter = new(SourceName);
    private static readonly Counter<long> RecordedCounter = RecorderMeter.CreateCounter<long>("trace.recorded");
    private static readonly Counter<long> DroppedCounter = RecorderMeter.CreateCounter<long>("trace.dropped");
    private static readonly Counter<long> ErrorsCounter = RecorderMeter.CreateCounter<long>("trace.errors");

    private readonly Channel<TraceEvent> _channel;
    private readonly Task _consumer;
    private readonly ActivityListener? _listener;
    private readonly bool _verbose;
    private readonly Func<string, Stream>? _openStream;
    private readonly string _tracesDirectory;
    private int _dropped;
    private int _written;
    private int _errors;
    private bool _disabled;
    private bool _disposed;

    /// <summary>
    ///     Resolve the traces directory for a Harbor home. When
    ///     <paramref name="harborHome" /> is null the <c>HARBOR_HOME</c>
    ///     environment variable wins, else <c>~/.harbor</c>.
    /// </summary>
    public static string ResolveTracesDirectory(string? harborHome = null) =>
        Path.Combine(ResolveHarborHome(harborHome), TracesDirectoryName);

    /// <summary>
    ///     Start recording the coarse spans for the process. Never throws: an
    ///     unwritable traces directory leaves the returned recorder inert.
    /// </summary>
    /// <param name="harborHome">Harbor home directory; null resolves from the environment.</param>
    /// <param name="capacity">Bounded queue capacity (records beyond it are dropped).</param>
    public static TraceRecorder Start(string? harborHome = null, int capacity = 256) =>
        new(ResolveTracesDirectory(harborHome), capacity, openStream: null, ReadVerboseFlag());

    /// <summary>Sanitize a session id into a safe single-file-name component.</summary>
    public static string SanitizeSessionId(string? sessionId)
    {
        if (sessionId is null || string.IsNullOrWhiteSpace(sessionId))
        {
            return "default";
        }

        int length = Math.Min(sessionId.Length, 128);
        var builder = new StringBuilder(length);
        ReadOnlySpan<char> input = sessionId.AsSpan(0, length);
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')
            {
                builder.Append(c);
            }
            else
            {
                builder.Append('_');
            }
        }

        string sanitized = builder.ToString().Trim('.');
        return sanitized.Length == 0 ? "default" : sanitized;
    }

    internal TraceRecorder(
        string tracesDirectory,
        int capacity,
        Func<string, Stream>? openStream = null,
        bool verbose = false)
    {
        _tracesDirectory = tracesDirectory;
        _verbose = verbose;
        _openStream = openStream;
        _channel = Channel.CreateBounded<TraceEvent>(new BoundedChannelOptions(Math.Max(1, capacity))
        {
            SingleReader = true,
            SingleWriter = false,
            // The producer uses TryWrite only: when the queue is full it drops
            // the record and counts it instead of blocking the agent thread.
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

    /// <summary>Stop listening, drain queued records and release the files.</summary>
    public void Dispose()
    {
        if (Volatile.Read(ref _disposed))
        {
            return;
        }

        Volatile.Write(ref _disposed, true);
        _listener?.Dispose();
        _channel.Writer.TryComplete();
        if (_consumer.IsCompleted)
        {
            return;
        }

        try
        {
            _consumer.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // ConsumeAsync absorbs its own failures; shutdown stays best-effort.
        }
    }

    private static string ResolveHarborHome(string? harborHome)
    {
        if (harborHome is { Length: > 0 })
        {
            return harborHome;
        }

        if (Environment.GetEnvironmentVariable(HarborHomeVariable) is { Length: > 0 } custom)
        {
            return custom;
        }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".harbor");
    }

    private static bool ReadVerboseFlag()
    {
        string? value = Environment.GetEnvironmentVariable(VerboseEnvironmentVariable);
        return string.Equals(value, "1", StringComparison.Ordinal)
               || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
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
            await foreach (TraceEvent evt in _channel.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                if (Volatile.Read(ref _disabled))
                {
                    break;
                }

                try
                {
                    Stream stream = GetStream(streams, evt.SessionId);
                    byte[] line = Serialize(evt);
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
                try
                {
                    stream.Dispose();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
                {
                    Interlocked.Increment(ref _errors);
                }
            }
        }
    }

    private Stream GetStream(Dictionary<string, Stream> streams, string sessionId)
    {
        if (streams.TryGetValue(sessionId, out Stream? existing))
        {
            return existing;
        }

        string path = Path.Combine(_tracesDirectory, sessionId + ".jsonl");
        Stream stream = _openStream is null
            ? new FileStream(
                path,
                FileMode.Append,
                FileAccess.Write,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 4096,
                useAsync: true)
            : _openStream(path);
        streams[sessionId] = stream;
        return stream;
    }

    private void Disable(Dictionary<string, Stream> streams)
    {
        Volatile.Write(ref _disabled, true);
        foreach (Stream stream in streams.Values)
        {
            try
            {
                stream.Dispose();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
            {
                Interlocked.Increment(ref _errors);
            }
        }

        streams.Clear();
        _channel.Writer.TryComplete();
    }

    private void OnActivityStopped(Activity activity)
    {
        if (Volatile.Read(ref _disposed) || Volatile.Read(ref _disabled))
        {
            return;
        }

        try
        {
            string kind = activity.OperationName switch
            {
                "Turn" => "turn",
                "LLM.Call" => "llm",
                "Tool.Execute" => "tool",
                "Permission.Check" => "permission",
                _ => string.Empty,
            };
            if (kind.Length == 0)
            {
                return;
            }

            TraceEvent evt = Map(activity, kind);
            if (!_channel.Writer.TryWrite(evt))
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

    private TraceEvent Map(Activity activity, string kind)
    {
        var evt = new TraceEvent
        {
            Timestamp = DateTimeOffset.UtcNow,
            Kind = kind,
            SessionId = SanitizeSessionId(TagText(activity, "session.id")),
            DurationMs = Math.Round(activity.Duration.TotalMilliseconds, 3),
        };

        if (kind == "turn")
        {
            evt.TurnId = TagInt(activity, "turn.id");
            evt.Model = TagText(activity, "gen_ai.request.model") ?? TagText(activity, "model");
            evt.StopReason = TagText(activity, "turn.stop_reason");
            evt.TokensIn = TagLong(activity, "tokens.in");
            evt.TokensOut = TagLong(activity, "tokens.out");
            evt.TokensCacheRead = TagLong(activity, "tokens.cache_read");
            evt.TokensCacheWrite = TagLong(activity, "tokens.cache_write");
            evt.TokensReasoning = TagLong(activity, "tokens.reasoning");
            evt.CostUsd = TagDouble(activity, "turn.cost_usd");
        }
        else if (kind == "llm")
        {
            evt.Provider = TagText(activity, "gen_ai.provider.name");
            evt.Model = TagText(activity, "gen_ai.request.model");
            evt.TokensIn = TagLong(activity, "gen_ai.prompt.tokens");
            evt.TokensOut = TagLong(activity, "gen_ai.completion.tokens");
            evt.TokensCacheRead = TagLong(activity, "gen_ai.cache_read.tokens");
            evt.TokensCacheWrite = TagLong(activity, "gen_ai.cache_write.tokens");
            evt.TokensReasoning = TagLong(activity, "gen_ai.reasoning.tokens");
            evt.CostUsd = TagDouble(activity, "llm.cost_usd");
            evt.TtftMs = TagDouble(activity, "llm.ttft_ms");
            evt.Retries = TagInt(activity, "llm.retries");
            evt.HttpStatus = TagInt(activity, "http.status_code");
        }
        else if (kind == "tool")
        {
            evt.ToolName = TagText(activity, "gen_ai.tool.name");
            object? rawArgs = activity.GetTagItem("tool.args");
            evt.ToolArgs = rawArgs is null ? null : TraceRedaction.FormatArgs(rawArgs);
            evt.ToolOutcome = TagText(activity, "tool.outcome");
            evt.Error = TagText(activity, "tool.error");
        }
        else if (kind == "permission")
        {
            evt.ToolName = TagText(activity, "permission.tool");
            evt.PermissionDecision = TagText(activity, "permission.decision");
            evt.Policy = TagText(activity, "permission.policy");
        }

        evt.Error ??= TagText(activity, "error")
                      ?? (activity.Status == ActivityStatusCode.Error ? activity.StatusDescription : null);
        if (kind == "llm" && evt.Error is null && evt.HttpStatus is >= 400)
        {
            evt.Error = "HTTP " + evt.HttpStatus.Value.ToString(CultureInfo.InvariantCulture);
        }

        if (_verbose)
        {
            evt.Details = CollectDetails(activity);
        }

        return evt;
    }

    private static List<KeyValuePair<string, string>>? CollectDetails(Activity activity)
    {
        List<KeyValuePair<string, string>>? details = null;
        foreach (KeyValuePair<string, object?> tag in activity.TagObjects)
        {
            if (string.Equals(tag.Key, "tool.args", StringComparison.Ordinal))
            {
                continue;
            }

            string? value = TraceRedaction.RedactValue(tag.Key, tag.Value);
            if (value is null)
            {
                continue;
            }

            (details ??= new List<KeyValuePair<string, string>>()).Add(new KeyValuePair<string, string>(tag.Key, value));
        }

        return details;
    }

    private static string? TagText(Activity activity, string key)
    {
        object? value = activity.GetTagItem(key);
        return value switch
        {
            null => null,
            string text => text,
            JsonElement element when element.ValueKind == JsonValueKind.String => element.GetString(),
            JsonElement element => element.GetRawText(),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture),
        };
    }

    private static int? TagInt(Activity activity, string key)
    {
        object? value = activity.GetTagItem(key);
        return value switch
        {
            int number => number,
            long number when number is >= int.MinValue and <= int.MaxValue => (int)number,
            string text when int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) => parsed,
            _ => null,
        };
    }

    private static long? TagLong(Activity activity, string key)
    {
        object? value = activity.GetTagItem(key);
        return value switch
        {
            int number => number,
            long number => number,
            string text when long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed) => parsed,
            _ => null,
        };
    }

    private static double? TagDouble(Activity activity, string key)
    {
        object? value = activity.GetTagItem(key);
        return value switch
        {
            double number => number,
            float number => number,
            int number => number,
            long number => number,
            decimal number => (double)number,
            string text when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) => parsed,
            _ => null,
        };
    }

    private static byte[] Serialize(TraceEvent evt)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("ts", evt.Timestamp.ToString("O", CultureInfo.InvariantCulture));
            writer.WriteString("kind", evt.Kind);
            writer.WriteString("session_id", evt.SessionId);
            if (evt.TurnId is int turnId)
            {
                writer.WriteNumber("turn_id", turnId);
            }

            WriteText(writer, "model", evt.Model);
            WriteText(writer, "provider", evt.Provider);
            WriteNumber(writer, "duration_ms", evt.DurationMs);
            WriteText(writer, "stop_reason", evt.StopReason);
            WriteInteger(writer, "tokens_in", evt.TokensIn);
            WriteInteger(writer, "tokens_out", evt.TokensOut);
            WriteInteger(writer, "tokens_cache_read", evt.TokensCacheRead);
            WriteInteger(writer, "tokens_cache_write", evt.TokensCacheWrite);
            WriteInteger(writer, "tokens_reasoning", evt.TokensReasoning);
            WriteNumber(writer, "cost_usd", evt.CostUsd);
            WriteNumber(writer, "ttft_ms", evt.TtftMs);
            if (evt.Retries is int retries)
            {
                writer.WriteNumber("retries", retries);
            }

            if (evt.HttpStatus is int httpStatus)
            {
                writer.WriteNumber("http_status", httpStatus);
            }

            WriteText(writer, "name", evt.ToolName);
            WriteText(writer, "args", evt.ToolArgs);
            WriteText(writer, "outcome", evt.ToolOutcome);
            WriteText(writer, "decision", evt.PermissionDecision);
            WriteText(writer, "policy", evt.Policy);
            WriteText(writer, "error", evt.Error);

            if (evt.Details is { Count: > 0 })
            {
                writer.WriteStartObject("details");
                foreach (KeyValuePair<string, string> detail in evt.Details)
                {
                    writer.WriteString(detail.Key, detail.Value);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndObject();
            writer.Flush();
        }

        byte[] line = new byte[buffer.WrittenCount + 1];
        buffer.WrittenSpan.CopyTo(line);
        line[^1] = (byte)'\n';
        return line;
    }

    private static void WriteText(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is not null)
        {
            writer.WriteString(name, value);
        }
    }

    private static void WriteNumber(Utf8JsonWriter writer, string name, double? value)
    {
        if (value is double number && double.IsFinite(number))
        {
            writer.WriteNumber(name, number);
        }
    }

    private static void WriteInteger(Utf8JsonWriter writer, string name, long? value)
    {
        if (value is long number)
        {
            writer.WriteNumber(name, number);
        }
    }
}

internal sealed class TraceEvent
{
    public DateTimeOffset Timestamp { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string SessionId { get; set; } = "default";
    public int? TurnId { get; set; }
    public string? Model { get; set; }
    public string? Provider { get; set; }
    public double? DurationMs { get; set; }
    public string? StopReason { get; set; }
    public long? TokensIn { get; set; }
    public long? TokensOut { get; set; }
    public long? TokensCacheRead { get; set; }
    public long? TokensCacheWrite { get; set; }
    public long? TokensReasoning { get; set; }
    public double? CostUsd { get; set; }
    public double? TtftMs { get; set; }
    public int? Retries { get; set; }
    public int? HttpStatus { get; set; }
    public string? ToolName { get; set; }
    public string? ToolArgs { get; set; }
    public string? ToolOutcome { get; set; }
    public string? PermissionDecision { get; set; }
    public string? Policy { get; set; }
    public string? Error { get; set; }
    public IReadOnlyList<KeyValuePair<string, string>>? Details { get; set; }
}
