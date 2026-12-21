using System.Globalization;
using System.Text.Json;
using ConsoleAppFramework;
using Harbor.Logging;

namespace Harbor.App.Cli.Commands;

/// <summary><c>harbor trace</c>: read flight-recorder JSONL files under <c>&lt;harbor-home&gt;/traces</c>.</summary>
internal static class TraceVerb
{
    internal const int DefaultTailLines = 50;

    internal static async Task<int> RunAsync(TextWriter output, TextWriter error, string[] args, string? tracesDirectory = null, CancellationToken ct = default)
    {
        string sub = args.Length > 0 ? args[0].ToLowerInvariant() : string.Empty;
        if (sub is "--help" or "-h" or "help")
        {
            PrintUsage(output);
            return 0;
        }
        if (sub != "tail" && sub != "errors" && sub != "stats")
        {
            PrintUsage(error);
            return 2;
        }

        int lines = DefaultTailLines;
        string? sessionId = null;
        for (int i = 1; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg is "--help" or "-h")
            {
                PrintUsage(output);
                return 0;
            }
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
            else if (sessionId is null) sessionId = arg;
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
            error.WriteLine(sessionId is null ? $"No trace files in {directory}." : $"No trace file for session '{sessionId}' in {directory}.");
            return 1;
        }
        if (sub == "tail")
        {
            return await TailAsync(output, error, path, lines, ct).ConfigureAwait(false);
        }

        return sub == "errors"
            ? await ErrorsAsync(output, error, path, ct).ConfigureAwait(false)
            : await StatsAsync(output, error, path, ct).ConfigureAwait(false);
    }

    private static string? ResolveTraceFile(string directory, string? sessionId)
    {
        if (!Directory.Exists(directory)) return null;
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
            if (latest is null || ticks > latestTicks || (ticks == latestTicks && string.CompareOrdinal(file, latest) > 0))
            {
                latest = file;
                latestTicks = ticks;
            }
        }
        return latest;
    }

    private static async Task<int> TailAsync(TextWriter output, TextWriter error, string path, int lines, CancellationToken ct)
    {
        List<string>? all = await ReadLinesAsync(path, error, ct).ConfigureAwait(false);
        if (all is null) return 2;
        output.WriteLine($"=== {path} ===");
        for (int i = Math.Max(0, all.Count - lines); i < all.Count; i++) output.WriteLine(all[i]);
        output.Flush();
        return 0;
    }

    private static async Task<int> ErrorsAsync(TextWriter output, TextWriter error, string path, CancellationToken ct)
    {
        List<string>? lines = await ReadLinesAsync(path, error, ct).ConfigureAwait(false);
        if (lines is null) return 2;
        var findings = new List<string>();
        int eventCount = 0;
        foreach (string line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            eventCount++;
            if (SummarizeError(line) is { } summary) findings.Add(summary);
        }

        output.WriteLine($"Trace: {path}");
        if (findings.Count == 0)
        {
            output.WriteLine($"No errors in {eventCount} event(s).");
            return 0;
        }
        output.WriteLine($"Errors: {findings.Count} of {eventCount} event(s)");
        foreach (string finding in findings) output.WriteLine("  " + finding);
        return 0;
    }

    private static async Task<int> StatsAsync(TextWriter output, TextWriter error, string path, CancellationToken ct)
    {
        List<string>? lines = await ReadLinesAsync(path, error, ct).ConfigureAwait(false);
        if (lines is null) return 2;

        int records = 0;
        int corrupt = 0;
        int turns = 0;
        int tools = 0;
        int llmCalls = 0;
        int llmUsageRecords = 0;
        int turnUsageRecords = 0;
        int ttftRecords = 0;
        bool sawTurnCost = false;
        bool sawLlmCost = false;
        bool sawMemory = false;
        double turnCost = 0;
        double llmCost = 0;
        double ttftSum = 0;
        long llmInput = 0;
        long llmOutput = 0;
        long llmCacheRead = 0;
        long llmCacheWrite = 0;
        long llmReasoning = 0;
        long turnInput = 0;
        long turnOutput = 0;
        long turnCacheRead = 0;
        long turnCacheWrite = 0;
        long turnReasoning = 0;
        long peakHeap = 0;
        long peakRss = 0;
        long peakThreads = 0;
        string? firstTs = null;
        string? lastTs = null;
        ContextSummary? contextSummary = null;
        var kindCounts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var errorsByKind = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var rootSessionIds = new HashSet<string>(StringComparer.Ordinal);
        if (Path.GetFileNameWithoutExtension(path) is { Length: > 0 } stem)
            rootSessionIds.Add(stem);

        foreach (string line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(line);
            }
            catch (JsonException)
            {
                corrupt++;
                continue;
            }

            using (document)
            {
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    corrupt++;
                    continue;
                }

                records++;
                string kind = GetString(root, "kind") ?? "unknown";
                kindCounts[kind] = kindCounts.GetValueOrDefault(kind) + 1;
                if (GetString(root, "session_id") is { Length: > 0 } mainSession)
                    rootSessionIds.Add(mainSession);
                if (GetString(root, "ts") is { Length: > 0 } timestamp)
                {
                    firstTs ??= timestamp;
                    lastTs = timestamp;
                }

                if (contextSummary is null && ContextSummary.FromRecord(root) is { } firstContext)
                {
                    contextSummary = firstContext;
                }

                if (kind == "turn")
                {
                    turns++;
                    if (TryGetDouble(root, "cost_usd", out double cost))
                    {
                        sawTurnCost = true;
                        turnCost += cost;
                    }
                    if (HasNumber(root, "tokens_in") || HasNumber(root, "tokens_cache_read"))
                    {
                        turnUsageRecords++;
                        turnInput += GetLong(root, "tokens_in") ?? 0;
                        turnOutput += GetLong(root, "tokens_out") ?? 0;
                        turnCacheRead += GetLong(root, "tokens_cache_read") ?? 0;
                        turnCacheWrite += GetLong(root, "tokens_cache_write") ?? 0;
                        turnReasoning += GetLong(root, "tokens_reasoning") ?? 0;
                    }
                }
                else if (kind == "llm")
                {
                    llmCalls++;
                    if (TryGetDouble(root, "cost_usd", out double cost))
                    {
                        sawLlmCost = true;
                        llmCost += cost;
                    }
                    if (TryGetDouble(root, "ttft_ms", out double ttft))
                    {
                        ttftRecords++;
                        ttftSum += ttft;
                    }
                    if (HasNumber(root, "tokens_in") || HasNumber(root, "tokens_cache_read"))
                    {
                        llmUsageRecords++;
                        llmInput += GetLong(root, "tokens_in") ?? 0;
                        llmOutput += GetLong(root, "tokens_out") ?? 0;
                        llmCacheRead += GetLong(root, "tokens_cache_read") ?? 0;
                        llmCacheWrite += GetLong(root, "tokens_cache_write") ?? 0;
                        llmReasoning += GetLong(root, "tokens_reasoning") ?? 0;
                    }
                }
                else if (kind == "tool")
                {
                    tools++;
                }

                if (GetLong(root, "heap_bytes") is { } heap)
                {
                    sawMemory = true;
                    if (heap > peakHeap) peakHeap = heap;
                }
                if (GetLong(root, "working_set_bytes") is { } rss)
                {
                    sawMemory = true;
                    if (rss > peakRss) peakRss = rss;
                }
                if (GetLong(root, "threads") is { } threads)
                {
                    sawMemory = true;
                    if (threads > peakThreads) peakThreads = threads;
                }

                bool isError = !string.IsNullOrEmpty(GetString(root, "error"))
                    || (kind == "tool" && GetString(root, "outcome") == "error")
                    || (kind == "permission" && GetString(root, "decision") == "deny");
                if (isError) errorsByKind[kind] = errorsByKind.GetValueOrDefault(kind) + 1;
            }
        }

        List<TraceFileSummary> childTraces = await CollectDescendantTracesAsync(
            Path.GetDirectoryName(path) ?? ".", path, rootSessionIds, ct).ConfigureAwait(false);

        output.WriteLine($"Trace: {path}");
        output.WriteLine($"Records: {records} (corrupt skipped: {corrupt})");
        output.WriteLine($"Time range: {(firstTs ?? "n/a")} .. {(lastTs ?? "n/a")}");
        output.WriteLine("Kinds: " + (kindCounts.Count == 0
            ? "none"
            : string.Join(", ", kindCounts.Select(static pair => $"{pair.Key}={pair.Value}"))));
        output.WriteLine($"Turns: {turns}");
        output.WriteLine($"Tools: {tools}");
        output.WriteLine($"LLM calls: {llmCalls}");
        output.WriteLine($"Cost: {FormatCost(sawTurnCost, turnCost, sawLlmCost, llmCost)}");

        bool useTurnTokens = turnUsageRecords > 0;
        long tokensIn = useTurnTokens ? turnInput : llmInput;
        long tokensOut = useTurnTokens ? turnOutput : llmOutput;
        long tokensCacheRead = useTurnTokens ? turnCacheRead : llmCacheRead;
        long tokensCacheWrite = useTurnTokens ? turnCacheWrite : llmCacheWrite;
        long tokensReasoning = useTurnTokens ? turnReasoning : llmReasoning;
        output.WriteLine($"Tokens: in={tokensIn} out={tokensOut} cache_read={tokensCacheRead} cache_write={tokensCacheWrite} reasoning={tokensReasoning}");

        long cacheInput = llmUsageRecords > 0 ? llmInput : turnInput;
        long cacheRead = llmUsageRecords > 0 ? llmCacheRead : turnCacheRead;
        bool hasCacheFields = llmUsageRecords > 0 || turnUsageRecords > 0;
        output.WriteLine($"Cache hit: {FormatCacheHit(hasCacheFields, cacheInput, cacheRead)}");
        output.WriteLine($"Avg TTFT: {(ttftRecords == 0
            ? "n/a"
            : (ttftSum / ttftRecords).ToString("F1", CultureInfo.InvariantCulture)
                + " ms (" + ttftRecords.ToString(CultureInfo.InvariantCulture) + " call(s))")}");
        int errors = errorsByKind.Values.Sum();
        output.WriteLine("Errors: " + (errors == 0
            ? "0"
            : errors.ToString(CultureInfo.InvariantCulture) + " (" + string.Join(", ",
                errorsByKind.Select(static pair => $"{pair.Key}={pair.Value}")) + ")"));
        output.WriteLine($"Peak memory: {FormatPeakMemory(sawMemory, peakHeap, peakRss, peakThreads)}");
        if (contextSummary is not null)
        {
            output.WriteLine(contextSummary.Format());
        }

        if (childTraces.Count > 0)
        {
            int childRecords = 0;
            int childTurns = 0;
            int childTools = 0;
            int childLlm = 0;
            int childErrors = 0;
            bool childSawCost = false;
            double childCost = 0;
            long childIn = 0;
            long childOut = 0;
            long childCacheRead = 0;
            long childCacheWrite = 0;
            long childReasoning = 0;
            for (int i = 0; i < childTraces.Count; i++)
            {
                TraceFileSummary trace = childTraces[i];
                childRecords += trace.Records;
                childTurns += trace.Turns;
                childTools += trace.Tools;
                childLlm += trace.LlmCalls;
                childErrors += trace.Errors;
                if (trace.SawCost)
                {
                    childSawCost = true;
                    childCost += trace.Cost;
                }

                childIn += trace.TokensIn;
                childOut += trace.TokensOut;
                childCacheRead += trace.TokensCacheRead;
                childCacheWrite += trace.TokensCacheWrite;
                childReasoning += trace.TokensReasoning;
            }

            bool mainSawCost = sawTurnCost || sawLlmCost;
            double mainCost = sawTurnCost ? turnCost : sawLlmCost ? llmCost : 0;
            string childCostText = childSawCost ? "$" + childCost.ToString("F4", CultureInfo.InvariantCulture) : "n/a";
            string totalCostText = mainSawCost || childSawCost
                ? "$" + (mainCost + childCost).ToString("F4", CultureInfo.InvariantCulture)
                : "n/a";
            output.WriteLine(
                $"Sub-agent roll-up: traces={childTraces.Count} records={childRecords} turns={childTurns} tools={childTools} "
                + $"llm={childLlm} cost={childCostText} tokens_in={childIn} tokens_out={childOut} "
                + $"cache_read={childCacheRead} cache_write={childCacheWrite} reasoning={childReasoning} errors={childErrors}");
            output.WriteLine(
                $"Total (with sub-agents): cost={totalCostText} tokens_in={tokensIn + childIn} tokens_out={tokensOut + childOut} "
                + $"cache_read={tokensCacheRead + childCacheRead} cache_write={tokensCacheWrite + childCacheWrite} "
                + $"reasoning={tokensReasoning + childReasoning}");
        }

        output.Flush();
        return 0;
    }

    private sealed class ContextSummary
    {
        public int? SystemPromptChars;
        public int? SystemPromptTokensEstimated;
        public int? ToolDefinitionCount;
        public long? ToolDefinitionBytes;
        public int? ToolDefinitionTokensEstimated;
        public int? SkillCatalogCount;
        public int? SkillCatalogChars;
        public int? SkillCatalogTokensEstimated;
        public int? ProjectContextTokensEstimated;
        public int? MessageHistoryTokensEstimated;
        public long? ProviderInputTokensActual;
        public int? ContextWindow;
        public int? ReservedOutputTokens;
        public int? EstimatedRemainingBudget;

        public static ContextSummary? FromRecord(JsonElement root)
        {
            var summary = new ContextSummary
            {
                SystemPromptChars = GetInt(root, "system_prompt_chars"),
                SystemPromptTokensEstimated = GetInt(root, "system_prompt_tokens_estimated"),
                ToolDefinitionCount = GetInt(root, "tool_definition_count"),
                ToolDefinitionBytes = GetLong(root, "tool_definition_bytes"),
                ToolDefinitionTokensEstimated = GetInt(root, "tool_definition_tokens_estimated"),
                SkillCatalogCount = GetInt(root, "skill_catalog_count"),
                SkillCatalogChars = GetInt(root, "skill_catalog_chars"),
                SkillCatalogTokensEstimated = GetInt(root, "skill_catalog_tokens_estimated"),
                ProjectContextTokensEstimated = GetInt(root, "project_context_tokens_estimated"),
                MessageHistoryTokensEstimated = GetInt(root, "message_history_tokens_estimated"),
                ProviderInputTokensActual = GetLong(root, "provider_input_tokens_actual"),
                ContextWindow = GetInt(root, "context_window"),
                ReservedOutputTokens = GetInt(root, "reserved_output_tokens"),
                EstimatedRemainingBudget = GetInt(root, "estimated_remaining_budget"),
            };
            bool any = summary.SystemPromptChars.HasValue
                || summary.SystemPromptTokensEstimated.HasValue
                || summary.ToolDefinitionCount.HasValue
                || summary.ToolDefinitionBytes.HasValue
                || summary.ToolDefinitionTokensEstimated.HasValue
                || summary.SkillCatalogCount.HasValue
                || summary.SkillCatalogChars.HasValue
                || summary.SkillCatalogTokensEstimated.HasValue
                || summary.ProjectContextTokensEstimated.HasValue
                || summary.MessageHistoryTokensEstimated.HasValue
                || summary.ProviderInputTokensActual.HasValue
                || summary.ContextWindow.HasValue
                || summary.ReservedOutputTokens.HasValue
                || summary.EstimatedRemainingBudget.HasValue;
            return any ? summary : null;
        }

        public string Format()
        {
            string Value(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "n/a";
            string LongValue(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "n/a";

            string prompt = $"system_prompt={Value(SystemPromptChars)} chars/~{Value(SystemPromptTokensEstimated)} tokens_est";
            string tools = $"tool_defs={Value(ToolDefinitionCount)}/{LongValue(ToolDefinitionBytes)} B/~{Value(ToolDefinitionTokensEstimated)} tokens_est";
            string skills = $"skills={Value(SkillCatalogCount)}/{Value(SkillCatalogChars)} chars/~{Value(SkillCatalogTokensEstimated)} tokens_est";
            string context = $"project_ctx=~{Value(ProjectContextTokensEstimated)} tokens_est, history=~{Value(MessageHistoryTokensEstimated)} tokens_est";
            string observed = $"provider_input_actual={LongValue(ProviderInputTokensActual)}";
            string budget = $"Context budget: window={Value(ContextWindow)} reserved_output={Value(ReservedOutputTokens)} remaining_est={Value(EstimatedRemainingBudget)}";
            return $"Context: {prompt}, {tools}, {skills}, {context}, {observed} ({budget})";
        }
    }

    private sealed class TraceFileSummary
    {
        public string? SessionId;
        public readonly HashSet<string> ParentIds = new(StringComparer.Ordinal);
        public int Records;
        public int Turns;
        public int Tools;
        public int LlmCalls;
        public int Errors;
        public bool SawTurnCost;
        public bool SawLlmCost;
        public double TurnCost;
        public double LlmCost;
        public bool HasTurnUsage;
        public long TurnIn, TurnOut, TurnCacheRead, TurnCacheWrite, TurnReasoning;
        public long LlmIn, LlmOut, LlmCacheRead, LlmCacheWrite, LlmReasoning;

        public bool SawCost => SawTurnCost || SawLlmCost;
        public double Cost => SawTurnCost ? TurnCost : LlmCost;
        public long TokensIn => HasTurnUsage ? TurnIn : LlmIn;
        public long TokensOut => HasTurnUsage ? TurnOut : LlmOut;
        public long TokensCacheRead => HasTurnUsage ? TurnCacheRead : LlmCacheRead;
        public long TokensCacheWrite => HasTurnUsage ? TurnCacheWrite : LlmCacheWrite;
        public long TokensReasoning => HasTurnUsage ? TurnReasoning : LlmReasoning;

        public void Add(JsonElement root)
        {
            Records++;
            string kind = GetString(root, "kind") ?? "unknown";
            if (kind == "turn")
            {
                Turns++;
                if (TryGetDouble(root, "cost_usd", out double cost))
                {
                    SawTurnCost = true;
                    TurnCost += cost;
                }
                if (HasNumber(root, "tokens_in") || HasNumber(root, "tokens_cache_read"))
                {
                    HasTurnUsage = true;
                    TurnIn += GetLong(root, "tokens_in") ?? 0;
                    TurnOut += GetLong(root, "tokens_out") ?? 0;
                    TurnCacheRead += GetLong(root, "tokens_cache_read") ?? 0;
                    TurnCacheWrite += GetLong(root, "tokens_cache_write") ?? 0;
                    TurnReasoning += GetLong(root, "tokens_reasoning") ?? 0;
                }
            }
            else if (kind == "llm")
            {
                LlmCalls++;
                if (TryGetDouble(root, "cost_usd", out double cost))
                {
                    SawLlmCost = true;
                    LlmCost += cost;
                }
                if (HasNumber(root, "tokens_in") || HasNumber(root, "tokens_cache_read"))
                {
                    LlmIn += GetLong(root, "tokens_in") ?? 0;
                    LlmOut += GetLong(root, "tokens_out") ?? 0;
                    LlmCacheRead += GetLong(root, "tokens_cache_read") ?? 0;
                    LlmCacheWrite += GetLong(root, "tokens_cache_write") ?? 0;
                    LlmReasoning += GetLong(root, "tokens_reasoning") ?? 0;
                }
            }
            else if (kind == "tool")
            {
                Tools++;
            }

            bool isError = !string.IsNullOrEmpty(GetString(root, "error"))
                || (kind == "tool" && GetString(root, "outcome") == "error")
                || (kind == "permission" && GetString(root, "decision") == "deny");
            if (isError) Errors++;
        }
    }

    private static async Task<List<TraceFileSummary>> CollectDescendantTracesAsync(
        string directory,
        string mainPath,
        IReadOnlySet<string> rootSessionIds,
        CancellationToken ct)
    {
        if (!Directory.Exists(directory))
            return [];
        string mainFull = Path.GetFullPath(mainPath);
        var candidates = new List<TraceFileSummary>();
        foreach (string file in Directory.EnumerateFiles(directory, "*.jsonl"))
        {
            if (string.Equals(Path.GetFullPath(file), mainFull, StringComparison.Ordinal))
                continue;
            List<string>? fileLines;
            try
            {
                fileLines = [];
                using var reader = new StreamReader(new FileStream(
                    file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true));
                string? line;
                while ((line = await reader.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
                    fileLines.Add(line);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            var summary = new TraceFileSummary();
            foreach (string line in fileLines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    using JsonDocument document = JsonDocument.Parse(line);
                    JsonElement root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) continue;
                    if (summary.SessionId is null && GetString(root, "session_id") is { Length: > 0 } sid)
                        summary.SessionId = sid;
                    if (GetString(root, "parent_session_id") is { Length: > 0 } parent)
                        summary.ParentIds.Add(parent);
                    summary.Add(root);
                }
                catch (JsonException)
                {
                    // Corrupt lines never link a trace to its parent.
                }
            }

            if (summary.ParentIds.Count > 0)
                candidates.Add(summary);
        }

        var included = new HashSet<string>(rootSessionIds, StringComparer.Ordinal);
        var selected = new List<TraceFileSummary>();
        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int i = 0; i < candidates.Count; i++)
            {
                TraceFileSummary candidate = candidates[i];
                if (selected.Contains(candidate))
                    continue;
                bool linked = false;
                foreach (string parent in candidate.ParentIds)
                {
                    if (included.Contains(parent))
                    {
                        linked = true;
                        break;
                    }
                }

                if (!linked)
                    continue;
                selected.Add(candidate);
                if (candidate.SessionId is { Length: > 0 } childId)
                    included.Add(childId);
                changed = true;
            }
        }

        return selected;
    }

    private static string FormatCost(bool sawTurnCost, double turnCost, bool sawLlmCost, double llmCost)
    {
        if (sawTurnCost) return "$" + turnCost.ToString("F4", CultureInfo.InvariantCulture);
        if (sawLlmCost) return "$" + llmCost.ToString("F4", CultureInfo.InvariantCulture);
        return "n/a";
    }

    private static string FormatCacheHit(bool hasFields, long input, long cacheRead)
    {
        if (!hasFields) return "n/a";
        long total = input + cacheRead;
        if (total <= 0) return "0.0% (cache_read=0 of 0 input tokens)";
        double percent = cacheRead * 100.0 / total;
        return percent.ToString("F1", CultureInfo.InvariantCulture) + "%"
            + " (cache_read=" + cacheRead.ToString(CultureInfo.InvariantCulture)
            + " of " + total.ToString(CultureInfo.InvariantCulture) + " input tokens)";
    }

    private static string FormatPeakMemory(bool sawMemory, long heap, long rss, long threads)
    {
        if (!sawMemory) return "n/a";
        const double MiB = 1024.0 * 1024.0;
        return "heap=" + (heap / MiB).ToString("F1", CultureInfo.InvariantCulture)
            + " MiB, rss=" + (rss / MiB).ToString("F1", CultureInfo.InvariantCulture)
            + " MiB, threads=" + threads.ToString(CultureInfo.InvariantCulture);
    }

    private static async Task<List<string>?> ReadLinesAsync(string path, TextWriter error, CancellationToken ct)
    {
        try
        {
            var lines = new List<string>();
            using var reader = new StreamReader(new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true));
            string? line;
            while ((line = await reader.ReadLineAsync(ct).ConfigureAwait(false)) is not null) lines.Add(line);
            return lines;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"Cannot read {path}: {ex.Message}");
            return null;
        }
    }

    private static string? SummarizeError(string line)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(line);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            string kind = GetString(root, "kind") ?? "event";
            string? error = GetString(root, "error");
            string? outcome = GetString(root, "outcome");
            string? decision = GetString(root, "decision");
            bool isError = !string.IsNullOrEmpty(error)
                           || (kind == "tool" && outcome == "error")
                           || (kind == "permission" && decision == "deny");
            if (!isError) return null;
            string detail = kind switch
            {
                "tool" => (GetString(root, "name") ?? "?") + " " + (error is not null ? "error=" + error : "outcome=" + (outcome ?? "?")),
                "llm" => (GetString(root, "provider") ?? "?") + "/" + (GetString(root, "model") ?? "?")
                    + (GetInt(root, "http_status") is int status ? " http=" + status.ToString(CultureInfo.InvariantCulture) : string.Empty)
                    + (error is not null ? " error=" + error : string.Empty),
                "turn" => "turn=" + (GetInt(root, "turn_id")?.ToString(CultureInfo.InvariantCulture) ?? "?")
                    + (GetString(root, "model") is { } model ? " model=" + model : string.Empty)
                    + (GetString(root, "stop_reason") is { } stop ? " stop=" + stop : string.Empty)
                    + (error is not null ? " error=" + error : string.Empty),
                "permission" => (GetString(root, "name") ?? "?") + " " + (decision ?? "?") + " policy=" + (GetString(root, "policy") ?? "?"),
                _ => error ?? string.Empty,
            };
            return $"{GetString(root, "ts") ?? string.Empty} {kind} {detail}".Trim();
        }
        catch (JsonException) { return null; }
    }

    private static string? GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? GetInt(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.TryGetInt32(out int parsed) ? parsed : null;

    private static long? GetLong(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out long parsed)
            ? parsed
            : null;

    private static bool HasNumber(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number;

    private static bool TryGetDouble(JsonElement root, string name, out double parsed)
    {
        parsed = 0;
        return root.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetDouble(out parsed);
    }

    private static void PrintUsage(TextWriter writer)
    {
        writer.WriteLine("""
                         harbor trace - inspect session flight-recorder traces.
                         Traces are stored in: <harbor-home>/traces/<session-id>.jsonl (HARBOR_HOME is honored)
                         HARBOR_DEBUG=1 additionally records startup, IPC, provider, LSP, compaction and per-turn memory detail.

                         Usage:
                           harbor trace tail [session-id] [--lines N]   Tail the latest or named session trace (default 50 lines)
                           harbor trace errors [session-id]             Summarize errors from the latest or named session trace
                           harbor trace stats [session-id]              Summarize cache hit, cost, TTFT, errors and peak memory
                           harbor trace --help                          Show this help

                         Stats units: memory is reported in MiB (1 MiB = 1024 * 1024 bytes); TTFT in milliseconds; cost in USD.
                         Shorthands: -n for --lines, -h for --help. Subcommands also accept --help.
                         """);
    }
}

/// <summary>CAF handler for the <c>trace</c> verb; delegates to <see cref="TraceVerb" />.</summary>
internal static class CafTraceCommands
{
    /// <summary>Inspect session flight-recorder traces.</summary>
    /// <param name="lines">-n, For 'tail', number of trailing lines to print (default: 50).</param>
    /// <param name="args">Positional tail (subcommand tail, errors or stats, and optional session id).</param>
    public static Task<int> Trace(int? lines = null, [Argument] params string[] args)
    {
        string[] tail = lines is null ? args : [..args, "--lines", lines.Value.ToString(CultureInfo.InvariantCulture)];
        return TraceVerb.RunAsync(Console.Out, Console.Error, tail);
    }
}
