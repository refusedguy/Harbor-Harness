using System.Text;
using System.Text.Json;

namespace Harbor.Evals.Telemetry;

/// <summary>
///     Aggregates Harbor trace JSONL into trace-stats.json. Structured trace
///     records are the source of truth; permission outcomes are kept separate
///     from non-policy tool failures, and every classification records the
///     source it came from.
/// </summary>
internal static class TraceMetricsBuilder
{
    public static TraceStatsArtifact Build(string attemptRoot)
        => BuildFromFiles(TraceJson.FindTraceFiles(attemptRoot), Path.Combine(attemptRoot, "home", ".harbor", "spill"));

    public static TraceStatsArtifact BuildFromFiles(IEnumerable<string> traceFiles, string? spillDirectory = null)
    {
        string[] files = traceFiles.OrderBy(f => f, StringComparer.Ordinal).ToArray();
        (int spillFileCount, long spillBytes) = CountSpillFiles(spillDirectory);
        var stats = new TraceStatsArtifact { TraceFiles = files.Length };

        if (files.Length == 0)
        {
            stats.Coverage = "missing";
            stats.Spill = new TraceSpillStats { Files = spillFileCount, Bytes = spillBytes };
            stats.CoverageNotes = ["no Harbor trace files found"];
            return stats;
        }

        int records = 0, corrupt = 0, turns = 0, llmCalls = 0, retries = 0, providerErrors = 0, ttftCount = 0;
        double durationMs = 0, ttftSum = 0;
        int toolCalls = 0, toolSuccess = 0, toolErrors = 0, toolDenied = 0, rawToolErrors = 0;
        int editAttempts = 0, editFailures = 0, anchorFailures = 0, staleFailures = 0;
        int permissionAsks = 0, permissionAllows = 0, permissionDenies = 0;
        int exactRepeatCalls = 0, unchangedRepeatReads = 0, postMutationReads = 0, duplicateReads = 0, duplicateListings = 0, repeatedIdenticalErrors = 0;
        int spillReads = 0, wrongToolReads = 0, compactions = 0;
        int repairAttempted = 0, repairApplied = 0, repairFailed = 0;
        long? firstCallInput = null, peakInput = null;
        TraceContextRequestMetrics? firstRequest = null;
        bool sawLlmUsage = false;
        long sumInput = 0, sumCacheRead = 0, sumCacheWrite = 0;
        int childCalls = 0;
        long childInput = 0, childOutput = 0;
        bool sawChildUsage = false;
        var childSessions = new HashSet<string>(StringComparer.Ordinal);
        var policyReasons = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var byCategory = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var bySubcategory = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var byPrimary = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var byTool = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var classificationSources = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var behaviorTags = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var fingerprints = new Dictionary<string, FingerprintBuilder>(StringComparer.Ordinal);

        var seenCalls = new HashSet<string>(StringComparer.Ordinal);
        var lastReadEpoch = new Dictionary<string, int>(StringComparer.Ordinal);
        var lastListingEpoch = new Dictionary<string, int>(StringComparer.Ordinal);
        var pathMutationEpoch = new Dictionary<string, int>(StringComparer.Ordinal);
        var globalMutationEpoch = new Dictionary<string, int>(StringComparer.Ordinal);
        var seenErrorFingerprints = new HashSet<string>(StringComparer.Ordinal);

        foreach (string file in files)
        {
            IEnumerable<string> lines;
            try { lines = File.ReadLines(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                corrupt++;
                continue;
            }

            foreach (string line in lines)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                JsonDocument document;
                try { document = JsonDocument.Parse(line); }
                catch (JsonException) { corrupt++; continue; }

                using (document)
                {
                    JsonElement root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object)
                    {
                        corrupt++;
                        continue;
                    }

                    records++;
                    string? kind = TraceJson.GetString(root, "kind") ?? "unknown";
                    string sessionId = TraceJson.GetString(root, "session_id") ?? "default";
                    string? parentSession = TraceJson.GetString(root, "parent_session_id");
                    if (!string.IsNullOrEmpty(parentSession))
                        childSessions.Add(sessionId);

                    if (kind == "llm")
                    {
                        llmCalls++;
                        retries += TraceJson.GetInt(root, "retries") ?? 0;
                        int? status = TraceJson.GetInt(root, "http_status");
                        if (!string.IsNullOrEmpty(TraceJson.GetString(root, "error")) || status is >= 400)
                            providerErrors++;
                        if (TraceJson.GetDouble(root, "ttft_ms") is { } ttft)
                        {
                            ttftCount++;
                            ttftSum += ttft;
                        }

                        firstRequest ??= ReadContextRequest(root);
                        bool hasUsage = HasTokenUsage(root);
                        long? inTokens = TraceJson.GetLong(root, "tokens_in");
                        long? cacheReadTokens = TraceJson.GetLong(root, "tokens_cache_read");
                        if (hasUsage)
                        {
                            sawLlmUsage = true;
                            sumInput += inTokens ?? 0;
                            sumCacheRead += cacheReadTokens ?? 0;
                            sumCacheWrite += TraceJson.GetLong(root, "tokens_cache_write") ?? 0;
                            long totalInput = (inTokens ?? 0) + (cacheReadTokens ?? 0);
                            firstCallInput ??= totalInput;
                            peakInput = peakInput is null ? totalInput : Math.Max(peakInput.Value, totalInput);
                        }

                        if (!string.IsNullOrEmpty(parentSession))
                        {
                            childCalls++;
                            if (hasUsage)
                            {
                                sawChildUsage = true;
                                childInput += inTokens ?? 0;
                                childOutput += TraceJson.GetLong(root, "tokens_out") ?? 0;
                            }
                        }
                    }
                    else if (kind == "turn")
                    {
                        firstRequest ??= ReadContextRequest(root);
                        turns++;
                        durationMs += TraceJson.GetDouble(root, "duration_ms") ?? 0;
                    }
                    else if (kind == "tool")
                    {
                        string? rawOutcome = TraceJson.GetString(root, "raw_outcome");
                        string? outcome = TraceJson.GetString(root, "outcome");
                        if (rawOutcome == "error" || (rawOutcome is null && outcome == "error"))
                        {
                            rawToolErrors++;
                        }

                        ProcessTool(
                            root, sessionId, ref toolCalls, ref toolSuccess, ref toolErrors, ref toolDenied,
                            ref editAttempts, ref editFailures, ref anchorFailures, ref staleFailures,
                            ref exactRepeatCalls, ref unchangedRepeatReads, ref postMutationReads,
                            ref duplicateReads, ref duplicateListings, ref repeatedIdenticalErrors,
                            ref spillReads, ref wrongToolReads,
                            byCategory, bySubcategory, byPrimary, byTool, classificationSources, behaviorTags,
                            fingerprints, seenCalls, lastReadEpoch, lastListingEpoch, pathMutationEpoch,
                            globalMutationEpoch, seenErrorFingerprints);
                    }
                    else if (kind == "permission")
                    {
                        string decision = TraceJson.GetString(root, "decision") ?? "unknown";
                        if (decision == "allow") permissionAllows++;
                        else if (decision == "deny") permissionDenies++;
                        else if (decision == "ask") permissionAsks++;
                        if (decision is "deny" or "ask")
                        {
                            string policy = TraceJson.GetString(root, "policy") ?? "unknown";
                            Increment(policyReasons, policy);
                        }
                    }
                    else if (kind == "compaction")
                    {
                        compactions++;
                    }
                    else if (kind == "repair")
                    {
                        repairAttempted++;
                        string status = TraceJson.GetString(root, "status") ?? TraceJson.GetString(root, "outcome") ?? string.Empty;
                        if (status.Contains("applied", StringComparison.OrdinalIgnoreCase))
                            repairApplied++;
                        else
                            repairFailed++;
                    }
                }
            }
        }

        var notes = new List<string>();
        stats.Records = records;
        stats.CorruptLines = corrupt;
        stats.Coverage = corrupt > 0 || records == 0 ? "partial" : "complete";
        stats.Execution = new TraceExecutionStats
        {
            DurationS = turns > 0 ? durationMs / 1000.0 : null,
            Turns = turns,
            LlmCalls = llmCalls,
            Retries = retries,
            ProviderErrors = providerErrors,
            TtftMsMean = ttftCount > 0 ? ttftSum / ttftCount : null,
        };
        stats.Tools = new TraceToolStats
        {
            Calls = toolCalls,
            Success = toolSuccess,
            Errors = toolErrors,
            Denied = toolDenied,
            NonPolicyErrors = toolErrors - toolDenied,
            ErrorRate = toolCalls > 0 ? (double)toolErrors / toolCalls : null,
            RawErrors = rawToolErrors,
            RawErrorRate = toolCalls > 0 ? (double)rawToolErrors / toolCalls : null,
            FinalErrorRate = toolCalls > 0 ? (double)toolErrors / toolCalls : null,
        };
        stats.Editing = new TraceEditingStats
        {
            EditAttempts = editAttempts,
            EditFailures = editFailures,
            AnchorFailures = anchorFailures,
            StaleFailures = staleFailures,
        };
        stats.Permissions = new TracePermissionStats
        {
            Asks = permissionAsks,
            Allows = permissionAllows,
            Denies = permissionDenies,
            PolicyReasons = policyReasons,
        };
        stats.Repetition = new TraceRepetitionStats
        {
            ExactRepeatCalls = exactRepeatCalls,
            UnchangedRepeatReads = unchangedRepeatReads,
            PostMutationReads = postMutationReads,
            SuspectedRedundantCalls = unchangedRepeatReads + duplicateListings,
            DuplicateReads = duplicateReads,
            DuplicateListings = duplicateListings,
            RepeatedIdenticalErrors = repeatedIdenticalErrors,
        };
        stats.Spill = new TraceSpillStats
        {
            Files = spillFileCount,
            Bytes = spillBytes,
            SpillReads = spillReads,
            WrongToolReads = wrongToolReads,
        };
        stats.Context = new TraceContextStats
        {
            FirstCallInputTokens = firstCallInput,
            PeakInputTokens = peakInput,
            Compactions = compactions,
            FirstRequest = firstRequest,
        };
        stats.Cache = new TraceCacheStats
        {
            UncachedInputTokens = sawLlmUsage ? sumInput : null,
            CacheReadTokens = sawLlmUsage ? sumCacheRead : null,
            CacheWriteTokens = sawLlmUsage ? sumCacheWrite : null,
            ReuseRate = sawLlmUsage && sumInput + sumCacheRead > 0
                ? (double)sumCacheRead / (sumInput + sumCacheRead)
                : null,
        };
        stats.Subagents = new TraceSubagentStats
        {
            Sessions = childSessions.Count,
            ChildCalls = childCalls,
            ChildInputUncachedTokens = sawChildUsage ? childInput : null,
            ChildOutputTokens = sawChildUsage ? childOutput : null,
        };
        stats.Recovery = new TraceRecoveryStats
        {
            RepairsAttempted = repairAttempted,
            RepairsApplied = repairApplied,
            RepairsFailed = repairFailed,
        };
        stats.ToolErrors = new TraceToolErrorStats
        {
            Total = toolErrors,
            PolicyOutcomes = toolDenied,
            NonPolicyErrors = toolErrors - toolDenied,
            ByCategory = byCategory,
            BySubcategory = bySubcategory,
            ByPrimaryOutcome = byPrimary,
            ByTool = byTool,
            ClassificationSources = classificationSources,
            BehaviorTags = behaviorTags,
        };
        stats.ErrorFingerprints = fingerprints
            .Select(pair => new TraceErrorFingerprint
            {
                Fingerprint = pair.Key,
                PrimaryOutcome = pair.Value.PrimaryOutcome,
                Tool = pair.Value.Tool,
                Count = pair.Value.Count,
                Tags = pair.Value.Tags.OrderBy(t => t, StringComparer.Ordinal).Distinct(StringComparer.Ordinal).ToArray(),
            })
            .OrderByDescending(f => f.Count)
            .ThenBy(f => f.Fingerprint, StringComparer.Ordinal)
            .ToList();

        if (corrupt > 0) notes.Add($"{corrupt} corrupt trace line(s) skipped");
        if (records == 0) notes.Add("trace files contained no records");
        if (compactions == 0)
            notes.Add("compaction_count counts compaction trace records; a zero also occurs when HARBOR_DEBUG is not enabled");
        stats.CoverageNotes = notes.Count == 0 ? null : notes;
        return stats;
    }

    private static void ProcessTool(
        JsonElement root,
        string sessionId,
        ref int toolCalls,
        ref int toolSuccess,
        ref int toolErrors,
        ref int toolDenied,
        ref int editAttempts,
        ref int editFailures,
        ref int anchorFailures,
        ref int staleFailures,
        ref int exactRepeatCalls,
        ref int unchangedRepeatReads,
        ref int postMutationReads,
        ref int duplicateReads,
        ref int duplicateListings,
        ref int repeatedIdenticalErrors,
        ref int spillReads,
        ref int wrongToolReads,
        SortedDictionary<string, int> byCategory,
        SortedDictionary<string, int> bySubcategory,
        SortedDictionary<string, int> byPrimary,
        SortedDictionary<string, int> byTool,
        SortedDictionary<string, int> classificationSources,
        SortedDictionary<string, int> behaviorTags,
        Dictionary<string, FingerprintBuilder> fingerprints,
        HashSet<string> seenCalls,
        Dictionary<string, int> lastReadEpoch,
        Dictionary<string, int> lastListingEpoch,
        Dictionary<string, int> pathMutationEpoch,
        Dictionary<string, int> globalMutationEpoch,
        HashSet<string> seenErrorFingerprints)
    {
        string toolName = TraceJson.GetString(root, "name") ?? "unknown";
        string args = TraceJson.GetString(root, "args") ?? string.Empty;
        string? outcome = TraceJson.GetString(root, "outcome");
        string? error = TraceJson.GetString(root, "error");
        string? errorCode = TraceJson.GetString(root, "error_code");
        bool isError = string.Equals(outcome, "error", StringComparison.Ordinal) || !string.IsNullOrWhiteSpace(error);
        toolCalls++;
        if (isError) toolErrors++;
        else toolSuccess++;

        string canonicalArgs = CanonicalizeArgs(args);
        string callKey = sessionId + "|" + toolName + "|" + canonicalArgs;
        if (!seenCalls.Add(callKey))
            exactRepeatCalls++;

        string? pathArg = TryGetArg(args, "path");
        var tags = new List<string>();
        string primaryOutcome = string.Empty;
        string? fingerprint = null;
        if (isError)
        {
            ToolClassification classification = ToolErrorClassifier.Classify(toolName, error, errorCode);
            primaryOutcome = classification.PrimaryOutcome;
            tags.AddRange(classification.Tags);
            Increment(byCategory, classification.Category);
            Increment(bySubcategory, classification.Subcategory);
            Increment(byPrimary, classification.PrimaryOutcome);
            Increment(byTool, toolName);
            Increment(classificationSources, classification.Source);
            if (classification.Category == ToolErrorClassifier.CatPolicyOutcome)
                toolDenied++;

            fingerprint = BuildFingerprint(toolName, classification.PrimaryOutcome, error);
            bool isRepeat = !seenErrorFingerprints.Add(fingerprint);
            if (isRepeat)
            {
                repeatedIdenticalErrors++;
                tags.Add("repeated_identical_error");
            }

            if (!fingerprints.TryGetValue(fingerprint, out FingerprintBuilder? fp))
            {
                fp = new FingerprintBuilder(toolName, classification.PrimaryOutcome);
                fingerprints[fingerprint] = fp;
            }

            fp.Count++;
            fp.Tags.AddRange(tags);
        }

        if (string.Equals(toolName, "read", StringComparison.Ordinal) && IsSpillPath(pathArg))
        {
            wrongToolReads++;
            tags.Add("spill_wrong_tool");
        }

        if (string.Equals(toolName, "spill_read", StringComparison.Ordinal))
            spillReads++;

        if (IsEditTool(toolName))
        {
            editAttempts++;
            if (isError)
                editFailures++;
            if (isError && (primaryOutcome == "anchor_mismatch"
                || (error ?? string.Empty).Contains("anchor", StringComparison.OrdinalIgnoreCase)))
                anchorFailures++;
            if (isError && (primaryOutcome == "stale_observation"
                || (error ?? string.Empty).Contains("stale", StringComparison.OrdinalIgnoreCase)))
                staleFailures++;
        }

        if (string.Equals(toolName, "read", StringComparison.Ordinal))
        {
            string key = sessionId + "|" + (pathArg ?? canonicalArgs);
            int epoch = pathMutationEpoch.GetValueOrDefault(key, 0);
            if (lastReadEpoch.TryGetValue(key, out int previousEpoch))
            {
                if (previousEpoch == epoch)
                {
                    unchangedRepeatReads++;
                    duplicateReads++;
                    tags.Add("duplicate_read");
                }
                else
                {
                    postMutationReads++;
                }
            }

            lastReadEpoch[key] = epoch;
        }
        else if (string.Equals(toolName, "ls", StringComparison.Ordinal))
        {
            string key = sessionId + "|" + canonicalArgs;
            int epoch = globalMutationEpoch.GetValueOrDefault(sessionId, 0);
            if (lastListingEpoch.TryGetValue(key, out int previousEpoch) && previousEpoch == epoch)
            {
                duplicateListings++;
                tags.Add("duplicate_listing");
            }

            lastListingEpoch[key] = epoch;
        }

        foreach (string tag in tags)
            Increment(behaviorTags, tag);

        if (!isError && IsMutationTool(toolName))
        {
            globalMutationEpoch[sessionId] = globalMutationEpoch.GetValueOrDefault(sessionId, 0) + 1;
            if (!string.IsNullOrEmpty(pathArg))
            {
                string key = sessionId + "|" + pathArg;
                pathMutationEpoch[key] = pathMutationEpoch.GetValueOrDefault(key, 0) + 1;
            }
        }
    }

    private static (int Files, long Bytes) CountSpillFiles(string? spillDirectory)
    {
        int count = 0;
        long bytes = 0;
        if (string.IsNullOrEmpty(spillDirectory) || !Directory.Exists(spillDirectory))
            return (0, 0);
        foreach (string file in Directory.EnumerateFiles(spillDirectory, "*", SearchOption.AllDirectories)
                     .OrderBy(f => f, StringComparer.Ordinal))
        {
            count++;
            try { bytes += new FileInfo(file).Length; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _ = ex; }
        }

        return (count, bytes);
    }

    private sealed class FingerprintBuilder
    {
        public FingerprintBuilder(string tool, string primary)
        {
            Tool = tool;
            PrimaryOutcome = primary;
        }

        public string Tool { get; }
        public string PrimaryOutcome { get; }
        public int Count { get; set; }
        public List<string> Tags { get; } = [];
    }

    private static void Increment(SortedDictionary<string, int> map, string key) =>
        map[key] = map.GetValueOrDefault(key) + 1;

    private static bool HasTokenUsage(JsonElement root) =>
        TraceJson.HasNumber(root, "tokens_in") || TraceJson.HasNumber(root, "tokens_out")
        || TraceJson.HasNumber(root, "tokens_cache_read") || TraceJson.HasNumber(root, "tokens_cache_write")
        || TraceJson.HasNumber(root, "tokens_reasoning");

    private static TraceContextRequestMetrics? ReadContextRequest(JsonElement root)
    {
        var metrics = new TraceContextRequestMetrics
        {
            SystemPromptChars = TraceJson.GetInt(root, "system_prompt_chars"),
            SystemPromptTokensEstimated = TraceJson.GetInt(root, "system_prompt_tokens_estimated"),
            ToolDefinitionCount = TraceJson.GetInt(root, "tool_definition_count"),
            ToolDefinitionBytes = TraceJson.GetLong(root, "tool_definition_bytes"),
            ToolDefinitionTokensEstimated = TraceJson.GetInt(root, "tool_definition_tokens_estimated"),
            SkillCatalogCount = TraceJson.GetInt(root, "skill_catalog_count"),
            SkillCatalogChars = TraceJson.GetInt(root, "skill_catalog_chars"),
            SkillCatalogTokensEstimated = TraceJson.GetInt(root, "skill_catalog_tokens_estimated"),
            ProjectContextTokensEstimated = TraceJson.GetInt(root, "project_context_tokens_estimated"),
            MessageHistoryTokensEstimated = TraceJson.GetInt(root, "message_history_tokens_estimated"),
            ProviderInputTokensActual = TraceJson.GetLong(root, "provider_input_tokens_actual"),
            ContextWindow = TraceJson.GetInt(root, "context_window"),
            ReservedOutputTokens = TraceJson.GetInt(root, "reserved_output_tokens"),
            EstimatedRemainingBudget = TraceJson.GetInt(root, "estimated_remaining_budget"),
        };
        return HasAnyContextMetric(metrics) ? metrics : null;
    }

    private static bool HasAnyContextMetric(TraceContextRequestMetrics metrics) =>
        metrics.SystemPromptChars.HasValue
        || metrics.SystemPromptTokensEstimated.HasValue
        || metrics.ToolDefinitionCount.HasValue
        || metrics.ToolDefinitionBytes.HasValue
        || metrics.ToolDefinitionTokensEstimated.HasValue
        || metrics.SkillCatalogCount.HasValue
        || metrics.SkillCatalogChars.HasValue
        || metrics.SkillCatalogTokensEstimated.HasValue
        || metrics.ProjectContextTokensEstimated.HasValue
        || metrics.MessageHistoryTokensEstimated.HasValue
        || metrics.ProviderInputTokensActual.HasValue
        || metrics.ContextWindow.HasValue
        || metrics.ReservedOutputTokens.HasValue
        || metrics.EstimatedRemainingBudget.HasValue;

    private static bool IsEditTool(string name) => name is "edit" or "patch" or "multi_edit";
    private static bool IsMutationTool(string name) => name is "edit" or "patch" or "multi_edit" or "write";

    private static bool IsSpillPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        string normalized = path.Replace('\\', '/');
        return normalized.Contains("/.harbor/spill/", StringComparison.Ordinal)
            || normalized.Contains("/spill/", StringComparison.Ordinal)
            || normalized.StartsWith(".harbor/spill/", StringComparison.Ordinal)
            || normalized.StartsWith("spill/", StringComparison.Ordinal);
    }

    private static string? TryGetArg(string args, string property)
    {
        if (string.IsNullOrWhiteSpace(args))
            return null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(args);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(property, out JsonElement value)
                && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static string CanonicalizeArgs(string? args)
    {
        if (string.IsNullOrWhiteSpace(args))
            return string.Empty;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(args);
            return Canonical(doc.RootElement);
        }
        catch (JsonException)
        {
            return args.Trim();
        }
    }

    private static string Canonical(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            IEnumerable<string> props = element.EnumerateObject()
                .OrderBy(p => p.Name, StringComparer.Ordinal)
                .Select(p => "\"" + p.Name + "\":" + Canonical(p.Value));
            return "{" + string.Join(",", props) + "}";
        }

        if (element.ValueKind == JsonValueKind.Array)
            return "[" + string.Join(",", element.EnumerateArray().Select(Canonical)) + "]";
        return element.GetRawText();
    }

    private static string BuildFingerprint(string tool, string primary, string? error)
    {
        string text = CollapseWhitespace((error ?? string.Empty).Trim().ToLowerInvariant());
        if (text.Length > 160)
            text = text[..160];
        if (text.Length == 0)
            text = "(no-error-text)";
        return tool + ": " + primary + ": " + text;
    }

    private static string CollapseWhitespace(string text)
    {
        var builder = new StringBuilder(text.Length);
        bool space = false;
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                space = true;
                continue;
            }

            if (space && builder.Length > 0)
                builder.Append(' ');
            space = false;
            builder.Append(c);
        }

        return builder.ToString();
    }
}
