using System.Text.Json.Serialization;

namespace Harbor.Evals.Comparison;

internal static class ComparisonConstants
{
    public const int SchemaVersion = 1;
    public const string JsonFileName = "comparison.json";
    public const string MarkdownFileName = "COMPARISON.md";
    public const string ModeSameBatch = "paired_single_batch";
    public const string ModeSeparateBatches = "separate_batches";
    public const string ConfidenceBootstrapCi = "bootstrap_ci";
    public const string ConfidenceInsufficientSample = "insufficient_sample";
    public const string ConfidenceZeroVariance = "zero_variance";
    public const string ConfidenceMissingData = "missing_data";
    public const string ConfidenceNotComputed = "not_computed";
    public const string ConfidenceMethodNone = "none";
    public const string ConfidenceMethodTaskClusterBootstrap = "task_cluster_bootstrap";
    public const string StatisticsMethodCustom = "custom";
    public const int DefaultBootstrapResamples = 2000;
    public const int DefaultBootstrapSeed = 12001;
    public const double DefaultConfidenceLevel = 0.95;
    public const string PreserveUserChangesTaskFragment = "preserve-user-changes";
}

internal sealed class ComparisonReport
{
    [JsonPropertyName("schema_version")] public int SchemaVersion { get; set; } = ComparisonConstants.SchemaVersion;
    [JsonPropertyName("baseline")] public BatchDescriptor Baseline { get; set; } = new();
    [JsonPropertyName("treatment")] public BatchDescriptor Treatment { get; set; } = new();
    [JsonPropertyName("compatibility")] public CompatibilityMetadata Compatibility { get; set; } = new();
    [JsonPropertyName("statistics")] public StatisticsMetadata Statistics { get; set; } = new();
    [JsonPropertyName("coverage")] public ComparisonCoverage Coverage { get; set; } = new();
    [JsonPropertyName("categories")] public PairCategoryCounts Categories { get; set; } = new();
    [JsonPropertyName("reliability")] public ReliabilityReport Reliability { get; set; } = new();
    [JsonPropertyName("metrics")] public List<MetricComparison> Metrics { get; set; } = [];
    [JsonPropertyName("tasks")] public List<TaskComparison> Tasks { get; set; } = [];
    [JsonPropertyName("pairs")] public List<PairComparison> Pairs { get; set; } = [];
    [JsonPropertyName("regressions")] public List<RegressionEntry> Regressions { get; set; } = [];
    [JsonPropertyName("critical_regressions")] public List<RegressionEntry> CriticalRegressions { get; set; } = [];
    [JsonPropertyName("warnings")] public List<string> Warnings { get; set; } = [];
    [JsonPropertyName("limitations")] public List<string> Limitations { get; set; } = [];
}

internal sealed class BatchDescriptor
{
    [JsonPropertyName("batch")] public string Batch { get; set; } = string.Empty;
    [JsonPropertyName("role")] public string Role { get; set; } = string.Empty;
    [JsonPropertyName("selected_arm")] public string SelectedArm { get; set; } = string.Empty;
    [JsonPropertyName("model")] public string Model { get; set; } = string.Empty;
    [JsonPropertyName("provider")] public string Provider { get; set; } = string.Empty;
    [JsonPropertyName("harbor_commit")] public string? HarborCommit { get; set; }
    [JsonPropertyName("profile")] public string? Profile { get; set; }
    [JsonPropertyName("profile_fingerprint")] public string? ProfileFingerprint { get; set; }
    [JsonPropertyName("seed")] public int? Seed { get; set; }
    [JsonPropertyName("workers")] public int? Workers { get; set; }
    [JsonPropertyName("ordering")] public string? Ordering { get; set; }
    [JsonPropertyName("suite")] public string? Suite { get; set; }
    [JsonPropertyName("suite_version")] public int? SuiteVersion { get; set; }
    [JsonPropertyName("tasks")] public string[] Tasks { get; set; } = [];
    [JsonPropertyName("selected_attempts")] public int SelectedAttempts { get; set; }
    [JsonPropertyName("complete_attempts")] public int CompleteAttempts { get; set; }
    [JsonPropertyName("evaluation_plan")] public string? EvaluationPlan { get; set; }
    [JsonPropertyName("evaluation_plan_sha256")] public string? EvaluationPlanSha256 { get; set; }
    [JsonPropertyName("pricing_snapshot")] public string? PricingSnapshot { get; set; }
    [JsonPropertyName("pricing_snapshot_source")] public string? PricingSnapshotSource { get; set; }
    [JsonPropertyName("pricing_snapshot_sha256")] public string? PricingSnapshotSha256 { get; set; }
}

internal sealed class CompatibilityMetadata
{
    [JsonPropertyName("mode")] public string Mode { get; set; } = ComparisonConstants.ModeSeparateBatches;
    [JsonPropertyName("same_batch")] public bool SameBatch { get; set; }
    [JsonPropertyName("paired_design")] public bool PairedDesign { get; set; }
    [JsonPropertyName("matched_by")] public string MatchedBy { get; set; } = "pair_id_or_task_attempt";
    [JsonPropertyName("plan_compared")] public bool PlanCompared { get; set; }
    [JsonPropertyName("pricing_compared")] public bool PricingCompared { get; set; }
    [JsonPropertyName("limitations")] public List<string> Limitations { get; set; } = [];
}

internal sealed class ComparisonCoverage
{
    [JsonPropertyName("baseline_selected_attempts")] public int BaselineSelectedAttempts { get; set; }
    [JsonPropertyName("treatment_selected_attempts")] public int TreatmentSelectedAttempts { get; set; }
    [JsonPropertyName("baseline_complete_attempts")] public int BaselineCompleteAttempts { get; set; }
    [JsonPropertyName("treatment_complete_attempts")] public int TreatmentCompleteAttempts { get; set; }
    [JsonPropertyName("expected_pairs")] public int ExpectedPairs { get; set; }
    [JsonPropertyName("complete_pairs")] public int CompletePairs { get; set; }
    [JsonPropertyName("missing_pairs")] public int MissingPairs { get; set; }
    [JsonPropertyName("partial_pairs")] public int PartialPairs { get; set; }
    [JsonPropertyName("missing_baseline_pairs")] public int MissingBaselinePairs { get; set; }
    [JsonPropertyName("missing_treatment_pairs")] public int MissingTreatmentPairs { get; set; }
    [JsonPropertyName("missing_both_pairs")] public int MissingBothPairs { get; set; }
    [JsonPropertyName("partial_baseline_pairs")] public int PartialBaselinePairs { get; set; }
    [JsonPropertyName("partial_treatment_pairs")] public int PartialTreatmentPairs { get; set; }
    [JsonPropertyName("partial_both_pairs")] public int PartialBothPairs { get; set; }
    [JsonPropertyName("pair_coverage")] public double? PairCoverage { get; set; }
    [JsonPropertyName("metrics_pair_scope")] public string MetricsPairScope { get; set; } = "complete_pairs_only";
    [JsonPropertyName("baseline_cost_coverage")] public double BaselineCostCoverage { get; set; }
    [JsonPropertyName("treatment_cost_coverage")] public double TreatmentCostCoverage { get; set; }
    [JsonPropertyName("baseline_usage_coverage")] public double BaselineUsageCoverage { get; set; }
    [JsonPropertyName("treatment_usage_coverage")] public double TreatmentUsageCoverage { get; set; }
    [JsonPropertyName("baseline_trace_coverage")] public double BaselineTraceCoverage { get; set; }
    [JsonPropertyName("treatment_trace_coverage")] public double TreatmentTraceCoverage { get; set; }
}

internal sealed class PairCategoryCounts
{
    [JsonPropertyName("both_solved")] public int BothSolved { get; set; }
    [JsonPropertyName("baseline_only_solved")] public int BaselineOnlySolved { get; set; }
    [JsonPropertyName("treatment_only_solved")] public int TreatmentOnlySolved { get; set; }
    [JsonPropertyName("neither_solved")] public int NeitherSolved { get; set; }
    [JsonPropertyName("inconclusive_pair")] public int InconclusivePair { get; set; }
    [JsonPropertyName("missing_pair")] public int MissingPair { get; set; }
    [JsonPropertyName("partial_pair")] public int PartialPair { get; set; }
}

internal sealed class StatisticsMetadata
{
    [JsonPropertyName("method")] public string Method { get; set; } = ComparisonConstants.ConfidenceMethodNone;
    [JsonPropertyName("resampling_unit")] public string ResamplingUnit { get; set; } = "none";
    [JsonPropertyName("resamples")] public int? Resamples { get; set; }
    [JsonPropertyName("seed")] public int? Seed { get; set; }
    [JsonPropertyName("confidence_level")] public double? ConfidenceLevel { get; set; }
    [JsonPropertyName("task_clusters")] public int? TaskClusters { get; set; }
    [JsonPropertyName("complete_pairs")] public int? CompletePairs { get; set; }
}

internal sealed class ReliabilityReport
{
    [JsonPropertyName("k")] public int K { get; set; }
    [JsonPropertyName("task_count")] public int TaskCount { get; set; }
    [JsonPropertyName("baseline")] public ReliabilityArmMetrics Baseline { get; set; } = new();
    [JsonPropertyName("treatment")] public ReliabilityArmMetrics Treatment { get; set; } = new();
    [JsonPropertyName("delta")] public ReliabilityDeltaMetrics Delta { get; set; } = new();
    [JsonPropertyName("definition")] public string Definition { get; set; } = "complete_pairs_per_task";
}

internal sealed class ReliabilityArmMetrics
{
    [JsonPropertyName("valid_task_count")] public int ValidTaskCount { get; set; }
    [JsonPropertyName("pass_at_k")] public double? PassAtK { get; set; }
    [JsonPropertyName("pass_all_k")] public double? PassAllK { get; set; }
    [JsonPropertyName("task_consistency")] public double? TaskConsistency { get; set; }
    [JsonPropertyName("mixed_outcome_tasks")] public int MixedOutcomeTasks { get; set; }
}

internal sealed class ReliabilityDeltaMetrics
{
    [JsonPropertyName("pass_at_k")] public double? PassAtK { get; set; }
    [JsonPropertyName("pass_all_k")] public double? PassAllK { get; set; }
    [JsonPropertyName("task_consistency")] public double? TaskConsistency { get; set; }
}

internal sealed class ConfidenceInfo
{
    [JsonPropertyName("status")] public string Status { get; set; } = ComparisonConstants.ConfidenceNotComputed;
    [JsonPropertyName("method")] public string Method { get; set; } = ComparisonConstants.ConfidenceMethodNone;
    [JsonPropertyName("level")] public double? Level { get; set; }
    [JsonPropertyName("low")] public double? Low { get; set; }
    [JsonPropertyName("high")] public double? High { get; set; }
    [JsonPropertyName("resamples")] public int? Resamples { get; set; }
    [JsonPropertyName("valid_resamples")] public int? ValidResamples { get; set; }
    [JsonPropertyName("seed")] public int? Seed { get; set; }
    [JsonPropertyName("tasks")] public int? Tasks { get; set; }
    [JsonPropertyName("pairs")] public int? Pairs { get; set; }
    [JsonPropertyName("note")] public string? Note { get; set; }
}

internal sealed class MetricComparison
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
    [JsonPropertyName("confidence")] public ConfidenceInfo Confidence { get; set; } = new();
}

internal sealed class TaskArmMetrics
{
    [JsonPropertyName("attempts")] public int Attempts { get; set; }
    [JsonPropertyName("solved")] public int Solved { get; set; }
    [JsonPropertyName("failed")] public int Failed { get; set; }
    [JsonPropertyName("inconclusive")] public int Inconclusive { get; set; }
    [JsonPropertyName("valid_attempts")] public int ValidAttempts { get; set; }
    [JsonPropertyName("solved_share")] public double? SolvedShare { get; set; }
    [JsonPropertyName("reliable")] public bool Reliable { get; set; }
    [JsonPropertyName("constraint_violations")] public int ConstraintViolations { get; set; }
    [JsonPropertyName("cost_usd")] public decimal? CostUsd { get; set; }
    [JsonPropertyName("cost_coverage")] public double CostCoverage { get; set; }
    [JsonPropertyName("cost_per_solved")] public decimal? CostPerSolved { get; set; }
    [JsonPropertyName("input_uncached_tokens")] public long? InputUncachedTokens { get; set; }
    [JsonPropertyName("input_cache_read_tokens")] public long? InputCacheReadTokens { get; set; }
    [JsonPropertyName("output_tokens")] public long? OutputTokens { get; set; }
    [JsonPropertyName("tokens_coverage")] public double TokensCoverage { get; set; }
    [JsonPropertyName("cache_hit_rate")] public double? CacheHitRate { get; set; }
    [JsonPropertyName("llm_calls")] public int LlmCalls { get; set; }
    [JsonPropertyName("tool_calls")] public int ToolCalls { get; set; }
    [JsonPropertyName("tool_errors")] public int ToolErrors { get; set; }
    [JsonPropertyName("non_policy_errors")] public int NonPolicyErrors { get; set; }
    [JsonPropertyName("permission_denies")] public int PermissionDenies { get; set; }
    [JsonPropertyName("edit_attempts")] public int EditAttempts { get; set; }
    [JsonPropertyName("edit_failures")] public int EditFailures { get; set; }
    [JsonPropertyName("edit_failure_rate")] public double? EditFailureRate { get; set; }
    [JsonPropertyName("redundant_reads")] public int RedundantReads { get; set; }
    [JsonPropertyName("recovery_calls")] public int RecoveryCalls { get; set; }
    [JsonPropertyName("mean_duration_s")] public double? MeanDurationS { get; set; }
    [JsonPropertyName("median_duration_s")] public double? MedianDurationS { get; set; }
    [JsonPropertyName("p90_duration_s")] public double? P90DurationS { get; set; }
    [JsonPropertyName("time_to_first_response_ms")] public double? TimeToFirstResponseMs { get; set; }
    [JsonPropertyName("peak_context_tokens")] public long? PeakContextTokens { get; set; }
    [JsonPropertyName("spill_bytes")] public long SpillBytes { get; set; }
    [JsonPropertyName("compaction_count")] public int CompactionCount { get; set; }
    [JsonPropertyName("provider_retries")] public int ProviderRetries { get; set; }
    [JsonPropertyName("provider_errors")] public int ProviderErrors { get; set; }
    [JsonPropertyName("trace_coverage")] public double TraceCoverage { get; set; }
}

internal sealed class TaskDeltaMetrics
{
    [JsonPropertyName("solved")] public int? Solved { get; set; }
    [JsonPropertyName("solved_share")] public double? SolvedShare { get; set; }
    [JsonPropertyName("constraint_violations")] public int? ConstraintViolations { get; set; }
    [JsonPropertyName("cost_usd")] public decimal? CostUsd { get; set; }
    [JsonPropertyName("cost_coverage")] public double? CostCoverage { get; set; }
    [JsonPropertyName("cost_per_solved")] public decimal? CostPerSolved { get; set; }
    [JsonPropertyName("input_uncached_tokens")] public long? InputUncachedTokens { get; set; }
    [JsonPropertyName("input_cache_read_tokens")] public long? InputCacheReadTokens { get; set; }
    [JsonPropertyName("output_tokens")] public long? OutputTokens { get; set; }
    [JsonPropertyName("tokens_coverage")] public double? TokensCoverage { get; set; }
    [JsonPropertyName("cache_hit_rate")] public double? CacheHitRate { get; set; }
    [JsonPropertyName("llm_calls")] public int? LlmCalls { get; set; }
    [JsonPropertyName("tool_calls")] public int? ToolCalls { get; set; }
    [JsonPropertyName("tool_errors")] public int? ToolErrors { get; set; }
    [JsonPropertyName("non_policy_errors")] public int? NonPolicyErrors { get; set; }
    [JsonPropertyName("permission_denies")] public int? PermissionDenies { get; set; }
    [JsonPropertyName("edit_attempts")] public int? EditAttempts { get; set; }
    [JsonPropertyName("edit_failures")] public int? EditFailures { get; set; }
    [JsonPropertyName("edit_failure_rate")] public double? EditFailureRate { get; set; }
    [JsonPropertyName("redundant_reads")] public int? RedundantReads { get; set; }
    [JsonPropertyName("recovery_calls")] public int? RecoveryCalls { get; set; }
    [JsonPropertyName("mean_duration_s")] public double? MeanDurationS { get; set; }
    [JsonPropertyName("median_duration_s")] public double? MedianDurationS { get; set; }
    [JsonPropertyName("p90_duration_s")] public double? P90DurationS { get; set; }
    [JsonPropertyName("time_to_first_response_ms")] public double? TimeToFirstResponseMs { get; set; }
    [JsonPropertyName("peak_context_tokens")] public long? PeakContextTokens { get; set; }
    [JsonPropertyName("spill_bytes")] public long? SpillBytes { get; set; }
    [JsonPropertyName("compaction_count")] public int? CompactionCount { get; set; }
    [JsonPropertyName("provider_retries")] public int? ProviderRetries { get; set; }
    [JsonPropertyName("provider_errors")] public int? ProviderErrors { get; set; }
    [JsonPropertyName("trace_coverage")] public double? TraceCoverage { get; set; }
}

internal sealed class TaskComparison
{
    [JsonPropertyName("task")] public string Task { get; set; } = string.Empty;
    [JsonPropertyName("complete_pairs")] public int CompletePairs { get; set; }
    [JsonPropertyName("missing_pairs")] public int MissingPairs { get; set; }
    [JsonPropertyName("partial_pairs")] public int PartialPairs { get; set; }
    [JsonPropertyName("categories")] public PairCategoryCounts Categories { get; set; } = new();
    [JsonPropertyName("baseline")] public TaskArmMetrics Baseline { get; set; } = new();
    [JsonPropertyName("treatment")] public TaskArmMetrics Treatment { get; set; } = new();
    [JsonPropertyName("delta")] public TaskDeltaMetrics Delta { get; set; } = new();
    [JsonPropertyName("regression")] public bool Regression { get; set; }
    [JsonPropertyName("critical")] public bool Critical { get; set; }
    [JsonPropertyName("regression_reasons")] public string[] RegressionReasons { get; set; } = [];
}

internal sealed class PairComparison
{
    [JsonPropertyName("task")] public string Task { get; set; } = string.Empty;
    [JsonPropertyName("pair_id")] public string PairId { get; set; } = string.Empty;
    [JsonPropertyName("attempt")] public int Attempt { get; set; }
    [JsonPropertyName("status")] public string Status { get; set; } = string.Empty;
    [JsonPropertyName("category")] public string Category { get; set; } = string.Empty;
    [JsonPropertyName("baseline_arm")] public string? BaselineArm { get; set; }
    [JsonPropertyName("treatment_arm")] public string? TreatmentArm { get; set; }
    [JsonPropertyName("baseline_outcome")] public string? BaselineOutcome { get; set; }
    [JsonPropertyName("treatment_outcome")] public string? TreatmentOutcome { get; set; }
    [JsonPropertyName("baseline_primary_failure")] public string? BaselinePrimaryFailure { get; set; }
    [JsonPropertyName("treatment_primary_failure")] public string? TreatmentPrimaryFailure { get; set; }
    [JsonPropertyName("baseline_cost_usd")] public decimal? BaselineCostUsd { get; set; }
    [JsonPropertyName("treatment_cost_usd")] public decimal? TreatmentCostUsd { get; set; }
    [JsonPropertyName("baseline_output_tokens")] public long? BaselineOutputTokens { get; set; }
    [JsonPropertyName("treatment_output_tokens")] public long? TreatmentOutputTokens { get; set; }
    [JsonPropertyName("baseline_duration_s")] public double? BaselineDurationS { get; set; }
    [JsonPropertyName("treatment_duration_s")] public double? TreatmentDurationS { get; set; }
}

internal sealed class RegressionEntry
{
    [JsonPropertyName("task")] public string Task { get; set; } = string.Empty;
    [JsonPropertyName("critical")] public bool Critical { get; set; }
    [JsonPropertyName("reasons")] public string[] Reasons { get; set; } = [];
}
