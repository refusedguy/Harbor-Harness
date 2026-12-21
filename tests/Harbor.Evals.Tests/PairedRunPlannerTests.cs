using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Evals;
using Harbor.Evals.Planning;

namespace Harbor.Evals.Tests;

public class PairedRunPlannerTests
{
    private const string SnapshotHash = "snapshot-sha";
    private const string Commit = "abc1234";

    private static EvalProfile LoadProfile(
        string repoRoot,
        string relativePath,
        string provider = "test",
        string model = "test/model",
        bool treatment = false)
    {
        string env = treatment
            ? $$"""{ "HARBOR_MODEL": "{{model}}", "HARBOR_TUI": "plain", "HARBOR_HASHLINE": "1" }"""
            : $$"""{ "HARBOR_MODEL": "{{model}}", "HARBOR_TUI": "plain" }""";
        string path = EvalTestSupport.WriteProfile(repoRoot, relativePath, provider, model, env);
        return EvalProfile.Load(path, repoRoot).Value;
    }

    private static IReadOnlyList<EvalTask> WriteTasks(string repoRoot, int count)
    {
        string tasksRoot = Path.Combine(repoRoot, "tasks");
        for (int i = 0; i < count; i++)
            EvalTestSupport.WriteMinimalTask(tasksRoot, $"task-{(char)('a' + i)}");
        var loaded = TaskLoader.LoadAll(tasksRoot);
        if (loaded.IsFailure)
            throw new InvalidOperationException(loaded.Error);
        return loaded.Value;
    }

    private static (EvalProfile Baseline, EvalProfile Treatment) WriteProfiles(string repoRoot)
    {
        EvalProfile baseline = LoadProfile(repoRoot, "profiles/baseline.json");
        EvalProfile treatment = LoadProfile(repoRoot, "profiles/treatment.json", treatment: true);
        return (baseline, treatment);
    }

    private static Result<EvaluationPlan> CreatePlan(
        string repoRoot,
        int taskCount = 2,
        int attempts = 3,
        int seed = 12001,
        int workers = 1)
    {
        (EvalProfile baseline, EvalProfile treatment) = WriteProfiles(repoRoot);
        IReadOnlyList<EvalTask> tasks = WriteTasks(repoRoot, taskCount);
        return PairedRunPlanner.CreatePlan(
            [baseline, treatment], tasks, attempts, seed, workers, repoRoot, SnapshotHash, Commit);
    }

    private static EvaluationPlan Clone(EvaluationPlan plan) =>
        JsonSerializer.Deserialize(EvaluationPlanStore.Serialize(plan), ArtifactJsonContext.Default.EvaluationPlan)
        ?? throw new InvalidOperationException("Plan clone failed.");

    [Test]
    public async Task PairedPlan_InterleavesEachTaskAttemptAndBalancesArms()
    {
        using var temp = new TempDirectory();
        var created = CreatePlan(temp.Root, taskCount: 4, attempts: 3, seed: 12001);
        await Assert.That(created.IsSuccess).IsTrue();
        EvaluationPlan plan = created.Value;

        await Assert.That(plan.SchemaVersion).IsEqualTo(1);
        await Assert.That(plan.Seed).IsEqualTo(12001);
        await Assert.That(plan.Ordering).IsEqualTo("paired_balanced");
        await Assert.That(plan.AttemptsPerTask).IsEqualTo(3);
        await Assert.That(plan.Workers).IsEqualTo(1);
        await Assert.That(plan.Arms.SequenceEqual(new[] { "baseline", "treatment" })).IsTrue();
        await Assert.That(plan.Profiles.Count).IsEqualTo(2);
        await Assert.That(plan.Profiles[0].ProfileFingerprint == plan.Profiles[1].ProfileFingerprint).IsFalse();
        await Assert.That(plan.Tasks.Count).IsEqualTo(4);
        await Assert.That(plan.Entries.Count).IsEqualTo(4 * 3 * 2);
        await Assert.That(plan.Routing.Provider).IsEqualTo("test");
        await Assert.That(plan.SkillsFixtureFingerprint.Length > 0).IsTrue();
        await Assert.That(plan.PricingSnapshot).IsEqualTo("pricing-snapshot.json");
        await Assert.That(plan.Tasks.All(task => task.ConfigHash.Length > 0 && task.FixtureHash.Length > 0 && task.VerifierHash.Length > 0)).IsTrue();

        for (int i = 0; i < plan.Entries.Count; i += 2)
        {
            PlanEntry first = plan.Entries[i];
            PlanEntry second = plan.Entries[i + 1];
            await Assert.That(first.Sequence).IsEqualTo(i);
            await Assert.That(second.Sequence).IsEqualTo(i + 1);
            await Assert.That(second.Task).IsEqualTo(first.Task);
            await Assert.That(second.Attempt).IsEqualTo(first.Attempt);
            await Assert.That(second.PairId).IsEqualTo(first.PairId);
            await Assert.That(first.PairId).IsEqualTo(AttemptLayout.PairId(first.Task, first.Attempt));
            await Assert.That(first.Arm == second.Arm).IsFalse();
            await Assert.That((first.Arm == "baseline" && second.Arm == "treatment")
                              || (first.Arm == "treatment" && second.Arm == "baseline")).IsTrue();
        }

        await Assert.That(plan.Entries.Select(entry => entry.PairId).Distinct(StringComparer.Ordinal).Count()).IsEqualTo(4 * 3);
        await Assert.That(plan.Entries.Count(entry => entry.Arm == "baseline")).IsEqualTo(4 * 3);
        await Assert.That(plan.Entries.Count(entry => entry.Arm == "treatment")).IsEqualTo(4 * 3);

        var firstArmByTask = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (PlanEntry entry in plan.Entries)
        {
            if (!firstArmByTask.TryGetValue(entry.Task, out List<string>? firstArms))
            {
                firstArms = [];
                firstArmByTask[entry.Task] = firstArms;
            }

            if (firstArms.Count < entry.Attempt)
                firstArms.Add(entry.Arm);
        }

        foreach (List<string> firstArms in firstArmByTask.Values)
        {
            int baselineFirst = firstArms.Count(arm => arm == "baseline");
            int treatmentFirst = firstArms.Count(arm => arm == "treatment");
            await Assert.That(Math.Abs(baselineFirst - treatmentFirst) <= 1).IsTrue();
        }

        var pairFirstArms = plan.Entries.Where((_, index) => index % 2 == 0).Select(entry => entry.Arm).ToList();
        int globalBaselineFirst = pairFirstArms.Count(arm => arm == "baseline");
        int globalTreatmentFirst = pairFirstArms.Count(arm => arm == "treatment");
        await Assert.That(Math.Abs(globalBaselineFirst - globalTreatmentFirst) <= 1).IsTrue();
        await Assert.That(EvaluationPlanValidator.Validate(plan).IsSuccess).IsTrue();
    }

    [Test]
    public async Task Seed_ReproducesScheduleAndDifferentSeedsVaryOrder()
    {
        using var temp = new TempDirectory();
        var firstPlan = CreatePlan(temp.Root, taskCount: 3, attempts: 2, seed: 777);
        var secondPlan = CreatePlan(temp.Root, taskCount: 3, attempts: 2, seed: 777);
        await Assert.That(firstPlan.IsSuccess).IsTrue();
        await Assert.That(secondPlan.IsSuccess).IsTrue();
        await Assert.That(EvaluationPlanStore.Serialize(firstPlan.Value)).IsEqualTo(EvaluationPlanStore.Serialize(secondPlan.Value));

        string[] ids = ["task-a", "task-b", "task-c", "task-d", "task-e", "task-f"];
        string[] arms = ["baseline", "treatment"];
        IReadOnlyList<ScheduledAttempt> firstSchedule = AttemptScheduler.Build(ids, 2, arms, seed: 42).Value;
        IReadOnlyList<ScheduledAttempt> secondSchedule = AttemptScheduler.Build(ids, 2, arms, seed: 42).Value;
        await Assert.That(Describe(firstSchedule)).IsEqualTo(Describe(secondSchedule));

        var variants = new HashSet<string>(StringComparer.Ordinal);
        for (int seed = 1; seed <= 12; seed++)
        {
            var schedule = AttemptScheduler.Build(ids, 2, arms, seed);
            await Assert.That(schedule.IsSuccess).IsTrue();
            variants.Add(Describe(schedule.Value));
        }

        await Assert.That(variants.Count > 1).IsTrue();
    }

    [Test]
    public async Task ProfilePairing_RejectsUnbalancedMissingAndDuplicateProfiles()
    {
        using var temp = new TempDirectory();
        (EvalProfile baseline, EvalProfile treatment) = WriteProfiles(temp.Root);
        IReadOnlyList<EvalTask> tasks = WriteTasks(temp.Root, 1);

        await Assert.That(EvalProfile.Load(Path.Combine(temp.Root, "profiles", "missing.json"), temp.Root).IsFailure).IsTrue();
        await Assert.That(PairedRunPlanner.ResolveArms([]).IsFailure).IsTrue();
        await Assert.That(PairedRunPlanner.ResolveArms([baseline, treatment, baseline]).IsFailure).IsTrue();
        await Assert.That(PairedRunPlanner.ResolveArms([baseline, baseline]).IsFailure).IsTrue();

        EvalProfile duplicateContent = LoadProfile(temp.Root, "profiles/baseline-copy.json");
        await Assert.That(PairedRunPlanner.ResolveArms([baseline, duplicateContent]).IsFailure).IsTrue();

        EvalProfile otherModel = LoadProfile(temp.Root, "profiles/other.json", model: "test/other");
        await Assert.That(PairedRunPlanner.ResolveArms([baseline, otherModel]).IsFailure).IsTrue();

        Result<EvaluationPlan> singleProfilePlan = PairedRunPlanner.CreatePlan(
            [baseline], tasks, 1, 1, 1, temp.Root, SnapshotHash, Commit);
        await Assert.That(singleProfilePlan.IsSuccess).IsTrue();
        await Assert.That(singleProfilePlan.Value.Arms.SequenceEqual(new[] { "single" })).IsTrue();
        await Assert.That(singleProfilePlan.Value.Entries.All(entry => entry.Arm == "single")).IsTrue();
    }

    [Test]
    public async Task PlanValidation_RejectsUniquenessCoverageAndPairingErrors()
    {
        using var temp = new TempDirectory();
        EvaluationPlan valid = CreatePlan(temp.Root, taskCount: 2, attempts: 2, seed: 5).Value;
        await Assert.That(EvaluationPlanValidator.Validate(valid).IsSuccess).IsTrue();

        EvaluationPlan duplicateTask = Clone(valid);
        duplicateTask.Tasks.Add(new PlanTask
        {
            Id = duplicateTask.Tasks[0].Id,
            FixtureVersion = 1,
            ConfigHash = "cfg",
            FixtureHash = "fix",
            VerifierHash = "ver",
        });
        await Assert.That(EvaluationPlanValidator.Validate(duplicateTask).IsFailure).IsTrue();

        EvaluationPlan missingCoverage = Clone(valid);
        missingCoverage.Entries.RemoveAt(missingCoverage.Entries.Count - 1);
        await Assert.That(EvaluationPlanValidator.Validate(missingCoverage).IsFailure).IsTrue();

        EvaluationPlan conflictingPair = Clone(valid);
        string firstPair = conflictingPair.Entries[0].PairId;
        PlanEntry otherPairEntry = conflictingPair.Entries.First(entry => entry.PairId != firstPair);
        otherPairEntry.PairId = firstPair;
        await Assert.That(EvaluationPlanValidator.Validate(conflictingPair).IsFailure).IsTrue();

        EvaluationPlan duplicateEntry = Clone(valid);
        duplicateEntry.Entries[1] = Clone(valid).Entries[0];
        await Assert.That(EvaluationPlanValidator.Validate(duplicateEntry).IsFailure).IsTrue();

        EvaluationPlan duplicateFingerprint = Clone(valid);
        duplicateFingerprint.Profiles[1].ProfileFingerprint = duplicateFingerprint.Profiles[0].ProfileFingerprint;
        await Assert.That(EvaluationPlanValidator.Validate(duplicateFingerprint).IsFailure).IsTrue();

        EvaluationPlan wrongProfile = Clone(valid);
        PlanEntry entry = wrongProfile.Entries.First(item => item.Arm == "baseline");
        entry.ProfileFingerprint = wrongProfile.Profiles.First(profile => profile.Arm == "treatment").ProfileFingerprint;
        await Assert.That(EvaluationPlanValidator.Validate(wrongProfile).IsFailure).IsTrue();

        await Assert.That(AttemptScheduler.Build([], 1, ["baseline", "treatment"], 1).IsFailure).IsTrue();
        await Assert.That(AttemptScheduler.Build(["a"], 1, ["baseline", "treatment", "extra"], 1).IsFailure).IsTrue();
        await Assert.That(AttemptScheduler.Build(["a", "a"], 1, ["baseline", "treatment"], 1).IsFailure).IsTrue();
    }

    [Test]
    public async Task PlanStore_PersistsPlanAndPreservesResumeSemantics()
    {
        using var temp = new TempDirectory();
        EvaluationPlan plan = CreatePlan(temp.Root, taskCount: 2, attempts: 2, seed: 31).Value;
        string batchDir = Path.Combine(temp.Root, "results", "batch");

        var written = EvaluationPlanStore.WriteOrVerify(batchDir, plan);
        await Assert.That(written.IsSuccess).IsTrue();
        string planPath = EvaluationPlanStore.PlanPath(batchDir);
        await Assert.That(File.Exists(planPath)).IsTrue();
        string firstBytes = File.ReadAllText(planPath);
        await Assert.That(firstBytes).IsEqualTo(EvaluationPlanStore.Serialize(plan));
        await Assert.That(EvalTestSupport.JsonInt(planPath, "schema_version")).IsEqualTo(1);
        await Assert.That(EvalTestSupport.JsonInt(planPath, "seed")).IsEqualTo(31);
        await Assert.That(EvalTestSupport.JsonString(planPath, "ordering")).IsEqualTo("paired_balanced");
        await Assert.That(EvalTestSupport.JsonInt(planPath, "attempts_per_task")).IsEqualTo(2);
        await Assert.That(EvalTestSupport.JsonStringArrayContains(planPath, "baseline", "arms")).IsTrue();
        await Assert.That(EvalTestSupport.JsonStringArrayContains(planPath, "treatment", "arms")).IsTrue();

        var repeat = EvaluationPlanStore.WriteOrVerify(batchDir, plan);
        await Assert.That(repeat.IsSuccess).IsTrue();
        await Assert.That(File.ReadAllText(planPath)).IsEqualTo(firstBytes);

        EvaluationPlan changed = CreatePlan(temp.Root, taskCount: 2, attempts: 2, seed: 32).Value;
        var mismatch = EvaluationPlanStore.WriteOrVerify(batchDir, changed);
        await Assert.That(mismatch.IsFailure).IsTrue();
        await Assert.That(File.ReadAllText(planPath)).IsEqualTo(firstBytes);

        var loaded = EvaluationPlanStore.LoadFromBatch(batchDir);
        await Assert.That(loaded.IsSuccess).IsTrue();
        await Assert.That(loaded.Value.Seed).IsEqualTo(31);
        await Assert.That(loaded.Value.Entries.Count).IsEqualTo(plan.Entries.Count);

        string attemptRoot = Path.Combine(batchDir, "task-a", "baseline", "attempt-1");
        Directory.CreateDirectory(attemptRoot);
        await Assert.That(AttemptLayout.IsComplete(attemptRoot)).IsFalse();
        EvalTestSupport.WriteFile(attemptRoot, "attempt.json", "{}");
        await Assert.That(AttemptLayout.IsComplete(attemptRoot)).IsFalse();
        EvalTestSupport.WriteFile(attemptRoot, "verdict.json", "{}");
        await Assert.That(AttemptLayout.IsComplete(attemptRoot)).IsTrue();

        PlanEntry first = plan.Entries[0];
        string pairedPath = AttemptLayout.RelativeAttemptPath(plan, first);
        await Assert.That(pairedPath.Contains(first.Arm)).IsTrue();

        EvaluationPlan single = PairedRunPlanner.CreatePlan(
            [LoadProfile(temp.Root, "profiles/baseline.json")],
            WriteTasks(temp.Root, 1),
            1, 9, 1, temp.Root, SnapshotHash, Commit).Value;
        await Assert.That(AttemptLayout.RelativeAttemptPath(single, single.Entries[0]))
            .IsEqualTo(Path.Combine(single.Entries[0].Task, "attempt-1"));

        await File.WriteAllTextAsync(planPath, "not json");
        await Assert.That(EvaluationPlanStore.LoadFromBatch(batchDir).IsFailure).IsTrue();
    }

    [Test]
    public async Task Summary_ReadsPairedLayoutAndRecordsPlanMetadata()
    {
        using var temp = new TempDirectory();
        EvaluationPlan plan = CreatePlan(temp.Root, taskCount: 1, attempts: 1, seed: 77).Value;
        string resultsRoot = Path.Combine(temp.Root, "results");
        string batchDir = Path.Combine(resultsRoot, "batch");
        await Assert.That(EvaluationPlanStore.WriteOrVerify(batchDir, plan).IsSuccess).IsTrue();

        DateTimeOffset started = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        WritePairAttempt(batchDir, plan, "task-a", "baseline", 1, "solved", started);
        WritePairAttempt(batchDir, plan, "task-a", "treatment", 1, "failed", started.AddSeconds(1));

        var written = SummaryBuilder.Write(resultsRoot, "batch", repoRoot: temp.Root);
        await Assert.That(written.IsSuccess).IsTrue();
        SummaryBuilder.BatchSummary summary = written.Value;

        await Assert.That(summary.Attempts).IsEqualTo(2);
        await Assert.That(summary.Metadata.Paired).IsTrue();
        await Assert.That(summary.Metadata.Arms.SequenceEqual(new[] { "baseline", "treatment" })).IsTrue();
        await Assert.That(summary.Metadata.Ordering).IsEqualTo("paired_balanced");
        await Assert.That(summary.Metadata.EvaluationPlan).IsEqualTo("evaluation-plan.json");
        await Assert.That(string.IsNullOrWhiteSpace(summary.Metadata.EvaluationPlanSha256)).IsFalse();
        await Assert.That(summary.Metadata.FixtureFingerprints.ContainsKey("task-a")).IsTrue();
        await Assert.That(summary.Items.Count).IsEqualTo(2);
        await Assert.That(summary.Items[0].Arm).IsEqualTo("baseline");
        await Assert.That(summary.Items[1].Arm).IsEqualTo("treatment");
        await Assert.That(summary.Items[0].PairId).IsEqualTo("task-a:attempt-1");
        await Assert.That(summary.Items[1].PairId).IsEqualTo("task-a:attempt-1");
        await Assert.That(summary.FailedTasks[0].ArtifactPath).IsEqualTo("batch/task-a/treatment/attempt-1");
        await Assert.That(summary.Warnings.Contains("Paired batch combines multiple arms; aggregate metrics include all arms.")).IsTrue();

        string summaryPath = Path.Combine(batchDir, "summary.json");
        await Assert.That(EvalTestSupport.JsonBool(summaryPath, "batch_metadata", "paired")).IsTrue();
        JsonElement items = EvalTestSupport.ReadJson(summaryPath, "items");
        await Assert.That(items[0].GetProperty("arm").GetString()).IsEqualTo("baseline");
        await Assert.That(EvalTestSupport.JsonStringArrayContains(summaryPath, "baseline", "batch_metadata", "arms")).IsTrue();
    }

    [Test]
    public async Task PairedPlan_RecordsSuiteMetadataAndSummaryKeepsBoth()
    {
        using var temp = new TempDirectory();
        (EvalProfile baseline, EvalProfile treatment) = WriteProfiles(temp.Root);
        IReadOnlyList<EvalTask> tasks = WriteTasks(temp.Root, 1);
        var created = PairedRunPlanner.CreatePlan(
            [baseline, treatment], tasks, 1, 9, 1, temp.Root, SnapshotHash, Commit,
            suite: "core", suiteVersion: 3, suiteLabels: ["core", "general"]);
        await Assert.That(created.IsSuccess).IsTrue();
        EvaluationPlan plan = created.Value;
        await Assert.That(plan.Suite).IsEqualTo("core");
        await Assert.That(plan.SuiteVersion ?? -1).IsEqualTo(3);
        await Assert.That(plan.SuiteLabels.SequenceEqual(["core", "general"])).IsTrue();

        string resultsRoot = Path.Combine(temp.Root, "results");
        string batchDir = Path.Combine(resultsRoot, "batch");
        await Assert.That(EvaluationPlanStore.WriteOrVerify(batchDir, plan).IsSuccess).IsTrue();
        DateTimeOffset started = new(2026, 12, 22, 11, 0, 0, TimeSpan.Zero);
        WritePairAttempt(batchDir, plan, "task-a", "baseline", 1, "solved", started,
            suite: "core", suiteVersion: 3, suiteLabels: ["core", "general"]);
        WritePairAttempt(batchDir, plan, "task-a", "treatment", 1, "solved", started.AddSeconds(1),
            suite: "core", suiteVersion: 3, suiteLabels: ["core", "general"]);

        var written = SummaryBuilder.Write(resultsRoot, "batch", repoRoot: temp.Root);
        await Assert.That(written.IsSuccess).IsTrue();
        SummaryBuilder.BatchSummary summary = written.Value;
        await Assert.That(summary.Metadata.Paired).IsTrue();
        await Assert.That(summary.Metadata.Arms.SequenceEqual(["baseline", "treatment"])).IsTrue();
        await Assert.That(summary.Metadata.Suite).IsEqualTo("core");
        await Assert.That(summary.Metadata.SuiteVersion ?? -1).IsEqualTo(3);
        await Assert.That(summary.Metadata.SuiteLabels.SequenceEqual(["core", "general"])).IsTrue();
        await Assert.That(summary.Metadata.EvaluationPlan).IsEqualTo("evaluation-plan.json");
        string markdown = File.ReadAllText(Path.Combine(batchDir, "SUMMARY.md"));
        await Assert.That(markdown.Contains("Suite: core", StringComparison.Ordinal)).IsTrue();
        await Assert.That(markdown.Contains("Ordering: paired_balanced", StringComparison.Ordinal)).IsTrue();
        await Assert.That(markdown.Contains("Arms: baseline, treatment", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task ArtifactWriter_RecordsPairIdArmAndOrdering()
    {
        using var temp = new TempDirectory();
        var profile = new EvalProfile
        {
            RepoRoot = temp.Root,
            Model = "test/model",
            Provider = "test",
            ProfilePath = Path.Combine(temp.Root, "profiles", "baseline.json"),
            ProfileFingerprint = "fingerprint",
            Harbor = new EvalProfile.HarborEntry(),
        };
        EvalTask task = EvalTestSupport.MinimalTask(temp.Root);
        string attemptRoot = Path.Combine(temp.Root, "batch", "task-a", "baseline", "attempt-1");

        ArtifactWriter.WriteHarnessError(
            attemptRoot, task, profile, "batch", 1, 42, 1,
            pairId: "task-a:attempt-1", arm: "baseline", ordering: "paired_balanced");

        string attemptPath = Path.Combine(attemptRoot, "attempt.json");
        await Assert.That(EvalTestSupport.JsonString(attemptPath, "pair_id")).IsEqualTo("task-a:attempt-1");
        await Assert.That(EvalTestSupport.JsonString(attemptPath, "arm")).IsEqualTo("baseline");
        await Assert.That(EvalTestSupport.JsonString(attemptPath, "ordering")).IsEqualTo("paired_balanced");
        await Assert.That(AttemptLayout.IsComplete(attemptRoot)).IsTrue();
    }

    private static string Describe(IReadOnlyList<ScheduledAttempt> schedule) =>
        string.Join("|", schedule.Select(item => $"{item.TaskId}:{item.Attempt}:{item.Arm}"));

    private static void WritePairAttempt(
        string batchDir,
        EvaluationPlan plan,
        string task,
        string arm,
        int attempt,
        string outcome,
        DateTimeOffset started,
        string? suite = null,
        int? suiteVersion = null,
        string[]? suiteLabels = null)
    {
        string attemptDir = Path.Combine(batchDir, task, arm, $"attempt-{attempt}");
        Directory.CreateDirectory(attemptDir);
        PlanProfile profile = plan.Profiles.First(item => item.Arm == arm);
        var record = new ArtifactWriter.AttemptRecord(
            batch: Path.GetFileName(batchDir),
            task: task,
            fixture: 1,
            attempt: attempt,
            harbor_commit: Commit,
            provider: plan.Provider,
            model: plan.Model,
            env_names: ["HOME", "HARBOR_TUI"],
            started_utc: started,
            ended_utc: started.AddSeconds(1),
            duration_s: 1.0,
            exit_code: 0,
            runner: "Harbor.Evals v1",
            profile: profile.Path,
            profile_fingerprint: profile.ProfileFingerprint,
            seed: plan.Seed,
            workers: plan.Workers,
            pair_id: AttemptLayout.PairId(task, attempt),
            arm: arm,
            ordering: plan.Ordering,
            suite: suite,
            suite_version: suiteVersion,
            suite_labels: suiteLabels);
        File.WriteAllText(Path.Combine(attemptDir, "attempt.json"),
            JsonSerializer.Serialize(record, ArtifactJsonContext.Default.AttemptRecord));
        var verdict = new ArtifactWriter.AttemptVerdict(
            Execution: "completed",
            Verification: outcome == "solved" ? "pass" : "fail",
            TaskOutcome: outcome,
            ConstraintsOutcome: "pass",
            AgentClaim: null,
            FalseSuccess: null,
            PrimaryFailure: outcome == "solved" ? null : "incorrect_change");
        File.WriteAllText(Path.Combine(attemptDir, "verdict.json"),
            JsonSerializer.Serialize(verdict, ArtifactJsonContext.Default.AttemptVerdict));
    }
}
