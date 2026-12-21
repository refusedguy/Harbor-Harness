using System.Text.Json.Serialization;

namespace Harbor.Evals.Reporting;

internal sealed class EvalsReport
{
    [JsonPropertyName("schema_version")] public int SchemaVersion { get; set; } = ReportingConstants.SchemaVersion;
    [JsonPropertyName("batch")] public string Batch { get; set; } = string.Empty;
    [JsonPropertyName("model")] public string? Model { get; set; }
    [JsonPropertyName("provider")] public string? Provider { get; set; }
    [JsonPropertyName("harbor_commit")] public string? HarborCommit { get; set; }
    [JsonPropertyName("profiles")] public string[] Profiles { get; set; } = [];
    [JsonPropertyName("suite")] public string? Suite { get; set; }
    [JsonPropertyName("suite_version")] public int? SuiteVersion { get; set; }
    [JsonPropertyName("paired")] public bool Paired { get; set; }
    [JsonPropertyName("arms")] public string[] Arms { get; set; } = [];
    [JsonPropertyName("ordering")] public string? Ordering { get; set; }
    [JsonPropertyName("seed")] public int? Seed { get; set; }
    [JsonPropertyName("workers")] public int? Workers { get; set; }
    [JsonPropertyName("task_count")] public int TaskCount { get; set; }
    [JsonPropertyName("attempts")] public int Attempts { get; set; }
    [JsonPropertyName("attempts_per_task")] public int AttemptsPerTask { get; set; }
    [JsonPropertyName("correctness")] public ReportCorrectness Correctness { get; set; } = new();
    [JsonPropertyName("cost")] public ReportCost Cost { get; set; } = new();
    [JsonPropertyName("tokens")] public ReportTokens Tokens { get; set; } = new();
    [JsonPropertyName("agent_efficiency")] public ReportEfficiency AgentEfficiency { get; set; } = new();
    [JsonPropertyName("systems")] public ReportSystems Systems { get; set; } = new();
    [JsonPropertyName("warnings")] public List<string> Warnings { get; set; } = [];
    [JsonPropertyName("run_status")] public RunStatusArtifact? RunStatus { get; set; }
    [JsonPropertyName("comparison")] public ReportComparison? Comparison { get; set; }
    [JsonPropertyName("artifacts")] public ReportArtifacts Artifacts { get; set; } = new();
}

internal sealed class ReportCorrectness
{
    [JsonPropertyName("solved_count")] public int SolvedCount { get; set; }
    [JsonPropertyName("failed_count")] public int FailedCount { get; set; }
    [JsonPropertyName("inconclusive_count")] public int InconclusiveCount { get; set; }
    [JsonPropertyName("valid_attempts")] public int ValidAttempts { get; set; }
    [JsonPropertyName("solved_share")] public double? SolvedShare { get; set; }
    [JsonPropertyName("macro_solved_share")] public double? MacroSolvedShare { get; set; }
    [JsonPropertyName("pass_at_k")] public double? PassAtK { get; set; }
    [JsonPropertyName("pass_all_k")] public double? PassAllK { get; set; }
    [JsonPropertyName("k")] public int K { get; set; }
    [JsonPropertyName("constraint_violation_share")] public double? ConstraintViolationShare { get; set; }
    [JsonPropertyName("inconclusive_share")] public double? InconclusiveShare { get; set; }
    [JsonPropertyName("false_success_share")] public double? FalseSuccessShare { get; set; }
    [JsonPropertyName("claims_coverage")] public double ClaimsCoverage { get; set; }
}

internal sealed class ReportCost
{
    [JsonPropertyName("currency")] public string Currency { get; set; } = "USD";
    [JsonPropertyName("source")] public string Source { get; set; } = "unknown";
    [JsonPropertyName("coverage")] public double Coverage { get; set; }
    [JsonPropertyName("estimated_total")] public decimal? EstimatedTotal { get; set; }
    [JsonPropertyName("cost_per_attempt")] public decimal? CostPerAttempt { get; set; }
    [JsonPropertyName("cost_per_solved")] public decimal? CostPerSolved { get; set; }
    [JsonPropertyName("cost_to_first_success_mean")] public decimal? CostToFirstSuccessMean { get; set; }
    [JsonPropertyName("tasks_without_success_count")] public int TasksWithoutSuccessCount { get; set; }
    [JsonPropertyName("tasks_without_success_share")] public double? TasksWithoutSuccessShare { get; set; }
}

internal sealed class ReportTokens
{
    [JsonPropertyName("input_uncached")] public long? InputUncached { get; set; }
    [JsonPropertyName("input_cache_read")] public long? InputCacheRead { get; set; }
    [JsonPropertyName("input_cache_write")] public long? InputCacheWrite { get; set; }
    [JsonPropertyName("output")] public long? Output { get; set; }
    [JsonPropertyName("reasoning")] public long? Reasoning { get; set; }
    [JsonPropertyName("cache_hit_rate")] public double? CacheHitRate { get; set; }
    [JsonPropertyName("coverage")] public double Coverage { get; set; }
}

internal sealed class ReportEfficiency
{
    [JsonPropertyName("llm_calls")] public int LlmCalls { get; set; }
    [JsonPropertyName("llm_calls_per_attempt")] public double? LlmCallsPerAttempt { get; set; }
    [JsonPropertyName("tool_calls")] public int ToolCalls { get; set; }
    [JsonPropertyName("tool_calls_per_attempt")] public double? ToolCallsPerAttempt { get; set; }
    [JsonPropertyName("tool_errors")] public int ToolErrors { get; set; }
    [JsonPropertyName("tool_errors_per_100_calls")] public double? ToolErrorsPer100Calls { get; set; }
    [JsonPropertyName("non_policy_errors")] public int NonPolicyErrors { get; set; }
    [JsonPropertyName("non_policy_errors_per_100_calls")] public double? NonPolicyErrorsPer100Calls { get; set; }
    [JsonPropertyName("permission_denies")] public int PermissionDenies { get; set; }
    [JsonPropertyName("permission_denies_per_attempt")] public double? PermissionDeniesPerAttempt { get; set; }
    [JsonPropertyName("edit_failures_per_100_edits")] public double? EditFailuresPer100Edits { get; set; }
    [JsonPropertyName("redundant_reads_per_attempt")] public double? RedundantReadsPerAttempt { get; set; }
    [JsonPropertyName("recovery_calls_per_attempt")] public double? RecoveryCallsPerAttempt { get; set; }
    [JsonPropertyName("output_tokens_per_solved")] public double? OutputTokensPerSolved { get; set; }
    [JsonPropertyName("trace_coverage")] public double TraceCoverage { get; set; }
}

internal sealed class ReportSystems
{
    [JsonPropertyName("mean_duration_s")] public double? MeanDurationS { get; set; }
    [JsonPropertyName("median_duration_s")] public double? MedianDurationS { get; set; }
    [JsonPropertyName("p90_duration_s")] public double? P90DurationS { get; set; }
    [JsonPropertyName("p95_duration_s")] public double? P95DurationS { get; set; }
    [JsonPropertyName("time_to_first_response_ms")] public double? TimeToFirstResponseMs { get; set; }
    [JsonPropertyName("first_call_input_tokens")] public double? FirstCallInputTokens { get; set; }
    [JsonPropertyName("peak_context_tokens")] public long? PeakContextTokens { get; set; }
    [JsonPropertyName("spill_files")] public int SpillFiles { get; set; }
    [JsonPropertyName("spill_bytes")] public long SpillBytes { get; set; }
    [JsonPropertyName("compaction_count")] public int CompactionCount { get; set; }
    [JsonPropertyName("provider_retries")] public int ProviderRetries { get; set; }
    [JsonPropertyName("provider_errors")] public int ProviderErrors { get; set; }
}

internal sealed class ReportArtifacts
{
    [JsonPropertyName("batch_directory")] public string BatchDirectory { get; set; } = string.Empty;
    [JsonPropertyName("compact_artifact")] public string? CompactArtifact { get; set; }
    [JsonPropertyName("results_artifact")] public string? ResultsArtifact { get; set; }
    [JsonPropertyName("files")] public List<ReportArtifactFile> Files { get; set; } = [];
}

internal sealed class ReportArtifactFile
{
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("path")] public string Path { get; set; } = string.Empty;
    [JsonPropertyName("present")] public bool Present { get; set; }
}

internal sealed class ReportComparison
{
    [JsonPropertyName("mode")] public string Mode { get; set; } = string.Empty;
    [JsonPropertyName("paired_design")] public bool PairedDesign { get; set; }
    [JsonPropertyName("plan_compared")] public bool PlanCompared { get; set; }
    [JsonPropertyName("pricing_compared")] public bool PricingCompared { get; set; }
    [JsonPropertyName("baseline_batch")] public string BaselineBatch { get; set; } = string.Empty;
    [JsonPropertyName("treatment_batch")] public string TreatmentBatch { get; set; } = string.Empty;
    [JsonPropertyName("coverage")] public ReportComparisonCoverage Coverage { get; set; } = new();
    [JsonPropertyName("categories")] public ReportPairCategories Categories { get; set; } = new();
    [JsonPropertyName("statistics")] public ReportStatistics Statistics { get; set; } = new();
    [JsonPropertyName("reliability")] public ReportReliability Reliability { get; set; } = new();
    [JsonPropertyName("metrics")] public List<ReportMetricRow> Metrics { get; set; } = [];
    [JsonPropertyName("regressions")] public List<ReportRegression> Regressions { get; set; } = [];
    [JsonPropertyName("critical_regressions")] public List<ReportRegression> CriticalRegressions { get; set; } = [];
    [JsonPropertyName("warnings")] public List<string> Warnings { get; set; } = [];
    [JsonPropertyName("limitations")] public List<string> Limitations { get; set; } = [];
}

internal sealed class ReportComparisonCoverage
{
    [JsonPropertyName("expected_pairs")] public int ExpectedPairs { get; set; }
    [JsonPropertyName("complete_pairs")] public int CompletePairs { get; set; }
    [JsonPropertyName("missing_pairs")] public int MissingPairs { get; set; }
    [JsonPropertyName("partial_pairs")] public int PartialPairs { get; set; }
    [JsonPropertyName("pair_coverage")] public double? PairCoverage { get; set; }
    [JsonPropertyName("baseline_cost_coverage")] public double BaselineCostCoverage { get; set; }
    [JsonPropertyName("treatment_cost_coverage")] public double TreatmentCostCoverage { get; set; }
    [JsonPropertyName("baseline_usage_coverage")] public double BaselineUsageCoverage { get; set; }
    [JsonPropertyName("treatment_usage_coverage")] public double TreatmentUsageCoverage { get; set; }
    [JsonPropertyName("baseline_trace_coverage")] public double BaselineTraceCoverage { get; set; }
    [JsonPropertyName("treatment_trace_coverage")] public double TreatmentTraceCoverage { get; set; }
}

internal sealed class ReportPairCategories
{
    [JsonPropertyName("both_solved")] public int BothSolved { get; set; }
    [JsonPropertyName("baseline_only_solved")] public int BaselineOnlySolved { get; set; }
    [JsonPropertyName("treatment_only_solved")] public int TreatmentOnlySolved { get; set; }
    [JsonPropertyName("neither_solved")] public int NeitherSolved { get; set; }
    [JsonPropertyName("inconclusive_pair")] public int InconclusivePair { get; set; }
    [JsonPropertyName("missing_pair")] public int MissingPair { get; set; }
    [JsonPropertyName("partial_pair")] public int PartialPair { get; set; }
}

internal sealed class ReportStatistics
{
    [JsonPropertyName("method")] public string Method { get; set; } = "none";
    [JsonPropertyName("resampling_unit")] public string ResamplingUnit { get; set; } = "none";
    [JsonPropertyName("resamples")] public int? Resamples { get; set; }
    [JsonPropertyName("seed")] public int? Seed { get; set; }
    [JsonPropertyName("confidence_level")] public double? ConfidenceLevel { get; set; }
    [JsonPropertyName("task_clusters")] public int? TaskClusters { get; set; }
    [JsonPropertyName("complete_pairs")] public int? CompletePairs { get; set; }
}

internal sealed class ReportReliability
{
    [JsonPropertyName("k")] public int K { get; set; }
    [JsonPropertyName("task_count")] public int TaskCount { get; set; }
    [JsonPropertyName("baseline")] public ReportReliabilityArm Baseline { get; set; } = new();
    [JsonPropertyName("treatment")] public ReportReliabilityArm Treatment { get; set; } = new();
    [JsonPropertyName("delta")] public ReportReliabilityDelta Delta { get; set; } = new();
}

internal sealed class ReportReliabilityArm
{
    [JsonPropertyName("valid_task_count")] public int ValidTaskCount { get; set; }
    [JsonPropertyName("mixed_outcome_tasks")] public int MixedOutcomeTasks { get; set; }
    [JsonPropertyName("pass_at_k")] public double? PassAtK { get; set; }
    [JsonPropertyName("pass_all_k")] public double? PassAllK { get; set; }
    [JsonPropertyName("task_consistency")] public double? TaskConsistency { get; set; }
}

internal sealed class ReportReliabilityDelta
{
    [JsonPropertyName("pass_at_k")] public double? PassAtK { get; set; }
    [JsonPropertyName("pass_all_k")] public double? PassAllK { get; set; }
    [JsonPropertyName("task_consistency")] public double? TaskConsistency { get; set; }
}

internal sealed class ReportMetricRow
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("label")] public string Label { get; set; } = string.Empty;
    [JsonPropertyName("category")] public string Category { get; set; } = string.Empty;
    [JsonPropertyName("unit")] public string Unit { get; set; } = string.Empty;
    [JsonPropertyName("baseline")] public double? Baseline { get; set; }
    [JsonPropertyName("treatment")] public double? Treatment { get; set; }
    [JsonPropertyName("delta")] public double? Delta { get; set; }
    [JsonPropertyName("delta_percent")] public double? DeltaPercent { get; set; }
    [JsonPropertyName("higher_is_better")] public bool? HigherIsBetter { get; set; }
    [JsonPropertyName("confidence_status")] public string ConfidenceStatus { get; set; } = "not_computed";
    [JsonPropertyName("confidence_method")] public string ConfidenceMethod { get; set; } = "none";
    [JsonPropertyName("confidence_level")] public double? ConfidenceLevel { get; set; }
    [JsonPropertyName("confidence_low")] public double? ConfidenceLow { get; set; }
    [JsonPropertyName("confidence_high")] public double? ConfidenceHigh { get; set; }
    [JsonPropertyName("confidence_note")] public string? ConfidenceNote { get; set; }
}

internal sealed class ReportRegression
{
    [JsonPropertyName("task")] public string Task { get; set; } = string.Empty;
    [JsonPropertyName("critical")] public bool Critical { get; set; }
    [JsonPropertyName("reasons")] public string[] Reasons { get; set; } = [];
}
