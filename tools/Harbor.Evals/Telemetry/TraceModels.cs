using System.Text.Json.Serialization;

namespace Harbor.Evals.Telemetry;

internal sealed class TraceStatsArtifact
{
    [JsonPropertyName("schema_version")] public int SchemaVersion { get; set; } = 1;
    [JsonPropertyName("source")] public string Source { get; set; } = "harbor_trace";
    [JsonPropertyName("coverage")] public string Coverage { get; set; } = "missing";
    [JsonPropertyName("trace_files")] public int TraceFiles { get; set; }
    [JsonPropertyName("records")] public int Records { get; set; }
    [JsonPropertyName("corrupt_lines")] public int CorruptLines { get; set; }
    [JsonPropertyName("execution")] public TraceExecutionStats Execution { get; set; } = new();
    [JsonPropertyName("tools")] public TraceToolStats Tools { get; set; } = new();
    [JsonPropertyName("editing")] public TraceEditingStats Editing { get; set; } = new();
    [JsonPropertyName("permissions")] public TracePermissionStats Permissions { get; set; } = new();
    [JsonPropertyName("repetition")] public TraceRepetitionStats Repetition { get; set; } = new();
    [JsonPropertyName("spill")] public TraceSpillStats Spill { get; set; } = new();
    [JsonPropertyName("context")] public TraceContextStats Context { get; set; } = new();
    [JsonPropertyName("cache")] public TraceCacheStats Cache { get; set; } = new();
    [JsonPropertyName("subagents")] public TraceSubagentStats Subagents { get; set; } = new();
    [JsonPropertyName("recovery")] public TraceRecoveryStats Recovery { get; set; } = new();
    [JsonPropertyName("tool_errors")] public TraceToolErrorStats ToolErrors { get; set; } = new();
    [JsonPropertyName("error_fingerprints")] public List<TraceErrorFingerprint> ErrorFingerprints { get; set; } = [];

    [JsonPropertyName("coverage_notes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? CoverageNotes { get; set; }
}

internal sealed class TraceExecutionStats
{
    [JsonPropertyName("duration_s")] public double? DurationS { get; set; }
    [JsonPropertyName("turns")] public int Turns { get; set; }
    [JsonPropertyName("llm_calls")] public int LlmCalls { get; set; }
    [JsonPropertyName("retries")] public int Retries { get; set; }
    [JsonPropertyName("provider_errors")] public int ProviderErrors { get; set; }
    [JsonPropertyName("ttft_ms_mean")] public double? TtftMsMean { get; set; }
}

internal sealed class TraceToolStats
{
    [JsonPropertyName("calls")] public int Calls { get; set; }
    [JsonPropertyName("success")] public int Success { get; set; }
    [JsonPropertyName("errors")] public int Errors { get; set; }
    [JsonPropertyName("denied")] public int Denied { get; set; }
    [JsonPropertyName("non_policy_errors")] public int NonPolicyErrors { get; set; }
    [JsonPropertyName("error_rate")] public double? ErrorRate { get; set; }
    [JsonPropertyName("raw_errors")] public int RawErrors { get; set; }
    [JsonPropertyName("raw_error_rate")] public double? RawErrorRate { get; set; }
    [JsonPropertyName("final_error_rate")] public double? FinalErrorRate { get; set; }
}

internal sealed class TraceEditingStats
{
    [JsonPropertyName("edit_attempts")] public int EditAttempts { get; set; }
    [JsonPropertyName("edit_failures")] public int EditFailures { get; set; }
    [JsonPropertyName("anchor_failures")] public int AnchorFailures { get; set; }
    [JsonPropertyName("stale_failures")] public int StaleFailures { get; set; }
}

internal sealed class TracePermissionStats
{
    [JsonPropertyName("asks")] public int Asks { get; set; }
    [JsonPropertyName("allows")] public int Allows { get; set; }
    [JsonPropertyName("denies")] public int Denies { get; set; }
    [JsonPropertyName("policy_reasons")] public SortedDictionary<string, int> PolicyReasons { get; set; } = new(StringComparer.Ordinal);
}

internal sealed class TraceRepetitionStats
{
    [JsonPropertyName("exact_repeat_calls")] public int ExactRepeatCalls { get; set; }
    [JsonPropertyName("unchanged_repeat_reads")] public int UnchangedRepeatReads { get; set; }
    [JsonPropertyName("post_mutation_reads")] public int PostMutationReads { get; set; }
    [JsonPropertyName("suspected_redundant_calls")] public int SuspectedRedundantCalls { get; set; }
    [JsonPropertyName("duplicate_reads")] public int DuplicateReads { get; set; }
    [JsonPropertyName("duplicate_listings")] public int DuplicateListings { get; set; }
    [JsonPropertyName("repeated_identical_errors")] public int RepeatedIdenticalErrors { get; set; }
}

internal sealed class TraceSpillStats
{
    [JsonPropertyName("files")] public int Files { get; set; }
    [JsonPropertyName("bytes")] public long Bytes { get; set; }
    [JsonPropertyName("spill_reads")] public int SpillReads { get; set; }
    [JsonPropertyName("wrong_tool_reads")] public int WrongToolReads { get; set; }
}

internal sealed class TraceContextStats
{
    [JsonPropertyName("first_call_input_tokens")] public long? FirstCallInputTokens { get; set; }
    [JsonPropertyName("peak_input_tokens")] public long? PeakInputTokens { get; set; }
    [JsonPropertyName("compactions")] public int Compactions { get; set; }
    [JsonPropertyName("first_request")] public TraceContextRequestMetrics? FirstRequest { get; set; }
}

internal sealed class TraceContextRequestMetrics
{
    [JsonPropertyName("system_prompt_chars")] public int? SystemPromptChars { get; set; }
    [JsonPropertyName("system_prompt_tokens_estimated")] public int? SystemPromptTokensEstimated { get; set; }
    [JsonPropertyName("tool_definition_count")] public int? ToolDefinitionCount { get; set; }
    [JsonPropertyName("tool_definition_bytes")] public long? ToolDefinitionBytes { get; set; }
    [JsonPropertyName("tool_definition_tokens_estimated")] public int? ToolDefinitionTokensEstimated { get; set; }
    [JsonPropertyName("skill_catalog_count")] public int? SkillCatalogCount { get; set; }
    [JsonPropertyName("skill_catalog_chars")] public int? SkillCatalogChars { get; set; }
    [JsonPropertyName("skill_catalog_tokens_estimated")] public int? SkillCatalogTokensEstimated { get; set; }
    [JsonPropertyName("project_context_tokens_estimated")] public int? ProjectContextTokensEstimated { get; set; }
    [JsonPropertyName("message_history_tokens_estimated")] public int? MessageHistoryTokensEstimated { get; set; }
    [JsonPropertyName("provider_input_tokens_actual")] public long? ProviderInputTokensActual { get; set; }
    [JsonPropertyName("context_window")] public int? ContextWindow { get; set; }
    [JsonPropertyName("reserved_output_tokens")] public int? ReservedOutputTokens { get; set; }
    [JsonPropertyName("estimated_remaining_budget")] public int? EstimatedRemainingBudget { get; set; }
}

internal sealed class TraceCacheStats
{
    [JsonPropertyName("uncached_input_tokens")] public long? UncachedInputTokens { get; set; }
    [JsonPropertyName("cache_read_tokens")] public long? CacheReadTokens { get; set; }
    [JsonPropertyName("cache_write_tokens")] public long? CacheWriteTokens { get; set; }
    [JsonPropertyName("reuse_rate")] public double? ReuseRate { get; set; }
}

internal sealed class TraceSubagentStats
{
    [JsonPropertyName("sessions")] public int Sessions { get; set; }
    [JsonPropertyName("child_calls")] public int ChildCalls { get; set; }
    [JsonPropertyName("child_input_uncached_tokens")] public long? ChildInputUncachedTokens { get; set; }
    [JsonPropertyName("child_output_tokens")] public long? ChildOutputTokens { get; set; }
}

internal sealed class TraceRecoveryStats
{
    [JsonPropertyName("repairs_attempted")] public int RepairsAttempted { get; set; }
    [JsonPropertyName("repairs_applied")] public int RepairsApplied { get; set; }
    [JsonPropertyName("repairs_failed")] public int RepairsFailed { get; set; }
}

internal sealed class TraceToolErrorStats
{
    [JsonPropertyName("total")] public int Total { get; set; }
    [JsonPropertyName("policy_outcomes")] public int PolicyOutcomes { get; set; }
    [JsonPropertyName("non_policy_errors")] public int NonPolicyErrors { get; set; }
    [JsonPropertyName("by_category")] public SortedDictionary<string, int> ByCategory { get; set; } = new(StringComparer.Ordinal);
    [JsonPropertyName("by_subcategory")] public SortedDictionary<string, int> BySubcategory { get; set; } = new(StringComparer.Ordinal);
    [JsonPropertyName("by_primary_outcome")] public SortedDictionary<string, int> ByPrimaryOutcome { get; set; } = new(StringComparer.Ordinal);
    [JsonPropertyName("by_tool")] public SortedDictionary<string, int> ByTool { get; set; } = new(StringComparer.Ordinal);
    [JsonPropertyName("classification_sources")] public SortedDictionary<string, int> ClassificationSources { get; set; } = new(StringComparer.Ordinal);
    [JsonPropertyName("behavior_tags")] public SortedDictionary<string, int> BehaviorTags { get; set; } = new(StringComparer.Ordinal);
}

internal sealed class TraceErrorFingerprint
{
    [JsonPropertyName("fingerprint")] public string Fingerprint { get; set; } = string.Empty;
    [JsonPropertyName("primary_outcome")] public string PrimaryOutcome { get; set; } = "unknown";
    [JsonPropertyName("tool")] public string Tool { get; set; } = string.Empty;
    [JsonPropertyName("count")] public int Count { get; set; }
    [JsonPropertyName("tags")] public string[] Tags { get; set; } = [];
}
