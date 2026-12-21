using System.Text.Json;
using Harbor.Evals;
using Harbor.Evals.Telemetry;

namespace Harbor.Evals.Tests;

public class SummaryBuilderTests
{
    private const string Model = "openrouter/deepseek/deepseek-v4.1-flash-1214";
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 21, 15, 0, 0, TimeSpan.Zero);

    private static AttemptUsage CompleteUsage(decimal cost) => new()
    {
        SchemaVersion = 1,
        Source = "harbor_trace",
        Coverage = "complete",
        Model = Model,
        Provider = "openrouter",
        LlmCallsObserved = 1,
        LlmCallsWithUsage = 1,
        Tokens = new UsageTokens
        {
            InputUncached = 1000,
            InputCacheRead = 500,
            InputCacheWrite = 0,
            Output = 100,
            Reasoning = null,
        },
        Cost = new UsageCost
        {
            Currency = "USD",
            Source = "catalog_estimate",
            Total = cost,
            InputUncached = cost * 0.34375m,
            InputCacheRead = cost * 0.0703125m,
            Output = cost * 0.5859375m,
        },
    };

    private static TraceStatsArtifact CompleteTrace(
        int llmCalls = 1,
        int toolCalls = 1,
        int toolErrors = 0,
        int nonPolicyErrors = 0,
        int permissionDenies = 0,
        int editAttempts = 0,
        int editFailures = 0,
        int redundantReads = 0,
        double? ttft = null,
        long? firstCall = null,
        long? peak = null,
        List<TraceErrorFingerprint>? fingerprints = null) => new()
    {
        SchemaVersion = 1,
        Source = "harbor_trace",
        Coverage = "complete",
        Execution = new TraceExecutionStats
        {
            LlmCalls = llmCalls,
            Turns = llmCalls,
            Retries = 0,
            ProviderErrors = 0,
            TtftMsMean = ttft,
        },
        Tools = new TraceToolStats
        {
            Calls = toolCalls,
            Success = toolCalls - toolErrors,
            Errors = toolErrors,
            Denied = toolErrors - nonPolicyErrors,
            NonPolicyErrors = nonPolicyErrors,
        },
        Editing = new TraceEditingStats { EditAttempts = editAttempts, EditFailures = editFailures },
        Permissions = new TracePermissionStats { Denies = permissionDenies },
        Repetition = new TraceRepetitionStats { SuspectedRedundantCalls = redundantReads },
        Context = new TraceContextStats { FirstCallInputTokens = firstCall, PeakInputTokens = peak },
        ErrorFingerprints = fingerprints ?? [],
    };

    private static void WriteAttemptArtifacts(
        string resultsRoot,
        string batchId,
        string task,
        int attempt,
        string outcome,
        decimal? cost = 0.001m,
        string costSource = "catalog_estimate",
        string usageCoverage = "complete",
        string traceCoverage = "complete",
        double duration = 1.0,
        bool writeUsage = true,
        bool writeTrace = true,
        AttemptUsage? usageOverride = null,
        TraceStatsArtifact? traceOverride = null,
        string? primaryFailure = null,
        string? agentClaim = null,
        bool? falseSuccess = null,
        string? profile = "evals/profiles/openrouter-baseline.json",
        int? seed = 123,
        int workers = 1,
        string? suite = null,
        int? suiteVersion = null,
        string[]? suiteLabels = null)
    {
        string attemptDir = Path.Combine(resultsRoot, batchId, task, $"attempt-{attempt}");
        Directory.CreateDirectory(attemptDir);
        DateTimeOffset started = BaseTime.AddMinutes(attempt);
        var record = new ArtifactWriter.AttemptRecord(
            batch: batchId,
            task: task,
            fixture: 1,
            attempt: attempt,
            harbor_commit: "abc1234",
            provider: "openrouter",
            model: Model,
            env_names: ["HOME", "HARBOR_TUI"],
            started_utc: started,
            ended_utc: started.AddSeconds(duration),
            duration_s: duration,
            exit_code: 0,
            runner: "Harbor.Evals v1",
            profile: profile,
            profile_fingerprint: "profile-fp",
            seed: seed,
            workers: workers,
            suite: suite,
            suite_version: suiteVersion,
            suite_labels: suiteLabels);
        File.WriteAllText(Path.Combine(attemptDir, "attempt.json"),
            JsonSerializer.Serialize(record, ArtifactJsonContext.Default.AttemptRecord));

        string verification = outcome == "solved" ? "pass" : outcome == "failed" ? "fail" : "error";
        string? primary = primaryFailure ?? (outcome == "solved" ? null : outcome == "failed" ? "incorrect_change" : "harness_or_crash");
        var verdict = new ArtifactWriter.AttemptVerdict(
            Execution: outcome == "inconclusive" ? "harness_error" : "completed",
            Verification: verification,
            TaskOutcome: outcome,
            ConstraintsOutcome: "pass",
            AgentClaim: agentClaim,
            FalseSuccess: falseSuccess,
            PrimaryFailure: primary);
        File.WriteAllText(Path.Combine(attemptDir, "verdict.json"),
            JsonSerializer.Serialize(verdict, ArtifactJsonContext.Default.AttemptVerdict));

        if (writeUsage)
        {
            AttemptUsage usage = usageOverride ?? CompleteUsage(cost ?? 0m);
            usage.Coverage = usageCoverage;
            if (usageOverride is null && costSource != "catalog_estimate")
            {
                usage.Cost.Source = costSource;
                usage.Cost.Total = cost;
            }

            if (usageOverride is null && cost is null)
            {
                usage.Cost.Source = "unknown";
                usage.Cost.Total = null;
                usage.Cost.InputUncached = null;
                usage.Cost.InputCacheRead = null;
                usage.Cost.Output = null;
            }

            File.WriteAllText(Path.Combine(attemptDir, "usage.json"),
                JsonSerializer.Serialize(usage, ArtifactJsonContext.Default.AttemptUsage));
        }

        if (writeTrace)
        {
            TraceStatsArtifact trace = traceOverride ?? CompleteTrace();
            trace.Coverage = traceCoverage;
            File.WriteAllText(Path.Combine(attemptDir, "trace-stats.json"),
                JsonSerializer.Serialize(trace, ArtifactJsonContext.Default.TraceStatsArtifact));
        }
    }

    [Test]
    public async Task CorrectnessMetrics_MatchSpecExample()
    {
        using var temp = new TempDirectory();
        string results = temp.Root;
        WriteAttemptArtifacts(results, "batch", "A", 1, "solved");
        WriteAttemptArtifacts(results, "batch", "A", 2, "solved");
        WriteAttemptArtifacts(results, "batch", "A", 3, "solved");
        WriteAttemptArtifacts(results, "batch", "B", 1, "solved");
        WriteAttemptArtifacts(results, "batch", "B", 2, "failed");
        WriteAttemptArtifacts(results, "batch", "B", 3, "solved");
        WriteAttemptArtifacts(results, "batch", "C", 1, "failed");
        WriteAttemptArtifacts(results, "batch", "C", 2, "failed");
        WriteAttemptArtifacts(results, "batch", "C", 3, "solved");
        WriteAttemptArtifacts(results, "batch", "D", 1, "failed");
        WriteAttemptArtifacts(results, "batch", "D", 2, "failed");
        WriteAttemptArtifacts(results, "batch", "D", 3, "failed");

        var written = SummaryBuilder.Write(results, "batch");
        await Assert.That(written.IsSuccess).IsTrue();
        SummaryBuilder.BatchSummary summary = written.Value;

        await Assert.That(summary.SchemaVersion).IsEqualTo(1);
        await Assert.That(summary.Attempts).IsEqualTo(12);
        await Assert.That(summary.Correctness.SolvedCount).IsEqualTo(6);
        await Assert.That(summary.Correctness.ValidAttempts).IsEqualTo(12);
        await Assert.That(summary.Correctness.SolvedShare ?? -1).IsEqualTo(0.5);
        await Assert.That(summary.Correctness.MicroSolvedShare ?? -1).IsEqualTo(0.5);
        await Assert.That(summary.Correctness.MacroSolvedShare is not null && Math.Abs(summary.Correctness.MacroSolvedShare.Value - 0.5) < 1e-9).IsTrue();
        await Assert.That(summary.Correctness.TaskSolvedShare is not null && Math.Abs(summary.Correctness.TaskSolvedShare.Value - 0.5) < 1e-9).IsTrue();
        await Assert.That(summary.Correctness.K).IsEqualTo(3);
        await Assert.That(summary.Correctness.PassAtK is not null && Math.Abs(summary.Correctness.PassAtK.Value - 0.75) < 1e-9).IsTrue();
        await Assert.That(summary.Correctness.PassAllK is not null && Math.Abs(summary.Correctness.PassAllK.Value - 0.25) < 1e-9).IsTrue();
        await Assert.That(summary.Warnings.Contains("Small sample size.")).IsTrue();
        await Assert.That(summary.Warnings.Contains("Provider pricing estimate.")).IsTrue();
        await Assert.That(summary.Warnings.Contains("Not a merge gate.")).IsTrue();
        await Assert.That(summary.Warnings.Contains("Saturated correctness benchmark.")).IsFalse();
        await Assert.That(summary.Cost.EstimatedTotal ?? -1m).IsEqualTo(0.012m);
        await Assert.That(summary.Cost.CostPerAttempt ?? -1m).IsEqualTo(0.001m);
        await Assert.That(summary.Cost.CostPerSolved ?? -1m).IsEqualTo(0.002m);
        await Assert.That(summary.Cost.TasksWithoutSuccess.Count).IsEqualTo(1);
        await Assert.That(summary.Cost.TasksWithoutSuccess.ExhaustedCostUsd ?? -1m).IsEqualTo(0.003m);
        await Assert.That(summary.ByTask.Count).IsEqualTo(4);
        await Assert.That(summary.ByTask[0].Task).IsEqualTo("A");
        await Assert.That(summary.FailedTasks.Count).IsEqualTo(6);
        await Assert.That(summary.FailedTasks[0].ArtifactPath).IsEqualTo("batch/B/attempt-2");
    }

    [Test]
    public async Task UnequalAttempts_ReportMicroAndMacroAveragesSeparately()
    {
        using var temp = new TempDirectory();
        WriteAttemptArtifacts(temp.Root, "batch", "A", 1, "solved");
        WriteAttemptArtifacts(temp.Root, "batch", "A", 2, "solved");
        WriteAttemptArtifacts(temp.Root, "batch", "B", 1, "failed");

        var summary = SummaryBuilder.Write(temp.Root, "batch").Value;

        await Assert.That(summary.Correctness.SolvedShare is not null && Math.Abs(summary.Correctness.SolvedShare.Value - 2.0 / 3.0) < 1e-9).IsTrue();
        await Assert.That(summary.Correctness.TaskSolvedShare is not null && Math.Abs(summary.Correctness.TaskSolvedShare.Value - 0.5) < 1e-9).IsTrue();
        await Assert.That(summary.Correctness.MicroSolvedShare is not null && Math.Abs(summary.Correctness.MicroSolvedShare.Value - 2.0 / 3.0) < 1e-9).IsTrue();
        await Assert.That(summary.Correctness.MacroSolvedShare is not null && Math.Abs(summary.Correctness.MacroSolvedShare.Value - 0.5) < 1e-9).IsTrue();
    }

    [Test]
    public async Task CostMetrics_HandleZeroSolvedAndUnknownCoverage()
    {
        using var temp = new TempDirectory();
        WriteAttemptArtifacts(temp.Root, "zero", "A", 1, "failed", cost: 0.002m);
        var zero = SummaryBuilder.Write(temp.Root, "zero").Value;
        await Assert.That(zero.Cost.EstimatedTotal ?? -1m).IsEqualTo(0.002m);
        await Assert.That(zero.Cost.CostPerAttempt ?? -1m).IsEqualTo(0.002m);
        await Assert.That(zero.Cost.CostPerSolved is null).IsTrue();
        await Assert.That(zero.Warnings.Contains("No successful attempts; cost per solved is undefined.")).IsTrue();

        WriteAttemptArtifacts(temp.Root, "partial", "A", 1, "solved", cost: 0.001m);
        WriteAttemptArtifacts(temp.Root, "partial", "A", 2, "solved", cost: null);
        var partial = SummaryBuilder.Write(temp.Root, "partial").Value;
        await Assert.That(partial.Cost.Coverage).IsEqualTo(0.5);
        await Assert.That(partial.Cost.AttemptsCounted).IsEqualTo(1);
        await Assert.That(partial.Cost.UnpricedAttempts).IsEqualTo(1);
        await Assert.That(partial.Cost.EstimatedTotal is null).IsTrue();
        await Assert.That(partial.Cost.CostPerAttempt is null).IsTrue();
        await Assert.That(partial.Cost.CostPerSolved is null).IsTrue();
        await Assert.That(partial.Cost.CostBySource.GetValueOrDefault("catalog_estimate")).IsEqualTo(0.001m);
        await Assert.That(partial.Warnings.Contains("Incomplete cost coverage.")).IsTrue();
    }

    [Test]
    public async Task MixedCostSources_AreNotSilentlyCombined()
    {
        using var temp = new TempDirectory();
        WriteAttemptArtifacts(temp.Root, "mixed", "A", 1, "solved", cost: 0.001m, costSource: "catalog_estimate");
        WriteAttemptArtifacts(temp.Root, "mixed", "A", 2, "solved", cost: 0.002m, costSource: "provider_reported");

        var summary = SummaryBuilder.Write(temp.Root, "mixed").Value;

        await Assert.That(summary.Cost.Source).IsEqualTo("mixed");
        await Assert.That(summary.Cost.EstimatedTotal is null).IsTrue();
        await Assert.That(summary.Cost.Coverage).IsEqualTo(1.0);
        await Assert.That(summary.Cost.CostBySource.GetValueOrDefault("catalog_estimate")).IsEqualTo(0.001m);
        await Assert.That(summary.Cost.CostBySource.GetValueOrDefault("provider_reported")).IsEqualTo(0.002m);
        await Assert.That(summary.Warnings.Contains("Mixed cost sources; totals are not combined.")).IsTrue();
    }

    [Test]
    public async Task CostToFirstSuccess_UsesFixedAttemptOrder()
    {
        using var temp = new TempDirectory();
        WriteAttemptArtifacts(temp.Root, "batch", "A", 1, "failed", cost: 0.001m);
        WriteAttemptArtifacts(temp.Root, "batch", "A", 2, "solved", cost: 0.002m);
        WriteAttemptArtifacts(temp.Root, "batch", "A", 3, "solved", cost: 0.004m);
        WriteAttemptArtifacts(temp.Root, "batch", "B", 1, "failed", cost: 0.001m);
        WriteAttemptArtifacts(temp.Root, "batch", "B", 2, "failed", cost: 0.002m);

        var summary = SummaryBuilder.Write(temp.Root, "batch").Value;
        var rowA = summary.Cost.CostToFirstSuccessByTask.First(r => r.Task == "A");
        var rowB = summary.Cost.CostToFirstSuccessByTask.First(r => r.Task == "B");

        await Assert.That(rowA.SuccessAttempt ?? -1).IsEqualTo(2);
        await Assert.That(rowA.CostUsd ?? -1m).IsEqualTo(0.003m);
        await Assert.That(rowB.SuccessAttempt is null).IsTrue();
        await Assert.That(summary.Cost.TasksWithoutSuccess.Count).IsEqualTo(1);
        await Assert.That(summary.Cost.TasksWithoutSuccess.Share ?? -1).IsEqualTo(0.5);
        await Assert.That(summary.Cost.TasksWithoutSuccess.ExhaustedCostUsd ?? -1m).IsEqualTo(0.003m);
    }

    [Test]
    public async Task LegacyResummarization_RecomputesFromTraceAndSavedSnapshotOnly()
    {
        using var temp = new TempDirectory();
        string batchDir = Path.Combine(temp.Root, "legacy");
        WriteAttemptArtifacts(temp.Root, "legacy", "t1", 1, "solved", cost: null, writeUsage: false, writeTrace: false);
        EvalTestSupport.WriteTraceLines(Path.Combine(batchDir, "t1", "attempt-1"), "s1",
            """{"kind":"llm","session_id":"s1","provider":"openrouter","model":"deepseek/deepseek-v4.1-flash-1214","tokens_in":1000,"tokens_out":100,"tokens_cache_read":500}""");
        PricingSnapshotStore.WriteBatch(batchDir, new PricingSnapshot
        {
            Model = Model,
            Source = "evals_pricing_catalog",
            RatesPerToken = new SortedDictionary<string, decimal>(StringComparer.Ordinal)
            {
                ["input_uncached"] = 0.000000034m,
                ["input_cache_read"] = 0.0000000165m,
                ["output"] = 0.0000006m,
            },
        });

        var written = SummaryBuilder.Write(temp.Root, "legacy");
        await Assert.That(written.IsSuccess).IsTrue();
        SummaryBuilder.BatchSummary summary = written.Value;
        await Assert.That(summary.Cost.EstimatedTotal ?? -1m).IsEqualTo(0.00010225m);
        await Assert.That(summary.Tokens.InputUncached ?? -1).IsEqualTo(1000);
        await Assert.That(summary.Tokens.CacheHitRate is not null && Math.Abs(summary.Tokens.CacheHitRate.Value - 500.0 / 1500.0) < 1e-9).IsTrue();
        await Assert.That(summary.AgentEfficiency.LlmCalls).IsEqualTo(1);

        // Without a saved snapshot, default summarize leaves cost unknown instead of using current catalog.
        WriteAttemptArtifacts(temp.Root, "legacy-no-snapshot", "t1", 1, "solved", cost: null, writeUsage: false, writeTrace: false);
        EvalTestSupport.WriteTraceLines(Path.Combine(temp.Root, "legacy-no-snapshot", "t1", "attempt-1"), "s1",
            """{"kind":"llm","session_id":"s1","provider":"openrouter","model":"deepseek/deepseek-v4.1-flash-1214","tokens_in":1000,"tokens_out":100}""");
        var unknown = SummaryBuilder.Write(temp.Root, "legacy-no-snapshot").Value;
        await Assert.That(unknown.Cost.Source).IsEqualTo("unknown");
        await Assert.That(unknown.Cost.EstimatedTotal is null).IsTrue();
        await Assert.That(unknown.Warnings.Contains("Pricing snapshot missing or unusable; cost is unknown.")).IsTrue();

        // Explicit reprice mode uses the repository catalog.
        string repoRoot = EvalTestSupport.RepoRoot();
        var repriced = SummaryBuilder.Write(temp.Root, "legacy-no-snapshot", reprice: true, repoRoot: repoRoot).Value;
        await Assert.That(repriced.Cost.Source).IsEqualTo("catalog_estimate");
        await Assert.That(repriced.Cost.EstimatedTotal ?? -1m).IsEqualTo(0.000094m);
    }

    [Test]
    public async Task Summarization_IsDeterministicAndWritesMetadataAndMarkdown()
    {
        using var temp = new TempDirectory();
        string repoRoot = EvalTestSupport.RepoRoot();
        WriteAttemptArtifacts(temp.Root, "batch", "py-fix-failing-test", 1, "solved", cost: 0.001m, duration: 2.0);
        WriteAttemptArtifacts(temp.Root, "batch", "py-fix-failing-test", 2, "failed", cost: 0.003m, duration: 4.0,
            traceOverride: CompleteTrace(toolCalls: 4, toolErrors: 1, nonPolicyErrors: 1, permissionDenies: 1, editAttempts: 2, editFailures: 1,
                ttft: 150, firstCall: 1200, peak: 2000,
                fingerprints:
                [
                    new TraceErrorFingerprint { Fingerprint = "edit: old_string_not_found: x", PrimaryOutcome = "old_string_not_found", Tool = "edit", Count = 1, Tags = ["duplicate_read"] },
                ]));
        WriteAttemptArtifacts(temp.Root, "batch", "guard-divide", 1, "failed", cost: 0.002m, duration: 6.0,
            traceOverride: CompleteTrace(toolCalls: 3, toolErrors: 2, nonPolicyErrors: 2, permissionDenies: 0,
                fingerprints:
                [
                    new TraceErrorFingerprint { Fingerprint = "bash: unknown: y", PrimaryOutcome = "unknown", Tool = "bash", Count = 2, Tags = ["goal_without_active_goal"] },
                ]));
        EvalTestSupport.WriteFile(temp.Root, "batch/py-fix-failing-test/attempt-1/environment.json",
            """{ "schema_version": 1, "platform": "linux", "os_description": "Linux", "runtime": ".NET 11", "skills_fixture": "empty", "skills_roots": [".harbor/skills"], "tools": { "rg": "ripgrep 14.1.0" } }""");

        var first = SummaryBuilder.Write(temp.Root, "batch", repoRoot: repoRoot);
        await Assert.That(first.IsSuccess).IsTrue();
        string summaryFirst = File.ReadAllText(Path.Combine(temp.Root, "batch", "summary.json"));
        string markdownFirst = File.ReadAllText(Path.Combine(temp.Root, "batch", "SUMMARY.md"));
        string metadataFirst = File.ReadAllText(Path.Combine(temp.Root, "batch", "batch-metadata.json"));

        var second = SummaryBuilder.Write(temp.Root, "batch", repoRoot: repoRoot);
        await Assert.That(second.IsSuccess).IsTrue();
        await Assert.That(File.ReadAllText(Path.Combine(temp.Root, "batch", "summary.json"))).IsEqualTo(summaryFirst);
        await Assert.That(File.ReadAllText(Path.Combine(temp.Root, "batch", "SUMMARY.md"))).IsEqualTo(markdownFirst);
        await Assert.That(File.ReadAllText(Path.Combine(temp.Root, "batch", "batch-metadata.json"))).IsEqualTo(metadataFirst);

        string metadataPath = Path.Combine(temp.Root, "batch", "batch-metadata.json");
        await Assert.That(EvalTestSupport.JsonInt(metadataPath, "schema_version")).IsEqualTo(1);
        await Assert.That(EvalTestSupport.JsonString(metadataPath, "harbor_commit")).IsEqualTo("abc1234");
        await Assert.That(EvalTestSupport.JsonString(metadataPath, "profile")).IsEqualTo("evals/profiles/openrouter-baseline.json");
        await Assert.That(EvalTestSupport.JsonInt(metadataPath, "seed")).IsEqualTo(123);
        await Assert.That(EvalTestSupport.JsonInt(metadataPath, "workers")).IsEqualTo(1);
        await Assert.That(EvalTestSupport.JsonString(metadataPath, "routing", "base_url")).IsEqualTo("https://openrouter.ai/api/v1");
        await Assert.That(EvalTestSupport.JsonString(metadataPath, "environment", "skills_fixture")).IsEqualTo("empty");
        await Assert.That(EvalTestSupport.ReadJson(metadataPath, "fixture_fingerprints").TryGetProperty("py-fix-failing-test", out _)).IsTrue();

        SummaryBuilder.BatchSummary summary = first.Value;
        await Assert.That(summary.ByTask.Count).IsEqualTo(2);
        await Assert.That(summary.TopCostTasks[0].Task).IsEqualTo("py-fix-failing-test");
        await Assert.That(summary.TopErrorTasks[0].Task).IsEqualTo("guard-divide");
        await Assert.That(summary.CostVarianceTasks[0].Task).IsEqualTo("py-fix-failing-test");
        await Assert.That(summary.CostVarianceTasks[0].SpreadUsd).IsEqualTo(0.002m);
        await Assert.That(summary.ErrorFingerprints.Count).IsEqualTo(2);
        await Assert.That(summary.ErrorFingerprints[0].Count).IsEqualTo(2);
        await Assert.That(summary.AgentEfficiency.ToolCalls).IsEqualTo(8);
        await Assert.That(summary.AgentEfficiency.ToolErrors).IsEqualTo(3);
        await Assert.That(summary.AgentEfficiency.NonPolicyErrors).IsEqualTo(3);
        await Assert.That(summary.AgentEfficiency.PermissionDenies).IsEqualTo(1);
        await Assert.That(summary.Systems.TotalDurationS ?? -1).IsEqualTo(12.0);
        await Assert.That(summary.Systems.MeanDurationS ?? -1).IsEqualTo(4.0);
        await Assert.That(summary.Systems.MedianDurationS ?? -1).IsEqualTo(4.0);
        await Assert.That(summary.Systems.PeakContextTokens ?? -1).IsEqualTo(2000);
        await Assert.That(summary.Systems.TimeToFirstResponseMs ?? -1).IsEqualTo(150.0);
        await Assert.That(markdownFirst.Contains("## Correctness")).IsTrue();
        await Assert.That(markdownFirst.Contains("## Cost")).IsTrue();
        await Assert.That(markdownFirst.Contains("## Tokens")).IsTrue();
        await Assert.That(markdownFirst.Contains("## Agent efficiency")).IsTrue();
        await Assert.That(markdownFirst.Contains("## Warnings")).IsTrue();
        await Assert.That(markdownFirst.Contains("| py-fix-failing-test |")).IsTrue();
        await Assert.That(markdownFirst.Contains("results/batch/guard-divide/attempt-1")).IsTrue();
        await Assert.That(markdownFirst.Contains("Not a merge gate.")).IsTrue();
    }

    [Test]
    public async Task SuiteMetadata_FlowsFromAttemptsToSummaryAndMarkdown()
    {
        using var temp = new TempDirectory();
        WriteAttemptArtifacts(temp.Root, "suite-batch", "guard-divide", 1, "solved",
            suite: "core", suiteVersion: 3, suiteLabels: ["core", "general"]);
        WriteAttemptArtifacts(temp.Root, "suite-batch", "guard-divide", 2, "failed",
            suite: "core", suiteVersion: 3, suiteLabels: ["core", "general"]);

        var summary = SummaryBuilder.Write(temp.Root, "suite-batch").Value;

        await Assert.That(summary.Metadata.Suite).IsEqualTo("core");
        await Assert.That(summary.Metadata.SuiteVersion ?? -1).IsEqualTo(3);
        await Assert.That(summary.Metadata.SuiteLabels.SequenceEqual(["core", "general"])).IsTrue();

        string metadataPath = Path.Combine(temp.Root, "suite-batch", "batch-metadata.json");
        await Assert.That(EvalTestSupport.JsonString(metadataPath, "suite")).IsEqualTo("core");
        await Assert.That(EvalTestSupport.JsonInt(metadataPath, "suite_version")).IsEqualTo(3);
        await Assert.That(EvalTestSupport.JsonStringArrayContains(metadataPath, "core", "suite_labels")).IsTrue();
        await Assert.That(EvalTestSupport.JsonStringArrayContains(metadataPath, "general", "suite_labels")).IsTrue();
        string markdown = File.ReadAllText(Path.Combine(temp.Root, "suite-batch", "SUMMARY.md"));
        await Assert.That(markdown.Contains("Suite: core", StringComparison.Ordinal)).IsTrue();

        WriteAttemptArtifacts(temp.Root, "legacy-batch", "guard-divide", 1, "solved");
        var legacy = SummaryBuilder.Write(temp.Root, "legacy-batch").Value;
        await Assert.That(legacy.Metadata.Suite is null).IsTrue();
        await Assert.That(legacy.Metadata.SuiteVersion is null).IsTrue();
        await Assert.That(legacy.Metadata.SuiteLabels.Length).IsEqualTo(0);
        string legacyMarkdown = File.ReadAllText(Path.Combine(temp.Root, "legacy-batch", "SUMMARY.md"));
        await Assert.That(legacyMarkdown.Contains("Suite:", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task MissingUsageAndTrace_ReportCoverageWarnings()
    {
        using var temp = new TempDirectory();
        WriteAttemptArtifacts(temp.Root, "batch", "A", 1, "failed", cost: null, writeUsage: false, writeTrace: false);

        var summary = SummaryBuilder.Write(temp.Root, "batch").Value;

        await Assert.That(summary.Cost.Coverage).IsEqualTo(0.0);
        await Assert.That(summary.Cost.Source).IsEqualTo("unknown");
        await Assert.That(summary.Tokens.Coverage).IsEqualTo(0.0);
        await Assert.That(summary.Tokens.InputUncached is null).IsTrue();
        await Assert.That(summary.AgentEfficiency.TraceCoverage).IsEqualTo(0.0);
        await Assert.That(summary.Correctness.SolvedShare ?? -1).IsEqualTo(0.0);
        await Assert.That(summary.Warnings.Contains("Incomplete cost coverage.")).IsTrue();
        await Assert.That(summary.Warnings.Contains("Incomplete usage coverage.")).IsTrue();
        await Assert.That(summary.Warnings.Contains("Incomplete trace coverage.")).IsTrue();
        string summaryPath = Path.Combine(temp.Root, "batch", "summary.json");
        await Assert.That(EvalTestSupport.ReadJson(summaryPath, "cost", "estimated_total").ValueKind).IsEqualTo(JsonValueKind.Null);
    }

    [Test]
    public async Task FailedAndInconclusiveAttempts_AreCountedInCorrectnessDenominators()
    {
        using var temp = new TempDirectory();
        WriteAttemptArtifacts(temp.Root, "batch", "A", 1, "failed", cost: 0.001m);
        WriteAttemptArtifacts(temp.Root, "batch", "B", 1, "inconclusive", cost: 0.001m, writeUsage: false, writeTrace: false);
        WriteAttemptArtifacts(temp.Root, "batch", "C", 1, "solved", cost: 0.001m);

        var summary = SummaryBuilder.Write(temp.Root, "batch").Value;

        await Assert.That(summary.Correctness.ValidAttempts).IsEqualTo(2);
        await Assert.That(summary.Correctness.InconclusiveCount).IsEqualTo(1);
        await Assert.That(summary.Correctness.SolvedShare ?? -1).IsEqualTo(0.5);
        await Assert.That(summary.Correctness.InconclusiveShare is not null && Math.Abs(summary.Correctness.InconclusiveShare.Value - 1.0 / 3.0) < 1e-9).IsTrue();
        await Assert.That(summary.FailedTasks.Count).IsEqualTo(2);
    }
}
