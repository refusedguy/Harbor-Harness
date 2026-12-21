using System.Globalization;
using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;

namespace Harbor.Evals.Comparison;

internal static class ComparisonReportWriter
{
    public static Result<ComparisonReport> Write(string outputDirectory, ComparisonReport report)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory))
            return Result.Failure<ComparisonReport>("Comparison output directory is empty.");
        if (report is null)
            return Result.Failure<ComparisonReport>("Comparison report is null.");

        try
        {
            Directory.CreateDirectory(outputDirectory);
            string json = JsonSerializer.Serialize(report, ArtifactJsonContext.Default.ComparisonReport);
            string markdown = BuildMarkdown(report);
            File.WriteAllText(Path.Combine(outputDirectory, ComparisonConstants.JsonFileName), json);
            File.WriteAllText(Path.Combine(outputDirectory, ComparisonConstants.MarkdownFileName), markdown);
            return Result.Success(report);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return Result.Failure<ComparisonReport>($"Cannot write comparison report: {ex.Message}");
        }
    }

    public static string BuildMarkdown(ComparisonReport report)
    {
        var md = new StringBuilder();
        md.AppendLine($"# Harbor Evals comparison: {report.Baseline.Batch} vs {report.Treatment.Batch}").AppendLine();
        md.AppendLine($"Mode: {report.Compatibility.Mode}");
        md.AppendLine($"Paired design: {(report.Compatibility.PairedDesign ? "yes" : "no")}");
        md.AppendLine($"Model: {report.Baseline.Model}");
        md.AppendLine($"Provider: {report.Baseline.Provider}");
        md.AppendLine($"Commit: {report.Baseline.HarborCommit ?? "unknown"}");
        md.AppendLine($"Baseline batch: {report.Baseline.Batch} (arm: {report.Baseline.SelectedArm}, attempts: {report.Baseline.SelectedAttempts})");
        md.AppendLine($"Treatment batch: {report.Treatment.Batch} (arm: {report.Treatment.SelectedArm}, attempts: {report.Treatment.SelectedAttempts})");
        md.AppendLine($"Plan compared: {(report.Compatibility.PlanCompared ? "yes" : "no")}");
        md.AppendLine($"Pricing compared: {(report.Compatibility.PricingCompared ? "yes" : "no")}");
        md.AppendLine($"Statistics method: {report.Statistics.Method}");
        if (!string.Equals(report.Statistics.ResamplingUnit, "none", StringComparison.Ordinal)
            && !string.Equals(report.Statistics.ResamplingUnit, "custom", StringComparison.Ordinal))
            md.AppendLine($"Resampling unit: {report.Statistics.ResamplingUnit}");
        if (report.Statistics.Resamples.HasValue)
            md.AppendLine($"Bootstrap resamples: {report.Statistics.Resamples.Value}");
        if (report.Statistics.Seed.HasValue)
            md.AppendLine($"Bootstrap seed: {report.Statistics.Seed.Value}");
        if (report.Statistics.ConfidenceLevel.HasValue)
            md.AppendLine($"Confidence level: {Pct(report.Statistics.ConfidenceLevel)}");
        if (report.Statistics.TaskClusters.HasValue)
            md.AppendLine($"Task clusters: {report.Statistics.TaskClusters.Value}");
        md.AppendLine();

        md.AppendLine("## Coverage").AppendLine();
        ComparisonCoverage coverage = report.Coverage;
        md.AppendLine($"- Expected pairs: {coverage.ExpectedPairs}");
        md.AppendLine($"- Complete pairs: {coverage.CompletePairs} ({Pct(coverage.PairCoverage)})");
        md.AppendLine($"- Missing pairs: {coverage.MissingPairs} (baseline {coverage.MissingBaselinePairs}, treatment {coverage.MissingTreatmentPairs}, both {coverage.MissingBothPairs})");
        md.AppendLine($"- Partial pairs: {coverage.PartialPairs} (baseline {coverage.PartialBaselinePairs}, treatment {coverage.PartialTreatmentPairs}, both {coverage.PartialBothPairs})");
        md.AppendLine($"- Inconclusive pairs: {report.Categories.InconclusivePair}");
        md.AppendLine($"- Baseline attempts: selected {coverage.BaselineSelectedAttempts}, complete {coverage.BaselineCompleteAttempts}");
        md.AppendLine($"- Treatment attempts: selected {coverage.TreatmentSelectedAttempts}, complete {coverage.TreatmentCompleteAttempts}");
        md.AppendLine($"- Cost coverage: baseline {Pct(coverage.BaselineCostCoverage)}, treatment {Pct(coverage.TreatmentCostCoverage)}");
        md.AppendLine($"- Usage coverage: baseline {Pct(coverage.BaselineUsageCoverage)}, treatment {Pct(coverage.TreatmentUsageCoverage)}");
        md.AppendLine($"- Trace coverage: baseline {Pct(coverage.BaselineTraceCoverage)}, treatment {Pct(coverage.TreatmentTraceCoverage)}");
        md.AppendLine($"- Metrics scope: {coverage.MetricsPairScope}");
        md.AppendLine();

        md.AppendLine("## Critical regressions").AppendLine();
        if (report.CriticalRegressions.Count == 0)
            md.AppendLine("- none");
        foreach (RegressionEntry entry in report.CriticalRegressions)
            md.AppendLine($"- {entry.Task}: {string.Join("; ", entry.Reasons)}");
        md.AppendLine();

        md.AppendLine("## Regressions").AppendLine();
        if (report.Regressions.Count == 0)
            md.AppendLine("- none");
        foreach (RegressionEntry entry in report.Regressions)
            md.AppendLine($"- {entry.Task}: {string.Join("; ", entry.Reasons)}");
        md.AppendLine();

        md.AppendLine("## Pair categories").AppendLine();
        md.AppendLine("| Category | Pairs |");
        md.AppendLine("|---|---:|");
        PairCategoryCounts categories = report.Categories;
        md.AppendLine($"| both_solved | {categories.BothSolved} |");
        md.AppendLine($"| baseline_only_solved | {categories.BaselineOnlySolved} |");
        md.AppendLine($"| treatment_only_solved | {categories.TreatmentOnlySolved} |");
        md.AppendLine($"| neither_solved | {categories.NeitherSolved} |");
        md.AppendLine($"| inconclusive_pair | {categories.InconclusivePair} |");
        md.AppendLine($"| missing_pair | {categories.MissingPair} |");
        md.AppendLine($"| partial_pair | {categories.PartialPair} |");
        md.AppendLine();

        md.AppendLine("## Metrics").AppendLine();
        md.AppendLine("| Metric | Baseline | Treatment | Delta | Confidence |");
        md.AppendLine("|---|---:|---:|---:|---|");
        foreach (MetricComparison metric in report.Metrics)
        {
            md.AppendLine($"| {metric.Label} | {FormatValue(metric, metric.Baseline)} | {FormatValue(metric, metric.Treatment)} | {FormatDelta(metric)} | {FormatConfidence(metric.Confidence)} |");
        }

        md.AppendLine();
        md.AppendLine("## Reliability").AppendLine();
        ReliabilityReport reliability = report.Reliability;
        md.AppendLine($"- Task clusters: {reliability.TaskCount}");
        md.AppendLine($"- k: {reliability.K}");
        md.AppendLine($"- Baseline valid tasks: {reliability.Baseline.ValidTaskCount}, mixed outcomes: {reliability.Baseline.MixedOutcomeTasks}");
        md.AppendLine($"- Treatment valid tasks: {reliability.Treatment.ValidTaskCount}, mixed outcomes: {reliability.Treatment.MixedOutcomeTasks}");
        md.AppendLine();
        md.AppendLine("| Reliability metric | Baseline | Treatment | Delta |");
        md.AppendLine("|---|---:|---:|---:|");
        md.AppendLine($"| Pass@{reliability.K} | {Pct(reliability.Baseline.PassAtK)} | {Pct(reliability.Treatment.PassAtK)} | {PctDelta(reliability.Delta.PassAtK)} |");
        md.AppendLine($"| Pass all {reliability.K} | {Pct(reliability.Baseline.PassAllK)} | {Pct(reliability.Treatment.PassAllK)} | {PctDelta(reliability.Delta.PassAllK)} |");
        md.AppendLine($"| Task consistency | {Pct(reliability.Baseline.TaskConsistency)} | {Pct(reliability.Treatment.TaskConsistency)} | {PctDelta(reliability.Delta.TaskConsistency)} |");
        md.AppendLine();
        md.AppendLine("## Tasks").AppendLine();
        md.AppendLine("| Task | Pairs | Missing | Partial | Solved B/T | Solved share delta | Cost delta | Output tokens delta | Non-policy delta | Denies delta | Edit failure rate delta | Median duration delta | Regression |");
        md.AppendLine("|---|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|---|");
        foreach (TaskComparison task in report.Tasks)
        {
            string regression = task.Regression
                ? (task.Critical ? "critical: " : "") + string.Join("; ", task.RegressionReasons)
                : "no";
            md.AppendLine($"| {task.Task} | {task.CompletePairs} | {task.MissingPairs} | {task.PartialPairs} | {task.Baseline.Solved}/{task.Treatment.Solved} | {Signed(task.Delta.SolvedShare, "ratio")} | {SignedDecimal(task.Delta.CostUsd, "usd")} | {SignedLong(task.Delta.OutputTokens)} | {SignedInt(task.Delta.NonPolicyErrors)} | {SignedInt(task.Delta.PermissionDenies)} | {Signed(task.Delta.EditFailureRate, "ratio")} | {Signed(task.Delta.MedianDurationS, "seconds")} | {regression} |");
        }

        md.AppendLine();
        md.AppendLine("## Incomplete and inconclusive pairs").AppendLine();
        var notablePairs = report.Pairs
            .Where(pair => pair.Status != "complete" || pair.Category == "inconclusive_pair")
            .ToList();
        if (notablePairs.Count == 0)
            md.AppendLine("- none");
        foreach (PairComparison pair in notablePairs)
            md.AppendLine($"- {pair.Task} {pair.PairId} attempt {pair.Attempt}: {pair.Status} ({pair.Category}), baseline={pair.BaselineOutcome ?? "missing"}, treatment={pair.TreatmentOutcome ?? "missing"}");

        md.AppendLine();
        md.AppendLine("## Warnings").AppendLine();
        foreach (string warning in report.Warnings)
            md.AppendLine($"- {warning}");
        md.AppendLine();
        md.AppendLine("## Limitations").AppendLine();
        foreach (string limitation in report.Limitations)
            md.AppendLine($"- {limitation}");
        md.AppendLine();
        return md.ToString();
    }

    private static string Pct(double? value) =>
        value.HasValue ? (value.Value * 100.0).ToString("F1", CultureInfo.InvariantCulture) + "%" : "n/a";

    private static string PctDelta(double? value) =>
        value.HasValue ? (value.Value * 100.0).ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + " pp" : "n/a";

    private static string FormatValue(MetricComparison metric, double? value)
    {
        if (!value.HasValue)
            return "n/a";
        return metric.Unit switch
        {
            "ratio" => Pct(value.Value),
            "usd" => "$" + value.Value.ToString("F6", CultureInfo.InvariantCulture),
            "seconds" => value.Value.ToString("F2", CultureInfo.InvariantCulture) + " s",
            "milliseconds" => value.Value.ToString("F1", CultureInfo.InvariantCulture) + " ms",
            "tokens" or "count" or "bytes" => value.Value.ToString("F0", CultureInfo.InvariantCulture),
            _ => value.Value.ToString("G6", CultureInfo.InvariantCulture),
        };
    }

    private static string FormatDelta(MetricComparison metric)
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

    private static string FormatConfidence(ConfidenceInfo confidence)
    {
        if (confidence.Low.HasValue && confidence.High.HasValue)
        {
            string level = confidence.Level.HasValue ? Pct(confidence.Level.Value) : "";
            string interval = $"{confidence.Status} [{confidence.Low.Value.ToString("G6", CultureInfo.InvariantCulture)}, {confidence.High.Value.ToString("G6", CultureInfo.InvariantCulture)}]{level}";
            return string.IsNullOrWhiteSpace(confidence.Note) ? interval : $"{interval} ({confidence.Note})";
        }

        return string.IsNullOrWhiteSpace(confidence.Note)
            ? confidence.Status
            : $"{confidence.Status} ({confidence.Note})";
    }

    private static string Signed(double? value, string unit)
    {
        if (!value.HasValue)
            return "n/a";
        return unit == "ratio"
            ? (value.Value * 100.0).ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + " pp"
            : value.Value.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture) + " s";
    }

    private static string SignedDecimal(decimal? value, string unit)
    {
        if (!value.HasValue)
            return "n/a";
        decimal delta = value.Value;
        return unit == "usd"
            ? (delta >= 0 ? "+$" : "-$") + Math.Abs(delta).ToString("F6", CultureInfo.InvariantCulture)
            : delta.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture);
    }

    private static string SignedLong(long? value) =>
        value.HasValue ? value.Value.ToString("+0;-0;0", CultureInfo.InvariantCulture) : "n/a";

    private static string SignedInt(int? value) =>
        value.HasValue ? value.Value.ToString("+0;-0;0", CultureInfo.InvariantCulture) : "n/a";
}
