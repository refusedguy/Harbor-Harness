using System.Globalization;
using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Evals.Comparison;
using Harbor.Evals.Validation;

namespace Harbor.Evals.Reporting;

internal static class ReportBuilder
{
    public static Result<EvalsReport> Write(
        string batchDirectory,
        string resultsRoot,
        string? summaryArtifactName = null,
        string? resultsArtifactName = null)
    {
        Result<EvalsReport> built = Build(batchDirectory, resultsRoot, summaryArtifactName, resultsArtifactName);
        if (built.IsFailure)
            return built;
        EvalsReport report = built.Value;

        string fullDirectory = Path.GetFullPath(batchDirectory);
        try
        {
            Directory.CreateDirectory(fullDirectory);
            File.WriteAllText(
                Path.Combine(fullDirectory, ReportingConstants.ReportJsonFileName),
                JsonSerializer.Serialize(report, ArtifactJsonContext.Default.EvalsReport));
            File.WriteAllText(
                Path.Combine(fullDirectory, ReportingConstants.ReportMarkdownFileName),
                BuildMarkdown(report));
            return Result.Success(report);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return Result.Failure<EvalsReport>($"Cannot write report artifacts: {ex.Message}");
        }
    }

    public static Result<EvalsReport> Build(
        string batchDirectory,
        string resultsRoot,
        string? summaryArtifactName = null,
        string? resultsArtifactName = null)
    {
        if (string.IsNullOrWhiteSpace(batchDirectory))
            return Result.Failure<EvalsReport>("Batch directory is empty.");

        string fullDirectory;
        string fullResultsRoot;
        try
        {
            fullDirectory = Path.GetFullPath(batchDirectory);
            fullResultsRoot = string.IsNullOrWhiteSpace(resultsRoot)
                ? Path.GetDirectoryName(fullDirectory) ?? fullDirectory
                : Path.GetFullPath(resultsRoot);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Result.Failure<EvalsReport>($"Invalid report path: {ex.Message}");
        }

        if (!Directory.Exists(fullDirectory))
            return Result.Failure<EvalsReport>($"Batch directory not found: {fullDirectory}");

        string summaryPath = Path.Combine(fullDirectory, "summary.json");
        if (!File.Exists(summaryPath))
            return Result.Failure<EvalsReport>($"Batch summary not found: {summaryPath}");

        SummaryBuilder.BatchSummary summary;
        try
        {
            SummaryBuilder.BatchSummary? loaded = JsonSerializer.Deserialize(
                File.ReadAllText(summaryPath), ArtifactJsonContext.Default.BatchSummary);
            if (loaded is null)
                return Result.Failure<EvalsReport>($"Batch summary is invalid: {summaryPath}");
            summary = loaded;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return Result.Failure<EvalsReport>($"Cannot read batch summary {summaryPath}: {ex.Message}");
        }

        ComparisonReport? comparison = null;
        string comparisonPath = Path.Combine(fullDirectory, ComparisonConstants.JsonFileName);
        if (File.Exists(comparisonPath))
        {
            try
            {
                comparison = JsonSerializer.Deserialize(
                    File.ReadAllText(comparisonPath), ArtifactJsonContext.Default.ComparisonReport);
                if (comparison is null)
                    return Result.Failure<EvalsReport>($"Comparison report is invalid: {comparisonPath}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return Result.Failure<EvalsReport>($"Cannot read comparison report {comparisonPath}: {ex.Message}");
            }
        }

        RunStatusArtifact? runStatus = null;
        string runStatusPath = Path.Combine(fullDirectory, ReportingConstants.RunStatusFileName);
        if (File.Exists(runStatusPath))
        {
            try
            {
                runStatus = JsonSerializer.Deserialize(
                    File.ReadAllText(runStatusPath), ArtifactJsonContext.Default.RunStatusArtifact);
                if (runStatus is null)
                    return Result.Failure<EvalsReport>($"Run status is invalid: {runStatusPath}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return Result.Failure<EvalsReport>($"Cannot read run status {runStatusPath}: {ex.Message}");
            }
        }

        string batchName = Path.GetFileName(fullDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? string.Empty;
        if (string.IsNullOrWhiteSpace(batchName))
            batchName = summary.Batch;
        string relativeDirectory = EvalPath.Normalize(Path.GetRelativePath(fullResultsRoot, fullDirectory));
        if (relativeDirectory.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relativeDirectory))
            relativeDirectory = batchName;

        var warnings = new List<string>();
        void AddWarnings(IEnumerable<string> items)
        {
            foreach (string item in items)
            {
                if (!string.IsNullOrWhiteSpace(item) && !warnings.Contains(item, StringComparer.Ordinal))
                    warnings.Add(item);
            }
        }

        AddWarnings(summary.Warnings);
        if (runStatus?.Budget is { StoppedEarly: true } budget)
        {
            AddWarnings([$"Run stopped early by budget policy: {budget.StopReason ?? "unknown"}."]);
        }

        ReportComparison? comparisonSummary = null;
        if (comparison is not null)
        {
            AddWarnings(comparison.Warnings);
            comparisonSummary = MapComparison(comparison);
        }

        var report = new EvalsReport
        {
            SchemaVersion = ReportingConstants.SchemaVersion,
            Batch = summary.Batch,
            Model = summary.Metadata.Model,
            Provider = summary.Metadata.Provider,
            HarborCommit = summary.Metadata.HarborCommit,
            Profiles = summary.Metadata.Profiles,
            Suite = summary.Metadata.Suite,
            SuiteVersion = summary.Metadata.SuiteVersion,
            Paired = summary.Metadata.Paired,
            Arms = summary.Metadata.Arms,
            Ordering = summary.Metadata.Ordering,
            Seed = summary.Metadata.Seed,
            Workers = summary.Metadata.Workers,
            TaskCount = summary.Metadata.TaskCount,
            Attempts = summary.Attempts,
            AttemptsPerTask = summary.Metadata.AttemptsPerTask,
            Correctness = new ReportCorrectness
            {
                SolvedCount = summary.Correctness.SolvedCount,
                FailedCount = summary.Correctness.FailedCount,
                InconclusiveCount = summary.Correctness.InconclusiveCount,
                ValidAttempts = summary.Correctness.ValidAttempts,
                SolvedShare = summary.Correctness.SolvedShare,
                MacroSolvedShare = summary.Correctness.MacroSolvedShare,
                PassAtK = summary.Correctness.PassAtK,
                PassAllK = summary.Correctness.PassAllK,
                K = summary.Correctness.K,
                ConstraintViolationShare = summary.Correctness.ConstraintViolationShare,
                InconclusiveShare = summary.Correctness.InconclusiveShare,
                FalseSuccessShare = summary.Correctness.FalseSuccessShare,
                ClaimsCoverage = summary.Correctness.ClaimsCoverage,
            },
            Cost = new ReportCost
            {
                Currency = summary.Cost.Currency,
                Source = summary.Cost.Source,
                Coverage = summary.Cost.Coverage,
                EstimatedTotal = summary.Cost.EstimatedTotal,
                CostPerAttempt = summary.Cost.CostPerAttempt,
                CostPerSolved = summary.Cost.CostPerSolved,
                CostToFirstSuccessMean = summary.Cost.CostToFirstSuccessMean,
                TasksWithoutSuccessCount = summary.Cost.TasksWithoutSuccess.Count,
                TasksWithoutSuccessShare = summary.Cost.TasksWithoutSuccess.Share,
            },
            Tokens = new ReportTokens
            {
                InputUncached = summary.Tokens.InputUncached,
                InputCacheRead = summary.Tokens.InputCacheRead,
                InputCacheWrite = summary.Tokens.InputCacheWrite,
                Output = summary.Tokens.Output,
                Reasoning = summary.Tokens.Reasoning,
                CacheHitRate = summary.Tokens.CacheHitRate,
                Coverage = summary.Tokens.Coverage,
            },
            AgentEfficiency = new ReportEfficiency
            {
                LlmCalls = summary.AgentEfficiency.LlmCalls,
                LlmCallsPerAttempt = summary.AgentEfficiency.LlmCallsPerAttempt,
                ToolCalls = summary.AgentEfficiency.ToolCalls,
                ToolCallsPerAttempt = summary.AgentEfficiency.ToolCallsPerAttempt,
                ToolErrors = summary.AgentEfficiency.ToolErrors,
                ToolErrorsPer100Calls = summary.AgentEfficiency.ToolErrorsPer100Calls,
                NonPolicyErrors = summary.AgentEfficiency.NonPolicyErrors,
                NonPolicyErrorsPer100Calls = summary.AgentEfficiency.NonPolicyErrorsPer100Calls,
                PermissionDenies = summary.AgentEfficiency.PermissionDenies,
                PermissionDeniesPerAttempt = summary.AgentEfficiency.PermissionDeniesPerAttempt,
                EditFailuresPer100Edits = summary.AgentEfficiency.EditFailuresPer100Edits,
                RedundantReadsPerAttempt = summary.AgentEfficiency.RedundantReadsPerAttempt,
                RecoveryCallsPerAttempt = summary.AgentEfficiency.RecoveryCallsPerAttempt,
                OutputTokensPerSolved = summary.AgentEfficiency.OutputTokensPerSolved,
                TraceCoverage = summary.AgentEfficiency.TraceCoverage,
            },
            Systems = new ReportSystems
            {
                MeanDurationS = summary.Systems.MeanDurationS,
                MedianDurationS = summary.Systems.MedianDurationS,
                P90DurationS = summary.Systems.P90DurationS,
                P95DurationS = summary.Systems.P95DurationS,
                TimeToFirstResponseMs = summary.Systems.TimeToFirstResponseMs,
                FirstCallInputTokens = summary.Systems.FirstCallInputTokens,
                PeakContextTokens = summary.Systems.PeakContextTokens,
                SpillFiles = summary.Systems.SpillFiles,
                SpillBytes = summary.Systems.SpillBytes,
                CompactionCount = summary.Systems.CompactionCount,
                ProviderRetries = summary.Systems.ProviderRetries,
                ProviderErrors = summary.Systems.ProviderErrors,
            },
            Warnings = warnings,
            RunStatus = runStatus,
            Comparison = comparisonSummary,
            Artifacts = BuildArtifacts(fullDirectory, relativeDirectory, summaryArtifactName, resultsArtifactName),
        };

        return Result.Success(report);
    }

    private static ReportComparison MapComparison(ComparisonReport comparison) => new()
    {
        Mode = comparison.Compatibility.Mode,
        PairedDesign = comparison.Compatibility.PairedDesign,
        PlanCompared = comparison.Compatibility.PlanCompared,
        PricingCompared = comparison.Compatibility.PricingCompared,
        BaselineBatch = comparison.Baseline.Batch,
        TreatmentBatch = comparison.Treatment.Batch,
        Coverage = new ReportComparisonCoverage
        {
            ExpectedPairs = comparison.Coverage.ExpectedPairs,
            CompletePairs = comparison.Coverage.CompletePairs,
            MissingPairs = comparison.Coverage.MissingPairs,
            PartialPairs = comparison.Coverage.PartialPairs,
            PairCoverage = comparison.Coverage.PairCoverage,
            BaselineCostCoverage = comparison.Coverage.BaselineCostCoverage,
            TreatmentCostCoverage = comparison.Coverage.TreatmentCostCoverage,
            BaselineUsageCoverage = comparison.Coverage.BaselineUsageCoverage,
            TreatmentUsageCoverage = comparison.Coverage.TreatmentUsageCoverage,
            BaselineTraceCoverage = comparison.Coverage.BaselineTraceCoverage,
            TreatmentTraceCoverage = comparison.Coverage.TreatmentTraceCoverage,
        },
        Categories = new ReportPairCategories
        {
            BothSolved = comparison.Categories.BothSolved,
            BaselineOnlySolved = comparison.Categories.BaselineOnlySolved,
            TreatmentOnlySolved = comparison.Categories.TreatmentOnlySolved,
            NeitherSolved = comparison.Categories.NeitherSolved,
            InconclusivePair = comparison.Categories.InconclusivePair,
            MissingPair = comparison.Categories.MissingPair,
            PartialPair = comparison.Categories.PartialPair,
        },
        Statistics = new ReportStatistics
        {
            Method = comparison.Statistics.Method,
            ResamplingUnit = comparison.Statistics.ResamplingUnit,
            Resamples = comparison.Statistics.Resamples,
            Seed = comparison.Statistics.Seed,
            ConfidenceLevel = comparison.Statistics.ConfidenceLevel,
            TaskClusters = comparison.Statistics.TaskClusters,
            CompletePairs = comparison.Statistics.CompletePairs,
        },
        Reliability = new ReportReliability
        {
            K = comparison.Reliability.K,
            TaskCount = comparison.Reliability.TaskCount,
            Baseline = new ReportReliabilityArm
            {
                ValidTaskCount = comparison.Reliability.Baseline.ValidTaskCount,
                MixedOutcomeTasks = comparison.Reliability.Baseline.MixedOutcomeTasks,
                PassAtK = comparison.Reliability.Baseline.PassAtK,
                PassAllK = comparison.Reliability.Baseline.PassAllK,
                TaskConsistency = comparison.Reliability.Baseline.TaskConsistency,
            },
            Treatment = new ReportReliabilityArm
            {
                ValidTaskCount = comparison.Reliability.Treatment.ValidTaskCount,
                MixedOutcomeTasks = comparison.Reliability.Treatment.MixedOutcomeTasks,
                PassAtK = comparison.Reliability.Treatment.PassAtK,
                PassAllK = comparison.Reliability.Treatment.PassAllK,
                TaskConsistency = comparison.Reliability.Treatment.TaskConsistency,
            },
            Delta = new ReportReliabilityDelta
            {
                PassAtK = comparison.Reliability.Delta.PassAtK,
                PassAllK = comparison.Reliability.Delta.PassAllK,
                TaskConsistency = comparison.Reliability.Delta.TaskConsistency,
            },
        },
        Metrics = comparison.Metrics.Select(metric => new ReportMetricRow
        {
            Id = metric.Id,
            Label = metric.Label,
            Category = metric.Category,
            Unit = metric.Unit,
            Baseline = metric.Baseline,
            Treatment = metric.Treatment,
            Delta = metric.Delta,
            DeltaPercent = metric.DeltaPercent,
            HigherIsBetter = metric.HigherIsBetter,
            ConfidenceStatus = metric.Confidence.Status,
            ConfidenceMethod = metric.Confidence.Method,
            ConfidenceLevel = metric.Confidence.Level,
            ConfidenceLow = metric.Confidence.Low,
            ConfidenceHigh = metric.Confidence.High,
            ConfidenceNote = metric.Confidence.Note,
        }).ToList(),
        Regressions = comparison.Regressions.Select(MapRegression).ToList(),
        CriticalRegressions = comparison.CriticalRegressions.Select(MapRegression).ToList(),
        Warnings = comparison.Warnings.ToList(),
        Limitations = comparison.Limitations.ToList(),
    };

    private static ReportRegression MapRegression(RegressionEntry entry) => new()
    {
        Task = entry.Task,
        Critical = entry.Critical,
        Reasons = entry.Reasons.ToArray(),
    };

    private static ReportArtifacts BuildArtifacts(
        string fullDirectory,
        string relativeDirectory,
        string? summaryArtifactName,
        string? resultsArtifactName)
    {
        (string Name, bool AlwaysPresent)[] names =
        [
            ("summary.json", false),
            ("SUMMARY.md", false),
            ("comparison.json", false),
            ("COMPARISON.md", false),
            ("pricing-snapshot.json", false),
            ("evaluation-plan.json", false),
            ("batch-metadata.json", false),
            (ReportingConstants.RunStatusFileName, false),
            (ReportingConstants.ReportJsonFileName, true),
            (ReportingConstants.ReportMarkdownFileName, true),
        ];
        string normalizedBatchDirectory = EvalPath.Normalize(relativeDirectory);
        var files = names.Select(item => new ReportArtifactFile
        {
            Name = item.Name,
            Path = $"evals/results/{normalizedBatchDirectory}/{item.Name}",
            Present = item.AlwaysPresent || File.Exists(Path.Combine(fullDirectory, item.Name)),
        }).ToList();

        return new ReportArtifacts
        {
            BatchDirectory = $"evals/results/{normalizedBatchDirectory}",
            CompactArtifact = string.IsNullOrWhiteSpace(summaryArtifactName) ? null : summaryArtifactName.Trim(),
            ResultsArtifact = string.IsNullOrWhiteSpace(resultsArtifactName) ? null : resultsArtifactName.Trim(),
            Files = files,
        };
    }

    public static string BuildMarkdown(EvalsReport report)
    {
        static string Pct(double? value) =>
            value.HasValue ? (value.Value * 100.0).ToString("F1", CultureInfo.InvariantCulture) + "%" : "n/a";
        static string PctDelta(double? value) =>
            value.HasValue ? (value.Value * 100.0).ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + " pp" : "n/a";
        static string Usd(decimal? value) =>
            value.HasValue ? "$" + value.Value.ToString("F6", CultureInfo.InvariantCulture) : "unknown";
        static string Num(double? value, string format = "F2") =>
            value.HasValue ? value.Value.ToString(format, CultureInfo.InvariantCulture) : "n/a";
        static string Long(long? value) =>
            value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : "unknown";
        static string Bool(bool value) => value ? "yes" : "no";

        var md = new StringBuilder();
        md.AppendLine($"# Harbor Evals report: {report.Batch}").AppendLine();
        md.AppendLine($"Model: {report.Model ?? "unknown"}");
        md.AppendLine($"Provider: {report.Provider ?? "unknown"}");
        md.AppendLine($"Commit: {report.HarborCommit ?? "unknown"}");
        if (report.Profiles.Length > 0)
            md.AppendLine($"Profiles: {string.Join(", ", report.Profiles)}");
        if (!string.IsNullOrWhiteSpace(report.Suite))
            md.AppendLine($"Suite: {report.Suite}{(report.SuiteVersion.HasValue ? $" (v{report.SuiteVersion.Value})" : string.Empty)}");
        md.AppendLine($"Tasks: {report.TaskCount}");
        md.AppendLine($"Attempts per task: {report.AttemptsPerTask}");
        md.AppendLine($"Total attempts: {report.Attempts}");
        if (report.Paired)
            md.AppendLine($"Paired: {Bool(true)} (arms: {string.Join(", ", report.Arms)})");
        if (!string.IsNullOrWhiteSpace(report.Ordering))
            md.AppendLine($"Ordering: {report.Ordering}");
        if (report.Seed.HasValue)
            md.AppendLine($"Seed: {report.Seed.Value}");
        if (report.Workers.HasValue)
            md.AppendLine($"Workers: {report.Workers.Value}");
        md.AppendLine();

        md.AppendLine("## Batch metrics").AppendLine();
        md.AppendLine("| Area | Metric | Value |");
        md.AppendLine("|---|---|---|");
        md.AppendLine($"| Correctness | Solved | {report.Correctness.SolvedCount}/{report.Correctness.ValidAttempts} ({Pct(report.Correctness.SolvedShare)}) |");
        md.AppendLine($"| Correctness | Macro solved share | {Pct(report.Correctness.MacroSolvedShare)} |");
        md.AppendLine($"| Correctness | Pass@{report.Correctness.K} | {Pct(report.Correctness.PassAtK)} |");
        md.AppendLine($"| Correctness | Pass all {report.Correctness.K} | {Pct(report.Correctness.PassAllK)} |");
        md.AppendLine($"| Correctness | Constraint violation share | {Pct(report.Correctness.ConstraintViolationShare)} |");
        md.AppendLine($"| Correctness | Inconclusive share | {Pct(report.Correctness.InconclusiveShare)} |");
        md.AppendLine($"| Cost | Source | {report.Cost.Source} |");
        md.AppendLine($"| Cost | Coverage | {Pct(report.Cost.Coverage)} |");
        md.AppendLine($"| Cost | Estimated total | {Usd(report.Cost.EstimatedTotal)} |");
        md.AppendLine($"| Cost | Cost / attempt | {Usd(report.Cost.CostPerAttempt)} |");
        md.AppendLine($"| Cost | Cost / solved | {Usd(report.Cost.CostPerSolved)} |");
        md.AppendLine($"| Cost | Cost to first success | {Usd(report.Cost.CostToFirstSuccessMean)} mean |");
        md.AppendLine($"| Cost | Tasks without success | {report.Cost.TasksWithoutSuccessCount} ({Pct(report.Cost.TasksWithoutSuccessShare)}) |");
        md.AppendLine($"| Tokens | Uncached input | {Long(report.Tokens.InputUncached)} |");
        md.AppendLine($"| Tokens | Cache read | {Long(report.Tokens.InputCacheRead)} |");
        md.AppendLine($"| Tokens | Output | {Long(report.Tokens.Output)} |");
        md.AppendLine($"| Tokens | Cache hit rate | {Pct(report.Tokens.CacheHitRate)} |");
        md.AppendLine($"| Tokens | Coverage | {Pct(report.Tokens.Coverage)} |");
        md.AppendLine($"| Efficiency | LLM calls | {report.AgentEfficiency.LlmCalls} ({Num(report.AgentEfficiency.LlmCallsPerAttempt)} / attempt) |");
        md.AppendLine($"| Efficiency | Tool calls | {report.AgentEfficiency.ToolCalls} ({Num(report.AgentEfficiency.ToolCallsPerAttempt)} / attempt) |");
        md.AppendLine($"| Efficiency | Tool errors | {report.AgentEfficiency.ToolErrors} ({Num(report.AgentEfficiency.ToolErrorsPer100Calls)} / 100 calls) |");
        md.AppendLine($"| Efficiency | Non-policy errors | {report.AgentEfficiency.NonPolicyErrors} ({Num(report.AgentEfficiency.NonPolicyErrorsPer100Calls)} / 100 calls) |");
        md.AppendLine($"| Efficiency | Permission denies | {report.AgentEfficiency.PermissionDenies} ({Num(report.AgentEfficiency.PermissionDeniesPerAttempt)} / attempt) |");
        md.AppendLine($"| Efficiency | Edit failures / 100 edits | {Num(report.AgentEfficiency.EditFailuresPer100Edits)} |");
        md.AppendLine($"| Efficiency | Redundant reads / attempt | {Num(report.AgentEfficiency.RedundantReadsPerAttempt)} |");
        md.AppendLine($"| Efficiency | Recovery calls / attempt | {Num(report.AgentEfficiency.RecoveryCallsPerAttempt)} |");
        md.AppendLine($"| Efficiency | Output tokens / solved | {Num(report.AgentEfficiency.OutputTokensPerSolved)} |");
        md.AppendLine($"| Efficiency | Trace coverage | {Pct(report.AgentEfficiency.TraceCoverage)} |");
        md.AppendLine($"| Systems | Mean duration | {Num(report.Systems.MeanDurationS)} s |");
        md.AppendLine($"| Systems | Median duration | {Num(report.Systems.MedianDurationS)} s |");
        md.AppendLine($"| Systems | P90 duration | {Num(report.Systems.P90DurationS)} s |");
        md.AppendLine($"| Systems | P95 duration | {Num(report.Systems.P95DurationS)} s |");
        md.AppendLine($"| Systems | Time to first response | {Num(report.Systems.TimeToFirstResponseMs, "F1")} ms |");
        md.AppendLine($"| Systems | First call input tokens | {Num(report.Systems.FirstCallInputTokens, "F1")} |");
        md.AppendLine($"| Systems | Peak context tokens | {(report.Systems.PeakContextTokens?.ToString(CultureInfo.InvariantCulture) ?? "unknown")} |");
        md.AppendLine($"| Systems | Spill | {report.Systems.SpillFiles} file(s), {report.Systems.SpillBytes} byte(s) |");
        md.AppendLine($"| Systems | Compactions | {report.Systems.CompactionCount} |");
        md.AppendLine($"| Systems | Provider retries / errors | {report.Systems.ProviderRetries} / {report.Systems.ProviderErrors} |");
        md.AppendLine();

        if (report.RunStatus is not null)
        {
            RunStatusArtifact status = report.RunStatus;
            BudgetStatus budget = status.Budget;
            md.AppendLine("## Run status").AppendLine();
            md.AppendLine($"- Budget limits: max cost {Usd(budget.Limits.MaxEstimatedCostUsd)}, max attempts {budget.Limits.MaxAttempts?.ToString(CultureInfo.InvariantCulture) ?? "none"}, max duration {(budget.Limits.MaxDurationSeconds.HasValue ? budget.Limits.MaxDurationSeconds.Value + " s" : "none")}");
            md.AppendLine($"- Attempts executed: {budget.AttemptsExecuted}, skipped: {budget.AttemptsSkipped}");
            md.AppendLine($"- Estimated cost: {Usd(budget.EstimatedCostUsd)} (priced {budget.PricedAttempts}, unpriced {budget.UnpricedAttempts})");
            md.AppendLine($"- Elapsed: {Num(budget.ElapsedSeconds, "F3")} s");
            md.AppendLine($"- Stopped early: {Bool(budget.StoppedEarly)}{(string.IsNullOrWhiteSpace(budget.StopReason) ? string.Empty : " (" + budget.StopReason + ")")}");
            md.AppendLine($"- Timeout lane: {status.TimeoutLane}; verifier timeout policy: {status.VerifierTimeoutPolicy}");
            md.AppendLine($"- Infrastructure retry limit: {status.InfrastructureRetryLimit}; workers: {status.Workers}");
            foreach (string note in budget.Notes)
                md.AppendLine($"- Note: {note}");
            md.AppendLine();
        }

        if (report.Comparison is not null)
        {
            ReportComparison comparison = report.Comparison;
            md.AppendLine("## Comparison").AppendLine();
            md.AppendLine($"- Mode: {comparison.Mode}");
            md.AppendLine($"- Paired design: {Bool(comparison.PairedDesign)}; plan compared: {Bool(comparison.PlanCompared)}; pricing compared: {Bool(comparison.PricingCompared)}");
            md.AppendLine($"- Baseline batch: {comparison.BaselineBatch}");
            md.AppendLine($"- Treatment batch: {comparison.TreatmentBatch}");
            md.AppendLine($"- Pairs: complete {comparison.Coverage.CompletePairs}/{comparison.Coverage.ExpectedPairs} ({Pct(comparison.Coverage.PairCoverage)}), missing {comparison.Coverage.MissingPairs}, partial {comparison.Coverage.PartialPairs}");
            md.AppendLine($"- Coverage: cost B/T {Pct(comparison.Coverage.BaselineCostCoverage)}/{Pct(comparison.Coverage.TreatmentCostCoverage)}, usage {Pct(comparison.Coverage.BaselineUsageCoverage)}/{Pct(comparison.Coverage.TreatmentUsageCoverage)}, trace {Pct(comparison.Coverage.BaselineTraceCoverage)}/{Pct(comparison.Coverage.TreatmentTraceCoverage)}");
            md.AppendLine($"- Pair categories: both_solved {comparison.Categories.BothSolved}, baseline_only {comparison.Categories.BaselineOnlySolved}, treatment_only {comparison.Categories.TreatmentOnlySolved}, neither {comparison.Categories.NeitherSolved}, inconclusive {comparison.Categories.InconclusivePair}");
            md.AppendLine($"- Statistics: method {comparison.Statistics.Method}, resampling unit {comparison.Statistics.ResamplingUnit}, resamples {comparison.Statistics.Resamples?.ToString(CultureInfo.InvariantCulture) ?? "n/a"}, seed {comparison.Statistics.Seed?.ToString(CultureInfo.InvariantCulture) ?? "n/a"}, confidence {Pct(comparison.Statistics.ConfidenceLevel)}, task clusters {comparison.Statistics.TaskClusters?.ToString(CultureInfo.InvariantCulture) ?? "n/a"}, complete pairs {comparison.Statistics.CompletePairs?.ToString(CultureInfo.InvariantCulture) ?? "n/a"}");
            md.AppendLine();
            md.AppendLine("### Reliability").AppendLine();
            md.AppendLine($"- k: {comparison.Reliability.K}; task clusters: {comparison.Reliability.TaskCount}");
            md.AppendLine($"- Baseline valid tasks: {comparison.Reliability.Baseline.ValidTaskCount}, mixed outcomes: {comparison.Reliability.Baseline.MixedOutcomeTasks}");
            md.AppendLine($"- Treatment valid tasks: {comparison.Reliability.Treatment.ValidTaskCount}, mixed outcomes: {comparison.Reliability.Treatment.MixedOutcomeTasks}");
            md.AppendLine();
            md.AppendLine("| Reliability metric | Baseline | Treatment | Delta |");
            md.AppendLine("|---|---:|---:|---:|");
            md.AppendLine($"| Pass@{comparison.Reliability.K} | {Pct(comparison.Reliability.Baseline.PassAtK)} | {Pct(comparison.Reliability.Treatment.PassAtK)} | {PctDelta(comparison.Reliability.Delta.PassAtK)} |");
            md.AppendLine($"| Pass all {comparison.Reliability.K} | {Pct(comparison.Reliability.Baseline.PassAllK)} | {Pct(comparison.Reliability.Treatment.PassAllK)} | {PctDelta(comparison.Reliability.Delta.PassAllK)} |");
            md.AppendLine($"| Task consistency | {Pct(comparison.Reliability.Baseline.TaskConsistency)} | {Pct(comparison.Reliability.Treatment.TaskConsistency)} | {PctDelta(comparison.Reliability.Delta.TaskConsistency)} |");
            md.AppendLine();
            md.AppendLine("### Metric deltas").AppendLine();
            md.AppendLine("| Metric | Baseline | Treatment | Delta | Confidence |");
            md.AppendLine("|---|---:|---:|---:|---|");
            foreach (ReportMetricRow metric in comparison.Metrics)
            {
                md.AppendLine($"| {metric.Label} | {FormatMetricValue(metric, metric.Baseline)} | {FormatMetricValue(metric, metric.Treatment)} | {FormatMetricDelta(metric)} | {FormatConfidence(metric)} |");
            }

            md.AppendLine();
            md.AppendLine("### Regressions").AppendLine();
            if (comparison.CriticalRegressions.Count == 0 && comparison.Regressions.Count == 0)
                md.AppendLine("- none");
            foreach (ReportRegression entry in comparison.CriticalRegressions)
                md.AppendLine($"- CRITICAL {entry.Task}: {string.Join("; ", entry.Reasons)}");
            foreach (ReportRegression entry in comparison.Regressions.Where(entry => !entry.Critical))
                md.AppendLine($"- {entry.Task}: {string.Join("; ", entry.Reasons)}");
            if (comparison.Limitations.Count > 0)
            {
                md.AppendLine();
                md.AppendLine("### Limitations").AppendLine();
                foreach (string limitation in comparison.Limitations)
                    md.AppendLine($"- {limitation}");
            }

            md.AppendLine();
        }

        md.AppendLine("## Warnings").AppendLine();
        if (report.Warnings.Count == 0)
            md.AppendLine("- none");
        foreach (string warning in report.Warnings)
            md.AppendLine($"- {warning}");
        md.AppendLine();

        md.AppendLine("## Artifacts").AppendLine();
        if (!string.IsNullOrWhiteSpace(report.Artifacts.CompactArtifact))
            md.AppendLine($"- Compact summary artifact: `{report.Artifacts.CompactArtifact}` (batch summaries, reports, per-attempt `usage.json` and `trace-stats.json`)");
        if (!string.IsNullOrWhiteSpace(report.Artifacts.ResultsArtifact))
            md.AppendLine($"- Full results artifact: `{report.Artifacts.ResultsArtifact}` (`{report.Artifacts.BatchDirectory}/`, including traces, logs, workspaces and verifier outputs)");
        md.AppendLine($"- Batch directory: `{report.Artifacts.BatchDirectory}/`");
        md.AppendLine();
        md.AppendLine("| File | Path | Present |");
        md.AppendLine("|---|---|---|");
        foreach (ReportArtifactFile file in report.Artifacts.Files)
            md.AppendLine($"| {file.Name} | `{file.Path}` | {Bool(file.Present)} |");
        md.AppendLine();
        return md.ToString();
    }

    private static string FormatMetricValue(ReportMetricRow metric, double? value)
    {
        if (!value.HasValue)
            return "n/a";
        return metric.Unit switch
        {
            "ratio" => (value.Value * 100.0).ToString("F1", CultureInfo.InvariantCulture) + "%",
            "usd" => "$" + value.Value.ToString("F6", CultureInfo.InvariantCulture),
            "seconds" => value.Value.ToString("F2", CultureInfo.InvariantCulture) + " s",
            "milliseconds" => value.Value.ToString("F1", CultureInfo.InvariantCulture) + " ms",
            "tokens" or "count" or "bytes" => value.Value.ToString("F0", CultureInfo.InvariantCulture),
            _ => value.Value.ToString("G6", CultureInfo.InvariantCulture),
        };
    }

    private static string FormatMetricDelta(ReportMetricRow metric)
    {
        if (!metric.Delta.HasValue)
            return "n/a";
        double delta = metric.Delta.Value;
        return metric.Unit switch
        {
            "ratio" => (delta * 100.0).ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + " pp",
            "usd" => (delta >= 0 ? "+$" : "-$") + Math.Abs(delta).ToString("F6", CultureInfo.InvariantCulture),
            "seconds" => delta.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture) + " s",
            "milliseconds" => delta.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + " ms",
            "tokens" or "count" or "bytes" => delta.ToString("+0;-0;0", CultureInfo.InvariantCulture),
            _ => delta.ToString("+0.######;-0.######;0", CultureInfo.InvariantCulture),
        };
    }

    private static string FormatConfidence(ReportMetricRow metric)
    {
        if (metric.ConfidenceLow.HasValue && metric.ConfidenceHigh.HasValue)
        {
            string level = metric.ConfidenceLevel.HasValue
                ? (metric.ConfidenceLevel.Value * 100.0).ToString("F1", CultureInfo.InvariantCulture) + "%"
                : string.Empty;
            string interval = $"{metric.ConfidenceStatus} [{metric.ConfidenceLow.Value.ToString("G6", CultureInfo.InvariantCulture)}, {metric.ConfidenceHigh.Value.ToString("G6", CultureInfo.InvariantCulture)}]{level}";
            return string.IsNullOrWhiteSpace(metric.ConfidenceNote) ? interval : $"{interval} ({metric.ConfidenceNote})";
        }

        return string.IsNullOrWhiteSpace(metric.ConfidenceNote)
            ? metric.ConfidenceStatus
            : $"{metric.ConfidenceStatus} ({metric.ConfidenceNote})";
    }
}
