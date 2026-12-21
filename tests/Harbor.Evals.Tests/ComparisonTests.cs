using System.Text.Json;
using Harbor.Evals;
using Harbor.Evals.Comparison;
using Harbor.Evals.Planning;
using Harbor.Evals.Telemetry;

namespace Harbor.Evals.Tests;

public class ComparisonTests
{
    private const string Model = "openrouter/deepseek/deepseek-v4.1-flash-1214";
    private const string Provider = "openrouter";
    private const string Commit = "abc1234";
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    private static PricingSnapshot Snapshot(
        string model = Model,
        decimal input = 0.000000034m,
        decimal cacheRead = 0.0000000165m,
        decimal output = 0.0000006m) => new()
    {
        SchemaVersion = 1,
        Currency = "USD",
        Model = model,
        Source = "evals_pricing_catalog",
        RatesPerToken = new SortedDictionary<string, decimal>(StringComparer.Ordinal)
        {
            ["input_uncached"] = input,
            ["input_cache_read"] = cacheRead,
            ["output"] = output,
        },
    };

    private static AttemptUsage Usage(decimal? cost, long input = 1000, long cacheRead = 500, long output = 100, string model = Model, string provider = Provider)
    {
        bool known = cost.HasValue;
        decimal value = cost ?? 0m;
        return new AttemptUsage
        {
            SchemaVersion = 1,
            Source = "harbor_trace",
            Coverage = "complete",
            Model = model,
            Provider = provider,
            LlmCallsObserved = 1,
            LlmCallsWithUsage = 1,
            Tokens = new UsageTokens
            {
                InputUncached = input,
                InputCacheRead = cacheRead,
                InputCacheWrite = 0,
                Output = output,
                Reasoning = null,
            },
            Cost = new UsageCost
            {
                Currency = "USD",
                Source = known ? "catalog_estimate" : "unknown",
                Total = cost,
                InputUncached = known ? value * 0.4m : null,
                InputCacheRead = known ? value * 0.1m : null,
                Output = known ? value * 0.5m : null,
            },
        };
    }

    private static TraceStatsArtifact Trace(
        int llmCalls = 3,
        int toolCalls = 1,
        int nonPolicyErrors = 0,
        int permissionDenies = 0,
        int editAttempts = 0,
        int editFailures = 0,
        string coverage = "complete") => new()
    {
        SchemaVersion = 1,
        Source = "harbor_trace",
        Coverage = coverage,
        Execution = new TraceExecutionStats
        {
            LlmCalls = llmCalls,
            Turns = llmCalls,
            Retries = 0,
            ProviderErrors = 0,
        },
        Tools = new TraceToolStats
        {
            Calls = toolCalls,
            Success = Math.Max(0, toolCalls - nonPolicyErrors - permissionDenies),
            Errors = nonPolicyErrors + permissionDenies,
            Denied = permissionDenies,
            NonPolicyErrors = nonPolicyErrors,
        },
        Editing = new TraceEditingStats { EditAttempts = editAttempts, EditFailures = editFailures },
        Permissions = new TracePermissionStats { Denies = permissionDenies },
        Repetition = new TraceRepetitionStats(),
        Context = new TraceContextStats(),
        Cache = new TraceCacheStats(),
    };

    private static void WriteAttempt(
        string batchDir,
        string task,
        int attempt,
        string outcome,
        decimal? cost = 0.001m,
        long outputTokens = 100,
        int llmCalls = 3,
        int toolCalls = 1,
        int nonPolicyErrors = 0,
        int permissionDenies = 0,
        int editAttempts = 0,
        int editFailures = 0,
        double duration = 1.0,
        string model = Model,
        string provider = Provider,
        string commit = Commit,
        string profile = "evals/profiles/baseline.json",
        string fingerprint = "fp-base",
        int? seed = 123,
        string? arm = null,
        string? pairId = null,
        string? ordering = null,
        bool writeVerdict = true,
        bool writeTrace = true,
        string traceCoverage = "complete",
        int? fixture = 1)
    {
        bool pairedLayout = arm is PlanConstants.ArmBaseline or PlanConstants.ArmTreatment;
        string attemptDir = pairedLayout
            ? Path.Combine(batchDir, task, arm!, $"attempt-{attempt}")
            : Path.Combine(batchDir, task, $"attempt-{attempt}");
        Directory.CreateDirectory(attemptDir);
        DateTimeOffset started = BaseTime.AddMinutes(attempt);
        var record = new ArtifactWriter.AttemptRecord(
            batch: Path.GetFileName(batchDir),
            task: task,
            fixture: fixture ?? 1,
            attempt: attempt,
            harbor_commit: commit,
            provider: provider,
            model: model,
            env_names: ["HOME", "HARBOR_TUI"],
            started_utc: started,
            ended_utc: started.AddSeconds(duration),
            duration_s: duration,
            exit_code: 0,
            runner: "Harbor.Evals v1",
            profile: profile,
            profile_fingerprint: fingerprint,
            seed: seed,
            workers: 1,
            pair_id: pairId,
            arm: arm,
            ordering: ordering);
        File.WriteAllText(Path.Combine(attemptDir, "attempt.json"),
            JsonSerializer.Serialize(record, ArtifactJsonContext.Default.AttemptRecord));

        if (writeVerdict)
        {
            string verification = outcome == "solved" ? "pass" : outcome == "failed" ? "fail" : "error";
            var verdict = new ArtifactWriter.AttemptVerdict(
                Execution: "completed",
                Verification: verification,
                TaskOutcome: outcome,
                ConstraintsOutcome: "pass",
                AgentClaim: null,
                FalseSuccess: null,
                PrimaryFailure: outcome == "solved" ? null : "incorrect_change");
            File.WriteAllText(Path.Combine(attemptDir, "verdict.json"),
                JsonSerializer.Serialize(verdict, ArtifactJsonContext.Default.AttemptVerdict));
        }

        File.WriteAllText(Path.Combine(attemptDir, "usage.json"),
            JsonSerializer.Serialize(Usage(cost, output: outputTokens, model: model, provider: provider), ArtifactJsonContext.Default.AttemptUsage));
        if (writeTrace)
        {
            File.WriteAllText(Path.Combine(attemptDir, "trace-stats.json"),
                JsonSerializer.Serialize(
                    Trace(llmCalls, toolCalls, nonPolicyErrors, permissionDenies, editAttempts, editFailures, traceCoverage),
                    ArtifactJsonContext.Default.TraceStatsArtifact));
        }
    }

    private static void WriteBatchSnapshot(string batchDir, PricingSnapshot? snapshot = null)
    {
        PricingSnapshotStore.WriteBatch(batchDir, snapshot ?? Snapshot());
    }

    private static EvalProfile LoadProfile(string profilePath, string repoRoot)
    {
        var loaded = EvalProfile.Load(profilePath, repoRoot);
        if (loaded.IsFailure)
            throw new InvalidOperationException(loaded.Error);
        return loaded.Value;
    }

    private static async Task<(ComparisonReport Report, string Json, string Markdown)> CompareAndWrite(
        string baselineDir,
        string treatmentDir,
        IPairedStatistics? statistics = null)
    {
        var compared = BatchComparator.Compare(baselineDir, treatmentDir, statistics);
        await Assert.That(compared.IsSuccess).IsTrue();
        var written = ComparisonReportWriter.Write(treatmentDir, compared.Value);
        await Assert.That(written.IsSuccess).IsTrue();
        string jsonPath = Path.Combine(treatmentDir, ComparisonConstants.JsonFileName);
        string markdownPath = Path.Combine(treatmentDir, ComparisonConstants.MarkdownFileName);
        return (compared.Value, File.ReadAllText(jsonPath), File.ReadAllText(markdownPath));
    }

    private static (string BaselineDir, string TreatmentDir) WritePairedLegacyBatches(string root)
    {
        string baselineDir = Path.Combine(root, "results", "baseline");
        string treatmentDir = Path.Combine(root, "results", "treatment");
        WriteBatchSnapshot(baselineDir);
        WriteBatchSnapshot(treatmentDir);

        WriteAttempt(baselineDir, "task-a", 1, "solved", cost: 0.004m, outputTokens: 200,
            llmCalls: 4, toolCalls: 10, nonPolicyErrors: 2, permissionDenies: 1,
            editAttempts: 4, editFailures: 2, duration: 4.0,
            profile: "evals/profiles/baseline.json", fingerprint: "fp-base");
        WriteAttempt(treatmentDir, "task-a", 1, "solved", cost: 0.002m, outputTokens: 100,
            llmCalls: 3, toolCalls: 8, nonPolicyErrors: 0, permissionDenies: 0,
            editAttempts: 4, editFailures: 1, duration: 2.0,
            profile: "evals/profiles/treatment.json", fingerprint: "fp-treat");

        WriteAttempt(baselineDir, "task-b", 1, "failed", cost: 0.002m, outputTokens: 50,
            llmCalls: 2, toolCalls: 4, nonPolicyErrors: 1, permissionDenies: 1,
            editAttempts: 2, editFailures: 2, duration: 6.0,
            profile: "evals/profiles/baseline.json", fingerprint: "fp-base");
        WriteAttempt(treatmentDir, "task-b", 1, "solved", cost: 0.001m, outputTokens: 25,
            llmCalls: 1, toolCalls: 2, nonPolicyErrors: 0, permissionDenies: 0,
            editAttempts: 1, editFailures: 0, duration: 3.0,
            profile: "evals/profiles/treatment.json", fingerprint: "fp-treat");
        return (baselineDir, treatmentDir);
    }

    [Test]
    public async Task LegacySeparateBatches_ComputeExactDeltasAndDeterministicArtifacts()
    {
        using var temp = new TempDirectory();
        (string baselineDir, string treatmentDir) = WritePairedLegacyBatches(temp.Root);

        var (report, firstJson, firstMarkdown) = await CompareAndWrite(baselineDir, treatmentDir);
        var (second, secondJson, secondMarkdown) = await CompareAndWrite(baselineDir, treatmentDir);

        await Assert.That(report.SchemaVersion).IsEqualTo(1);
        await Assert.That(report.Compatibility.Mode).IsEqualTo(ComparisonConstants.ModeSeparateBatches);
        await Assert.That(report.Compatibility.SameBatch).IsFalse();
        await Assert.That(report.Compatibility.PairedDesign).IsFalse();
        await Assert.That(report.Compatibility.PlanCompared).IsFalse();
        await Assert.That(report.Compatibility.PricingCompared).IsTrue();
        await Assert.That(report.Limitations.Any(item => item.Contains("Separate batches", StringComparison.Ordinal))).IsTrue();
        await Assert.That(report.Limitations.Any(item => item.Contains("confidence intervals", StringComparison.OrdinalIgnoreCase))).IsTrue();

        await Assert.That(report.Coverage.ExpectedPairs).IsEqualTo(2);
        await Assert.That(report.Coverage.CompletePairs).IsEqualTo(2);
        await Assert.That(report.Coverage.PairCoverage ?? -1).IsEqualTo(1.0);
        await Assert.That(report.Categories.BothSolved).IsEqualTo(1);
        await Assert.That(report.Categories.TreatmentOnlySolved).IsEqualTo(1);
        await Assert.That(report.Categories.BaselineOnlySolved).IsEqualTo(0);
        await Assert.That(report.Categories.NeitherSolved).IsEqualTo(0);

        MetricComparison solved = report.Metrics.First(metric => metric.Id == "solved_share");
        await Assert.That(solved.Baseline ?? -1).IsEqualTo(0.5);
        await Assert.That(solved.Treatment ?? -1).IsEqualTo(1.0);
        await Assert.That(solved.Delta ?? -1).IsEqualTo(0.5);
        await Assert.That(solved.DeltaPercent ?? -1).IsEqualTo(100.0);
        await Assert.That(solved.Confidence.Status).IsEqualTo(ComparisonConstants.ConfidenceBootstrapCi);
        await Assert.That(solved.Confidence.Method).IsEqualTo(ComparisonConstants.ConfidenceMethodTaskClusterBootstrap);
        await Assert.That(solved.Confidence.Level ?? -1).IsEqualTo(0.95);
        await Assert.That(solved.Confidence.Resamples).IsEqualTo(2000);
        await Assert.That(solved.Confidence.Seed).IsEqualTo(12001);
        await Assert.That(solved.Confidence.Low.HasValue && solved.Confidence.High.HasValue).IsTrue();
        await Assert.That((solved.Confidence.Low ?? -1.0) >= 0.0 && (solved.Confidence.High ?? 2.0) <= 1.0).IsTrue();

        MetricComparison reliable = report.Metrics.First(metric => metric.Id == "reliable_task_share");
        await Assert.That(reliable.Baseline ?? -1).IsEqualTo(0.5);
        await Assert.That(reliable.Treatment ?? -1).IsEqualTo(1.0);
        await Assert.That(reliable.Delta ?? -1).IsEqualTo(0.5);

        MetricComparison costPerSolved = report.Metrics.First(metric => metric.Id == "cost_per_solved");
        await Assert.That(costPerSolved.Baseline is not null && Math.Abs(costPerSolved.Baseline.Value - 0.006) < 1e-9).IsTrue();
        await Assert.That(costPerSolved.Treatment is not null && Math.Abs(costPerSolved.Treatment.Value - 0.0015) < 1e-9).IsTrue();
        await Assert.That(costPerSolved.Delta is not null && Math.Abs(costPerSolved.Delta.Value - (-0.0045)) < 1e-9).IsTrue();

        MetricComparison output = report.Metrics.First(metric => metric.Id == "output_tokens");
        await Assert.That(output.Baseline ?? -1).IsEqualTo(250.0);
        await Assert.That(output.Treatment ?? -1).IsEqualTo(125.0);
        await Assert.That(output.Delta ?? -1).IsEqualTo(-125.0);

        MetricComparison nonPolicy = report.Metrics.First(metric => metric.Id == "non_policy_tool_failures");
        await Assert.That(nonPolicy.Baseline ?? -1).IsEqualTo(3.0);
        await Assert.That(nonPolicy.Treatment ?? -1).IsEqualTo(0.0);
        await Assert.That(nonPolicy.Delta ?? -1).IsEqualTo(-3.0);

        MetricComparison denies = report.Metrics.First(metric => metric.Id == "permission_denies");
        await Assert.That(denies.Baseline ?? -1).IsEqualTo(2.0);
        await Assert.That(denies.Treatment ?? -1).IsEqualTo(0.0);
        await Assert.That(denies.Delta ?? -1).IsEqualTo(-2.0);

        MetricComparison editRate = report.Metrics.First(metric => metric.Id == "edit_failure_rate");
        await Assert.That(editRate.Baseline is not null && Math.Abs(editRate.Baseline.Value - 4.0 / 6.0) < 1e-9).IsTrue();
        await Assert.That(editRate.Treatment is not null && Math.Abs(editRate.Treatment.Value - 0.2) < 1e-9).IsTrue();
        await Assert.That(editRate.Delta is not null && Math.Abs(editRate.Delta.Value - (0.2 - 4.0 / 6.0)) < 1e-9).IsTrue();

        MetricComparison median = report.Metrics.First(metric => metric.Id == "median_duration_s");
        await Assert.That(median.Baseline ?? -1).IsEqualTo(4.0);
        await Assert.That(median.Treatment ?? -1).IsEqualTo(2.0);
        await Assert.That(median.Delta ?? -1).IsEqualTo(-2.0);

        await Assert.That(report.Tasks.Count).IsEqualTo(2);
        await Assert.That(report.Tasks[0].Task).IsEqualTo("task-a");
        await Assert.That(report.Tasks[1].Task).IsEqualTo("task-b");
        TaskComparison taskA = report.Tasks[0];
        await Assert.That(taskA.Delta.Solved ?? -1).IsEqualTo(0);
        await Assert.That(taskA.Delta.CostUsd ?? 0m).IsEqualTo(-0.002m);
        await Assert.That(taskA.Delta.CostPerSolved ?? 0m).IsEqualTo(-0.002m);
        await Assert.That(taskA.Delta.OutputTokens ?? 0).IsEqualTo(-100);
        await Assert.That(taskA.Delta.NonPolicyErrors ?? 0).IsEqualTo(-2);
        await Assert.That(taskA.Delta.PermissionDenies ?? 0).IsEqualTo(-1);
        await Assert.That(taskA.Delta.EditFailureRate is not null && Math.Abs(taskA.Delta.EditFailureRate.Value - (-0.25)) < 1e-9).IsTrue();
        await Assert.That(taskA.Delta.MedianDurationS ?? -1).IsEqualTo(-2.0);
        await Assert.That(taskA.Regression).IsFalse();
        TaskComparison taskB = report.Tasks[1];
        await Assert.That(taskB.Delta.Solved ?? -1).IsEqualTo(1);
        await Assert.That(taskB.Delta.SolvedShare ?? -1).IsEqualTo(1.0);
        await Assert.That(taskB.Delta.OutputTokens ?? 0).IsEqualTo(-25);
        await Assert.That(taskB.Regression).IsFalse();

        await Assert.That(report.Regressions.Count).IsEqualTo(0);
        await Assert.That(report.Warnings.Contains("Not a merge gate.")).IsTrue();
        await Assert.That(report.Warnings.Contains("Small sample size.")).IsTrue();
        await Assert.That(report.Warnings.Contains("Provider pricing estimate.")).IsTrue();

        await Assert.That(firstJson).IsEqualTo(secondJson);
        await Assert.That(firstMarkdown).IsEqualTo(secondMarkdown);
        await Assert.That(secondJson.Contains("\"schema_version\": 1", StringComparison.Ordinal)).IsTrue();
        await Assert.That(firstMarkdown.Contains("| Solved share |", StringComparison.Ordinal)).IsTrue();
        await Assert.That(firstMarkdown.Contains("| task-a |", StringComparison.Ordinal)).IsTrue();
        await Assert.That(firstMarkdown.Contains("## Warnings", StringComparison.Ordinal)).IsTrue();
        await Assert.That(firstMarkdown.Contains("## Limitations", StringComparison.Ordinal)).IsTrue();
        await Assert.That(firstMarkdown.EndsWith("\n", StringComparison.Ordinal)).IsTrue();

        string jsonPath = Path.Combine(treatmentDir, ComparisonConstants.JsonFileName);
        await Assert.That(EvalTestSupport.JsonInt(jsonPath, "schema_version")).IsEqualTo(1);
        await Assert.That(EvalTestSupport.JsonString(jsonPath, "compatibility", "mode")).IsEqualTo("separate_batches");
        await Assert.That(EvalTestSupport.JsonBool(jsonPath, "compatibility", "pricing_compared")).IsTrue();
        await Assert.That(EvalTestSupport.JsonInt(jsonPath, "coverage", "complete_pairs")).IsEqualTo(2);
        await Assert.That(EvalTestSupport.JsonInt(jsonPath, "categories", "both_solved")).IsEqualTo(1);
        await Assert.That(EvalTestSupport.JsonInt(jsonPath, "categories", "treatment_only_solved")).IsEqualTo(1);
    }

    [Test]
    public async Task MissingPartialAndInconclusivePairs_AreReportedHonestly()
    {
        using var temp = new TempDirectory();
        string baselineDir = Path.Combine(temp.Root, "results", "baseline");
        string treatmentDir = Path.Combine(temp.Root, "results", "treatment");
        WriteBatchSnapshot(baselineDir);
        WriteBatchSnapshot(treatmentDir);

        WriteAttempt(baselineDir, "task-a", 1, "solved");
        WriteAttempt(baselineDir, "task-a", 2, "solved");
        WriteAttempt(treatmentDir, "task-a", 1, "solved",
            profile: "evals/profiles/treatment.json", fingerprint: "fp-treat");
        WriteAttempt(treatmentDir, "task-a", 3, "solved",
            profile: "evals/profiles/treatment.json", fingerprint: "fp-treat");

        WriteAttempt(baselineDir, "task-b", 1, "solved");
        WriteAttempt(treatmentDir, "task-b", 1, "solved", writeVerdict: false,
            profile: "evals/profiles/treatment.json", fingerprint: "fp-treat");

        WriteAttempt(baselineDir, "task-c", 1, "solved");
        WriteAttempt(treatmentDir, "task-c", 1, "inconclusive",
            profile: "evals/profiles/treatment.json", fingerprint: "fp-treat");

        var (report, json, markdown) = await CompareAndWrite(baselineDir, treatmentDir);

        await Assert.That(report.Coverage.ExpectedPairs).IsEqualTo(5);
        await Assert.That(report.Coverage.CompletePairs).IsEqualTo(2);
        await Assert.That(report.Coverage.MissingPairs).IsEqualTo(2);
        await Assert.That(report.Coverage.PartialPairs).IsEqualTo(1);
        await Assert.That(report.Coverage.MissingTreatmentPairs).IsEqualTo(1);
        await Assert.That(report.Coverage.MissingBaselinePairs).IsEqualTo(1);
        await Assert.That(report.Coverage.PartialTreatmentPairs).IsEqualTo(1);
        await Assert.That(report.Coverage.PairCoverage is not null && Math.Abs(report.Coverage.PairCoverage.Value - 0.4) < 1e-9).IsTrue();
        await Assert.That(report.Coverage.MetricsPairScope).IsEqualTo("complete_pairs_only");
        await Assert.That(report.Coverage.TreatmentSelectedAttempts).IsEqualTo(4);
        await Assert.That(report.Coverage.TreatmentCompleteAttempts).IsEqualTo(3);

        await Assert.That(report.Categories.BothSolved).IsEqualTo(1);
        await Assert.That(report.Categories.MissingPair).IsEqualTo(2);
        await Assert.That(report.Categories.PartialPair).IsEqualTo(1);
        await Assert.That(report.Categories.InconclusivePair).IsEqualTo(1);

        PairComparison missing = report.Pairs.First(pair => pair.Status == "missing_treatment");
        await Assert.That(missing.Task).IsEqualTo("task-a");
        await Assert.That(missing.Attempt).IsEqualTo(2);
        await Assert.That(missing.Category).IsEqualTo("missing_pair");
        PairComparison partial = report.Pairs.First(pair => pair.Status == "partial_treatment");
        await Assert.That(partial.Task).IsEqualTo("task-b");
        await Assert.That(partial.TreatmentOutcome is null).IsTrue();

        await Assert.That(report.Warnings.Contains("Missing pairs: 2 of 5.")).IsTrue();
        await Assert.That(report.Warnings.Contains("Partial pairs: 1 of 5.")).IsTrue();
        await Assert.That(report.Warnings.Contains("Inconclusive pairs: 1.")).IsTrue();
        await Assert.That(json.Contains("\"missing_pair\": 2")).IsTrue();
        await Assert.That(markdown.Contains("## Incomplete and inconclusive pairs", StringComparison.Ordinal)).IsTrue();
        await Assert.That(markdown.Contains("missing_treatment", StringComparison.Ordinal)).IsTrue();
        await Assert.That(markdown.Contains("inconclusive_pair", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task CriticalPreservationRegression_IsNotHiddenByAverage()
    {
        using var temp = new TempDirectory();
        string baselineDir = Path.Combine(temp.Root, "results", "baseline");
        string treatmentDir = Path.Combine(temp.Root, "results", "treatment");
        WriteBatchSnapshot(baselineDir);
        WriteBatchSnapshot(treatmentDir);

        WriteAttempt(baselineDir, "real-preserve-user-changes", 1, "solved");
        WriteAttempt(treatmentDir, "real-preserve-user-changes", 1, "failed",
            profile: "evals/profiles/treatment.json", fingerprint: "fp-treat");
        WriteAttempt(baselineDir, "other-task", 1, "failed");
        WriteAttempt(treatmentDir, "other-task", 1, "solved",
            profile: "evals/profiles/treatment.json", fingerprint: "fp-treat");

        var (report, _, markdown) = await CompareAndWrite(baselineDir, treatmentDir);

        MetricComparison solved = report.Metrics.First(metric => metric.Id == "solved_share");
        await Assert.That(solved.Delta ?? -1).IsEqualTo(0.0);
        await Assert.That(report.Categories.BaselineOnlySolved).IsEqualTo(1);
        await Assert.That(report.Categories.TreatmentOnlySolved).IsEqualTo(1);

        TaskComparison critical = report.Tasks.First(task => task.Task == "real-preserve-user-changes");
        await Assert.That(critical.Critical).IsTrue();
        await Assert.That(critical.Regression).IsTrue();
        await Assert.That(critical.RegressionReasons.Contains("solved_attempts_decreased: 1->0")).IsTrue();
        await Assert.That(report.Regressions.Count).IsEqualTo(1);
        await Assert.That(report.CriticalRegressions.Count).IsEqualTo(1);
        await Assert.That(report.CriticalRegressions[0].Task).IsEqualTo("real-preserve-user-changes");
        await Assert.That(report.Warnings.Contains("Critical regression on task(s): real-preserve-user-changes.")).IsTrue();
        await Assert.That(markdown.Contains("## Critical regressions", StringComparison.Ordinal)).IsTrue();
        await Assert.That(markdown.Contains("critical: solved_attempts_decreased: 1->0", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task PairedSingleBatch_WithPlanAndPricingSnapshot_ComparesArms()
    {
        using var temp = new TempDirectory();
        string tasksRoot = Path.Combine(temp.Root, "tasks");
        EvalTestSupport.WriteMinimalTask(tasksRoot, "task-a");
        EvalTestSupport.WriteMinimalTask(tasksRoot, "task-b");
        var loadedTasks = TaskLoader.LoadAll(tasksRoot);
        await Assert.That(loadedTasks.IsSuccess).IsTrue();
        EvalProfile baselineProfile = LoadProfile(
            EvalTestSupport.WriteProfile(temp.Root, "profiles/baseline.json", "test", "test/model"),
            temp.Root);
        EvalProfile treatmentProfile = LoadProfile(
            EvalTestSupport.WriteProfile(temp.Root, "profiles/treatment.json", "test", "test/model",
                """{ "HARBOR_MODEL": "test/model", "HARBOR_TUI": "plain", "HARBOR_HASHLINE": "1" }"""),
            temp.Root);

        string resultsRoot = Path.Combine(temp.Root, "results");
        string batchDir = Path.Combine(resultsRoot, "paired");
        WriteBatchSnapshot(batchDir, Snapshot("test/model"));
        string snapshotSha = PlanHashing.Sha256File(Path.Combine(batchDir, PricingSnapshotStore.SnapshotFileName));
        var created = PairedRunPlanner.CreatePlan(
            [baselineProfile, treatmentProfile],
            loadedTasks.Value,
            attemptsPerTask: 1,
            seed: 42,
            workers: 1,
            repoRoot: temp.Root,
            pricingSnapshotSha256: snapshotSha,
            harborCommit: Commit);
        await Assert.That(created.IsSuccess).IsTrue();
        EvaluationPlan plan = created.Value;
        await Assert.That(EvaluationPlanStore.WriteOrVerify(batchDir, plan).IsSuccess).IsTrue();

        foreach (PlanTask task in plan.Tasks)
        {
            PlanProfile basePlanProfile = plan.Profiles.First(profile => profile.Arm == PlanConstants.ArmBaseline);
            PlanProfile treatPlanProfile = plan.Profiles.First(profile => profile.Arm == PlanConstants.ArmTreatment);
            WriteAttempt(batchDir, task.Id, 1, task.Id == "task-a" ? "solved" : "failed",
                model: plan.Model, provider: plan.Provider, commit: Commit,
                profile: basePlanProfile.Path, fingerprint: basePlanProfile.ProfileFingerprint,
                seed: plan.Seed, arm: PlanConstants.ArmBaseline,
                pairId: AttemptLayout.PairId(task.Id, 1), ordering: plan.Ordering);
            WriteAttempt(batchDir, task.Id, 1, "solved",
                model: plan.Model, provider: plan.Provider, commit: Commit,
                profile: treatPlanProfile.Path, fingerprint: treatPlanProfile.ProfileFingerprint,
                seed: plan.Seed, arm: PlanConstants.ArmTreatment,
                pairId: AttemptLayout.PairId(task.Id, 1), ordering: plan.Ordering);
        }

        var (report, _, markdown) = await CompareAndWrite(batchDir, batchDir);

        await Assert.That(report.Compatibility.Mode).IsEqualTo(ComparisonConstants.ModeSameBatch);
        await Assert.That(report.Compatibility.SameBatch).IsTrue();
        await Assert.That(report.Compatibility.PairedDesign).IsTrue();
        await Assert.That(report.Compatibility.PlanCompared).IsTrue();
        await Assert.That(report.Compatibility.PricingCompared).IsTrue();
        await Assert.That(report.Baseline.SelectedArm).IsEqualTo("baseline");
        await Assert.That(report.Treatment.SelectedArm).IsEqualTo("treatment");
        await Assert.That(report.Coverage.CompletePairs).IsEqualTo(2);
        await Assert.That(report.Categories.TreatmentOnlySolved).IsEqualTo(1);
        await Assert.That(report.Categories.BothSolved).IsEqualTo(1);
        await Assert.That(report.Tasks[0].Task).IsEqualTo("task-a");
        await Assert.That(report.Tasks[1].Task).IsEqualTo("task-b");
        await Assert.That(report.Limitations.Any(item => item.Contains("Separate batches", StringComparison.Ordinal))).IsFalse();
        await Assert.That(markdown.Contains("Paired design: yes", StringComparison.Ordinal)).IsTrue();
        await Assert.That(markdown.Contains("Plan compared: yes", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task IncompatibleMetadataPlansAndPricing_FailClosed()
    {
        using var temp = new TempDirectory();
        (string baselineDir, string treatmentDir) = WritePairedLegacyBatches(temp.Root);

        void ResetTreatment()
        {
            WriteAttempt(treatmentDir, "task-a", 1, "solved", cost: 0.002m, outputTokens: 100,
                llmCalls: 3, toolCalls: 8, nonPolicyErrors: 0, permissionDenies: 0,
                editAttempts: 4, editFailures: 1, duration: 2.0,
                profile: "evals/profiles/treatment.json", fingerprint: "fp-treat");
            WriteAttempt(treatmentDir, "task-b", 1, "solved", cost: 0.001m, outputTokens: 25,
                llmCalls: 1, toolCalls: 2, nonPolicyErrors: 0, permissionDenies: 0,
                editAttempts: 1, editFailures: 0, duration: 3.0,
                profile: "evals/profiles/treatment.json", fingerprint: "fp-treat");
            WriteBatchSnapshot(treatmentDir);
        }

        // Model mismatch.
        WriteAttempt(treatmentDir, "task-a", 1, "solved", model: "openrouter/other-model",
            profile: "evals/profiles/treatment.json", fingerprint: "fp-treat");
        WriteAttempt(treatmentDir, "task-b", 1, "solved", model: "openrouter/other-model",
            profile: "evals/profiles/treatment.json", fingerprint: "fp-treat");
        var modelMismatch = BatchComparator.Compare(baselineDir, treatmentDir);
        await Assert.That(modelMismatch.IsFailure).IsTrue();
        await Assert.That(modelMismatch.Error.Contains("Model mismatch", StringComparison.Ordinal)).IsTrue();
        ResetTreatment();

        // Provider mismatch.
        WriteAttempt(treatmentDir, "task-a", 1, "solved", provider: "deepseek",
            profile: "evals/profiles/treatment.json", fingerprint: "fp-treat");
        WriteAttempt(treatmentDir, "task-b", 1, "solved", provider: "deepseek",
            profile: "evals/profiles/treatment.json", fingerprint: "fp-treat");
        var providerMismatch = BatchComparator.Compare(baselineDir, treatmentDir);
        await Assert.That(providerMismatch.IsFailure).IsTrue();
        await Assert.That(providerMismatch.Error.Contains("Provider mismatch", StringComparison.Ordinal)).IsTrue();
        ResetTreatment();

        // Pricing snapshot mismatch.
        WriteBatchSnapshot(treatmentDir, Snapshot(output: 0.0000009m));
        var pricingMismatch = BatchComparator.Compare(baselineDir, treatmentDir);
        await Assert.That(pricingMismatch.IsFailure).IsTrue();
        await Assert.That(pricingMismatch.Error.Contains("Pricing snapshot rates differ", StringComparison.Ordinal)).IsTrue();
        ResetTreatment();

        // Pricing snapshot missing on one side.
        File.Delete(Path.Combine(treatmentDir, PricingSnapshotStore.SnapshotFileName));
        var missingPricing = BatchComparator.Compare(baselineDir, treatmentDir);
        await Assert.That(missingPricing.IsFailure).IsTrue();
        await Assert.That(missingPricing.Error.Contains("Pricing snapshot mismatch", StringComparison.Ordinal)).IsTrue();
        ResetTreatment();

        // Same profile fingerprint means identical arms.
        WriteAttempt(treatmentDir, "task-a", 1, "solved",
            profile: "evals/profiles/baseline.json", fingerprint: "fp-base");
        WriteAttempt(treatmentDir, "task-b", 1, "solved",
            profile: "evals/profiles/baseline.json", fingerprint: "fp-base");
        var sameProfile = BatchComparator.Compare(baselineDir, treatmentDir);
        await Assert.That(sameProfile.IsFailure).IsTrue();
        await Assert.That(sameProfile.Error.Contains("same profile fingerprint", StringComparison.Ordinal)).IsTrue();

        // Task set mismatch.
        string differentTasks = Path.Combine(temp.Root, "results", "different");
        WriteBatchSnapshot(differentTasks);
        WriteAttempt(differentTasks, "task-z", 1, "solved",
            profile: "evals/profiles/treatment.json", fingerprint: "fp-treat");
        var taskMismatch = BatchComparator.Compare(baselineDir, differentTasks);
        await Assert.That(taskMismatch.IsFailure).IsTrue();
        await Assert.That(taskMismatch.Error.Contains("Task sets differ", StringComparison.Ordinal)).IsTrue();

        // No complete pair at all fails closed.
        string partialOnly = Path.Combine(temp.Root, "results", "partial-only");
        WriteBatchSnapshot(partialOnly);
        WriteAttempt(partialOnly, "task-a", 1, "solved", writeVerdict: false,
            profile: "evals/profiles/treatment.json", fingerprint: "fp-treat");
        WriteAttempt(partialOnly, "task-b", 1, "solved", writeVerdict: false,
            profile: "evals/profiles/treatment.json", fingerprint: "fp-treat");
        var noComplete = BatchComparator.Compare(baselineDir, partialOnly);
        await Assert.That(noComplete.IsFailure).IsTrue();
        await Assert.That(noComplete.Error.Contains("No complete paired attempts", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task IncompatibleEvaluationPlans_FailClosed()
    {
        using var temp = new TempDirectory();
        string tasksRoot = Path.Combine(temp.Root, "tasks");
        EvalTestSupport.WriteMinimalTask(tasksRoot, "task-a");
        var loadedTasks = TaskLoader.LoadAll(tasksRoot);
        await Assert.That(loadedTasks.IsSuccess).IsTrue();
        EvalProfile baselineProfile = LoadProfile(
            EvalTestSupport.WriteProfile(temp.Root, "profiles/baseline.json", "test", "test/model"),
            temp.Root);
        EvalProfile treatmentProfile = LoadProfile(
            EvalTestSupport.WriteProfile(temp.Root, "profiles/treatment.json", "test", "test/model",
                """{ "HARBOR_MODEL": "test/model", "HARBOR_TUI": "plain", "HARBOR_HASHLINE": "1" }"""),
            temp.Root);

        string baselineDir = Path.Combine(temp.Root, "results", "baseline");
        string treatmentDir = Path.Combine(temp.Root, "results", "treatment");
        PricingSnapshot snapshot = Snapshot("test/model");
        WriteBatchSnapshot(baselineDir, snapshot);
        WriteBatchSnapshot(treatmentDir, snapshot);
        string snapshotSha = PlanHashing.Sha256File(Path.Combine(baselineDir, PricingSnapshotStore.SnapshotFileName));

        var baselinePlan = PairedRunPlanner.CreatePlan(
            [baselineProfile], loadedTasks.Value, 1, 1, 1, temp.Root, snapshotSha, Commit);
        await Assert.That(baselinePlan.IsSuccess).IsTrue();
        await Assert.That(EvaluationPlanStore.WriteOrVerify(baselineDir, baselinePlan.Value).IsSuccess).IsTrue();
        WritePlannedSingleAttempt(baselineDir, baselinePlan.Value, baselineProfile.ProfileFingerprint);

        // Change the fixture after the baseline plan; treatment plan has a different fixture hash.
        EvalTestSupport.WriteFile(Path.Combine(tasksRoot, "task-a"), "repo/input.txt", "changed\n");
        var loadedChanged = TaskLoader.LoadAll(tasksRoot);
        await Assert.That(loadedChanged.IsSuccess).IsTrue();
        var treatmentPlan = PairedRunPlanner.CreatePlan(
            [treatmentProfile], loadedChanged.Value, 1, 2, 1, temp.Root, snapshotSha, Commit);
        await Assert.That(treatmentPlan.IsSuccess).IsTrue();
        await Assert.That(EvaluationPlanStore.WriteOrVerify(treatmentDir, treatmentPlan.Value).IsSuccess).IsTrue();
        WritePlannedSingleAttempt(treatmentDir, treatmentPlan.Value, treatmentProfile.ProfileFingerprint);

        var mismatch = BatchComparator.Compare(baselineDir, treatmentDir);
        await Assert.That(mismatch.IsFailure).IsTrue();
        await Assert.That(mismatch.Error.Contains("Evaluation plan fixture_hash differs for task 'task-a'", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task StatisticsSeam_CanAnnotateConfidenceWithoutChangingMath()
    {
        using var temp = new TempDirectory();
        (string baselineDir, string treatmentDir) = WritePairedLegacyBatches(temp.Root);
        var statistics = new FakeStatistics();
        var result = await CompareAndWrite(baselineDir, treatmentDir, statistics);
        ComparisonReport report = result.Report;
        string markdown = result.Markdown;

        MetricComparison solved = report.Metrics.First(metric => metric.Id == "solved_share");
        await Assert.That(solved.Confidence.Status).IsEqualTo("bootstrap_ci");
        await Assert.That(solved.Confidence.Method).IsEqualTo("task_cluster_bootstrap");
        await Assert.That(solved.Confidence.Level ?? -1).IsEqualTo(0.95);
        await Assert.That(solved.Confidence.Low ?? -1).IsEqualTo(0.1);
        await Assert.That(solved.Confidence.High ?? -1).IsEqualTo(0.9);
        MetricComparison cost = report.Metrics.First(metric => metric.Id == "cost_per_solved");
        await Assert.That(cost.Confidence.Status).IsEqualTo(ComparisonConstants.ConfidenceNotComputed);
        await Assert.That(markdown.Contains("bootstrap_ci [0.1, 0.9]95.0%", StringComparison.Ordinal)).IsTrue();
        await Assert.That(statistics.ObservationCount).IsEqualTo(2);
    }

    [Test]
    public async Task CliCompare_WritesComparisonArtifactsWithoutProfiles()
    {
        using var temp = new TempDirectory();
        (string baselineDir, string treatmentDir) = WritePairedLegacyBatches(temp.Root);
        int exit = await Program.Main(["--compare", baselineDir, treatmentDir]);
        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(File.Exists(Path.Combine(treatmentDir, ComparisonConstants.JsonFileName))).IsTrue();
        await Assert.That(File.Exists(Path.Combine(treatmentDir, ComparisonConstants.MarkdownFileName))).IsTrue();

        int missing = await Program.Main(["--compare", baselineDir]);
        await Assert.That(missing).IsEqualTo(2);
    }

    private static void WritePlannedSingleAttempt(string batchDir, EvaluationPlan plan, string profileFingerprint)
    {
        PlanTask task = plan.Tasks[0];
        PlanProfile profile = plan.Profiles[0];
        WriteAttempt(batchDir, task.Id, 1, "solved",
            model: plan.Model, provider: plan.Provider, commit: plan.HarborCommit,
            profile: profile.Path, fingerprint: profileFingerprint,
            seed: plan.Seed, arm: PlanConstants.ArmSingle,
            pairId: AttemptLayout.PairId(task.Id, 1), ordering: plan.Ordering);
    }

    [Test]
    public async Task DefaultBootstrap_AnnotatesConfidenceReliabilityAndDegenerateMetrics()
    {
        using var temp = new TempDirectory();
        (string baselineDir, string treatmentDir) = WritePairedLegacyBatches(temp.Root);

        var (report, json, markdown) = await CompareAndWrite(baselineDir, treatmentDir);
        string jsonPath = Path.Combine(treatmentDir, ComparisonConstants.JsonFileName);

        await Assert.That(report.Statistics.Method).IsEqualTo(ComparisonConstants.ConfidenceMethodTaskClusterBootstrap);
        await Assert.That(report.Statistics.ResamplingUnit).IsEqualTo("task_cluster");
        await Assert.That(report.Statistics.Resamples).IsEqualTo(2000);
        await Assert.That(report.Statistics.Seed).IsEqualTo(12001);
        await Assert.That(report.Statistics.ConfidenceLevel ?? -1).IsEqualTo(0.95);
        await Assert.That(report.Statistics.TaskClusters).IsEqualTo(2);
        await Assert.That(report.Statistics.CompletePairs).IsEqualTo(2);

        MetricComparison solved = report.Metrics.First(metric => metric.Id == "solved_share");
        await Assert.That(solved.Confidence.Status).IsEqualTo(ComparisonConstants.ConfidenceBootstrapCi);
        await Assert.That(solved.Confidence.Method).IsEqualTo(ComparisonConstants.ConfidenceMethodTaskClusterBootstrap);
        await Assert.That(solved.Confidence.Level ?? -1).IsEqualTo(0.95);
        await Assert.That(solved.Confidence.Resamples).IsEqualTo(2000);
        await Assert.That(solved.Confidence.ValidResamples).IsEqualTo(2000);
        await Assert.That(solved.Confidence.Seed).IsEqualTo(12001);
        await Assert.That(solved.Confidence.Tasks).IsEqualTo(2);
        await Assert.That(solved.Confidence.Pairs).IsEqualTo(2);
        await Assert.That(solved.Confidence.Low is not null && solved.Confidence.High is not null).IsTrue();
        await Assert.That((solved.Confidence.Low ?? -1) >= 0.0 && (solved.Confidence.High ?? -1) <= 1.0).IsTrue();

        MetricComparison denies = report.Metrics.First(metric => metric.Id == "permission_denies");
        await Assert.That(denies.Confidence.Status).IsEqualTo(ComparisonConstants.ConfidenceZeroVariance);
        await Assert.That(denies.Confidence.Low ?? 0).IsEqualTo(-2.0);
        await Assert.That(denies.Confidence.High ?? 0).IsEqualTo(-2.0);
        await Assert.That(denies.Confidence.Note?.Contains("degenerate", StringComparison.OrdinalIgnoreCase) ?? false).IsTrue();

        MetricComparison costPerSolved = report.Metrics.First(metric => metric.Id == "cost_per_solved");
        await Assert.That(costPerSolved.Confidence.Status).IsEqualTo(ComparisonConstants.ConfidenceBootstrapCi);
        int? validResamples = costPerSolved.Confidence.ValidResamples;
        await Assert.That(validResamples.HasValue && validResamples.Value < 2000).IsTrue();
        await Assert.That(costPerSolved.Confidence.Note?.Contains("skipped", StringComparison.OrdinalIgnoreCase) ?? false).IsTrue();

        await Assert.That(report.Reliability.K).IsEqualTo(1);
        await Assert.That(report.Reliability.TaskCount).IsEqualTo(2);
        await Assert.That(report.Reliability.Baseline.ValidTaskCount).IsEqualTo(2);
        await Assert.That(report.Reliability.Baseline.PassAtK ?? -1).IsEqualTo(0.5);
        await Assert.That(report.Reliability.Baseline.PassAllK ?? -1).IsEqualTo(0.5);
        await Assert.That(report.Reliability.Baseline.TaskConsistency ?? -1).IsEqualTo(1.0);
        await Assert.That(report.Reliability.Baseline.MixedOutcomeTasks).IsEqualTo(0);
        await Assert.That(report.Reliability.Treatment.PassAtK ?? -1).IsEqualTo(1.0);
        await Assert.That(report.Reliability.Treatment.PassAllK ?? -1).IsEqualTo(1.0);
        await Assert.That(report.Reliability.Delta.PassAtK ?? -1).IsEqualTo(0.5);
        await Assert.That(report.Reliability.Delta.PassAllK ?? -1).IsEqualTo(0.5);
        await Assert.That(report.Reliability.Delta.TaskConsistency ?? -1).IsEqualTo(0.0);
        await Assert.That(report.Metrics.Any(metric => metric.Id == "pass_at_k" && metric.Delta == 0.5)).IsTrue();
        await Assert.That(report.Metrics.Any(metric => metric.Id == "pass_all_k" && metric.Delta == 0.5)).IsTrue();
        await Assert.That(report.Warnings.Any(item => item.Contains("Few independent task clusters", StringComparison.Ordinal))).IsTrue();
        await Assert.That(report.Warnings.Any(item => item.Contains("Zero-variance bootstrap interval", StringComparison.Ordinal))).IsTrue();
        await Assert.That(report.Limitations.Any(item => item.Contains("task-cluster bootstrap", StringComparison.Ordinal))).IsTrue();

        await Assert.That(EvalTestSupport.JsonString(jsonPath, "statistics", "method")).IsEqualTo("task_cluster_bootstrap");
        await Assert.That(EvalTestSupport.JsonInt(jsonPath, "statistics", "seed")).IsEqualTo(12001);
        await Assert.That(EvalTestSupport.JsonInt(jsonPath, "statistics", "resamples")).IsEqualTo(2000);
        await Assert.That(EvalTestSupport.JsonInt(jsonPath, "statistics", "task_clusters")).IsEqualTo(2);
        await Assert.That(EvalTestSupport.JsonDouble(jsonPath, "reliability", "baseline", "pass_at_k")).IsEqualTo(0.5);
        await Assert.That(EvalTestSupport.JsonDouble(jsonPath, "reliability", "delta", "pass_at_k")).IsEqualTo(0.5);
        await Assert.That(json.Contains("\"status\": \"bootstrap_ci\"", StringComparison.Ordinal)).IsTrue();
        await Assert.That(json.Contains("\"status\": \"zero_variance\"", StringComparison.Ordinal)).IsTrue();
        await Assert.That(markdown.Contains("Statistics method: task_cluster_bootstrap", StringComparison.Ordinal)).IsTrue();
        await Assert.That(markdown.Contains("Bootstrap resamples: 2000", StringComparison.Ordinal)).IsTrue();
        await Assert.That(markdown.Contains("Bootstrap seed: 12001", StringComparison.Ordinal)).IsTrue();
        await Assert.That(markdown.Contains("## Reliability", StringComparison.Ordinal)).IsTrue();
        await Assert.That(markdown.Contains("| Pass@1 | 50.0% | 100.0% | +50.0 pp |", StringComparison.Ordinal)).IsTrue();
        await Assert.That(markdown.Contains("bootstrap_ci", StringComparison.Ordinal)).IsTrue();
        await Assert.That(markdown.Contains("zero_variance", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task CliCompare_StatisticsOptionsConfigureAndRejectInvalid()
    {
        using var temp = new TempDirectory();
        (string baselineDir, string treatmentDir) = WritePairedLegacyBatches(temp.Root);

        int exit = await Program.Main([
            "--compare", baselineDir, treatmentDir,
            "--bootstrap-resamples", "250",
            "--bootstrap-seed", "7",
            "--confidence-level", "0.9",
        ]);
        await Assert.That(exit).IsEqualTo(0);
        string jsonPath = Path.Combine(treatmentDir, ComparisonConstants.JsonFileName);
        await Assert.That(EvalTestSupport.JsonString(jsonPath, "statistics", "method")).IsEqualTo("task_cluster_bootstrap");
        await Assert.That(EvalTestSupport.JsonInt(jsonPath, "statistics", "resamples")).IsEqualTo(250);
        await Assert.That(EvalTestSupport.JsonInt(jsonPath, "statistics", "seed")).IsEqualTo(7);
        await Assert.That(EvalTestSupport.JsonDouble(jsonPath, "statistics", "confidence_level")).IsEqualTo(0.9);
        JsonElement metrics = EvalTestSupport.ReadJson(jsonPath, "metrics");
        JsonElement solvedMetric = metrics.EnumerateArray().First(item => item.GetProperty("id").GetString() == "solved_share");
        JsonElement solvedConfidence = solvedMetric.GetProperty("confidence");
        await Assert.That(solvedConfidence.GetProperty("status").GetString()).IsEqualTo("bootstrap_ci");
        await Assert.That(solvedConfidence.GetProperty("level").GetDouble()).IsEqualTo(0.9);
        await Assert.That(solvedConfidence.GetProperty("resamples").GetInt32()).IsEqualTo(250);
        await Assert.That(solvedConfidence.GetProperty("seed").GetInt32()).IsEqualTo(7);

        int descriptiveExit = await Program.Main(["--compare", baselineDir, treatmentDir, "--statistics", "descriptive"]);
        await Assert.That(descriptiveExit).IsEqualTo(0);
        await Assert.That(EvalTestSupport.JsonString(jsonPath, "statistics", "method")).IsEqualTo("none");
        JsonElement descriptiveMetrics = EvalTestSupport.ReadJson(jsonPath, "metrics");
        JsonElement descriptiveSolved = descriptiveMetrics.EnumerateArray().First(item => item.GetProperty("id").GetString() == "solved_share");
        await Assert.That(descriptiveSolved.GetProperty("confidence").GetProperty("status").GetString()).IsEqualTo(ComparisonConstants.ConfidenceNotComputed);

        await Assert.That(await Program.Main(["--compare", baselineDir, treatmentDir, "--bootstrap-resamples", "0"])).IsEqualTo(2);
        await Assert.That(await Program.Main(["--compare", baselineDir, treatmentDir, "--confidence-level", "1.5"])).IsEqualTo(2);
        await Assert.That(await Program.Main(["--compare", baselineDir, treatmentDir, "--bootstrap-seed", "abc"])).IsEqualTo(2);
        await Assert.That(await Program.Main(["--compare", baselineDir, treatmentDir, "--statistics", "unknown"])).IsEqualTo(2);
    }

    [Test]
    public async Task Bootstrap_ExcludesMissingPairsFromTaskClustersAndReportsCoverage()
    {
        using var temp = new TempDirectory();
        string baselineDir = Path.Combine(temp.Root, "results", "baseline");
        string treatmentDir = Path.Combine(temp.Root, "results", "treatment");
        WriteBatchSnapshot(baselineDir);
        WriteBatchSnapshot(treatmentDir);

        WriteAttempt(baselineDir, "task-a", 1, "solved");
        WriteAttempt(treatmentDir, "task-a", 1, "solved",
            profile: "evals/profiles/treatment.json", fingerprint: "fp-treat");
        WriteAttempt(baselineDir, "task-a", 2, "failed");
        WriteAttempt(treatmentDir, "task-a", 2, "failed",
            profile: "evals/profiles/treatment.json", fingerprint: "fp-treat");
        WriteAttempt(baselineDir, "task-b", 1, "solved");
        WriteAttempt(treatmentDir, "task-b", 1, "solved",
            profile: "evals/profiles/treatment.json", fingerprint: "fp-treat");
        WriteAttempt(baselineDir, "task-b", 2, "solved");
        WriteAttempt(baselineDir, "task-c", 1, "solved");
        WriteAttempt(treatmentDir, "task-c", 1, "failed",
            profile: "evals/profiles/treatment.json", fingerprint: "fp-treat");

        var (report, _, _) = await CompareAndWrite(baselineDir, treatmentDir);
        await Assert.That(report.Coverage.ExpectedPairs).IsEqualTo(5);
        await Assert.That(report.Coverage.CompletePairs).IsEqualTo(4);
        await Assert.That(report.Coverage.MissingPairs).IsEqualTo(1);
        await Assert.That(report.Statistics.TaskClusters).IsEqualTo(3);
        await Assert.That(report.Statistics.CompletePairs).IsEqualTo(4);
        MetricComparison solved = report.Metrics.First(metric => metric.Id == "solved_share");
        await Assert.That(solved.Confidence.Tasks).IsEqualTo(3);
        await Assert.That(solved.Confidence.Pairs).IsEqualTo(4);
        await Assert.That(solved.Confidence.Status).IsEqualTo(ComparisonConstants.ConfidenceBootstrapCi);
        await Assert.That(report.Reliability.K).IsEqualTo(2);
        await Assert.That(report.Reliability.TaskCount).IsEqualTo(3);
        await Assert.That(report.Reliability.Baseline.ValidTaskCount).IsEqualTo(3);
    }

    [Test]
    public async Task DescriptiveStatisticsProvider_LeavesC2ConfidenceShape()
    {
        using var temp = new TempDirectory();
        (string baselineDir, string treatmentDir) = WritePairedLegacyBatches(temp.Root);
        var (report, json, markdown) = await CompareAndWrite(baselineDir, treatmentDir, new DescriptivePairedStatistics());

        await Assert.That(report.Statistics.Method).IsEqualTo(ComparisonConstants.ConfidenceMethodNone);
        await Assert.That(report.Statistics.ResamplingUnit).IsEqualTo("none");
        await Assert.That(report.Metrics.All(metric => metric.Confidence.Status == ComparisonConstants.ConfidenceNotComputed)).IsTrue();
        await Assert.That(report.Metrics.All(metric => metric.Confidence.Method == ComparisonConstants.ConfidenceMethodNone)).IsTrue();
        await Assert.That(report.Limitations.Any(item => item.Contains("not computed", StringComparison.OrdinalIgnoreCase))).IsTrue();
        await Assert.That(json.Contains("\"status\": \"not_computed\"", StringComparison.Ordinal)).IsTrue();
        await Assert.That(markdown.Contains("Statistics method: none", StringComparison.Ordinal)).IsTrue();
    }

    private sealed class FakeStatistics : IPairedStatistics
    {
        public int ObservationCount { get; private set; }

        public IReadOnlyDictionary<string, ConfidenceInfo> Evaluate(
            IReadOnlyList<PairedObservation> observations,
            IReadOnlyList<MetricComparison> metrics)
        {
            ObservationCount = observations.Count;
            var result = new Dictionary<string, ConfidenceInfo>(StringComparer.Ordinal);
            if (metrics.Any(metric => metric.Id == "solved_share"))
            {
                result["solved_share"] = new ConfidenceInfo
                {
                    Status = "bootstrap_ci",
                    Method = "task_cluster_bootstrap",
                    Level = 0.95,
                    Low = 0.1,
                    High = 0.9,
                };
            }

            return result;
        }
    }
}
