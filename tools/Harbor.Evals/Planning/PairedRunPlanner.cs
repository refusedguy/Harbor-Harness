using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Evals.Telemetry;
using Harbor.Evals.Validation;

namespace Harbor.Evals.Planning;

internal sealed record ArmProfile(string Arm, EvalProfile Profile);

internal static class PairedRunPlanner
{
    public static Result<IReadOnlyList<ArmProfile>> ResolveArms(IReadOnlyList<EvalProfile> profiles)
    {
        if (profiles is null || profiles.Count == 0)
            return Result.Failure<IReadOnlyList<ArmProfile>>("At least one eval profile is required.");
        if (profiles.Count > 2)
            return Result.Failure<IReadOnlyList<ArmProfile>>(
                $"Expected one eval profile or a baseline,treatment pair; got {profiles.Count}.");

        foreach (EvalProfile profile in profiles)
        {
            if (string.IsNullOrWhiteSpace(profile.Model) || string.IsNullOrWhiteSpace(profile.Provider))
                return Result.Failure<IReadOnlyList<ArmProfile>>("Eval profile is missing model or provider.");
            if (string.IsNullOrWhiteSpace(profile.ProfileFingerprint))
                return Result.Failure<IReadOnlyList<ArmProfile>>("Eval profile has no fingerprint.");
        }

        if (profiles.Count == 1)
            return Result.Success<IReadOnlyList<ArmProfile>>(
                [new ArmProfile(PlanConstants.ArmSingle, profiles[0])]);

        EvalProfile baseline = profiles[0];
        EvalProfile treatment = profiles[1];
        if (string.Equals(baseline.ProfileFingerprint, treatment.ProfileFingerprint, StringComparison.Ordinal))
            return Result.Failure<IReadOnlyList<ArmProfile>>(
                "Paired profiles must be distinct; got the same profile fingerprint twice.");
        if (!string.Equals(baseline.Provider, treatment.Provider, StringComparison.Ordinal)
            || !string.Equals(baseline.Model, treatment.Model, StringComparison.Ordinal))
            return Result.Failure<IReadOnlyList<ArmProfile>>(
                $"Paired profiles must share provider and model: baseline={baseline.Provider}/{baseline.Model}, treatment={treatment.Provider}/{treatment.Model}.");

        return Result.Success<IReadOnlyList<ArmProfile>>(
        [
            new ArmProfile(PlanConstants.ArmBaseline, baseline),
            new ArmProfile(PlanConstants.ArmTreatment, treatment),
        ]);
    }

    public static Result<EvaluationPlan> CreatePlan(
        IReadOnlyList<EvalProfile> profiles,
        IReadOnlyList<EvalTask> tasks,
        int attemptsPerTask,
        int seed,
        int workers,
        string repoRoot,
        string pricingSnapshotSha256,
        string harborCommit,
        string ordering = PlanConstants.OrderingPairedBalanced,
        string? suite = null,
        int? suiteVersion = null,
        string[]? suiteLabels = null)
    {
        Result<IReadOnlyList<ArmProfile>> armsResult = ResolveArms(profiles);
        if (armsResult.IsFailure)
            return Result.Failure<EvaluationPlan>(armsResult.Error);
        IReadOnlyList<ArmProfile> arms = armsResult.Value;
        if (!string.Equals(ordering, PlanConstants.OrderingPairedBalanced, StringComparison.Ordinal))
            return Result.Failure<EvaluationPlan>($"Unsupported ordering '{ordering}'.");
        if (attemptsPerTask <= 0)
            return Result.Failure<EvaluationPlan>("attemptsPerTask must be positive.");
        if (workers <= 0)
            return Result.Failure<EvaluationPlan>("workers must be positive.");
        if (tasks is null || tasks.Count == 0)
            return Result.Failure<EvaluationPlan>("No eval tasks selected.");
        if (string.IsNullOrWhiteSpace(pricingSnapshotSha256))
            return Result.Failure<EvaluationPlan>("pricingSnapshotSha256 is empty.");
        if (string.IsNullOrWhiteSpace(harborCommit))
            return Result.Failure<EvaluationPlan>("harborCommit is empty.");

        var sortedTasks = tasks.OrderBy(t => t.Id, StringComparer.Ordinal).ToList();
        var seenTasks = new HashSet<string>(StringComparer.Ordinal);
        foreach (EvalTask task in sortedTasks)
        {
            if (string.IsNullOrWhiteSpace(task.Id) || !seenTasks.Add(task.Id))
                return Result.Failure<EvaluationPlan>("Task ids must be non-empty and unique.");
        }

        try
        {
            string[] armNames = arms.Select(arm => arm.Arm).ToArray();
            Result<IReadOnlyList<ScheduledAttempt>> scheduleResult = AttemptScheduler.Build(
                sortedTasks.Select(task => task.Id).ToList(), attemptsPerTask, armNames, seed);
            if (scheduleResult.IsFailure)
                return Result.Failure<EvaluationPlan>(scheduleResult.Error);
            IReadOnlyList<ScheduledAttempt> schedule = scheduleResult.Value;

            var profileByArm = arms.ToDictionary(arm => arm.Arm, StringComparer.Ordinal);
            var profileDescriptors = new List<PlanProfile>();
            var profilePaths = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (ArmProfile arm in arms)
            {
                string relativePath = ArtifactWriter.RelativeProfilePath(arm.Profile) ?? string.Empty;
                profilePaths[arm.Arm] = relativePath;
                profileDescriptors.Add(new PlanProfile
                {
                    Arm = arm.Arm,
                    Path = relativePath,
                    ProfileFingerprint = arm.Profile.ProfileFingerprint,
                    Model = arm.Profile.Model,
                    Provider = arm.Profile.Provider,
                });
            }

            var taskDescriptors = new List<PlanTask>();
            foreach (EvalTask task in sortedTasks)
            {
                taskDescriptors.Add(new PlanTask
                {
                    Id = task.Id,
                    FixtureVersion = task.FixtureVersion,
                    ConfigHash = TaskConfigHash(task),
                    FixtureHash = PlanHashing.Sha256Directory(Path.Combine(task.TaskDir, task.SourceDirectory)),
                    VerifierHash = PlanHashing.Sha256Directory(Path.Combine(task.TaskDir, "verifier")),
                });
            }

            var entries = new List<PlanEntry>(schedule.Count);
            for (int index = 0; index < schedule.Count; index++)
            {
                ScheduledAttempt item = schedule[index];
                ArmProfile arm = profileByArm[item.Arm];
                entries.Add(new PlanEntry
                {
                    Sequence = index,
                    PairId = AttemptLayout.PairId(item.TaskId, item.Attempt),
                    Task = item.TaskId,
                    Attempt = item.Attempt,
                    Arm = item.Arm,
                    Profile = profilePaths[item.Arm],
                    ProfileFingerprint = arm.Profile.ProfileFingerprint,
                });
            }

            EvalProfile primary = arms[0].Profile;
            var plan = new EvaluationPlan
            {
                SchemaVersion = PlanConstants.SchemaVersion,
                Seed = seed,
                Ordering = ordering,
                SchedulerVersion = PlanConstants.SchedulerVersion,
                Suite = suite,
                SuiteVersion = suiteVersion,
                SuiteLabels = suiteLabels?.ToArray() ?? [],
                AttemptsPerTask = attemptsPerTask,
                Arms = armNames,
                Workers = workers,
                HarborCommit = harborCommit,
                Model = primary.Model,
                Provider = primary.Provider,
                Routing = new PlanRouting
                {
                    Provider = primary.Provider,
                    Model = primary.Model,
                    BaseUrl = ReadBaseUrl(repoRoot, primary.Provider),
                },
                PricingSnapshot = PricingSnapshotStore.SnapshotFileName,
                PricingSnapshotSha256 = pricingSnapshotSha256,
                PermissionProfile = WorkspacePreparer.PermissionProfileName,
                SkillsFixture = EnvironmentProbe.DefaultSkillsFixture,
                SkillsFixtureFingerprint = SkillsFixtureFingerprint(),
                Profiles = profileDescriptors,
                Tasks = taskDescriptors,
                Entries = entries,
            };

            Result validation = EvaluationPlanValidator.Validate(plan);
            if (validation.IsFailure)
                return Result.Failure<EvaluationPlan>($"Generated evaluation plan is invalid: {validation.Error}");
            return Result.Success(plan);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return Result.Failure<EvaluationPlan>($"Cannot build evaluation plan: {ex.Message}");
        }
    }

    private static string TaskConfigHash(EvalTask task)
    {
        var entries = new List<(string Name, byte[] Content)>
        {
            ("task.json", ReadTaskFile(task.TaskDir, "task.json")),
            (EvalPath.Normalize(task.PromptFile), ReadTaskFile(task.TaskDir, task.PromptFile)),
            (EvalPath.Normalize(task.ConstraintsFile), ReadTaskFile(task.TaskDir, task.ConstraintsFile)),
        };
        return PlanHashing.Sha256Entries(entries);
    }

    private static byte[] ReadTaskFile(string taskDir, string relative)
    {
        string path = Path.Combine(taskDir, relative);
        return File.Exists(path) ? File.ReadAllBytes(path) : [];
    }

    private static string? ReadBaseUrl(string repoRoot, string provider)
    {
        string file = Path.Combine(repoRoot, "providers", provider + ".json");
        if (!File.Exists(file))
            return null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(file));
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("baseUrl", out JsonElement value)
                && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _ = ex;
            return null;
        }
    }

    private static string SkillsFixtureFingerprint() =>
        PlanHashing.Sha256Text(
            EnvironmentProbe.DefaultSkillsFixture + "\n" + string.Join("\n", EnvironmentProbe.DefaultSkillsRoots()));
}
