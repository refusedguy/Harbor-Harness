using System.Globalization;
using System.Text.Json;
using ConsoleAppFramework;
using Harbor.Logging;

namespace Harbor.App.Cli.Commands;

/// <summary>
///     <c>harbor trace</c>: read JSONL flight-recorder files written by
///     <see cref="TraceRecorder" /> under <c>&lt;harbor-home&gt;/traces</c>.
/// </summary>
internal static class TraceVerb
{
    internal const int DefaultTailLines = 50;

    internal static async Task<int> RunAsync(
        TextWriter output,
        TextWriter error,
        string[] args,
        string? tracesDirectory = null,
        CancellationToken ct = default)
    {
        string sub = args.Length > 0 ? args[0].ToLowerInvariant() : string.Empty;
        if (sub is "--help" or "-h" or "help")
        {
            PrintUsage(output);
            return 0;
        }

        if (sub is not "tail" and not "errors")
        {
            PrintUsage(error);
            return 2;
        }

        int lines = DefaultTailLines;
        string? sessionId = null;
        for (int i = 1; i < args.Length; i++)
        {
            string arg = args[i];
            if (sub == "tail" && (arg == "--lines" || arg == "-n"))
            {
                if (i + 1 >= args.Length
                    || !int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out lines)
                    || lines <= 0)
                {
                    error.WriteLine("--lines needs a positive integer.");
                    return 2;
                }
            }
            else if (arg.StartsWith('-'))
            {
                error.WriteLine($"Unknown option: {arg}");
                PrintUsage(error);
                return 2;
            }
            else if (sessionId is null)
            {
                sessionId = arg;
            }
            else
            {
                error.WriteLine($"Unexpected argument: {arg}");
                return 2;
            }
        }

        string directory = tracesDirectory ?? TraceRecorder.ResolveTracesDirectory();
        string? path = ResolveTraceFile(directory, sessionId);
        if (path is null)
        {
            error.WriteLine(sessionId is null
                ? $"No trace files in {directory}."
                : $"No trace file for session '{sessionId}' in {directory}.");
            return 1;
        }

        return sub == "tail"
            ? await TailAsync(output, error, path, lines, ct).ConfigureAwait(false)
            : await ErrorsAsync(output, error, path, ct).ConfigureAwait(false);
    }

    private static string? ResolveTraceFile(string directory, string? sessionId)
    {
        if (!Directory.Exists(directory))
        {
            return null;
        }

        if (sessionId is not null)
        {
            string candidate = Path.Combine(directory, TraceRecorder.SanitizeSessionId(sessionId) + ".jsonl");
            return File.Exists(candidate) ? candidate : null;
        }

        string? latest = null;
        long latestTicks = long.MinValue;
        foreach (string file in Directory.EnumerateFiles(directory, "*.jsonl"))
        {
            long ticks = File.GetLastWriteTimeUtc(file).Ticks;
            if (latest is null
                || ticks > latestTicks
                || (ticks == latestTicks && string.CompareOrdinal(file, latest) > 0))
            {
                latest = file;
                latestTicks = ticks;
            }
        }

        return latest;
    }

    private static async Task<int> TailAsync(
        TextWriter output,
        TextWriter error,
        string path,
        int lines,
        CancellationToken ct)
    {
        try
        {
            var all = new List<string>();
            using var reader = OpenReader(path);
            string? line;
            while ((line = await reader.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
            {
                all.Add(line);
            }

            output.WriteLine($"=== {path} ===");
            for (int i = Math.Max(0, all.Count - lines); i < all.Count; i++)
            {
                output.WriteLine(all[i]);
            }

            output.Flush();
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"Cannot read {path}: {ex.Message}");
            return 2;
        }
    }

    private static async Task<int> ErrorsAsync(
        TextWriter output,
        TextWriter error,
        string path,
        CancellationToken ct)
    {
        try
        {
            var findings = new List<string>();
            int eventCount = 0;
            using var reader = OpenReader(path);
            string? line;
            while ((line = await reader.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                eventCount++;
                if (SummarizeError(line) is { } summary)
                {
                    findings.Add(summary);
                }
            }

            output.WriteLine($"Trace: {path}");
            if (findings.Count == 0)
            {
                output.WriteLine($"No errors in {eventCount} event(s).");
                return 0;
            }

            output.WriteLine($"Errors: {findings.Count} of {eventCount} event(s)");
            foreach (string finding in findings)
            {
                output.WriteLine("  " + finding);
            }

            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"Cannot read {path}: {ex.Message}");
            return 2;
        }
    }

    private static StreamReader OpenReader(string path) =>
        new(new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 4096,
            useAsync: true));

    private static string? SummarizeError(string line)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(line);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string kind = GetString(root, "kind") ?? "event";
            string? error = GetString(root, "error");
            string? outcome = GetString(root, "outcome");
            string? decision = GetString(root, "decision");
            bool isError = !string.IsNullOrEmpty(error)
                           || (kind == "tool" && outcome == "error")
                           || (kind == "permission" && decision == "deny");
            if (!isError)
            {
                return null;
            }

            string timestamp = GetString(root, "ts") ?? string.Empty;
            string detail = kind switch
            {
                "tool" => (GetString(root, "name") ?? "?") + " "
                    + (error is not null ? "error=" + error : "outcome=" + (outcome ?? "?")),
                "llm" => (GetString(root, "provider") ?? "?") + "/" + (GetString(root, "model") ?? "?")
                    + (GetInt(root, "http_status") is int status
                        ? " http=" + status.ToString(CultureInfo.InvariantCulture)
                        : string.Empty)
                    + (error is not null ? " error=" + error : string.Empty),
                "turn" => "turn=" + (GetInt(root, "turn_id")?.ToString(CultureInfo.InvariantCulture) ?? "?")
                    + (GetString(root, "model") is { } model ? " model=" + model : string.Empty)
                    + (GetString(root, "stop_reason") is { } stop ? " stop=" + stop : string.Empty)
                    + (error is not null ? " error=" + error : string.Empty),
                "permission" => (GetString(root, "name") ?? "?") + " " + (decision ?? "?")
                    + " policy=" + (GetString(root, "policy") ?? "?"),
                _ => error ?? string.Empty,
            };
            return $"{timestamp} {kind} {detail}".Trim();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? GetInt(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.TryGetInt32(out int parsed)
            ? parsed
            : null;

    private static void PrintUsage(TextWriter writer)
    {
        writer.WriteLine("""
                         harbor trace - inspect session flight-recorder traces.
                         Traces are stored in: <harbor-home>/traces/<session-id>.jsonl (HARBOR_HOME is honored)

                         Usage:
                           harbor trace tail [session-id] [--lines N]   Tail the latest or named session trace (default 50 lines)
                           harbor trace errors [session-id]             Summarize errors from the latest or named session trace
                           harbor trace --help                          Show this help

                         Shorthands: -n for --lines, -h for --help.
                         """);
    }
}

/// <summary>
///     CAF handler for the <c>trace</c> verb. The single builder lives in
///     <see cref="CafPilotVerbs" />; this handler delegates to
///     <see cref="TraceVerb" />.
/// </summary>
internal static class CafTraceCommands
{
    /// <summary>Inspect session flight-recorder traces.</summary>
    /// <param name="lines">-n, For 'tail', number of trailing lines to print (default: 50).</param>
    /// <param name="args">Positional tail (subcommand and optional session id).</param>
    public static Task<int> Trace(int? lines = null, [Argument] params string[] args)
    {
        string[] tail = lines is null
            ? args
            : [..args, "--lines", lines.Value.ToString(CultureInfo.InvariantCulture)];
        return TraceVerb.RunAsync(Console.Out, Console.Error, tail);
    }
}
