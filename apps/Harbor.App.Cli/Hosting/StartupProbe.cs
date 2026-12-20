using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Harbor.App.Cli.Hosting;

/// <summary>
///     Phase timing and footprint probe for one CLI process startup.
///     The summary is logged at Debug (file logs) by default; with
///     <c>HARBOR_STARTUP_TRACE</c> truthy the summary and phase lines are
///     emitted at Info so one-shot console output stays clean otherwise.
/// </summary>
internal static class StartupProbe
{
    internal const string TraceVariable = "HARBOR_STARTUP_TRACE";

    internal const long VersionMaxTotalMs = 1_500;
    internal const long VersionMaxPeakRssBytes = 96L * 1024 * 1024;
    internal const long ProvidersMaxTotalMs = 3_000;
    internal const long ProvidersMaxPeakRssBytes = 128L * 1024 * 1024;
    internal const long HostMaxTotalMs = 10_000;
    internal const long HostMaxPeakRssBytes = 160L * 1024 * 1024;

    private static readonly object Gate = new();
    private static readonly List<Phase> Phases = new();
    private static readonly List<AttachMetric> AttachMetrics = new();

    private static bool _active;
    private static bool _reported;
    private static bool _everStarted;
    private static bool _traceEnabled;
    private static bool _attachMode;
    private static string _command = "unknown";
    private static long _startTimestamp;
    private static long _lastTimestamp;
    private static long _preMainMs;
    private static long _attachStartTimestamp;
    private static long _attachConnectedTimestamp;
    private static bool _awaitingDataFrame;
    private static bool _dataFrameRecorded;
    private static TaskCompletionSource<bool>? _firstFrame;
    private static ILogger? _logger;

    internal readonly record struct Phase(string Name, double OffsetMs, double DeltaMs);

    internal readonly record struct AttachMetric(
        string Name,
        double Ms,
        long GcBytes,
        long RssBytes,
        long PeakRssBytes,
        long CpuMs,
        int Threads);

    internal readonly record struct StartupReport(
        string Command,
        long TotalMs,
        long PreMainMs,
        long GcBytes,
        long RssBytes,
        long PeakRssBytes,
        long CpuMs,
        int Threads,
        IReadOnlyList<Phase> Phases);

    internal readonly record struct Budget(string Command, long MaxTotalMs, long MaxPeakRssBytes);

    internal enum BudgetVerdict
    {
        WithinBudget,
        OverBudget,
    }

    /// <summary>Start a fresh probe for this process invocation.</summary>
    internal static void Begin(string[] args)
    {
        long now = Stopwatch.GetTimestamp();
        bool measurePreMain;
        lock (Gate)
        {
            measurePreMain = !_everStarted;
        }

        long preMainMs = measurePreMain ? MeasurePreMainMs() : 0;
        string command = InferCommand(args);
        lock (Gate)
        {
            _active = true;
            _reported = false;
            _everStarted = true;
            _traceEnabled = IsTraceEnabled(Environment.GetEnvironmentVariable(TraceVariable));
            _command = command;
            _startTimestamp = now;
            _lastTimestamp = now;
            _preMainMs = preMainMs;
            _logger = null;
            _attachMode = false;
            _attachStartTimestamp = 0;
            _attachConnectedTimestamp = 0;
            _awaitingDataFrame = false;
            _dataFrameRecorded = false;
            _firstFrame = null;
            Phases.Clear();
            AttachMetrics.Clear();
            if (_traceEnabled)
            {
                Phases.Add(new Phase("process-entry", 0, preMainMs));
            }
        }
    }

    /// <summary>Start an attach-specific measurement scope for this process invocation.</summary>
    internal static void BeginAttach()
    {
        lock (Gate)
        {
            if (!_active)
            {
                _traceEnabled = IsTraceEnabled(Environment.GetEnvironmentVariable(TraceVariable));
            }

            _attachMode = true;
            _attachStartTimestamp = Stopwatch.GetTimestamp();
            _attachConnectedTimestamp = 0;
            _awaitingDataFrame = false;
            _dataFrameRecorded = false;
            _firstFrame = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            AttachMetrics.Clear();
        }
    }

    /// <summary>Signal that the first painted frame reached the terminal.</summary>
    internal static void MarkFirstFrame()
    {
        TaskCompletionSource<bool>? firstFrame;
        double ttfdMs;
        bool attach;
        lock (Gate)
        {
            firstFrame = _firstFrame;
            attach = _attachMode;
            long now = Stopwatch.GetTimestamp();
            ttfdMs = _active
                ? _preMainMs + ToMilliseconds(now - _startTimestamp)
                : _attachStartTimestamp > 0
                    ? ToMilliseconds(now - _attachStartTimestamp)
                    : 0;
        }

        firstFrame?.TrySetResult(true);
        if (attach)
        {
            RecordAttachMetric("ttfd_ms", ttfdMs);
        }

        NotifyFrameRendered();
    }

    /// <summary>End the attach measurement scope while keeping the recorded metrics.</summary>
    internal static void EndAttach()
    {
        lock (Gate)
        {
            _attachMode = false;
            _awaitingDataFrame = false;
        }
    }

    /// <summary>Wait until the REPL paints its first frame (or the wait is cancelled).</summary>
    internal static Task WaitForFirstFrameAsync(CancellationToken ct)
    {
        Task task;
        lock (Gate)
        {
            TaskCompletionSource<bool> firstFrame = _firstFrame
                ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            task = firstFrame.Task;
        }

        return task.WaitAsync(ct);
    }

    /// <summary>Record the connect phase from first dial to a completed handshake.</summary>
    internal static void RecordAttachConnect(double connectMs)
    {
        lock (Gate)
        {
            _attachConnectedTimestamp = Stopwatch.GetTimestamp();
            _awaitingDataFrame = true;
            _dataFrameRecorded = false;
        }

        RecordAttachMetric("connect_ms", connectMs);
    }

    /// <summary>Record history fetch and projection, arming the first data frame.</summary>
    internal static void RecordAttachHistoryLoad(double historyLoadMs)
    {
        lock (Gate)
        {
            _awaitingDataFrame = true;
        }

        RecordAttachMetric("history_load_ms", historyLoadMs);
    }

    /// <summary>Mark one rendered frame; records first_data_frame_ms once after history.</summary>
    internal static void NotifyFrameRendered()
    {
        long connected;
        double dataFrameMs;
        lock (Gate)
        {
            if (!_attachMode || !_awaitingDataFrame || _dataFrameRecorded || _attachConnectedTimestamp == 0)
            {
                return;
            }

            connected = _attachConnectedTimestamp;
            _awaitingDataFrame = false;
            _dataFrameRecorded = true;
            dataFrameMs = ToMilliseconds(Stopwatch.GetTimestamp() - connected);
        }

        RecordAttachMetric("first_data_frame_ms", dataFrameMs);
    }

    internal static void RecordAttachMetric(string name, double ms)
    {
        (long gcBytes, long rssBytes, long peakRssBytes, long cpuMs, int threads) = CaptureProcessMetrics();
        var metric = new AttachMetric(name, ms, gcBytes, rssBytes, peakRssBytes, cpuMs, threads);
        ILogger? logger;
        bool trace;
        lock (Gate)
        {
            AttachMetrics.Add(metric);
            logger = _logger;
            trace = _traceEnabled;
        }

        if (!trace)
        {
            return;
        }

        string line = FormatAttachMetric(metric);
        if (logger is not null)
        {
            logger.LogInformation("{Line}", line);
        }
        else
        {
            Console.WriteLine(line);
        }
    }

    internal static IReadOnlyList<AttachMetric> GetAttachMetrics()
    {
        lock (Gate)
        {
            return [.. AttachMetrics];
        }
    }

    internal static string FormatAttachMetric(AttachMetric metric)
    {
        var builder = new StringBuilder(160);
        builder.Append("startup trace: attach ").Append(metric.Name).Append('=');
        builder.Append(metric.Ms.ToString("F1", CultureInfo.InvariantCulture));
        builder.Append(" gc_mb=").Append(FormatMiB(metric.GcBytes));
        builder.Append(" rss_mb=").Append(FormatMiB(metric.RssBytes));
        builder.Append(" peak_rss_mb=").Append(FormatMiB(metric.PeakRssBytes));
        builder.Append(" cpu_ms=").Append(metric.CpuMs.ToString(CultureInfo.InvariantCulture));
        builder.Append(" threads=").Append(metric.Threads.ToString(CultureInfo.InvariantCulture));
        return builder.ToString();
    }

    internal static void SetCommand(string command)
    {
        lock (Gate)
        {
            if (!_active)
            {
                return;
            }

            _command = command;
        }
    }

    internal static void BindLogger(ILogger logger)
    {
        lock (Gate)
        {
            // Program's logger is created first with file-Debug and the console
            // filter; keep it so the Debug summary still reaches the file log
            // when the host logging level is Information.
            if (_active && _logger is null)
            {
                _logger = logger;
            }
        }
    }

    /// <summary>Close the current phase and start the next one.</summary>
    internal static void Checkpoint(string name)
    {
        lock (Gate)
        {
            if (!_active || _reported || !_traceEnabled)
            {
                return;
            }

            long now = Stopwatch.GetTimestamp();
            Phases.Add(new Phase(
                name,
                ToMilliseconds(now - _startTimestamp),
                ToMilliseconds(now - _lastTimestamp)));
            _lastTimestamp = now;
        }
    }

    /// <summary>Emit the summary (and trace lines when enabled) exactly once.</summary>
    internal static void ReportOnce(ILogger? fallbackLogger = null)
    {
        StartupReport report;
        ILogger? target;
        bool trace;
        lock (Gate)
        {
            if (!_active || _reported)
            {
                return;
            }

            _reported = true;
            long now = Stopwatch.GetTimestamp();
            long elapsedMs = (long)Math.Round(ToMilliseconds(now - _startTimestamp));
            Phase[] phases = _traceEnabled ? Phases.ToArray() : Array.Empty<Phase>();
            report = new StartupReport(
                _command,
                _preMainMs + elapsedMs,
                _preMainMs,
                0,
                0,
                0,
                0,
                0,
                phases);
            target = _logger ?? fallbackLogger;
            trace = _traceEnabled;
        }

        (long gcBytes, long rssBytes, long peakRssBytes, long cpuMs, int threads) = CaptureProcessMetrics();
        report = report with
        {
            GcBytes = gcBytes,
            RssBytes = rssBytes,
            PeakRssBytes = peakRssBytes,
            CpuMs = cpuMs,
            Threads = threads,
        };

        Emit(target, FormatSummary(report), trace, FormatTrace(report.Phases));
    }

    internal static bool IsTraceEnabled(string? value) =>
        value is not null
        && (value.Equals("1", StringComparison.Ordinal)
            || value.Equals("true", StringComparison.OrdinalIgnoreCase)
            || value.Equals("yes", StringComparison.OrdinalIgnoreCase));

    internal static Budget GetBudget(string command) =>
        command.ToLowerInvariant() switch
        {
            "version" => new Budget(command, VersionMaxTotalMs, VersionMaxPeakRssBytes),
            "providers" => new Budget(command, ProvidersMaxTotalMs, ProvidersMaxPeakRssBytes),
            _ => new Budget(command, HostMaxTotalMs, HostMaxPeakRssBytes),
        };

    internal static BudgetVerdict ClassifyBudget(string command, long totalMs, long peakRssBytes)
    {
        Budget budget = GetBudget(command);
        return totalMs > budget.MaxTotalMs || peakRssBytes > budget.MaxPeakRssBytes
            ? BudgetVerdict.OverBudget
            : BudgetVerdict.WithinBudget;
    }

    internal static LogLevel SummaryLogLevel(bool traceEnabled) =>
        traceEnabled ? LogLevel.Information : LogLevel.Debug;

    internal static string FormatSummary(StartupReport report)
    {
        BudgetVerdict verdict = ClassifyBudget(report.Command, report.TotalMs, report.PeakRssBytes);
        var builder = new StringBuilder(160);
        builder.Append("startup summary: command=").Append(report.Command);
        builder.Append(" total_ms=").Append(report.TotalMs.ToString(CultureInfo.InvariantCulture));
        builder.Append(" pre_main_ms=").Append(report.PreMainMs.ToString(CultureInfo.InvariantCulture));
        builder.Append(" gc_mb=").Append(FormatMiB(report.GcBytes));
        builder.Append(" rss_mb=").Append(FormatMiB(report.RssBytes));
        builder.Append(" peak_rss_mb=").Append(FormatMiB(report.PeakRssBytes));
        builder.Append(" cpu_ms=").Append(report.CpuMs.ToString(CultureInfo.InvariantCulture));
        builder.Append(" threads=").Append(report.Threads.ToString(CultureInfo.InvariantCulture));
        builder.Append(" budget=").Append(verdict == BudgetVerdict.WithinBudget ? "ok" : "over");
        return builder.ToString();
    }

    internal static IReadOnlyList<string> FormatTrace(IReadOnlyList<Phase> phases)
    {
        var lines = new List<string>(phases.Count);
        foreach (Phase phase in phases)
        {
            lines.Add(
                "startup trace: phase=" + phase.Name
                + " offset_ms=" + phase.OffsetMs.ToString("F1", CultureInfo.InvariantCulture)
                + " delta_ms=" + phase.DeltaMs.ToString("F1", CultureInfo.InvariantCulture));
        }

        return lines;
    }

    private static string FormatMiB(long bytes) =>
        (bytes / (1024.0 * 1024.0)).ToString("F1", CultureInfo.InvariantCulture);

    private static void Emit(ILogger? logger, string summary, bool trace, IReadOnlyList<string> traceLines)
    {
        if (logger is not null)
        {
            if (SummaryLogLevel(trace) == LogLevel.Information)
            {
                logger.LogInformation("{Line}", summary);
                foreach (string line in traceLines)
                {
                    logger.LogInformation("{Line}", line);
                }
            }
            else
            {
                // The file log keeps Debug; default one-shot stdout stays clean.
                logger.LogDebug("{Line}", summary);
            }

            return;
        }

        Console.WriteLine(summary);
        if (trace)
        {
            foreach (string line in traceLines)
            {
                Console.WriteLine(line);
            }
        }
    }

    private static long MeasurePreMainMs()
    {
        try
        {
            using Process process = Process.GetCurrentProcess();
            double age = (DateTime.UtcNow - process.StartTime.ToUniversalTime()).TotalMilliseconds;
            return age > 0 ? (long)Math.Round(age) : 0;
        }
        catch
        {
            return 0;
        }
    }

    private static (long GcBytes, long RssBytes, long PeakRssBytes, long CpuMs, int Threads) CaptureProcessMetrics()
    {
        long gcBytes = 0;
        long rssBytes = 0;
        long peakRssBytes = 0;
        long cpuMs = 0;
        int threads = 0;
        try
        {
            gcBytes = GC.GetTotalMemory(false);
        }
        catch
        {
            // Metrics are diagnostic only.
        }

        try
        {
            using Process process = Process.GetCurrentProcess();
            rssBytes = process.WorkingSet64;
            peakRssBytes = process.PeakWorkingSet64;
            cpuMs = (long)process.TotalProcessorTime.TotalMilliseconds;
            threads = process.Threads.Count;
        }
        catch
        {
            // Metrics are diagnostic only.
        }

        return (gcBytes, rssBytes, peakRssBytes, cpuMs, threads);
    }

    private static string InferCommand(string[] args)
    {
        if (args.Length == 0)
        {
            return "repl";
        }

        string first = args[0];
        return string.IsNullOrWhiteSpace(first) ? "unknown" : first.ToLowerInvariant();
    }

    private static double ToMilliseconds(long timestampDelta) =>
        timestampDelta * (1000.0 / Stopwatch.Frequency);
}
