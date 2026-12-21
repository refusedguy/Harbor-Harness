using System.Text.Json;
using Harbor.Evals;
using Harbor.Evals.Comparison;
using Harbor.Evals.Reporting;

namespace Harbor.Evals.Tests;

public class ReportingTests
{
    private const string Model = "openrouter/deepseek/deepseek-v4.1-flash-1214";

    private static void WriteSnapshot(string batchDir) => EvalTestSupport.WriteFile(batchDir, "pricing-snapshot.json",
        $$"""
        {
          "schema_version": 1,
          "currency": "USD",
          "model": "{{Model}}",
          "source": "evals_pricing_catalog",
          "rates_per_token": {
            "input_uncached": 0.000000034,
            "input_cache_read": 0.0000000165,
            "output": 0.0000006
          }
        }
        """);

    private static void WriteAttempt(
        string batchDir,
        string task,
        int attempt,
        string outcome,
        decimal cost = 0.001m,
        double duration = 2.0,
        string profile = "evals/profiles/baseline.json",
        string fingerprint = "fp-base")
    {
        string attemptDir = Path.Combine(batchDir, task, $"attempt-{attempt}");
        string verification = outcome == "solved" ? "pass" : outcome == "failed" ? "fail" : "error";
        string primaryFailure = outcome == "solved" ? "null" : "\"incorrect_change\"";
        EvalTestSupport.WriteFile(attemptDir, "attempt.json",
            $$"""
            {
              "batch": "{{Path.GetFileName(batchDir)}}",
              "task": "{{task}}",
              "fixture": 1,
              "attempt": {{attempt}},
              "harbor_commit": "abc1234",
              "provider": "openrouter",
              "model": "{{Model}}",
              "env_names": ["HOME", "HARBOR_TUI"],
              "started_utc": "2026-12-22T12:01:00Z",
              "ended_utc": "2026-12-22T12:01:02Z",
              "duration_s": {{duration.ToString(System.Globalization.CultureInfo.InvariantCulture)}},
              "exit_code": 0,
              "runner": "Harbor.Evals v1",
              "profile": "{{profile}}",
              "profile_fingerprint": "{{fingerprint}}",
              "seed": 12001,
              "workers": 1
            }
            """);
        EvalTestSupport.WriteFile(attemptDir, "verdict.json",
            $$"""
            {
              "Execution": "completed",
              "Verification": "{{verification}}",
              "TaskOutcome": "{{outcome}}",
              "ConstraintsOutcome": "pass",
              "AgentClaim": null,
              "FalseSuccess": null,
              "PrimaryFailure": {{primaryFailure}}
            }
            """);
        EvalTestSupport.WriteFile(attemptDir, "usage.json",
            $$"""
            {
              "schema_version": 1,
              "source": "harbor_trace",
              "coverage": "complete",
              "model": "{{Model}}",
              "provider": "openrouter",
              "llm_calls_observed": 2,
              "llm_calls_with_usage": 2,
              "tokens": {
                "input_uncached": 1000,
                "input_cache_read": 500,
                "input_cache_write": 0,
                "output": 100,
                "reasoning": null
              },
              "cost": {
                "currency": "USD",
                "source": "catalog_estimate",
                "total": {{cost.ToString(System.Globalization.CultureInfo.InvariantCulture)}},
                "input_uncached": 0.00034375,
                "input_cache_read": 0.0000703125,
                "output": 0.0005859375
              }
            }
            """);
        EvalTestSupport.WriteFile(attemptDir, "trace-stats.json",
            """
            {
              "schema_version": 1,
              "source": "harbor_trace",
              "coverage": "complete",
              "execution": { "llm_calls": 2, "turns": 2, "retries": 0, "provider_errors": 0, "ttft_ms_mean": 120.0 },
              "tools": { "calls": 2, "success": 2, "errors": 0, "denied": 0, "non_policy_errors": 0 },
              "editing": { "edit_attempts": 0, "edit_failures": 0 },
              "permissions": { "denies": 0 },
              "repetition": { "suspected_redundant_calls": 0 },
              "spill": { "files": 0, "bytes": 0 },
              "context": { "first_call_input_tokens": 900, "peak_input_tokens": 1500, "compactions": 0 },
              "recovery": { "repairs_attempted": 0 }
            }
            """);
    }

    private static RunStatusArtifact SampleRunStatus(bool stoppedEarly = false, string? stopReason = null) => new()
    {
        SchemaVersion = 1,
        Budget = new BudgetStatus
        {
            Limits = new BudgetLimits { MaxEstimatedCostUsd = 10m, MaxAttempts = 480, MaxDurationSeconds = 7200 },
            AttemptsExecuted = 2,
            AttemptsSkipped = 0,
            PricedAttempts = 2,
            UnpricedAttempts = 0,
            EstimatedCostUsd = 0.002m,
            ElapsedSeconds = 4.0,
            StoppedEarly = stoppedEarly,
            StopReason = stopReason,
            Notes = [],
        },
        TimeoutLane = TimeoutLanePolicy.Standard,
        VerifierTimeoutPolicy = "task_defined",
        InfrastructureRetryLimit = 1,
        Workers = 1,
    };

    [Test]
    public async Task Report_IncludesKeyMetricsWarningsRunStatusAndArtifactPathsDeterministically()
    {
        using var temp = new TempDirectory();
        string resultsRoot = Path.Combine(temp.Root, "results");
        string batchDir = Path.Combine(resultsRoot, "batch-a");
        WriteSnapshot(batchDir);
        WriteAttempt(batchDir, "task-a", 1, "solved", cost: 0.001m);
        WriteAttempt(batchDir, "task-b", 1, "failed", cost: 0.002m);
        EvalTestSupport.WriteFile(batchDir, ReportingConstants.RunStatusFileName,
            JsonSerializer.Serialize(SampleRunStatus(stoppedEarly: true, stopReason: BudgetStopReasons.MaxAttempts),
                ArtifactJsonContext.Default.RunStatusArtifact));
        var summarized = SummaryBuilder.Write(resultsRoot, "batch-a", repoRoot: EvalTestSupport.RepoRoot());
        await Assert.That(summarized.IsSuccess).IsTrue();

        var first = ReportBuilder.Write(batchDir, resultsRoot, "evals-summary-abc", "evals-results-abc");
        await Assert.That(first.IsSuccess).IsTrue();
        string firstJson = File.ReadAllText(Path.Combine(batchDir, ReportingConstants.ReportJsonFileName));
        string firstMarkdown = File.ReadAllText(Path.Combine(batchDir, ReportingConstants.ReportMarkdownFileName));
        var second = ReportBuilder.Write(batchDir, resultsRoot, "evals-summary-abc", "evals-results-abc");
        await Assert.That(second.IsSuccess).IsTrue();
        await Assert.That(File.ReadAllText(Path.Combine(batchDir, ReportingConstants.ReportJsonFileName))).IsEqualTo(firstJson);
        await Assert.That(File.ReadAllText(Path.Combine(batchDir, ReportingConstants.ReportMarkdownFileName))).IsEqualTo(firstMarkdown);

        string reportPath = Path.Combine(batchDir, ReportingConstants.ReportJsonFileName);
        await Assert.That(EvalTestSupport.JsonInt(reportPath, "schema_version")).IsEqualTo(1);
        await Assert.That(EvalTestSupport.JsonInt(reportPath, "correctness", "solved_count")).IsEqualTo(1);
        await Assert.That(EvalTestSupport.JsonInt(reportPath, "correctness", "failed_count")).IsEqualTo(1);
        await Assert.That(EvalTestSupport.JsonDouble(reportPath, "correctness", "solved_share")).IsEqualTo(0.5);
        await Assert.That(EvalTestSupport.JsonDouble(reportPath, "cost", "estimated_total")).IsEqualTo(0.003);
        await Assert.That(EvalTestSupport.JsonInt(reportPath, "tokens", "input_uncached")).IsEqualTo(2000);
        await Assert.That(EvalTestSupport.JsonInt(reportPath, "agent_efficiency", "llm_calls")).IsEqualTo(4);
        await Assert.That(EvalTestSupport.JsonInt(reportPath, "systems", "peak_context_tokens")).IsEqualTo(1500);
        await Assert.That(EvalTestSupport.JsonBool(reportPath, "run_status", "budget", "stopped_early")).IsTrue();
        await Assert.That(EvalTestSupport.JsonString(reportPath, "run_status", "budget", "stop_reason")).IsEqualTo("max_attempts");
        await Assert.That(EvalTestSupport.JsonString(reportPath, "run_status", "timeout_lane")).IsEqualTo("standard");
        await Assert.That(EvalTestSupport.JsonString(reportPath, "artifacts", "compact_artifact")).IsEqualTo("evals-summary-abc");
        await Assert.That(EvalTestSupport.JsonString(reportPath, "artifacts", "results_artifact")).IsEqualTo("evals-results-abc");
        await Assert.That(EvalTestSupport.JsonStringArrayContains(reportPath, "Not a merge gate.", "warnings")).IsTrue();
        await Assert.That(EvalTestSupport.JsonStringArrayContains(reportPath, "Small sample size.", "warnings")).IsTrue();
        await Assert.That(EvalTestSupport.JsonStringArrayContains(reportPath, "Run stopped early by budget policy: max_attempts.", "warnings")).IsTrue();
        await Assert.That(firstMarkdown.Contains("## Batch metrics", StringComparison.Ordinal)).IsTrue();
        await Assert.That(firstMarkdown.Contains("## Run status", StringComparison.Ordinal)).IsTrue();
        await Assert.That(firstMarkdown.Contains("## Artifacts", StringComparison.Ordinal)).IsTrue();
        await Assert.That(firstMarkdown.Contains("evals-summary-abc", StringComparison.Ordinal)).IsTrue();
        await Assert.That(firstMarkdown.Contains("evals-results-abc", StringComparison.Ordinal)).IsTrue();
        await Assert.That(firstMarkdown.Contains("`evals/results/batch-a/summary.json`", StringComparison.Ordinal)).IsTrue();
        await Assert.That(firstMarkdown.Contains("Stopped early: yes (max_attempts)", StringComparison.Ordinal)).IsTrue();
        await Assert.That(firstMarkdown.Contains("| Systems | P90 duration |", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task Report_WithComparison_IncludesReliabilityStatisticsRegressionsAndLimitations()
    {
        using var temp = new TempDirectory();
        string resultsRoot = Path.Combine(temp.Root, "results");
        string baselineDir = Path.Combine(resultsRoot, "baseline");
        string treatmentDir = Path.Combine(resultsRoot, "treatment");
        WriteSnapshot(baselineDir);
        WriteSnapshot(treatmentDir);
        WriteAttempt(baselineDir, "task-a", 1, "solved", cost: 0.004m, duration: 4.0,
            profile: "evals/profiles/baseline.json", fingerprint: "fp-base");
        WriteAttempt(baselineDir, "task-b", 1, "failed", cost: 0.002m, duration: 6.0,
            profile: "evals/profiles/baseline.json", fingerprint: "fp-base");
        WriteAttempt(treatmentDir, "task-a", 1, "failed", cost: 0.002m, duration: 2.0,
            profile: "evals/profiles/treatment.json", fingerprint: "fp-treat");
        WriteAttempt(treatmentDir, "task-b", 1, "solved", cost: 0.001m, duration: 3.0,
            profile: "evals/profiles/treatment.json", fingerprint: "fp-treat");
        await Assert.That(SummaryBuilder.Write(resultsRoot, "baseline", repoRoot: EvalTestSupport.RepoRoot()).IsSuccess).IsTrue();
        await Assert.That(SummaryBuilder.Write(resultsRoot, "treatment", repoRoot: EvalTestSupport.RepoRoot()).IsSuccess).IsTrue();

        var compared = BatchComparator.Compare(baselineDir, treatmentDir);
        await Assert.That(compared.IsSuccess).IsTrue();
        await Assert.That(ComparisonReportWriter.Write(treatmentDir, compared.Value).IsSuccess).IsTrue();

        var reported = ReportBuilder.Write(treatmentDir, resultsRoot);
        await Assert.That(reported.IsSuccess).IsTrue();
        string reportPath = Path.Combine(treatmentDir, ReportingConstants.ReportJsonFileName);
        string markdown = File.ReadAllText(Path.Combine(treatmentDir, ReportingConstants.ReportMarkdownFileName));

        await Assert.That(EvalTestSupport.JsonString(reportPath, "comparison", "mode")).IsEqualTo(ComparisonConstants.ModeSeparateBatches);
        await Assert.That(EvalTestSupport.JsonString(reportPath, "comparison", "statistics", "method")).IsEqualTo(ComparisonConstants.ConfidenceMethodTaskClusterBootstrap);
        await Assert.That(EvalTestSupport.JsonInt(reportPath, "comparison", "statistics", "seed")).IsEqualTo(12001);
        await Assert.That(EvalTestSupport.JsonInt(reportPath, "comparison", "statistics", "resamples")).IsEqualTo(2000);
        await Assert.That(EvalTestSupport.JsonInt(reportPath, "comparison", "coverage", "complete_pairs")).IsEqualTo(2);
        await Assert.That(EvalTestSupport.JsonInt(reportPath, "comparison", "categories", "baseline_only_solved")).IsEqualTo(1);
        await Assert.That(EvalTestSupport.JsonInt(reportPath, "comparison", "categories", "treatment_only_solved")).IsEqualTo(1);
        await Assert.That(EvalTestSupport.JsonDouble(reportPath, "comparison", "reliability", "baseline", "pass_at_k")).IsEqualTo(0.5);
        await Assert.That(EvalTestSupport.JsonDouble(reportPath, "comparison", "reliability", "treatment", "pass_at_k")).IsEqualTo(0.5);
        JsonElement metrics = EvalTestSupport.ReadJson(reportPath, "comparison", "metrics");
        await Assert.That(metrics.GetArrayLength() > 0).IsTrue();
        JsonElement regressions = EvalTestSupport.ReadJson(reportPath, "comparison", "regressions");
        await Assert.That(regressions.GetArrayLength() >= 1).IsTrue();
        await Assert.That(EvalTestSupport.ReadJson(reportPath, "artifacts", "files").EnumerateArray()
            .Any(item => item.GetProperty("name").GetString() == "comparison.json" && item.GetProperty("present").GetBoolean())).IsTrue();
        await Assert.That(markdown.Contains("## Comparison", StringComparison.Ordinal)).IsTrue();
        await Assert.That(markdown.Contains("### Reliability", StringComparison.Ordinal)).IsTrue();
        await Assert.That(markdown.Contains("### Metric deltas", StringComparison.Ordinal)).IsTrue();
        await Assert.That(markdown.Contains("task_cluster_bootstrap", StringComparison.Ordinal)).IsTrue();
        await Assert.That(markdown.Contains("### Limitations", StringComparison.Ordinal)).IsTrue();
        await Assert.That(markdown.Contains("- CRITICAL", StringComparison.Ordinal) || markdown.Contains("- task-a", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task ArtifactExporter_CopiesOnlyCompactFilesAndPreservesRelativeLayout()
    {
        using var temp = new TempDirectory();
        string batchDir = Path.Combine(temp.Root, "results", "batch-a");
        string outputDir = Path.Combine(temp.Root, "summary-out");
        foreach (string file in new[]
                 {
                     "summary.json", "SUMMARY.md", "comparison.json", "COMPARISON.md",
                     "pricing-snapshot.json", "evaluation-plan.json", "batch-metadata.json",
                     "run-status.json", "report.json", "REPORT.md",
                 })
            EvalTestSupport.WriteFile(batchDir, file, "{}");
        EvalTestSupport.WriteFile(batchDir, "task-a/attempt-1/usage.json", "{}");
        EvalTestSupport.WriteFile(batchDir, "task-a/attempt-1/trace-stats.json", "{}");
        EvalTestSupport.WriteFile(batchDir, "task-a/attempt-1/stdout.raw.log", "raw");
        EvalTestSupport.WriteFile(batchDir, "task-a/attempt-1/events.jsonl", "{}\n");
        EvalTestSupport.WriteFile(batchDir, "task-a/attempt-1/verification.json", "{}");
        EvalTestSupport.WriteFile(batchDir, "task-a/attempt-1/home/.harbor/traces/s.jsonl", "{}\n");
        EvalTestSupport.WriteFile(batchDir, "task-a/attempt-1/workspace/secret.txt", "raw workspace");
        EvalTestSupport.WriteFile(batchDir, ".infrastructure/incomplete/task-a_attempt-1/usage.json", "{}");

        var exported = ArtifactExporter.ExportSummary(batchDir, outputDir);
        await Assert.That(exported.IsSuccess).IsTrue();
        string[] copied = exported.Value.ToArray();
        await Assert.That(copied.Contains("summary.json")).IsTrue();
        await Assert.That(copied.Contains("comparison.json")).IsTrue();
        await Assert.That(copied.Contains("REPORT.md")).IsTrue();
        await Assert.That(copied.Contains("task-a/attempt-1/usage.json")).IsTrue();
        await Assert.That(copied.Contains("task-a/attempt-1/trace-stats.json")).IsTrue();
        await Assert.That(copied.Contains("task-a/attempt-1/stdout.raw.log")).IsFalse();
        await Assert.That(copied.Contains("task-a/attempt-1/home/.harbor/traces/s.jsonl")).IsFalse();
        await Assert.That(copied.Contains("task-a/attempt-1/workspace/secret.txt")).IsFalse();
        await Assert.That(copied.Any(path => path.Contains(".infrastructure", StringComparison.Ordinal))).IsFalse();
        await Assert.That(File.Exists(Path.Combine(outputDir, "task-a", "attempt-1", "usage.json"))).IsTrue();
        await Assert.That(File.Exists(Path.Combine(outputDir, "task-a", "attempt-1", "stdout.raw.log"))).IsFalse();
        await Assert.That(Directory.Exists(Path.Combine(outputDir, "task-a", "attempt-1", "home"))).IsFalse();

        var second = ArtifactExporter.ExportSummary(batchDir, outputDir);
        await Assert.That(second.IsSuccess).IsTrue();
        await Assert.That(second.Value.SequenceEqual(copied)).IsTrue();

        string missingSummary = Path.Combine(temp.Root, "results", "empty");
        Directory.CreateDirectory(missingSummary);
        await Assert.That(ArtifactExporter.ExportSummary(missingSummary, Path.Combine(temp.Root, "out2")).IsFailure).IsTrue();
    }

    [Test]
    public async Task CliReportAndExportSummary_WorkWithExplicitPathsAndRejectMissingBatch()
    {
        using var temp = new TempDirectory();
        string resultsRoot = Path.Combine(temp.Root, "results");
        string batchDir = Path.Combine(resultsRoot, "batch-cli");
        WriteSnapshot(batchDir);
        WriteAttempt(batchDir, "task-a", 1, "solved");
        await Assert.That(SummaryBuilder.Write(resultsRoot, "batch-cli", repoRoot: EvalTestSupport.RepoRoot()).IsSuccess).IsTrue();

        int reportExit = await Program.Main([
            "--report", batchDir,
            "--summary-artifact-name", "evals-summary-deadbeef",
            "--results-artifact-name", "evals-results-deadbeef",
        ]);
        await Assert.That(reportExit).IsEqualTo(0);
        await Assert.That(File.Exists(Path.Combine(batchDir, "report.json"))).IsTrue();
        await Assert.That(File.Exists(Path.Combine(batchDir, "REPORT.md"))).IsTrue();
        await Assert.That(EvalTestSupport.JsonString(Path.Combine(batchDir, "report.json"), "artifacts", "results_artifact")).IsEqualTo("evals-results-deadbeef");

        string outputDir = Path.Combine(temp.Root, "compact");
        int exportExit = await Program.Main(["--export-summary", batchDir, "--output", outputDir]);
        await Assert.That(exportExit).IsEqualTo(0);
        await Assert.That(File.Exists(Path.Combine(outputDir, "summary.json"))).IsTrue();
        await Assert.That(File.Exists(Path.Combine(outputDir, "report.json"))).IsTrue();
        await Assert.That(File.Exists(Path.Combine(outputDir, "task-a", "attempt-1", "usage.json"))).IsTrue();

        await Assert.That(await Program.Main(["--report", Path.Combine(temp.Root, "missing")])).IsEqualTo(1);
        await Assert.That(await Program.Main(["--export-summary", batchDir])).IsEqualTo(2);
        await Assert.That(await Program.Main(["--report"])).IsEqualTo(2);
    }

    [Test]
    public async Task SecretScanner_FindsPlantedSecretsAcrossArchiveWithoutExposingValues()
    {
        using var temp = new TempDirectory();
        string root = Path.Combine(temp.Root, "artifacts");
        string knownSecret = "sk-supersecret-1234567890";
        EvalTestSupport.WriteFile(root, "batch/attempt/stdout.raw.log", $"clean line\nleaked token {knownSecret}\n");
        EvalTestSupport.WriteFile(root, "batch/attempt/home/.harbor/traces/s.jsonl", """{"kind":"x","value":"ghp_abcdefghijklmnopqrstuvwxyz012345"}""" + "\n");
        EvalTestSupport.WriteFile(root, "batch/attempt/verifier.stderr.log", "clean\n");

        var scan = SecretScanner.ScanPath(root, [knownSecret]);
        await Assert.That(scan.IsSuccess).IsTrue();
        await Assert.That(scan.Value.FilesScanned).IsEqualTo(3);
        await Assert.That(scan.Value.Findings.Any(f => f.Path == "batch/attempt/stdout.raw.log" && f.Line == 2 && f.Kind == "known_env_secret")).IsTrue();
        await Assert.That(scan.Value.Findings.Any(f => f.Path == "batch/attempt/home/.harbor/traces/s.jsonl" && f.Kind == "github_token")).IsTrue();
        string rendered = string.Join("\n", scan.Value.Findings.Select(f => $"{f.Path}:{f.Line}:{f.Kind}"));
        await Assert.That(rendered.Contains(knownSecret, StringComparison.Ordinal)).IsFalse();
        await Assert.That(rendered.Contains("ghp_", StringComparison.Ordinal)).IsFalse();

        string cleanRoot = Path.Combine(temp.Root, "clean");
        EvalTestSupport.WriteFile(cleanRoot, "nested/file.txt", "no credentials here\n");
        var clean = SecretScanner.ScanPath(cleanRoot, [knownSecret]);
        await Assert.That(clean.IsSuccess).IsTrue();
        await Assert.That(clean.Value.Findings.Count).IsEqualTo(0);
        await Assert.That(clean.Value.FilesScanned).IsEqualTo(1);

        var missing = SecretScanner.ScanPath(Path.Combine(temp.Root, "missing"), [knownSecret]);
        await Assert.That(missing.IsFailure).IsTrue();
        await Assert.That(missing.Error.Contains(knownSecret, StringComparison.Ordinal)).IsFalse();
    }
}
