using System.Text.Json.Serialization;

namespace Harbor.Evals.Telemetry;

internal sealed class UsageTokens
{
    [JsonPropertyName("input_uncached")] public long? InputUncached { get; set; }
    [JsonPropertyName("input_cache_read")] public long? InputCacheRead { get; set; }
    [JsonPropertyName("input_cache_write")] public long? InputCacheWrite { get; set; }
    [JsonPropertyName("output")] public long? Output { get; set; }
    [JsonPropertyName("reasoning")] public long? Reasoning { get; set; }
}

internal sealed class UsageCost
{
    [JsonPropertyName("currency")] public string Currency { get; set; } = "USD";
    [JsonPropertyName("source")] public string Source { get; set; } = "unknown";
    [JsonPropertyName("total")] public decimal? Total { get; set; }
    [JsonPropertyName("input_uncached")] public decimal? InputUncached { get; set; }
    [JsonPropertyName("input_cache_read")] public decimal? InputCacheRead { get; set; }
    [JsonPropertyName("input_cache_write")] public decimal? InputCacheWrite { get; set; }
    [JsonPropertyName("output")] public decimal? Output { get; set; }
}

internal sealed class AttemptUsage
{
    [JsonPropertyName("schema_version")] public int SchemaVersion { get; set; } = 1;
    [JsonPropertyName("source")] public string Source { get; set; } = "harbor_trace";
    [JsonPropertyName("coverage")] public string Coverage { get; set; } = "missing";
    [JsonPropertyName("model")] public string Model { get; set; } = string.Empty;
    [JsonPropertyName("provider")] public string Provider { get; set; } = string.Empty;
    [JsonPropertyName("llm_calls_observed")] public int LlmCallsObserved { get; set; }
    [JsonPropertyName("llm_calls_with_usage")] public int LlmCallsWithUsage { get; set; }
    [JsonPropertyName("tokens")] public UsageTokens Tokens { get; set; } = new();
    [JsonPropertyName("cost")] public UsageCost Cost { get; set; } = new();
    [JsonPropertyName("trace_files")] public int TraceFiles { get; set; }
    [JsonPropertyName("corrupt_lines")] public int CorruptLines { get; set; }
    [JsonPropertyName("child_sessions")] public int ChildSessions { get; set; }

    [JsonPropertyName("notes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Notes { get; set; }
}

internal sealed class PricingSnapshot
{
    [JsonPropertyName("schema_version")] public int SchemaVersion { get; set; } = 1;
    [JsonPropertyName("currency")] public string Currency { get; set; } = "USD";
    [JsonPropertyName("model")] public string Model { get; set; } = string.Empty;
    [JsonPropertyName("source")] public string Source { get; set; } = "evals_pricing_catalog";
    [JsonPropertyName("rates_per_token")] public SortedDictionary<string, decimal>? RatesPerToken { get; set; }
}

internal sealed class PricingCatalog
{
    [JsonPropertyName("schema_version")] public int SchemaVersion { get; set; } = 1;
    [JsonPropertyName("currency")] public string Currency { get; set; } = "USD";
    [JsonPropertyName("source")] public string Source { get; set; } = "evals_pricing_catalog";
    [JsonPropertyName("models")] public Dictionary<string, SortedDictionary<string, decimal>> Models { get; set; } = new(StringComparer.Ordinal);
}
