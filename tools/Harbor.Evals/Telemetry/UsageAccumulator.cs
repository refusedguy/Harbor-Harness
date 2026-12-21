using System.Text.Json;

namespace Harbor.Evals.Telemetry;

/// <summary>
///     Accumulates normalized token usage from Harbor trace JSONL. LLM records
///     are the usage source of truth; turn records are only a fallback when no
///     LLM records exist, so a turn and its call are never counted twice. Child
///     session traces are separate files and are each counted once.
/// </summary>
internal static class UsageAccumulator
{
    public static AttemptUsage Build(string attemptRoot, string provider, string model, PricingSnapshot snapshot)
        => BuildFromFiles(TraceJson.FindTraceFiles(attemptRoot), provider, model, snapshot);

    public static AttemptUsage BuildFromFiles(
        IEnumerable<string> traceFiles,
        string provider,
        string model,
        PricingSnapshot snapshot)
    {
        string[] files = traceFiles.OrderBy(f => f, StringComparer.Ordinal).ToArray();
        int llmObserved = 0, llmWithUsage = 0, turnObserved = 0, turnWithUsage = 0, corruptLines = 0;
        var llmTokens = new TokenSums();
        var turnTokens = new TokenSums();
        int providerCostCalls = 0;
        decimal providerCostTotal = 0m;
        string? traceProvider = null, traceModel = null;
        var childSessions = new HashSet<string>(StringComparer.Ordinal);

        foreach (string file in files)
        {
            IEnumerable<string> lines;
            try
            {
                lines = File.ReadLines(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                corruptLines++;
                continue;
            }

            foreach (string line in lines)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                JsonDocument document;
                try
                {
                    document = JsonDocument.Parse(line);
                }
                catch (JsonException)
                {
                    corruptLines++;
                    continue;
                }

                using (document)
                {
                    JsonElement root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object)
                    {
                        corruptLines++;
                        continue;
                    }

                    string? sessionId = TraceJson.GetString(root, "session_id");
                    string? parentSession = TraceJson.GetString(root, "parent_session_id");
                    if (!string.IsNullOrEmpty(parentSession) && !string.IsNullOrEmpty(sessionId))
                        childSessions.Add(sessionId);

                    string? kind = TraceJson.GetString(root, "kind");
                    if (kind == "llm")
                    {
                        llmObserved++;
                        traceProvider ??= TraceJson.GetString(root, "provider");
                        traceModel ??= TraceJson.GetString(root, "model");
                        if (HasUsage(root))
                        {
                            llmWithUsage++;
                            llmTokens.Add(root);
                        }

                        decimal? providerCost = TraceJson.GetDecimal(root, "provider_cost_usd")
                            ?? TraceJson.GetDecimal(root, "billed_cost_usd");
                        if (providerCost is not null)
                        {
                            providerCostCalls++;
                            providerCostTotal += providerCost.Value;
                        }
                    }
                    else if (kind == "turn")
                    {
                        turnObserved++;
                        if (HasUsage(root))
                        {
                            turnWithUsage++;
                            turnTokens.Add(root);
                        }
                    }
                }
            }
        }

        bool useTurns = llmObserved == 0 && turnObserved > 0;
        int observed = useTurns ? turnObserved : llmObserved;
        int withUsage = useTurns ? turnWithUsage : llmWithUsage;
        TokenSums tokensUsed = useTurns ? turnTokens : llmTokens;
        if (useTurns)
        {
            providerCostCalls = 0;
            providerCostTotal = 0m;
        }

        string coverage;
        if (files.Length == 0 || observed == 0 || withUsage == 0)
            coverage = "missing";
        else if (withUsage == observed && corruptLines == 0)
            coverage = "complete";
        else
            coverage = "partial";

        string resolvedProvider = !string.IsNullOrWhiteSpace(provider) ? provider : traceProvider ?? string.Empty;
        string resolvedModel = !string.IsNullOrWhiteSpace(model)
            ? model
            : QualifyModel(traceProvider, traceModel);

        var tokens = new UsageTokens();
        if (tokensUsed.SawUsage)
        {
            tokens.InputUncached = tokensUsed.Input;
            tokens.InputCacheRead = tokensUsed.CacheRead;
            tokens.InputCacheWrite = tokensUsed.CacheWrite;
            tokens.Output = tokensUsed.Output;
            tokens.Reasoning = tokensUsed.SawReasoning ? tokensUsed.Reasoning : null;
        }

        var notes = new List<string>();
        if (files.Length == 0)
            notes.Add("no Harbor trace files found");
        else if (observed == 0)
            notes.Add("no LLM call records found in trace");
        if (files.Length > 0 && observed > 0 && withUsage < observed)
            notes.Add($"{observed - withUsage} LLM call(s) had no usage record");
        if (corruptLines > 0)
            notes.Add($"{corruptLines} corrupt trace line(s) skipped");

        var cost = new UsageCost { Currency = "USD", Source = CostCalculator.Unknown };
        if (coverage == "complete" && !useTurns && providerCostCalls == observed)
        {
            cost.Source = CostCalculator.ProviderReported;
            cost.Total = providerCostTotal;
        }
        else if (coverage == "complete" && !useTurns && providerCostCalls > 0)
        {
            notes.Add("mixed provider-reported and estimated cost were not combined; cost left unknown");
        }
        else if (coverage == "complete")
        {
            bool modelMatches = string.IsNullOrWhiteSpace(snapshot.Model)
                || string.IsNullOrWhiteSpace(resolvedModel)
                || string.Equals(snapshot.Model, resolvedModel, StringComparison.OrdinalIgnoreCase);
            if (!modelMatches)
            {
                notes.Add($"pricing snapshot model '{snapshot.Model}' does not match '{resolvedModel}'; cost left unknown");
            }
            else
            {
                CostResult result = CostCalculator.Estimate(tokens, snapshot, usageComplete: true);
                cost.Source = result.Source;
                cost.Total = result.Total;
                cost.InputUncached = result.InputUncached;
                cost.InputCacheRead = result.InputCacheRead;
                cost.InputCacheWrite = result.InputCacheWrite;
                cost.Output = result.Output;
                if (result.Source == CostCalculator.Unknown)
                    notes.Add("pricing snapshot has no complete rates for this model; cost left unknown");
            }
        }
        else if (coverage != "missing")
        {
            notes.Add($"usage coverage is {coverage}; cost left unknown");
        }

        return new AttemptUsage
        {
            SchemaVersion = 1,
            Source = "harbor_trace",
            Coverage = coverage,
            Model = resolvedModel,
            Provider = resolvedProvider,
            LlmCallsObserved = observed,
            LlmCallsWithUsage = withUsage,
            Tokens = tokens,
            Cost = cost,
            TraceFiles = files.Length,
            CorruptLines = corruptLines,
            ChildSessions = childSessions.Count,
            Notes = notes.Count == 0 ? null : notes.OrderBy(n => n, StringComparer.Ordinal).ToList(),
        };
    }

    private sealed class TokenSums
    {
        public long Input;
        public long CacheRead;
        public long CacheWrite;
        public long Output;
        public long Reasoning;
        public bool SawUsage;
        public bool SawReasoning;

        public void Add(JsonElement root)
        {
            SawUsage = true;
            Input += TraceJson.GetLong(root, "tokens_in") ?? 0;
            Output += TraceJson.GetLong(root, "tokens_out") ?? 0;
            CacheRead += TraceJson.GetLong(root, "tokens_cache_read") ?? 0;
            CacheWrite += TraceJson.GetLong(root, "tokens_cache_write") ?? 0;
            if (TraceJson.GetLong(root, "tokens_reasoning") is { } reasoningValue)
            {
                SawReasoning = true;
                Reasoning += reasoningValue;
            }
        }
    }

    private static bool HasUsage(JsonElement root) =>
        TraceJson.HasNumber(root, "tokens_in")
        || TraceJson.HasNumber(root, "tokens_out")
        || TraceJson.HasNumber(root, "tokens_cache_read")
        || TraceJson.HasNumber(root, "tokens_cache_write")
        || TraceJson.HasNumber(root, "tokens_reasoning");

    private static string QualifyModel(string? provider, string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
            return provider ?? string.Empty;
        if (string.IsNullOrWhiteSpace(provider) || model.StartsWith(provider + "/", StringComparison.OrdinalIgnoreCase))
            return model;
        return provider + "/" + model;
    }
}
