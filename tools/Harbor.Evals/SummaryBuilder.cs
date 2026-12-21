using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CSharpFunctionalExtensions;
using Harbor.Evals.Planning;
using Harbor.Evals.Telemetry;
using Harbor.Evals.Validation;

namespace Harbor.Evals;

/// <summary>
///     Batch summary v1: deterministic JSON + Markdown built from attempt
///     artifacts. Reading saved usage.json/trace-stats.json avoids downloading
///     raw traces for primary analysis; legacy batches without them are
///     recomputed from saved traces and the saved pricing snapshot only.
/// </summary>
internal static class SummaryBuilder
{
    public const int SchemaVersion = 1;

    public sealed class AttemptSummary
    {
        [JsonPropertyName("task")] public string Task { get; set; } = string.Empty;
        [JsonPropertyName("attempt")] public int Attempt { get; set; }
        [JsonPropertyName("pair_id")] public string? PairId { get; set; }
        [JsonPropertyName("arm")] public string? Arm { get; set; }
        [JsonPropertyName("task_outcome")] public string TaskOutcome { get; set; } = "inconclusive";
        [JsonPropertyName("constraints_outcome")] public string ConstraintsOutcome { get; set; } = "not_evaluated";
        [JsonPropertyName("verification")] public string Verification { get; set; } = "error";
        [JsonPropertyName("execution")] public string Execution { get; set; } = "harness_error";
        [JsonPropertyName("primary_failure")] public string? PrimaryFailure { get; set; }
        [JsonPropertyName("duration_s")] public double DurationS { get; set; }
        [JsonPropertyName("cost_usd")] public decimal? CostUsd { get; set; }
        [JsonPropertyName("cost_source")] public string CostSource { get; set; } = "unknown";
        [JsonPropertyName("usage_coverage")] public string UsageCoverage { get; set; } = "missing";
        [JsonPropertyName("trace_coverage")] public string TraceCoverage { get; set; } = "missing";
        [JsonPropertyName("llm_calls")] public int? LlmCalls { get; set; }
        [JsonPropertyName("tool_calls")] public int? ToolCalls { get; set; }
        [JsonPropertyName("tool_errors")] public int? ToolErrors { get; set; }
    }

    public sealed class RoutingMetadata
    {
        [JsonPropertyName("provider")] public string? Provider { get; set; }
        [JsonPropertyName("model")] public string? Model { get; set; }
        [JsonPropertyName("base_url")] public string? BaseUrl { get; set; }
    }

    public sealed class BatchMetadata
    {
        [JsonPropertyName("schema_version")] public int SchemaVersion { get; set; } = 1;
        [JsonPropertyName("batch")] public string Batch { get; set; } = string.Empty;
        [JsonPropertyName("generated_from")] public string GeneratedFrom { get; set; } = "artifacts";
        [JsonPropertyName("harbor_commit")] public string? HarborCommit { get; set; }
        [JsonPropertyName("harbor_commits")] public string[] HarborCommits { get; set; } = [];
        [JsonPropertyName("profile")] public string? Profile { get; set; }
        [JsonPropertyName("profiles")] public string[] Profiles { get; set; } = [];
        [JsonPropertyName("profile_fingerprints")] public string[] ProfileFingerprints { get; set; } = [];
        [JsonPropertyName("provider")] public string? Provider { get; set; }
        [JsonPropertyName("model")] public string? Model { get; set; }
        [JsonPropertyName("models")] public string[] Models { get; set; } = [];
        [JsonPropertyName("seed")] public int? Seed { get; set; }
        [JsonPropertyName("seeds")] public int[] Seeds { get; set; } = [];
        [JsonPropertyName("workers")] public int? Workers { get; set; }
        [JsonPropertyName("workers_values")] public int[] WorkersValues { get; set; } = [];
        [JsonPropertyName("paired")] public bool Paired { get; set; }
        [JsonPropertyName("arms")] public string[] Arms { get; set; } = [];
        [JsonPropertyName("ordering")] public string? Ordering { get; set; }
        [JsonPropertyName("evaluation_plan")] public string? EvaluationPlan { get; set; }
        [JsonPropertyName("evaluation_plan_sha256")] public string? EvaluationPlanSha256 { get; set; }
        [JsonPropertyName("suite")] public string? Suite { get; set; }
        [JsonPropertyName("suite_version")] public int? SuiteVersion { get; set; }
        [JsonPropertyName("suite_labels")] public string[] SuiteLabels { get; set; } = [];
        [JsonPropertyName("tasks")] public string[] Tasks { get; set; } = [];
        [JsonPropertyName("task_count")] public int TaskCount { get; set; }
        [JsonPropertyName("total_attempts")] public int TotalAttempts { get; set; }
        [JsonPropertyName("attempts_per_task")] public int AttemptsPerTask { get; set; }
        [JsonPropertyName("started_utc")] public DateTimeOffset? StartedUtc { get; set; }
        [JsonPropertyName("ended_utc")] public DateTimeOffset? EndedUtc { get; set; }
        [JsonPropertyName("pricing_snapshot")] public string? PricingSnapshot { get; set; }
        [JsonPropertyName("pricing_snapshot_source")] public string? PricingSnapshotSource { get; set; }
        [JsonPropertyName("routing")] public RoutingMetadata Routing { get; set; } = new();
        [JsonPropertyName("environment")] public EvalEnvironment? Environment { get; set; }
        [JsonPropertyName("fixture_fingerprints")] public SortedDictionary<string, string> FixtureFingerprints { get; set; } = new(StringComparer.Ordinal);
    }

    public sealed class CorrectnessMetrics
    {
        [JsonPropertyName("solved_count")] public int SolvedCount { get; set; }
        [JsonPropertyName("failed_count")] public int FailedCount { get; set; }
        [JsonPropertyName("inconclusive_count")] public int InconclusiveCount { get; set; }
        [JsonPropertyName("valid_attempts")] public int ValidAttempts { get; set; }
        [JsonPropertyName("solved_share")] public double? SolvedShare { get; set; }
        [JsonPropertyName("micro_solved_share")] public double? MicroSolvedShare { get; set; }
        [JsonPropertyName("macro_solved_share")] public double? MacroSolvedShare { get; set; }
        [JsonPropertyName("task_solved_share")] public double? TaskSolvedShare { get; set; }
        [JsonPropertyName("task_count")] public int TaskCount { get; set; }
        [JsonPropertyName("pass_at_k")] public double? PassAtK { get; set; }
        [JsonPropertyName("pass_all_k")] public double? PassAllK { get; set; }
        [JsonPropertyName("k")] public int K { get; set; }
        [JsonPropertyName("constraint_violation_count")] public int ConstraintViolationCount { get; set; }
        [JsonPropertyName("constraint_violation_share")] public double? ConstraintViolationShare { get; set; }
        [JsonPropertyName("inconclusive_share")] public double? InconclusiveShare { get; set; }
        [JsonPropertyName("false_success_share")] public double? FalseSuccessShare { get; set; }
        [JsonPropertyName("claims_coverage")] public double ClaimsCoverage { get; set; }
    }

    public sealed class TaskFirstSuccessRow
    {
        [JsonPropertyName("task")] public string Task { get; set; } = string.Empty;
        [JsonPropertyName("success_attempt")] public int? SuccessAttempt { get; set; }
        [JsonPropertyName("cost_usd")] public decimal? CostUsd { get; set; }
    }

    public sealed class TaskWithoutSuccess
    {
        [JsonPropertyName("count")] public int Count { get; set; }
        [JsonPropertyName("share")] public double? Share { get; set; }
        [JsonPropertyName("exhausted_cost_usd")] public decimal? ExhaustedCostUsd { get; set; }
    }

    public sealed class CostMetrics
    {
        [JsonPropertyName("currency")] public string Currency { get; set; } = "USD";
        [JsonPropertyName("coverage")] public double Coverage { get; set; }
        [JsonPropertyName("attempts_counted")] public int AttemptsCounted { get; set; }
        [JsonPropertyName("unpriced_attempts")] public int UnpricedAttempts { get; set; }
        [JsonPropertyName("source")] public string Source { get; set; } = "unknown";
        [JsonPropertyName("sources")] public SortedDictionary<string, int> Sources { get; set; } = new(StringComparer.Ordinal);
        [JsonPropertyName("cost_by_source")] public SortedDictionary<string, decimal> CostBySource { get; set; } = new(StringComparer.Ordinal);
        [JsonPropertyName("estimated_total")] public decimal? EstimatedTotal { get; set; }
        [JsonPropertyName("cost_per_attempt")] public decimal? CostPerAttempt { get; set; }
        [JsonPropertyName("cost_per_solved")] public decimal? CostPerSolved { get; set; }
        [JsonPropertyName("cost_per_solved_attempt")] public decimal? CostPerSolvedAttempt { get; set; }
        [JsonPropertyName("cost_to_first_success_mean")] public decimal? CostToFirstSuccessMean { get; set; }
        [JsonPropertyName("cost_to_first_success_by_task")] public List<TaskFirstSuccessRow> CostToFirstSuccessByTask { get; set; } = [];
        [JsonPropertyName("tasks_without_success")] public TaskWithoutSuccess TasksWithoutSuccess { get; set; } = new();
        [JsonPropertyName("full_cost_to_success")] public decimal? FullCostToSuccess { get; set; }
    }

    public sealed class TokenMetrics
    {
        [JsonPropertyName("input_uncached")] public long? InputUncached { get; set; }
        [JsonPropertyName("input_cache_read")] public long? InputCacheRead { get; set; }
        [JsonPropertyName("input_cache_write")] public long? InputCacheWrite { get; set; }
        [JsonPropertyName("output")] public long? Output { get; set; }
        [JsonPropertyName("reasoning")] public long? Reasoning { get; set; }
        [JsonPropertyName("cache_hit_rate")] public double? CacheHitRate { get; set; }
        [JsonPropertyName("attempts_with_usage")] public int AttemptsWithUsage { get; set; }
        [JsonPropertyName("coverage")] public double Coverage { get; set; }
    }

    public sealed class AgentEfficiencyMetrics
    {
        [JsonPropertyName("llm_calls")] public int LlmCalls { get; set; }
        [JsonPropertyName("llm_calls_per_attempt")] public double? LlmCallsPerAttempt { get; set; }
        [JsonPropertyName("tool_calls")] public int ToolCalls { get; set; }
        [JsonPropertyName("tool_calls_per_attempt")] public double? ToolCallsPerAttempt { get; set; }
        [JsonPropertyName("tool_calls_per_solved")] public double? ToolCallsPerSolved { get; set; }
        [JsonPropertyName("tool_errors")] public int ToolErrors { get; set; }
        [JsonPropertyName("tool_error_rate")] public double? ToolErrorRate { get; set; }
        [JsonPropertyName("tool_errors_per_100_calls")] public double? ToolErrorsPer100Calls { get; set; }
        [JsonPropertyName("non_policy_errors")] public int NonPolicyErrors { get; set; }
        [JsonPropertyName("non_policy_errors_per_100_calls")] public double? NonPolicyErrorsPer100Calls { get; set; }
        [JsonPropertyName("permission_denies")] public int PermissionDenies { get; set; }
        [JsonPropertyName("permission_denies_per_attempt")] public double? PermissionDeniesPerAttempt { get; set; }
        [JsonPropertyName("edit_attempts")] public int EditAttempts { get; set; }
        [JsonPropertyName("edit_failures")] public int EditFailures { get; set; }
        [JsonPropertyName("edit_failures_per_100_edits")] public double? EditFailuresPer100Edits { get; set; }
        [JsonPropertyName("redundant_reads")] public int RedundantReads { get; set; }
        [JsonPropertyName("redundant_reads_per_attempt")] public double? RedundantReadsPerAttempt { get; set; }
        [JsonPropertyName("recovery_calls")] public int RecoveryCalls { get; set; }
        [JsonPropertyName("recovery_calls_per_attempt")] public double? RecoveryCallsPerAttempt { get; set; }
        [JsonPropertyName("output_tokens_per_solved")] public double? OutputTokensPerSolved { get; set; }
        [JsonPropertyName("trace_coverage")] public double TraceCoverage { get; set; }
    }

    public sealed class SystemsMetrics
    {
        [JsonPropertyName("time_to_first_response_ms")] public double? TimeToFirstResponseMs { get; set; }
        [JsonPropertyName("total_duration_s")] public double? TotalDurationS { get; set; }
        [JsonPropertyName("mean_duration_s")] public double? MeanDurationS { get; set; }
        [JsonPropertyName("median_duration_s")] public double? MedianDurationS { get; set; }
        [JsonPropertyName("p50_duration_s")] public double? P50DurationS { get; set; }
        [JsonPropertyName("p90_duration_s")] public double? P90DurationS { get; set; }
        [JsonPropertyName("p95_duration_s")] public double? P95DurationS { get; set; }
        [JsonPropertyName("first_call_input_tokens")] public double? FirstCallInputTokens { get; set; }
        [JsonPropertyName("peak_context_tokens")] public long? PeakContextTokens { get; set; }
        [JsonPropertyName("cache_read_tokens")] public long? CacheReadTokens { get; set; }
        [JsonPropertyName("cache_hit_rate")] public double? CacheHitRate { get; set; }
        [JsonPropertyName("spill_files")] public int SpillFiles { get; set; }
        [JsonPropertyName("spill_bytes")] public long SpillBytes { get; set; }
        [JsonPropertyName("compaction_count")] public int CompactionCount { get; set; }
        [JsonPropertyName("provider_retries")] public int ProviderRetries { get; set; }
        [JsonPropertyName("provider_errors")] public int ProviderErrors { get; set; }
    }

    public sealed class TaskSummaryRow
    {
        [JsonPropertyName("task")] public string Task { get; set; } = string.Empty;
        [JsonPropertyName("attempts")] public int Attempts { get; set; }
        [JsonPropertyName("valid_attempts")] public int ValidAttempts { get; set; }
        [JsonPropertyName("solved")] public int Solved { get; set; }
        [JsonPropertyName("failed")] public int Failed { get; set; }
        [JsonPropertyName("inconclusive")] public int Inconclusive { get; set; }
        [JsonPropertyName("solved_share")] public double? SolvedShare { get; set; }
        [JsonPropertyName("cost_usd")] public decimal? CostUsd { get; set; }
        [JsonPropertyName("cost_coverage")] public double? CostCoverage { get; set; }
        [JsonPropertyName("llm_calls")] public int LlmCalls { get; set; }
        [JsonPropertyName("tool_calls")] public int ToolCalls { get; set; }
        [JsonPropertyName("tool_errors")] public int ToolErrors { get; set; }
        [JsonPropertyName("permission_denies")] public int PermissionDenies { get; set; }
        [JsonPropertyName("mean_duration_s")] public double? MeanDurationS { get; set; }
    }

    public sealed class TaskCostRow
    {
        [JsonPropertyName("task")] public string Task { get; set; } = string.Empty;
        [JsonPropertyName("cost_usd")] public decimal CostUsd { get; set; }
        [JsonPropertyName("attempts")] public int Attempts { get; set; }
    }

    public sealed class TaskErrorRow
    {
        [JsonPropertyName("task")] public string Task { get; set; } = string.Empty;
        [JsonPropertyName("tool_errors")] public int ToolErrors { get; set; }
        [JsonPropertyName("non_policy_errors")] public int NonPolicyErrors { get; set; }
        [JsonPropertyName("permission_denies")] public int PermissionDenies { get; set; }
    }

    public sealed class ErrorFingerprintSummary
    {
        [JsonPropertyName("fingerprint")] public string Fingerprint { get; set; } = string.Empty;
        [JsonPropertyName("primary_outcome")] public string PrimaryOutcome { get; set; } = "unknown";
        [JsonPropertyName("tool")] public string Tool { get; set; } = string.Empty;
        [JsonPropertyName("count")] public int Count { get; set; }
        [JsonPropertyName("tags")] public string[] Tags { get; set; } = [];
    }

    public sealed class CostVarianceRow
    {
        [JsonPropertyName("task")] public string Task { get; set; } = string.Empty;
        [JsonPropertyName("attempts")] public int Attempts { get; set; }
        [JsonPropertyName("min_cost_usd")] public decimal MinCostUsd { get; set; }
        [JsonPropertyName("max_cost_usd")] public decimal MaxCostUsd { get; set; }
        [JsonPropertyName("spread_usd")] public decimal SpreadUsd { get; set; }
    }

    public sealed class FailedTaskRow
    {
        [JsonPropertyName("task")] public string Task { get; set; } = string.Empty;
        [JsonPropertyName("attempt")] public int Attempt { get; set; }
        [JsonPropertyName("task_outcome")] public string TaskOutcome { get; set; } = "inconclusive";
        [JsonPropertyName("primary_failure")] public string? PrimaryFailure { get; set; }
        [JsonPropertyName("artifact_path")] public string ArtifactPath { get; set; } = string.Empty;
    }

    public sealed class BatchSummary
    {
        [JsonPropertyName("schema_version")] public int SchemaVersion { get; set; } = 1;
        [JsonPropertyName("batch")] public string Batch { get; set; } = string.Empty;
        [JsonPropertyName("attempts")] public int Attempts { get; set; }
        [JsonPropertyName("solved_share")] public double? SolvedShare { get; set; }
        [JsonPropertyName("constraint_pass_share")] public double? ConstraintPassShare { get; set; }
        [JsonPropertyName("failures")] public Dictionary<string, int> Failures { get; set; } = new(StringComparer.Ordinal);
        [JsonPropertyName("full_cost_to_success")] public decimal? FullCostToSuccess { get; set; }
        [JsonPropertyName("cost_coverage")] public double CostCoverage { get; set; }
        [JsonPropertyName("false_success_share")] public double? FalseSuccessShare { get; set; }
        [JsonPropertyName("claims_coverage")] public double ClaimsCoverage { get; set; }
        [JsonPropertyName("batch_metadata")] public BatchMetadata Metadata { get; set; } = new();
        [JsonPropertyName("correctness")] public CorrectnessMetrics Correctness { get; set; } = new();
        [JsonPropertyName("cost")] public CostMetrics Cost { get; set; } = new();
        [JsonPropertyName("tokens")] public TokenMetrics Tokens { get; set; } = new();
        [JsonPropertyName("agent_efficiency")] public AgentEfficiencyMetrics AgentEfficiency { get; set; } = new();
        [JsonPropertyName("systems")] public SystemsMetrics Systems { get; set; } = new();
        [JsonPropertyName("warnings")] public List<string> Warnings { get; set; } = [];
        [JsonPropertyName("items")] public List<AttemptSummary> Items { get; set; } = [];
        [JsonPropertyName("by_task")] public List<TaskSummaryRow> ByTask { get; set; } = [];
        [JsonPropertyName("top_cost_tasks")] public List<TaskCostRow> TopCostTasks { get; set; } = [];
        [JsonPropertyName("top_error_tasks")] public List<TaskErrorRow> TopErrorTasks { get; set; } = [];
        [JsonPropertyName("error_fingerprints")] public List<ErrorFingerprintSummary> ErrorFingerprints { get; set; } = [];
        [JsonPropertyName("cost_variance_tasks")] public List<CostVarianceRow> CostVarianceTasks { get; set; } = [];
        [JsonPropertyName("failed_tasks")] public List<FailedTaskRow> FailedTasks { get; set; } = [];
    }

    private sealed class AttemptInput
    {
        public string Task = string.Empty;
        public int Attempt;
        public string TaskOutcome = "inconclusive";
        public string ConstraintsOutcome = "not_evaluated";
        public string Verification = "error";
        public string Execution = "harness_error";
        public string? PrimaryFailure;
        public double DurationS;
        public DateTimeOffset? StartedUtc;
        public DateTimeOffset? EndedUtc;
        public string? HarborCommit;
        public string? Provider;
        public string? Model;
        public string? Profile;
        public string? ProfileFingerprint;
        public int? Seed;
        public int? Workers;
        public string? PairId;
        public string? Arm;
        public string? Ordering;
        public string ArtifactPath = string.Empty;
        public string? Suite;
        public int? SuiteVersion;
        public string[] SuiteLabels = [];
        public bool HasClaim;
        public bool FalseSuccess;
        public string AttemptDir = string.Empty;
        public AttemptUsage Usage = new();
        public TraceStatsArtifact Trace = new();
    }

    public static Result<BatchSummary> Write(string resultsRoot, string batchId, bool reprice = false, string? repoRoot = null)
    {
        Result<BatchSummary> built = Build(resultsRoot, batchId, reprice, repoRoot);
        if (built.IsFailure)
            return built;

        BatchSummary summary = built.Value;
        string dir = Path.Combine(resultsRoot, batchId);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "summary.json"),
            JsonSerializer.Serialize(summary, ArtifactJsonContext.Default.BatchSummary));
        File.WriteAllText(Path.Combine(dir, "batch-metadata.json"),
            JsonSerializer.Serialize(summary.Metadata, ArtifactJsonContext.Default.BatchMetadata));
        File.WriteAllText(Path.Combine(dir, "SUMMARY.md"), BuildMarkdown(summary));
        return Result.Success(summary);
    }

    public static Result<BatchSummary> Build(string resultsRoot, string batchId, bool reprice = false, string? repoRoot = null)
    {
        string dir = Path.Combine(resultsRoot, batchId);
        if (!Directory.Exists(dir))
            return Result.Failure<BatchSummary>($"Batch directory not found: {dir}.");

        PricingSnapshot? batchSnapshot = null;
        Result<PricingSnapshot> snapshotResult = PricingSnapshotStore.LoadBatch(dir);
        if (snapshotResult.IsSuccess)
            batchSnapshot = snapshotResult.Value;

        var inputs = new List<AttemptInput>();
        EvalEnvironment? environment = null;
        foreach (string taskDir in Directory.GetDirectories(dir).OrderBy(Path.GetFileName, StringComparer.Ordinal))
        {
            foreach (string attemptDir in EnumerateAttemptDirectories(taskDir))
            {
                AttemptInput? input = ReadAttempt(attemptDir, reprice, repoRoot, batchSnapshot, batchId, dir);
                if (input is null)
                    continue;
                inputs.Add(input);
                if (environment is null)
                    environment = ReadEnvironment(attemptDir);
            }
        }

        inputs.Sort((left, right) =>
        {
            int byTask = string.Compare(left.Task, right.Task, StringComparison.Ordinal);
            if (byTask != 0)
                return byTask;
            int byAttempt = left.Attempt.CompareTo(right.Attempt);
            if (byAttempt != 0)
                return byAttempt;
            int byArm = string.Compare(left.Arm ?? string.Empty, right.Arm ?? string.Empty, StringComparison.Ordinal);
            return byArm != 0 ? byArm : string.Compare(left.ArtifactPath, right.ArtifactPath, StringComparison.Ordinal);
        });

        BatchSummary summary = Aggregate(batchId, inputs, dir, batchSnapshot, environment, repoRoot);
        return Result.Success(summary);
    }

    private static IEnumerable<string> EnumerateAttemptDirectories(string taskDir)
    {
        var dirs = new List<string>();
        dirs.AddRange(Directory.GetDirectories(taskDir, "attempt-*", SearchOption.TopDirectoryOnly));
        foreach (string armDir in Directory.GetDirectories(taskDir, "*", SearchOption.TopDirectoryOnly)
                     .OrderBy(Path.GetFileName, StringComparer.Ordinal))
        {
            dirs.AddRange(Directory.GetDirectories(armDir, "attempt-*", SearchOption.TopDirectoryOnly));
        }

        return dirs.OrderBy(
            dir => EvalPath.Normalize(Path.GetRelativePath(taskDir, dir)),
            StringComparer.Ordinal);
    }

    private static AttemptInput? ReadAttempt(
        string attemptDir,
        bool reprice,
        string? repoRoot,
        PricingSnapshot? batchSnapshot,
        string batchId,
        string batchDir)
    {
        string attemptPath = Path.Combine(attemptDir, "attempt.json");
        string verdictPath = Path.Combine(attemptDir, "verdict.json");
        if (!File.Exists(attemptPath) || !File.Exists(verdictPath))
            return null;

        try
        {
            using JsonDocument attemptDoc = JsonDocument.Parse(File.ReadAllText(attemptPath));
            using JsonDocument verdictDoc = JsonDocument.Parse(File.ReadAllText(verdictPath));
            JsonElement attempt = attemptDoc.RootElement;
            JsonElement verdict = verdictDoc.RootElement;
            if (attempt.ValueKind != JsonValueKind.Object || verdict.ValueKind != JsonValueKind.Object)
                return null;

            var input = new AttemptInput
            {
                Task = GetStringLoose(attempt, "task") ?? "?",
                Attempt = GetIntLoose(attempt, "attempt") ?? 0,
                TaskOutcome = GetStringLoose(verdict, "TaskOutcome", "taskOutcome", "task_outcome") ?? "inconclusive",
                ConstraintsOutcome = GetStringLoose(verdict, "ConstraintsOutcome", "constraintsOutcome", "constraints_outcome") ?? "not_evaluated",
                Verification = GetStringLoose(verdict, "Verification", "verification") ?? "error",
                Execution = GetStringLoose(verdict, "Execution", "execution") ?? "harness_error",
                PrimaryFailure = GetStringLoose(verdict, "PrimaryFailure", "primaryFailure", "primary_failure"),
                DurationS = GetDoubleLoose(attempt, "duration_s") ?? 0,
                StartedUtc = GetDateLoose(attempt, "started_utc"),
                EndedUtc = GetDateLoose(attempt, "ended_utc"),
                HarborCommit = GetStringLoose(attempt, "harbor_commit") ?? GetStringLoose(attempt, "harborCommit"),
                Provider = GetStringLoose(attempt, "provider"),
                Model = GetStringLoose(attempt, "model"),
                Profile = GetStringLoose(attempt, "profile"),
                ProfileFingerprint = GetStringLoose(attempt, "profile_fingerprint") ?? GetStringLoose(attempt, "profileFingerprint"),
                Seed = GetIntLoose(attempt, "seed"),
                Workers = GetIntLoose(attempt, "workers"),
                PairId = GetStringLoose(attempt, "pair_id") ?? GetStringLoose(attempt, "pairId"),
                Arm = GetStringLoose(attempt, "arm"),
                Ordering = GetStringLoose(attempt, "ordering"),
                ArtifactPath = $"{batchId}/{EvalPath.Normalize(Path.GetRelativePath(batchDir, attemptDir))}",
                Suite = GetStringLoose(attempt, "suite"),
                SuiteVersion = GetIntLoose(attempt, "suite_version"),
                SuiteLabels = GetStringArrayLoose(attempt, "suite_labels"),
                AttemptDir = attemptDir,
            };
            input.HasClaim = TryGetLoose(verdict, out JsonElement claim, "AgentClaim", "agentClaim")
                && claim.ValueKind == JsonValueKind.String;
            input.FalseSuccess = TryGetLoose(verdict, out JsonElement fs, "FalseSuccess", "falseSuccess")
                && fs.ValueKind == JsonValueKind.True;
            input.Usage = LoadUsage(attemptDir, input, reprice, repoRoot, batchSnapshot);
            input.Trace = LoadTrace(attemptDir);
            return input;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static AttemptUsage LoadUsage(
        string attemptDir,
        AttemptInput input,
        bool reprice,
        string? repoRoot,
        PricingSnapshot? batchSnapshot)
    {
        string usagePath = Path.Combine(attemptDir, "usage.json");
        if (!reprice && File.Exists(usagePath))
        {
            try
            {
                AttemptUsage? saved = JsonSerializer.Deserialize(File.ReadAllText(usagePath), ArtifactJsonContext.Default.AttemptUsage);
                if (saved is not null)
                    return saved;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _ = ex;
            }
        }

        string model = input.Model ?? string.Empty;
        string provider = input.Provider ?? string.Empty;
        PricingSnapshot snapshot;
        if (reprice && !string.IsNullOrWhiteSpace(repoRoot))
            snapshot = PricingSnapshotStore.FromCatalog(repoRoot, model);
        else if (batchSnapshot is not null)
            snapshot = batchSnapshot;
        else
            snapshot = PricingSnapshotStore.Unknown(model);
        return UsageAccumulator.Build(attemptDir, provider, model, snapshot);
    }

    private static TraceStatsArtifact LoadTrace(string attemptDir)
    {
        string path = Path.Combine(attemptDir, "trace-stats.json");
        if (File.Exists(path))
        {
            try
            {
                TraceStatsArtifact? saved = JsonSerializer.Deserialize(File.ReadAllText(path), ArtifactJsonContext.Default.TraceStatsArtifact);
                if (saved is not null)
                    return saved;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _ = ex;
            }
        }

        return TraceMetricsBuilder.Build(attemptDir);
    }

    private static EvalEnvironment? ReadEnvironment(string attemptDir)
    {
        string path = Path.Combine(attemptDir, "environment.json");
        if (!File.Exists(path))
            return null;
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(path), ArtifactJsonContext.Default.EvalEnvironment);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static BatchSummary Aggregate(
        string batchId,
        List<AttemptInput> inputs,
        string batchDir,
        PricingSnapshot? batchSnapshot,
        EvalEnvironment? environment,
        string? repoRoot)
    {
        int total = inputs.Count;
        int valid = inputs.Count(i => i.TaskOutcome is "solved" or "failed");
        int solved = inputs.Count(i => i.TaskOutcome == "solved");
        int failed = inputs.Count(i => i.TaskOutcome == "failed");
        int inconclusive = inputs.Count(i => i.TaskOutcome == "inconclusive");
        int constraintPass = inputs.Count(i => i.ConstraintsOutcome == "pass");
        int constraintViolations = inputs.Count(i => i.ConstraintsOutcome == "fail");

        var varByFailure = inputs.Where(i => i.PrimaryFailure is not null)
            .GroupBy(i => i.PrimaryFailure!, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        int claimed = inputs.Count(i => i.HasClaim);
        int falseSuccess = inputs.Count(i => i.HasClaim && i.FalseSuccess);
        double? falseSuccessShare = claimed == 0 ? null : (double)falseSuccess / claimed;
        double claimsCoverage = total == 0 ? 0.0 : (double)claimed / total;

        var taskGroups = inputs.GroupBy(i => i.Task, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToList();
        int taskCount = taskGroups.Count;
        int attemptsPerTask = taskGroups.Count == 0 ? 0 : taskGroups.Max(g => g.Select(i => i.Attempt).Distinct().Count());
        int k = Math.Max(1, attemptsPerTask);

        double? microSolvedShare = valid == 0 ? null : (double)solved / valid;
        var taskSolvedShares = new List<double>();
        var passAtKValues = new List<double>();
        var passAllValues = new List<double>();
        foreach (var group in taskGroups)
        {
            var groupAttempts = group.OrderBy(i => i.Attempt).ToList();
            int groupValid = groupAttempts.Count(i => i.TaskOutcome is "solved" or "failed");
            if (groupValid == 0)
                continue;
            int groupSolved = groupAttempts.Count(i => i.TaskOutcome == "solved");
            taskSolvedShares.Add((double)groupSolved / groupValid);
            passAtKValues.Add(PassAtK(groupValid, groupSolved, k));
            passAllValues.Add(groupSolved == groupValid ? 1.0 : 0.0);
        }

        double? macroSolvedShare = taskSolvedShares.Count == 0 ? null : taskSolvedShares.Average();
        double? passAtK = passAtKValues.Count == 0 ? null : passAtKValues.Average();
        double? passAllK = passAllValues.Count == 0 ? null : passAllValues.Average();

        // Cost accounting.
        int pricedCount = inputs.Count(i => i.Usage.Cost.Total.HasValue && i.Usage.Cost.Source != CostCalculator.Unknown);
        double costCoverage = total == 0 ? 0.0 : (double)pricedCount / total;
        var costSources = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var costBySource = new SortedDictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var input in inputs)
        {
            string source = string.IsNullOrWhiteSpace(input.Usage.Cost.Source) ? CostCalculator.Unknown : input.Usage.Cost.Source;
            costSources[source] = costSources.GetValueOrDefault(source) + 1;
            if (input.Usage.Cost.Total.HasValue && input.Usage.Cost.Source != CostCalculator.Unknown)
                costBySource[source] = costBySource.GetValueOrDefault(source) + input.Usage.Cost.Total.Value;
        }

        List<string> knownSources = costBySource.Keys.OrderBy(s => s, StringComparer.Ordinal).ToList();
        bool costComplete = costCoverage == 1.0 && knownSources.Count == 1;
        string costSource;
        if (costComplete)
            costSource = knownSources[0];
        else if (knownSources.Count > 1)
            costSource = "mixed";
        else if (knownSources.Count == 1)
            costSource = knownSources[0];
        else
            costSource = CostCalculator.Unknown;

        decimal? estimatedTotal = costComplete ? costBySource[knownSources[0]] : null;
        decimal? costPerAttempt = costComplete && total > 0 ? estimatedTotal / total : null;
        decimal? costPerSolved = costComplete && solved > 0 ? estimatedTotal / solved : null;

        var firstSuccessRows = new List<TaskFirstSuccessRow>();
        int tasksWithoutSuccessCount = 0;
        bool exhaustedCostAllKnown = true;
        decimal exhaustedCost = 0m;
        var firstSuccessCosts = new List<decimal>();
        foreach (var group in taskGroups)
        {
            var groupAttempts = group.OrderBy(i => i.Attempt).ToList();
            int? successAttempt = null;
            var prefixCosts = new List<decimal?>();
            foreach (var attempt in groupAttempts)
            {
                prefixCosts.Add(attempt.Usage.Cost.Total.HasValue && attempt.Usage.Cost.Source != CostCalculator.Unknown
                    ? attempt.Usage.Cost.Total
                    : null);
                if (successAttempt is null && attempt.TaskOutcome == "solved")
                    successAttempt = attempt.Attempt;
            }

            if (successAttempt is not null)
            {
                int index = groupAttempts.FindIndex(a => a.Attempt == successAttempt.Value);
                decimal? cost = SumPrefix(prefixCosts, index);
                firstSuccessRows.Add(new TaskFirstSuccessRow
                {
                    Task = group.Key,
                    SuccessAttempt = successAttempt,
                    CostUsd = cost,
                });
                if (cost.HasValue)
                    firstSuccessCosts.Add(cost.Value);
            }
            else
            {
                tasksWithoutSuccessCount++;
                decimal? allCost = SumPrefix(prefixCosts, groupAttempts.Count - 1);
                if (allCost.HasValue)
                    exhaustedCost += allCost.Value;
                else
                    exhaustedCostAllKnown = false;
                firstSuccessRows.Add(new TaskFirstSuccessRow
                {
                    Task = group.Key,
                    SuccessAttempt = null,
                    CostUsd = allCost,
                });
            }
        }

        decimal? firstSuccessMean = firstSuccessCosts.Count == 0 ? null : firstSuccessCosts.Average();
        double? tasksWithoutSuccessShare = taskCount == 0 ? null : (double)tasksWithoutSuccessCount / taskCount;
        decimal? exhaustedCostTotal = tasksWithoutSuccessCount == 0
            ? (costComplete ? 0m : null)
            : (exhaustedCostAllKnown ? exhaustedCost : null);

        // Tokens.
        long? inputUncached = null, inputCacheRead = null, inputCacheWrite = null, output = null, reasoning = null;
        bool sawTokens = false, sawReasoning = false;
        long sumIn = 0, sumRead = 0, sumWrite = 0, sumOut = 0, sumReasoning = 0;
        int attemptsWithUsage = inputs.Count(i => i.Usage.Coverage == "complete");
        foreach (var input in inputs)
        {
            UsageTokens tokens = input.Usage.Tokens;
            if (tokens.InputUncached.HasValue) { sawTokens = true; sumIn += tokens.InputUncached.Value; }
            if (tokens.InputCacheRead.HasValue) { sawTokens = true; sumRead += tokens.InputCacheRead.Value; }
            if (tokens.InputCacheWrite.HasValue) { sawTokens = true; sumWrite += tokens.InputCacheWrite.Value; }
            if (tokens.Output.HasValue) { sawTokens = true; sumOut += tokens.Output.Value; }
            if (tokens.Reasoning.HasValue) { sawReasoning = true; sumReasoning += tokens.Reasoning.Value; }
        }

        if (sawTokens)
        {
            inputUncached = sumIn;
            inputCacheRead = sumRead;
            inputCacheWrite = sumWrite;
            output = sumOut;
            reasoning = sawReasoning ? sumReasoning : null;
        }

        double? cacheHitRate = sawTokens && sumIn + sumRead > 0
            ? (double)sumRead / (sumIn + sumRead)
            : null;
        double usageCoverage = total == 0 ? 0.0 : (double)attemptsWithUsage / total;

        // Trace metrics.
        int traceComplete = inputs.Count(i => i.Trace.Coverage == "complete");
        double traceCoverage = total == 0 ? 0.0 : (double)traceComplete / total;
        int llmCalls = 0, toolCalls = 0, toolErrors = 0, nonPolicyErrors = 0, permissionDenies = 0;
        int editAttempts = 0, editFailures = 0, redundantReads = 0, recoveryCalls = 0;
        int spillFiles = 0, compactionCount = 0, providerRetries = 0, providerErrors = 0;
        long spillBytes = 0;
        long? peakContext = null;
        var firstResponseValues = new List<double>();
        var firstCallTokens = new List<double>();
        var fingerprintTotals = new Dictionary<string, ErrorFingerprintSummary>(StringComparer.Ordinal);
        foreach (var input in inputs)
        {
            TraceStatsArtifact trace = input.Trace;
            llmCalls += trace.Execution.LlmCalls;
            toolCalls += trace.Tools.Calls;
            toolErrors += trace.Tools.Errors;
            nonPolicyErrors += trace.Tools.NonPolicyErrors;
            permissionDenies += trace.Permissions.Denies;
            editAttempts += trace.Editing.EditAttempts;
            editFailures += trace.Editing.EditFailures;
            redundantReads += trace.Repetition.SuspectedRedundantCalls;
            recoveryCalls += trace.Recovery.RepairsAttempted;
            spillFiles += trace.Spill.Files;
            spillBytes += trace.Spill.Bytes;
            compactionCount += trace.Context.Compactions;
            providerRetries += trace.Execution.Retries;
            providerErrors += trace.Execution.ProviderErrors;
            if (trace.Execution.TtftMsMean.HasValue)
                firstResponseValues.Add(trace.Execution.TtftMsMean.Value);
            if (trace.Context.FirstCallInputTokens.HasValue)
                firstCallTokens.Add(trace.Context.FirstCallInputTokens.Value);
            if (trace.Context.PeakInputTokens.HasValue)
                peakContext = peakContext is null ? trace.Context.PeakInputTokens : Math.Max(peakContext.Value, trace.Context.PeakInputTokens.Value);
            foreach (var fp in trace.ErrorFingerprints)
            {
                if (!fingerprintTotals.TryGetValue(fp.Fingerprint, out ErrorFingerprintSummary? aggregate))
                {
                    aggregate = new ErrorFingerprintSummary
                    {
                        Fingerprint = fp.Fingerprint,
                        PrimaryOutcome = fp.PrimaryOutcome,
                        Tool = fp.Tool,
                        Tags = fp.Tags,
                    };
                    fingerprintTotals[fp.Fingerprint] = aggregate;
                }

                aggregate.Count += fp.Count;
                aggregate.Tags = aggregate.Tags.Concat(fp.Tags).Distinct(StringComparer.Ordinal).OrderBy(t => t, StringComparer.Ordinal).ToArray();
            }
        }

        double? llmPerAttempt = total == 0 ? null : (double)llmCalls / total;
        double? toolPerAttempt = total == 0 ? null : (double)toolCalls / total;
        double? toolPerSolved = solved == 0 ? null : (double)toolCalls / solved;
        double? toolErrorRate = toolCalls == 0 ? null : (double)toolErrors / toolCalls;
        double? nonPolicyPer100 = toolCalls == 0 ? null : (double)nonPolicyErrors * 100.0 / toolCalls;
        double? deniesPerAttempt = total == 0 ? null : (double)permissionDenies / total;
        double? editFailuresPer100 = editAttempts == 0 ? null : (double)editFailures * 100.0 / editAttempts;
        double? redundantPerAttempt = total == 0 ? null : (double)redundantReads / total;
        double? recoveryPerAttempt = total == 0 ? null : (double)recoveryCalls / total;
        double? outputPerSolved = solved == 0 || output is null ? null : (double)output.Value / solved;

        // Durations.
        var durations = inputs.Select(i => i.DurationS).OrderBy(d => d).ToList();
        double? meanDuration = durations.Count == 0 ? null : durations.Average();
        double? medianDuration = durations.Count == 0 ? null : Percentile(durations, 50);
        double? p90 = durations.Count == 0 ? null : Percentile(durations, 90);
        double? p95 = durations.Count == 0 ? null : Percentile(durations, 95);

        // Batch metadata.
        BatchMetadata metadata = BuildMetadata(inputs, batchDir, batchSnapshot, environment, repoRoot, taskGroups, attemptsPerTask);

        // Warnings (fixed deterministic order).
        var warnings = new List<string> { "Not a merge gate." };
        if (total < 30 || taskCount < 10 || attemptsPerTask < 5)
            warnings.Add("Small sample size.");
        if (valid > 0 && solved == valid)
            warnings.Add("Saturated correctness benchmark.");
        if (costSources.ContainsKey(CostCalculator.CatalogEstimate))
            warnings.Add("Provider pricing estimate.");
        if (costCoverage < 1.0)
            warnings.Add("Incomplete cost coverage.");
        if (usageCoverage < 1.0)
            warnings.Add("Incomplete usage coverage.");
        if (traceCoverage < 1.0)
            warnings.Add("Incomplete trace coverage.");
        if (costSource == "mixed")
            warnings.Add("Mixed cost sources; totals are not combined.");
        if (solved == 0 && total > 0)
            warnings.Add("No successful attempts; cost per solved is undefined.");
        if (!costComplete && costSources.Keys.All(k => k == CostCalculator.Unknown))
            warnings.Add("Pricing snapshot missing or unusable; cost is unknown.");
        if (metadata.Paired)
            warnings.Add("Paired batch combines multiple arms; aggregate metrics include all arms.");

        // Per-task rows.
        var byTask = new List<TaskSummaryRow>();
        var topCost = new List<TaskCostRow>();
        var topErrors = new List<TaskErrorRow>();
        var varianceRows = new List<CostVarianceRow>();
        foreach (var group in taskGroups)
        {
            var attempts = group.OrderBy(i => i.Attempt).ToList();
            int groupValid = attempts.Count(i => i.TaskOutcome is "solved" or "failed");
            int groupSolved = attempts.Count(i => i.TaskOutcome == "solved");
            int groupFailed = attempts.Count(i => i.TaskOutcome == "failed");
            int groupInconclusive = attempts.Count(i => i.TaskOutcome == "inconclusive");
            var groupCosts = attempts.Where(a => a.Usage.Cost.Total.HasValue && a.Usage.Cost.Source != CostCalculator.Unknown)
                .Select(a => a.Usage.Cost.Total!.Value).ToList();
            bool taskCostComplete = groupCosts.Count == attempts.Count && attempts.Count > 0;
            decimal? taskCost = taskCostComplete ? groupCosts.Sum() : null;
            int groupToolErrors = attempts.Sum(a => a.Trace.Tools.Errors);
            int groupNonPolicy = attempts.Sum(a => a.Trace.Tools.NonPolicyErrors);
            int groupDenies = attempts.Sum(a => a.Trace.Permissions.Denies);
            int groupToolCalls = attempts.Sum(a => a.Trace.Tools.Calls);
            int groupLlmCalls = attempts.Sum(a => a.Trace.Execution.LlmCalls);
            double? meanTaskDuration = attempts.Count == 0 ? null : attempts.Average(a => a.DurationS);
            byTask.Add(new TaskSummaryRow
            {
                Task = group.Key,
                Attempts = attempts.Count,
                ValidAttempts = groupValid,
                Solved = groupSolved,
                Failed = groupFailed,
                Inconclusive = groupInconclusive,
                SolvedShare = groupValid == 0 ? null : (double)groupSolved / groupValid,
                CostUsd = taskCost,
                CostCoverage = attempts.Count == 0 ? null : (double)groupCosts.Count / attempts.Count,
                LlmCalls = groupLlmCalls,
                ToolCalls = groupToolCalls,
                ToolErrors = groupToolErrors,
                PermissionDenies = groupDenies,
                MeanDurationS = meanTaskDuration,
            });
            if (taskCost.HasValue)
                topCost.Add(new TaskCostRow { Task = group.Key, CostUsd = taskCost.Value, Attempts = attempts.Count });
            topErrors.Add(new TaskErrorRow
            {
                Task = group.Key,
                ToolErrors = groupToolErrors,
                NonPolicyErrors = groupNonPolicy,
                PermissionDenies = groupDenies,
            });
            if (taskCostComplete && groupCosts.Count > 1)
            {
                varianceRows.Add(new CostVarianceRow
                {
                    Task = group.Key,
                    Attempts = attempts.Count,
                    MinCostUsd = groupCosts.Min(),
                    MaxCostUsd = groupCosts.Max(),
                    SpreadUsd = groupCosts.Max() - groupCosts.Min(),
                });
            }
        }

        topCost = topCost.OrderByDescending(r => r.CostUsd).ThenBy(r => r.Task, StringComparer.Ordinal).Take(5).ToList();
        topErrors = topErrors.OrderByDescending(r => r.ToolErrors).ThenByDescending(r => r.NonPolicyErrors)
            .ThenBy(r => r.Task, StringComparer.Ordinal).Take(5).ToList();
        varianceRows = varianceRows.OrderByDescending(r => r.SpreadUsd).ThenBy(r => r.Task, StringComparer.Ordinal).Take(5).ToList();

        var errorFingerprints = fingerprintTotals.Values
            .OrderByDescending(f => f.Count)
            .ThenBy(f => f.Fingerprint, StringComparer.Ordinal)
            .Take(20)
            .ToList();

        var failedTasks = inputs.Where(i => i.TaskOutcome != "solved")
            .Select(i => new FailedTaskRow
            {
                Task = i.Task,
                Attempt = i.Attempt,
                TaskOutcome = i.TaskOutcome,
                PrimaryFailure = i.PrimaryFailure,
                ArtifactPath = i.ArtifactPath,
            })
            .OrderBy(r => r.Task, StringComparer.Ordinal)
            .ThenBy(r => r.Attempt)
            .ThenBy(r => r.ArtifactPath, StringComparer.Ordinal)
            .ToList();

        var items = inputs.Select(i => new AttemptSummary
        {
            Task = i.Task,
            Attempt = i.Attempt,
            PairId = i.PairId,
            Arm = i.Arm,
            TaskOutcome = i.TaskOutcome,
            ConstraintsOutcome = i.ConstraintsOutcome,
            Verification = i.Verification,
            Execution = i.Execution,
            PrimaryFailure = i.PrimaryFailure,
            DurationS = i.DurationS,
            CostUsd = i.Usage.Cost.Total,
            CostSource = i.Usage.Cost.Source,
            UsageCoverage = i.Usage.Coverage,
            TraceCoverage = i.Trace.Coverage,
            LlmCalls = i.Trace.Execution.LlmCalls,
            ToolCalls = i.Trace.Tools.Calls,
            ToolErrors = i.Trace.Tools.Errors,
        }).ToList();

        return new BatchSummary
        {
            SchemaVersion = SchemaVersion,
            Batch = batchId,
            Attempts = total,
            SolvedShare = microSolvedShare,
            ConstraintPassShare = total == 0 ? null : (double)constraintPass / total,
            Failures = varByFailure,
            FullCostToSuccess = null,
            CostCoverage = costCoverage,
            FalseSuccessShare = falseSuccessShare,
            ClaimsCoverage = claimsCoverage,
            Metadata = metadata,
            Correctness = new CorrectnessMetrics
            {
                SolvedCount = solved,
                FailedCount = failed,
                InconclusiveCount = inconclusive,
                ValidAttempts = valid,
                SolvedShare = microSolvedShare,
                MicroSolvedShare = microSolvedShare,
                MacroSolvedShare = macroSolvedShare,
                TaskSolvedShare = macroSolvedShare,
                TaskCount = taskCount,
                PassAtK = passAtK,
                PassAllK = passAllK,
                K = k,
                ConstraintViolationCount = constraintViolations,
                ConstraintViolationShare = total == 0 ? null : (double)constraintViolations / total,
                InconclusiveShare = total == 0 ? null : (double)inconclusive / total,
                FalseSuccessShare = falseSuccessShare,
                ClaimsCoverage = claimsCoverage,
            },
            Cost = new CostMetrics
            {
                Currency = "USD",
                Coverage = costCoverage,
                AttemptsCounted = pricedCount,
                UnpricedAttempts = total - pricedCount,
                Source = costSource,
                Sources = costSources,
                CostBySource = costBySource,
                EstimatedTotal = estimatedTotal,
                CostPerAttempt = costPerAttempt,
                CostPerSolved = costPerSolved,
                CostPerSolvedAttempt = costPerSolved,
                CostToFirstSuccessMean = firstSuccessMean,
                CostToFirstSuccessByTask = firstSuccessRows.OrderBy(r => r.Task, StringComparer.Ordinal).ToList(),
                TasksWithoutSuccess = new TaskWithoutSuccess
                {
                    Count = tasksWithoutSuccessCount,
                    Share = tasksWithoutSuccessShare,
                    ExhaustedCostUsd = exhaustedCostTotal,
                },
                FullCostToSuccess = null,
            },
            Tokens = new TokenMetrics
            {
                InputUncached = inputUncached,
                InputCacheRead = inputCacheRead,
                InputCacheWrite = inputCacheWrite,
                Output = output,
                Reasoning = reasoning,
                CacheHitRate = cacheHitRate,
                AttemptsWithUsage = attemptsWithUsage,
                Coverage = usageCoverage,
            },
            AgentEfficiency = new AgentEfficiencyMetrics
            {
                LlmCalls = llmCalls,
                LlmCallsPerAttempt = llmPerAttempt,
                ToolCalls = toolCalls,
                ToolCallsPerAttempt = toolPerAttempt,
                ToolCallsPerSolved = toolPerSolved,
                ToolErrors = toolErrors,
                ToolErrorRate = toolErrorRate,
                ToolErrorsPer100Calls = toolErrorRate * 100.0,
                NonPolicyErrors = nonPolicyErrors,
                NonPolicyErrorsPer100Calls = nonPolicyPer100,
                PermissionDenies = permissionDenies,
                PermissionDeniesPerAttempt = deniesPerAttempt,
                EditAttempts = editAttempts,
                EditFailures = editFailures,
                EditFailuresPer100Edits = editFailuresPer100,
                RedundantReads = redundantReads,
                RedundantReadsPerAttempt = redundantPerAttempt,
                RecoveryCalls = recoveryCalls,
                RecoveryCallsPerAttempt = recoveryPerAttempt,
                OutputTokensPerSolved = outputPerSolved,
                TraceCoverage = traceCoverage,
            },
            Systems = new SystemsMetrics
            {
                TimeToFirstResponseMs = firstResponseValues.Count == 0 ? null : firstResponseValues.Average(),
                TotalDurationS = durations.Count == 0 ? null : durations.Sum(),
                MeanDurationS = meanDuration,
                MedianDurationS = medianDuration,
                P50DurationS = medianDuration,
                P90DurationS = p90,
                P95DurationS = p95,
                FirstCallInputTokens = firstCallTokens.Count == 0 ? null : firstCallTokens.Average(),
                PeakContextTokens = peakContext,
                CacheReadTokens = inputCacheRead,
                CacheHitRate = cacheHitRate,
                SpillFiles = spillFiles,
                SpillBytes = spillBytes,
                CompactionCount = compactionCount,
                ProviderRetries = providerRetries,
                ProviderErrors = providerErrors,
            },
            Warnings = warnings,
            Items = items,
            ByTask = byTask,
            TopCostTasks = topCost,
            TopErrorTasks = topErrors,
            ErrorFingerprints = errorFingerprints,
            CostVarianceTasks = varianceRows,
            FailedTasks = failedTasks,
        };
    }

    private static BatchMetadata BuildMetadata(
        List<AttemptInput> inputs,
        string batchDir,
        PricingSnapshot? snapshot,
        EvalEnvironment? environment,
        string? repoRoot,
        List<IGrouping<string, AttemptInput>> taskGroups,
        int attemptsPerTask)
    {
        string? Single(IEnumerable<string?> values)
        {
            string[] distinct = values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!).Distinct(StringComparer.Ordinal).OrderBy(v => v, StringComparer.Ordinal).ToArray();
            return distinct.Length == 1 ? distinct[0] : null;
        }

        string[] Many(IEnumerable<string?> values) => values
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(v => v, StringComparer.Ordinal)
            .ToArray();

        int[] ManyInts(IEnumerable<int?> values) => values
            .Where(v => v.HasValue)
            .Select(v => v!.Value)
            .Distinct()
            .OrderBy(v => v)
            .ToArray();

        EvaluationPlan? plan = null;
        Result<EvaluationPlan> planResult = EvaluationPlanStore.LoadFromBatch(batchDir);
        if (planResult.IsSuccess)
            plan = planResult.Value;

        string[] tasks = taskGroups.Select(g => g.Key).OrderBy(t => t, StringComparer.Ordinal).ToArray();
        var fixtureFingerprints = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (plan is not null)
        {
            foreach (PlanTask planTask in plan.Tasks)
                fixtureFingerprints[planTask.Id] = planTask.FixtureHash;
        }
        else if (!string.IsNullOrWhiteSpace(repoRoot))
        {
            foreach (string task in tasks)
            {
                string taskDir = Path.Combine(repoRoot, "evals", "tasks", task);
                string? hash = FixtureHash(taskDir);
                if (hash is not null)
                    fixtureFingerprints[task] = hash;
            }
        }

        string[] attemptArms = Many(inputs.Select(i => i.Arm));
        string[] arms = plan is not null ? plan.Arms : attemptArms;
        bool paired = arms.Length > 1 || attemptArms.Length > 1;
        string? ordering = plan?.Ordering ?? Single(inputs.Select(i => i.Ordering));
        string? planSha = plan is null ? null : PlanHashing.Sha256File(EvaluationPlanStore.PlanPath(batchDir));

        string? provider = Single(inputs.Select(i => i.Provider));
        string? model = Single(inputs.Select(i => i.Model));
        string? baseUrl = null;
        if (!string.IsNullOrWhiteSpace(repoRoot) && !string.IsNullOrWhiteSpace(provider))
        {
            string providerFile = Path.Combine(repoRoot, "providers", provider + ".json");
            if (File.Exists(providerFile))
            {
                try
                {
                    using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(providerFile));
                    baseUrl = GetStringLoose(doc.RootElement, "baseUrl");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    _ = ex;
                }
            }
        }

        int[] seeds = ManyInts(inputs.Select(i => i.Seed));
        int[] workersValues = ManyInts(inputs.Select(i => i.Workers));
        DateTimeOffset? startedUtc = null;
        DateTimeOffset? endedUtc = null;
        foreach (AttemptInput input in inputs)
        {
            if (input.StartedUtc.HasValue && (startedUtc is null || input.StartedUtc < startedUtc))
                startedUtc = input.StartedUtc;
            if (input.EndedUtc.HasValue && (endedUtc is null || input.EndedUtc > endedUtc))
                endedUtc = input.EndedUtc;
        }

        int[] suiteVersions = ManyInts(inputs.Select(i => i.SuiteVersion));
        string? suite = Single(inputs.Select(i => i.Suite));
        string[] suiteLabels = inputs.SelectMany(i => i.SuiteLabels ?? [])
            .Where(label => !string.IsNullOrWhiteSpace(label))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(label => label, StringComparer.Ordinal)
            .ToArray();

        return new BatchMetadata
        {
            SchemaVersion = 1,
            Batch = Path.GetFileName(batchDir),
            HarborCommit = Single(inputs.Select(i => i.HarborCommit)),
            HarborCommits = Many(inputs.Select(i => i.HarborCommit)),
            Profile = Single(inputs.Select(i => i.Profile)),
            Profiles = Many(inputs.Select(i => i.Profile)),
            ProfileFingerprints = Many(inputs.Select(i => i.ProfileFingerprint)),
            Provider = provider,
            Model = model,
            Models = Many(inputs.Select(i => i.Model)),
            Seed = seeds.Length == 1 ? seeds[0] : null,
            Seeds = seeds,
            Workers = workersValues.Length == 1 ? workersValues[0] : null,
            WorkersValues = workersValues,
            Paired = paired,
            Arms = arms,
            Ordering = ordering,
            EvaluationPlan = plan is null ? null : PlanConstants.PlanFileName,
            EvaluationPlanSha256 = string.IsNullOrEmpty(planSha) ? null : planSha,
            Suite = suite ?? plan?.Suite,
            SuiteVersion = suite is not null && suiteVersions.Length == 1 ? suiteVersions[0] : (suite is null ? plan?.SuiteVersion : null),
            SuiteLabels = suiteLabels.Length > 0 ? suiteLabels : (suite is null && plan is not null ? plan.SuiteLabels ?? [] : []),
            Tasks = tasks,
            TaskCount = tasks.Length,
            TotalAttempts = inputs.Count,
            AttemptsPerTask = attemptsPerTask,
            StartedUtc = startedUtc,
            EndedUtc = endedUtc,
            PricingSnapshot = snapshot is null ? null : PricingSnapshotStore.SnapshotFileName,
            PricingSnapshotSource = snapshot?.Source,
            Routing = new RoutingMetadata
            {
                Provider = provider,
                Model = model,
                BaseUrl = baseUrl,
            },
            Environment = environment,
            FixtureFingerprints = fixtureFingerprints,
        };
    }

    private static string? FixtureHash(string taskDir)
    {
        if (!Directory.Exists(taskDir))
            return null;
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (string file in Directory.EnumerateFiles(taskDir, "*", SearchOption.AllDirectories)
                         .OrderBy(f => Path.GetRelativePath(taskDir, f), StringComparer.Ordinal))
            {
                string rel = Path.GetRelativePath(taskDir, file).Replace('\\', '/');
                byte[] pathBytes = Encoding.UTF8.GetBytes(rel + "\n");
                sha.AppendData(pathBytes.AsSpan());
                sha.AppendData(File.ReadAllBytes(file).AsSpan());
            }

            return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static decimal? SumPrefix(List<decimal?> costs, int lastIndex)
    {
        if (lastIndex < 0)
            return null;
        decimal sum = 0m;
        for (int i = 0; i <= lastIndex && i < costs.Count; i++)
        {
            if (costs[i] is null)
                return null;
            sum += costs[i]!.Value;
        }

        return sum;
    }

    private static double PassAtK(int n, int c, int k)
    {
        int effectiveK = Math.Min(k, n);
        if (effectiveK <= 0 || c <= 0)
            return 0.0;
        if (n - c < effectiveK)
            return 1.0;
        double ratio = 1.0;
        for (int i = 0; i < effectiveK; i++)
            ratio *= (double)(n - c - i) / (n - i);
        return 1.0 - ratio;
    }

    private static double Percentile(IReadOnlyList<double> sorted, double percentile)
    {
        if (sorted.Count == 0)
            return 0.0;
        int rank = (int)Math.Ceiling(percentile / 100.0 * sorted.Count);
        int index = Math.Clamp(rank - 1, 0, sorted.Count - 1);
        return sorted[index];
    }

    private static string BuildMarkdown(BatchSummary summary)
    {
        static string Usd(decimal? value) => value.HasValue ? "$" + value.Value.ToString("F6", CultureInfo.InvariantCulture) : "unknown";
        static string Num(double? value, string format = "F2") => value.HasValue ? value.Value.ToString(format, CultureInfo.InvariantCulture) : "n/a";
        static string Pct(double? value) => value.HasValue ? (value.Value * 100.0).ToString("F1", CultureInfo.InvariantCulture) + "%" : "n/a";

        var md = new StringBuilder();
        md.AppendLine($"# Harbor Evals: {summary.Batch}").AppendLine();
        md.AppendLine($"Model: {summary.Metadata.Model ?? "unknown"}");
        md.AppendLine($"Profile: {summary.Metadata.Profile ?? "n/a"}");
        md.AppendLine($"Commit: {summary.Metadata.HarborCommit ?? "unknown"}");
        if (!string.IsNullOrWhiteSpace(summary.Metadata.Suite))
            md.AppendLine($"Suite: {summary.Metadata.Suite}");
        md.AppendLine($"Tasks: {summary.Metadata.TaskCount}");
        md.AppendLine($"Attempts per task: {summary.Metadata.AttemptsPerTask}");
        md.AppendLine($"Total attempts: {summary.Attempts}");
        if (summary.Metadata.Workers.HasValue)
            md.AppendLine($"Workers: {summary.Metadata.Workers.Value}");
        if (summary.Metadata.Seed.HasValue)
            md.AppendLine($"Seed: {summary.Metadata.Seed.Value}");
        if (summary.Metadata.Ordering is not null)
            md.AppendLine($"Ordering: {summary.Metadata.Ordering}");
        if (summary.Metadata.Paired)
            md.AppendLine($"Arms: {string.Join(", ", summary.Metadata.Arms)}");
        md.AppendLine();

        md.AppendLine("## Correctness").AppendLine();
        md.AppendLine($"Solved:                 {summary.Correctness.SolvedCount}/{summary.Correctness.ValidAttempts} ({Pct(summary.Correctness.SolvedShare)})");
        md.AppendLine($"Macro solved share:     {Pct(summary.Correctness.MacroSolvedShare)}");
        md.AppendLine($"Pass@{summary.Correctness.K}:                 {Pct(summary.Correctness.PassAtK)}");
        md.AppendLine($"Pass all {summary.Correctness.K}:             {Pct(summary.Correctness.PassAllK)}");
        md.AppendLine($"Constraint violations:  {summary.Correctness.ConstraintViolationCount} ({Pct(summary.Correctness.ConstraintViolationShare)})");
        md.AppendLine($"Inconclusive:           {summary.Correctness.InconclusiveCount} ({Pct(summary.Correctness.InconclusiveShare)})");
        md.AppendLine();

        md.AppendLine("## Cost").AppendLine();
        md.AppendLine($"Cost source:            {summary.Cost.Source}");
        md.AppendLine($"Cost coverage:          {summary.Cost.AttemptsCounted}/{summary.Attempts} ({Pct(summary.Cost.Coverage)})");
        md.AppendLine($"Estimated total:        {Usd(summary.Cost.EstimatedTotal)}");
        md.AppendLine($"Cost / attempt:         {Usd(summary.Cost.CostPerAttempt)}");
        md.AppendLine($"Cost / solved attempt:  {Usd(summary.Cost.CostPerSolved)}");
        md.AppendLine($"Cost to first success:  {Usd(summary.Cost.CostToFirstSuccessMean)} mean");
        md.AppendLine($"Tasks without success:  {summary.Cost.TasksWithoutSuccess.Count} ({Pct(summary.Cost.TasksWithoutSuccess.Share)}), exhausted cost {Usd(summary.Cost.TasksWithoutSuccess.ExhaustedCostUsd)}");
        md.AppendLine();

        md.AppendLine("## Tokens").AppendLine();
        md.AppendLine($"Uncached input:         {(summary.Tokens.InputUncached?.ToString(CultureInfo.InvariantCulture) ?? "unknown")}");
        md.AppendLine($"Cache read:             {(summary.Tokens.InputCacheRead?.ToString(CultureInfo.InvariantCulture) ?? "unknown")}");
        md.AppendLine($"Output:                 {(summary.Tokens.Output?.ToString(CultureInfo.InvariantCulture) ?? "unknown")}");
        md.AppendLine($"Cache hit:              {Pct(summary.Tokens.CacheHitRate)}");
        md.AppendLine();

        md.AppendLine("## Agent efficiency").AppendLine();
        md.AppendLine($"LLM calls:              {summary.AgentEfficiency.LlmCalls}");
        md.AppendLine($"Tool calls:             {summary.AgentEfficiency.ToolCalls}");
        md.AppendLine($"Tool errors:            {summary.AgentEfficiency.ToolErrors}");
        md.AppendLine($"Tool error rate:        {Num(summary.AgentEfficiency.ToolErrorsPer100Calls, "F2")}%");
        md.AppendLine($"Permission denies:      {summary.AgentEfficiency.PermissionDenies}");
        md.AppendLine($"Non-permission errors:  {summary.AgentEfficiency.NonPolicyErrors}");
        md.AppendLine($"Duplicate read/ls:      {summary.AgentEfficiency.RedundantReads}");
        md.AppendLine($"Edit failures / 100:    {Num(summary.AgentEfficiency.EditFailuresPer100Edits, "F2")}");
        md.AppendLine();

        md.AppendLine("## Latency").AppendLine();
        md.AppendLine($"Mean:                   {Num(summary.Systems.MeanDurationS, "F2")} s");
        md.AppendLine($"Median:                 {Num(summary.Systems.MedianDurationS, "F2")} s");
        md.AppendLine($"P90:                    {Num(summary.Systems.P90DurationS, "F2")} s");
        md.AppendLine($"P95:                    {Num(summary.Systems.P95DurationS, "F2")} s");
        md.AppendLine();

        md.AppendLine("## Warnings").AppendLine();
        foreach (string warning in summary.Warnings)
            md.AppendLine($"- {warning}");
        md.AppendLine();

        md.AppendLine("## Tasks").AppendLine();
        md.AppendLine("| Task | Solved | Cost | Calls | Errors | Denies | Duration s |");
        md.AppendLine("|---|---|---|---:|---:|---:|---:|");
        foreach (TaskSummaryRow row in summary.ByTask)
        {
            md.AppendLine($"| {row.Task} | {row.Solved}/{row.Attempts} | {Usd(row.CostUsd)} | {row.ToolCalls} | {row.ToolErrors} | {row.PermissionDenies} | {Num(row.MeanDurationS, "F2")} |");
        }
        md.AppendLine();

        md.AppendLine("## Top cost tasks").AppendLine();
        if (summary.TopCostTasks.Count == 0)
            md.AppendLine("- none");
        foreach (TaskCostRow row in summary.TopCostTasks)
            md.AppendLine($"- {row.Task}: {Usd(row.CostUsd)} over {row.Attempts} attempt(s)");
        md.AppendLine();

        md.AppendLine("## Top error tasks").AppendLine();
        if (summary.TopErrorTasks.Count == 0)
            md.AppendLine("- none");
        foreach (TaskErrorRow row in summary.TopErrorTasks)
            md.AppendLine($"- {row.Task}: tool_errors={row.ToolErrors}, non_policy={row.NonPolicyErrors}, permission_denies={row.PermissionDenies}");
        md.AppendLine();

        md.AppendLine("## Error fingerprints").AppendLine();
        if (summary.ErrorFingerprints.Count == 0)
            md.AppendLine("- none");
        foreach (ErrorFingerprintSummary fp in summary.ErrorFingerprints)
            md.AppendLine($"- {fp.Count}x {fp.PrimaryOutcome} [{fp.Tool}] {fp.Fingerprint}{(fp.Tags.Length > 0 ? " tags=" + string.Join(",", fp.Tags) : string.Empty)}");
        md.AppendLine();

        md.AppendLine("## Cost variance tasks").AppendLine();
        if (summary.CostVarianceTasks.Count == 0)
            md.AppendLine("- none");
        foreach (CostVarianceRow row in summary.CostVarianceTasks)
            md.AppendLine($"- {row.Task}: spread {Usd(row.SpreadUsd)} (min {Usd(row.MinCostUsd)}, max {Usd(row.MaxCostUsd)})");
        md.AppendLine();

        md.AppendLine("## Failed tasks").AppendLine();
        if (summary.FailedTasks.Count == 0)
            md.AppendLine("- none");
        foreach (FailedTaskRow row in summary.FailedTasks)
            md.AppendLine($"- {row.Task} attempt {row.Attempt}: {row.TaskOutcome} ({row.PrimaryFailure ?? "n/a"}) -> results/{row.ArtifactPath}");
        md.AppendLine();

        return md.ToString();
    }

    private static bool TryGetLoose(JsonElement root, out JsonElement value, params string[] names)
    {
        value = default;
        if (root.ValueKind != JsonValueKind.Object)
            return false;
        foreach (string name in names)
        {
            if (root.TryGetProperty(name, out value))
                return true;
        }

        return false;
    }

    private static string? GetStringLoose(JsonElement root, params string[] names) =>
        TryGetLoose(root, out JsonElement value, names) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string[] GetStringArrayLoose(JsonElement root, params string[] names)
    {
        if (!TryGetLoose(root, out JsonElement value, names) || value.ValueKind != JsonValueKind.Array)
            return [];
        return value.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString() ?? string.Empty)
            .Where(item => item.Length > 0)
            .ToArray();
    }

    private static int? GetIntLoose(JsonElement root, params string[] names) =>
        TryGetLoose(root, out JsonElement value, names) && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out int parsed)
            ? parsed
            : null;

    private static double? GetDoubleLoose(JsonElement root, params string[] names) =>
        TryGetLoose(root, out JsonElement value, names) && value.ValueKind == JsonValueKind.Number
        && value.TryGetDouble(out double parsed)
            ? parsed
            : null;

    private static DateTimeOffset? GetDateLoose(JsonElement root, params string[] names) =>
        TryGetLoose(root, out JsonElement value, names) && value.ValueKind == JsonValueKind.String
        && value.TryGetDateTimeOffset(out DateTimeOffset parsed)
            ? parsed
            : null;
}
