using System.Text.Json;
using System.Text.Json.Serialization;
using Harbor.Evals.Comparison;
using Harbor.Evals.Planning;
using Harbor.Evals.Reporting;
using Harbor.Evals.Suites;
using Harbor.Evals.Telemetry;

namespace Harbor.Evals;

// Source-generation contexts behind issue #1565 batch-4: every
// JsonSerializer.Serialize/Deserialize site in this tool resolves its
// JsonTypeInfo from one of these contexts instead of the runtime-reflection
// contract. AOT-safe and deterministic property order:
//   - EvalContractJsonContext  — task/profile/constraint FILES (case-insensitive).
//   - ArtifactJsonContext      — attempt artifacts + summary + pricing + usage/trace schemas (indented).
//   - EventJsonContext         — events.jsonl lines: DEFAULT (compact) options.

// Deserialization roots: evals/tasks/task.json + constraints.json and the
// --profile JSON.
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(EvalProfile))]
[JsonSerializable(typeof(EvalTask))]
[JsonSerializable(typeof(EvalConstraints))]
[JsonSerializable(typeof(SuiteManifest))]
internal sealed partial class EvalContractJsonContext : JsonSerializerContext;

// Artifact + summary writers: everything under results/batch/attempt-*/ and the batch files.
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(SummaryBuilder.BatchSummary))]
[JsonSerializable(typeof(SummaryBuilder.AttemptSummary))]
[JsonSerializable(typeof(SummaryBuilder.BatchMetadata))]
[JsonSerializable(typeof(SummaryBuilder.CorrectnessMetrics))]
[JsonSerializable(typeof(SummaryBuilder.CostMetrics))]
[JsonSerializable(typeof(SummaryBuilder.TokenMetrics))]
[JsonSerializable(typeof(SummaryBuilder.AgentEfficiencyMetrics))]
[JsonSerializable(typeof(SummaryBuilder.SystemsMetrics))]
[JsonSerializable(typeof(SummaryBuilder.TaskSummaryRow))]
[JsonSerializable(typeof(SummaryBuilder.TaskCostRow))]
[JsonSerializable(typeof(SummaryBuilder.TaskErrorRow))]
[JsonSerializable(typeof(SummaryBuilder.CostVarianceRow))]
[JsonSerializable(typeof(SummaryBuilder.FailedTaskRow))]
[JsonSerializable(typeof(SummaryBuilder.TaskFirstSuccessRow))]
[JsonSerializable(typeof(SummaryBuilder.TaskWithoutSuccess))]
[JsonSerializable(typeof(SummaryBuilder.ErrorFingerprintSummary))]
[JsonSerializable(typeof(SummaryBuilder.RoutingMetadata))]
[JsonSerializable(typeof(SortedDictionary<string, string>))]
[JsonSerializable(typeof(ArtifactWriter.AttemptRecord))]
[JsonSerializable(typeof(ArtifactWriter.AttemptVerdict))]
[JsonSerializable(typeof(ArtifactWriter.ParserDiagnostics))]
[JsonSerializable(typeof(ArtifactWriter.ManifestDiff))]
[JsonSerializable(typeof(ArtifactWriter.VerificationReport))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(VerifierRunner.CheckResult))]
[JsonSerializable(typeof(AttemptUsage))]
[JsonSerializable(typeof(UsageTokens))]
[JsonSerializable(typeof(UsageCost))]
[JsonSerializable(typeof(TraceStatsArtifact))]
[JsonSerializable(typeof(TraceExecutionStats))]
[JsonSerializable(typeof(TraceToolStats))]
[JsonSerializable(typeof(TraceEditingStats))]
[JsonSerializable(typeof(TracePermissionStats))]
[JsonSerializable(typeof(TraceRepetitionStats))]
[JsonSerializable(typeof(TraceSpillStats))]
[JsonSerializable(typeof(TraceContextStats))]
[JsonSerializable(typeof(TraceContextRequestMetrics))]
[JsonSerializable(typeof(TraceCacheStats))]
[JsonSerializable(typeof(TraceSubagentStats))]
[JsonSerializable(typeof(TraceRecoveryStats))]
[JsonSerializable(typeof(TraceToolErrorStats))]
[JsonSerializable(typeof(TraceErrorFingerprint))]
[JsonSerializable(typeof(EvaluationPlan))]
[JsonSerializable(typeof(PlanRouting))]
[JsonSerializable(typeof(PlanProfile))]
[JsonSerializable(typeof(PlanTask))]
[JsonSerializable(typeof(PlanEntry))]
[JsonSerializable(typeof(PricingSnapshot))]
[JsonSerializable(typeof(PricingCatalog))]
[JsonSerializable(typeof(SortedDictionary<string, decimal>))]
[JsonSerializable(typeof(SortedDictionary<string, int>))]
[JsonSerializable(typeof(ComparisonReport))]
[JsonSerializable(typeof(BatchDescriptor))]
[JsonSerializable(typeof(CompatibilityMetadata))]
[JsonSerializable(typeof(StatisticsMetadata))]
[JsonSerializable(typeof(ComparisonCoverage))]
[JsonSerializable(typeof(PairCategoryCounts))]
[JsonSerializable(typeof(ReliabilityReport))]
[JsonSerializable(typeof(ReliabilityArmMetrics))]
[JsonSerializable(typeof(ReliabilityDeltaMetrics))]
[JsonSerializable(typeof(ConfidenceInfo))]
[JsonSerializable(typeof(MetricComparison))]
[JsonSerializable(typeof(TaskArmMetrics))]
[JsonSerializable(typeof(TaskDeltaMetrics))]
[JsonSerializable(typeof(TaskComparison))]
[JsonSerializable(typeof(PairComparison))]
[JsonSerializable(typeof(RegressionEntry))]
[JsonSerializable(typeof(EvalEnvironment))]
[JsonSerializable(typeof(EvalsReport))]
[JsonSerializable(typeof(ReportCorrectness))]
[JsonSerializable(typeof(ReportCost))]
[JsonSerializable(typeof(ReportTokens))]
[JsonSerializable(typeof(ReportEfficiency))]
[JsonSerializable(typeof(ReportSystems))]
[JsonSerializable(typeof(ReportArtifacts))]
[JsonSerializable(typeof(ReportArtifactFile))]
[JsonSerializable(typeof(ReportComparison))]
[JsonSerializable(typeof(ReportComparisonCoverage))]
[JsonSerializable(typeof(ReportPairCategories))]
[JsonSerializable(typeof(ReportStatistics))]
[JsonSerializable(typeof(ReportReliability))]
[JsonSerializable(typeof(ReportReliabilityArm))]
[JsonSerializable(typeof(ReportReliabilityDelta))]
[JsonSerializable(typeof(ReportMetricRow))]
[JsonSerializable(typeof(ReportRegression))]
[JsonSerializable(typeof(RunStatusArtifact))]
[JsonSerializable(typeof(BudgetLimits))]
[JsonSerializable(typeof(BudgetStatus))]
internal sealed partial class ArtifactJsonContext : JsonSerializerContext;

// events.jsonl lines — written with DEFAULT options (compact, one object per
// line); a shared WriteIndented context would have changed the file shape.
[JsonSerializable(typeof(EventParser.ParseEvent))]
internal sealed partial class EventJsonContext : JsonSerializerContext;
