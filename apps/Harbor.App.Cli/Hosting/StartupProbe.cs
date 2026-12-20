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

    private static bool _active;
    private static bool _reported;
    private static bool _everStarted;
    private static bool _traceEnabled;
    private static string _command = "unknown";
    private static long _startTimestamp;
    private static long _lastTimestamp;
    private static long _preMainMs;
    private static ILogger? _logger;

    internal readonly record struct Phase(string Name, double OffsetMs, double DeltaMs);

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
            Phases.Clear();
            if (_traceEnabled)
            {
                Phases.Add(new Phase("process-entry", 0, preMainMs));
            }
        }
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
