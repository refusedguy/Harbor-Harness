using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CSharpFunctionalExtensions;
using Harbor.Evals.Validation;

namespace Harbor.Evals.Planning;

internal static class PlanConstants
{
    public const int SchemaVersion = 1;
    public const int SchedulerVersion = 1;
    public const string OrderingPairedBalanced = "paired_balanced";
    public const string ArmBaseline = "baseline";
    public const string ArmTreatment = "treatment";
    public const string ArmSingle = "single";
    public const string PlanFileName = "evaluation-plan.json";
}

internal sealed class EvaluationPlan
{
    [JsonPropertyName("schema_version")] public int SchemaVersion { get; set; } = PlanConstants.SchemaVersion;
    [JsonPropertyName("seed")] public int Seed { get; set; }
    [JsonPropertyName("ordering")] public string Ordering { get; set; } = PlanConstants.OrderingPairedBalanced;
    [JsonPropertyName("scheduler_version")] public int SchedulerVersion { get; set; } = PlanConstants.SchedulerVersion;
    [JsonPropertyName("suite")] public string? Suite { get; set; }
    [JsonPropertyName("suite_version")] public int? SuiteVersion { get; set; }
    [JsonPropertyName("suite_labels")] public string[] SuiteLabels { get; set; } = [];
    [JsonPropertyName("attempts_per_task")] public int AttemptsPerTask { get; set; }
    [JsonPropertyName("arms")] public string[] Arms { get; set; } = [];
    [JsonPropertyName("workers")] public int Workers { get; set; } = 1;
    [JsonPropertyName("harbor_commit")] public string HarborCommit { get; set; } = "unknown";
    [JsonPropertyName("model")] public string Model { get; set; } = string.Empty;
    [JsonPropertyName("provider")] public string Provider { get; set; } = string.Empty;
    [JsonPropertyName("routing")] public PlanRouting Routing { get; set; } = new();
    [JsonPropertyName("pricing_snapshot")] public string PricingSnapshot { get; set; } = string.Empty;
    [JsonPropertyName("pricing_snapshot_sha256")] public string PricingSnapshotSha256 { get; set; } = string.Empty;
    [JsonPropertyName("permission_profile")] public string PermissionProfile { get; set; } = string.Empty;
    [JsonPropertyName("skills_fixture")] public string SkillsFixture { get; set; } = string.Empty;
    [JsonPropertyName("skills_fixture_fingerprint")] public string SkillsFixtureFingerprint { get; set; } = string.Empty;
    [JsonPropertyName("profiles")] public List<PlanProfile> Profiles { get; set; } = [];
    [JsonPropertyName("tasks")] public List<PlanTask> Tasks { get; set; } = [];
    [JsonPropertyName("entries")] public List<PlanEntry> Entries { get; set; } = [];
}

internal sealed class PlanRouting
{
    [JsonPropertyName("provider")] public string? Provider { get; set; }
    [JsonPropertyName("model")] public string? Model { get; set; }
    [JsonPropertyName("base_url")] public string? BaseUrl { get; set; }
}

internal sealed class PlanProfile
{
    [JsonPropertyName("arm")] public string Arm { get; set; } = string.Empty;
    [JsonPropertyName("path")] public string Path { get; set; } = string.Empty;
    [JsonPropertyName("profile_fingerprint")] public string ProfileFingerprint { get; set; } = string.Empty;
    [JsonPropertyName("model")] public string Model { get; set; } = string.Empty;
    [JsonPropertyName("provider")] public string Provider { get; set; } = string.Empty;
}

internal sealed class PlanTask
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("fixture_version")] public int FixtureVersion { get; set; }
    [JsonPropertyName("config_hash")] public string ConfigHash { get; set; } = string.Empty;
    [JsonPropertyName("fixture_hash")] public string FixtureHash { get; set; } = string.Empty;
    [JsonPropertyName("verifier_hash")] public string VerifierHash { get; set; } = string.Empty;
}

internal sealed class PlanEntry
{
    [JsonPropertyName("sequence")] public int Sequence { get; set; }
    [JsonPropertyName("pair_id")] public string PairId { get; set; } = string.Empty;
    [JsonPropertyName("task")] public string Task { get; set; } = string.Empty;
    [JsonPropertyName("attempt")] public int Attempt { get; set; }
    [JsonPropertyName("arm")] public string Arm { get; set; } = string.Empty;
    [JsonPropertyName("profile")] public string Profile { get; set; } = string.Empty;
    [JsonPropertyName("profile_fingerprint")] public string ProfileFingerprint { get; set; } = string.Empty;
}

internal static class AttemptLayout
{
    public static string PairId(string taskId, int attempt) => $"{taskId}:attempt-{attempt}";

    public static string RelativeAttemptPath(EvaluationPlan plan, PlanEntry entry)
    {
        string leaf = $"attempt-{entry.Attempt}";
        return plan.Arms.Length > 1
            ? Path.Combine(entry.Task, entry.Arm, leaf)
            : Path.Combine(entry.Task, leaf);
    }

    public static bool IsComplete(string attemptRoot) =>
        File.Exists(Path.Combine(attemptRoot, "attempt.json"))
        && File.Exists(Path.Combine(attemptRoot, "verdict.json"));
}

internal static class EvaluationPlanValidator
{
    public static Result Validate(EvaluationPlan? plan)
    {
        if (plan is null)
            return Result.Failure("Evaluation plan is null.");

        var errors = new List<string>();
        if (plan.SchemaVersion != PlanConstants.SchemaVersion)
            errors.Add($"Unsupported schema_version {plan.SchemaVersion}; expected {PlanConstants.SchemaVersion}.");
        if (!string.Equals(plan.Ordering, PlanConstants.OrderingPairedBalanced, StringComparison.Ordinal))
            errors.Add($"Unsupported ordering '{plan.Ordering}'.");
        if (plan.SchedulerVersion != PlanConstants.SchedulerVersion)
            errors.Add($"Unsupported scheduler_version {plan.SchedulerVersion}; expected {PlanConstants.SchedulerVersion}.");
        if (plan.SuiteVersion.HasValue && plan.SuiteVersion.Value <= 0)
            errors.Add("suite_version must be positive.");
        string[] suiteLabels = plan.SuiteLabels ?? [];
        if (suiteLabels.Any(label => string.IsNullOrWhiteSpace(label)))
            errors.Add("suite_labels contains an empty label.");
        if (suiteLabels.Distinct(StringComparer.Ordinal).Count() != suiteLabels.Length)
            errors.Add("suite_labels contains duplicate labels.");
        if (plan.AttemptsPerTask <= 0)
            errors.Add("attempts_per_task must be positive.");
        if (plan.Workers <= 0)
            errors.Add("workers must be positive.");
        if (string.IsNullOrWhiteSpace(plan.HarborCommit))
            errors.Add("harbor_commit is empty.");
        if (string.IsNullOrWhiteSpace(plan.Model))
            errors.Add("model is empty.");
        if (string.IsNullOrWhiteSpace(plan.Provider))
            errors.Add("provider is empty.");
        if (string.IsNullOrWhiteSpace(plan.PricingSnapshot))
            errors.Add("pricing_snapshot is empty.");
        if (string.IsNullOrWhiteSpace(plan.PricingSnapshotSha256))
            errors.Add("pricing_snapshot_sha256 is empty.");
        if (string.IsNullOrWhiteSpace(plan.PermissionProfile))
            errors.Add("permission_profile is empty.");
        if (string.IsNullOrWhiteSpace(plan.SkillsFixture))
            errors.Add("skills_fixture is empty.");
        if (string.IsNullOrWhiteSpace(plan.SkillsFixtureFingerprint))
            errors.Add("skills_fixture_fingerprint is empty.");

        string[] arms = plan.Arms ?? [];
        bool paired = arms.Length == 2;
        if (arms.Length == 1)
        {
            if (!string.Equals(arms[0], PlanConstants.ArmSingle, StringComparison.Ordinal))
                errors.Add($"Single-arm plan must use arm '{PlanConstants.ArmSingle}'.");
        }
        else if (paired)
        {
            if (!string.Equals(arms[0], PlanConstants.ArmBaseline, StringComparison.Ordinal)
                || !string.Equals(arms[1], PlanConstants.ArmTreatment, StringComparison.Ordinal))
                errors.Add("Paired plan arms must be baseline and treatment in that order.");
        }
        else
        {
            errors.Add("Plan must declare one or two arms.");
        }

        var armSet = arms.ToHashSet(StringComparer.Ordinal);
        var profileByArm = new Dictionary<string, PlanProfile>(StringComparer.Ordinal);
        if (plan.Profiles is null || plan.Profiles.Count == 0)
        {
            errors.Add("Plan has no profiles.");
        }
        else
        {
            if (plan.Profiles.Count != arms.Length)
                errors.Add($"Plan profiles count {plan.Profiles.Count} does not match arms count {arms.Length}.");
            var seenFingerprints = new HashSet<string>(StringComparer.Ordinal);
            foreach (PlanProfile profile in plan.Profiles)
            {
                if (profile is null)
                {
                    errors.Add("Plan contains a null profile.");
                    continue;
                }

                if (string.IsNullOrWhiteSpace(profile.Arm) || !armSet.Contains(profile.Arm))
                    errors.Add($"Profile arm '{profile.Arm}' is not declared in arms.");
                else if (!profileByArm.TryAdd(profile.Arm, profile))
                    errors.Add($"Duplicate profile for arm '{profile.Arm}'.");
                if (string.IsNullOrWhiteSpace(profile.Path))
                    errors.Add($"Profile for arm '{profile.Arm}' has no path.");
                if (string.IsNullOrWhiteSpace(profile.ProfileFingerprint))
                    errors.Add($"Profile for arm '{profile.Arm}' has no fingerprint.");
                else if (!seenFingerprints.Add(profile.ProfileFingerprint))
                    errors.Add($"Duplicate profile fingerprint '{profile.ProfileFingerprint}'.");
                if (!string.Equals(profile.Model, plan.Model, StringComparison.Ordinal)
                    || !string.Equals(profile.Provider, plan.Provider, StringComparison.Ordinal))
                    errors.Add($"Profile for arm '{profile.Arm}' does not match plan model/provider.");
            }

            foreach (string arm in arms)
            {
                if (!profileByArm.ContainsKey(arm))
                    errors.Add($"Plan has no profile for arm '{arm}'.");
            }
        }

        var taskIds = new HashSet<string>(StringComparer.Ordinal);
        List<PlanTask> tasks = plan.Tasks ?? [];
        if (tasks.Count == 0)
        {
            errors.Add("Plan has no tasks.");
        }
        else
        {
            foreach (PlanTask task in tasks)
            {
                if (task is null || string.IsNullOrWhiteSpace(task.Id))
                {
                    errors.Add("Plan contains a task with an empty id.");
                    continue;
                }

                if (!taskIds.Add(task.Id))
                    errors.Add($"Duplicate task id '{task.Id}' in plan.");
                if (task.FixtureVersion < 0)
                    errors.Add($"Task '{task.Id}' has negative fixture_version.");
                if (string.IsNullOrWhiteSpace(task.ConfigHash))
                    errors.Add($"Task '{task.Id}' has no config_hash.");
                if (string.IsNullOrWhiteSpace(task.FixtureHash))
                    errors.Add($"Task '{task.Id}' has no fixture_hash.");
                if (string.IsNullOrWhiteSpace(task.VerifierHash))
                    errors.Add($"Task '{task.Id}' has no verifier_hash.");
            }
        }

        List<PlanEntry> entries = plan.Entries ?? [];
        if (entries.Count == 0)
        {
            errors.Add("Plan has no entries.");
            return errors.Count == 0 ? Result.Success() : Result.Failure(string.Join(" | ", errors));
        }

        int expectedEntries = tasks.Count * plan.AttemptsPerTask * arms.Length;
        if (entries.Count != expectedEntries)
            errors.Add($"Plan entries count {entries.Count} does not match expected coverage {expectedEntries}.");

        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var pairTargets = new Dictionary<string, (string Task, int Attempt)>(StringComparer.Ordinal);
        var countsByPair = new Dictionary<string, int>(StringComparer.Ordinal);
        var armsByPair = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        for (int index = 0; index < entries.Count; index++)
        {
            PlanEntry entry = entries[index];
            if (entry is null)
            {
                errors.Add($"Plan entry at index {index} is null.");
                continue;
            }

            if (entry.Sequence != index)
                errors.Add($"Plan entry at index {index} has sequence {entry.Sequence}.");
            if (string.IsNullOrWhiteSpace(entry.PairId))
                errors.Add($"Plan entry at index {index} has no pair_id.");
            if (string.IsNullOrWhiteSpace(entry.Task) || !taskIds.Contains(entry.Task))
                errors.Add($"Plan entry at index {index} references unknown task '{entry.Task}'.");
            if (entry.Attempt < 1 || entry.Attempt > plan.AttemptsPerTask)
                errors.Add($"Plan entry at index {index} has invalid attempt {entry.Attempt}.");
            if (string.IsNullOrWhiteSpace(entry.Arm) || !armSet.Contains(entry.Arm))
                errors.Add($"Plan entry at index {index} has unknown arm '{entry.Arm}'.");
            if (string.IsNullOrWhiteSpace(entry.ProfileFingerprint))
                errors.Add($"Plan entry at index {index} has no profile_fingerprint.");
            else if (profileByArm.TryGetValue(entry.Arm, out PlanProfile? armProfile)
                     && armProfile is not null
                     && !string.Equals(armProfile.ProfileFingerprint, entry.ProfileFingerprint, StringComparison.Ordinal))
                errors.Add($"Plan entry at index {index} profile_fingerprint does not match arm '{entry.Arm}'.");

            string expectedPairId = AttemptLayout.PairId(entry.Task, entry.Attempt);
            if (!string.IsNullOrWhiteSpace(entry.PairId)
                && !string.Equals(entry.PairId, expectedPairId, StringComparison.Ordinal))
                errors.Add($"Plan entry at index {index} pair_id '{entry.PairId}' does not match '{expectedPairId}'.");

            string key = $"{entry.Task}\u001f{entry.Attempt}\u001f{entry.Arm}";
            if (!seenKeys.Add(key))
                errors.Add($"Duplicate plan entry for task '{entry.Task}', attempt {entry.Attempt}, arm '{entry.Arm}'.");

            if (!string.IsNullOrWhiteSpace(entry.PairId))
            {
                if (pairTargets.TryGetValue(entry.PairId, out (string Task, int Attempt) target))
                {
                    if (!string.Equals(target.Task, entry.Task, StringComparison.Ordinal) || target.Attempt != entry.Attempt)
                        errors.Add($"Pair id '{entry.PairId}' maps to more than one task/attempt.");
                }
                else
                {
                    pairTargets[entry.PairId] = (entry.Task, entry.Attempt);
                }

                countsByPair[entry.PairId] = countsByPair.GetValueOrDefault(entry.PairId) + 1;
                if (!armsByPair.TryGetValue(entry.PairId, out HashSet<string>? pairArms))
                {
                    pairArms = new HashSet<string>(StringComparer.Ordinal);
                    armsByPair[entry.PairId] = pairArms;
                }

                pairArms.Add(entry.Arm);
            }
        }

        foreach (string taskId in taskIds.OrderBy(id => id, StringComparer.Ordinal))
        {
            for (int attempt = 1; attempt <= plan.AttemptsPerTask; attempt++)
            {
                string pairId = AttemptLayout.PairId(taskId, attempt);
                int count = countsByPair.GetValueOrDefault(pairId);
                if (count != arms.Length)
                    errors.Add($"Pair '{pairId}' covers {count} arm entries; expected {arms.Length}.");
                if (!armsByPair.TryGetValue(pairId, out HashSet<string>? pairArms)
                    || pairArms is null
                    || pairArms.Count != arms.Length
                    || arms.Any(arm => !pairArms.Contains(arm)))
                    errors.Add($"Pair '{pairId}' does not cover all arms.");
                if (paired && count == arms.Length && pairArms is not null && pairArms.Count != 2)
                    errors.Add($"Paired pair '{pairId}' must cover both baseline and treatment.");
            }
        }

        return errors.Count == 0 ? Result.Success() : Result.Failure(string.Join(" | ", errors));
    }
}

internal static class EvaluationPlanStore
{
    public static string PlanPath(string batchDir) => Path.Combine(batchDir, PlanConstants.PlanFileName);

    public static bool Exists(string batchDir) => File.Exists(PlanPath(batchDir));

    public static string Serialize(EvaluationPlan plan) =>
        JsonSerializer.Serialize(plan, ArtifactJsonContext.Default.EvaluationPlan);

    public static Result<EvaluationPlan> LoadFromBatch(string batchDir)
    {
        string path = PlanPath(batchDir);
        if (!File.Exists(path))
            return Result.Failure<EvaluationPlan>($"Evaluation plan not found: {path}.");
        try
        {
            EvaluationPlan? plan = JsonSerializer.Deserialize(
                File.ReadAllText(path), ArtifactJsonContext.Default.EvaluationPlan);
            if (plan is null)
                return Result.Failure<EvaluationPlan>($"Invalid evaluation plan: {path}.");
            Result validation = EvaluationPlanValidator.Validate(plan);
            if (validation.IsFailure)
                return Result.Failure<EvaluationPlan>($"Invalid evaluation plan {path}: {validation.Error}");
            return Result.Success(plan);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return Result.Failure<EvaluationPlan>($"Cannot read evaluation plan {path}: {ex.Message}");
        }
    }

    public static Result<EvaluationPlan> WriteOrVerify(string batchDir, EvaluationPlan plan)
    {
        Result validation = EvaluationPlanValidator.Validate(plan);
        if (validation.IsFailure)
            return Result.Failure<EvaluationPlan>($"Invalid evaluation plan: {validation.Error}");

        string path = PlanPath(batchDir);
        string tempPath = path + ".tmp";
        try
        {
            Directory.CreateDirectory(batchDir);
            if (File.Exists(path))
            {
                Result<EvaluationPlan> loaded = LoadFromBatch(batchDir);
                if (loaded.IsFailure)
                    return Result.Failure<EvaluationPlan>(loaded.Error);
                string existing = Serialize(loaded.Value);
                string requested = Serialize(plan);
                if (!string.Equals(existing, requested, StringComparison.Ordinal))
                    return Result.Failure<EvaluationPlan>(
                        $"Existing evaluation plan '{path}' does not match this run; use a new batch id or matching seed, profiles and tasks.");
                return Result.Success(loaded.Value);
            }

            File.WriteAllText(tempPath, Serialize(plan));
            File.Move(tempPath, path, overwrite: false);
            return Result.Success(plan);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                _ = cleanup;
            }

            return Result.Failure<EvaluationPlan>($"Cannot write evaluation plan {path}: {ex.Message}");
        }
    }
}

internal static class PlanHashing
{
    public static string Sha256Text(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    public static string Sha256File(string path) =>
        File.Exists(path)
            ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant()
            : string.Empty;

    public static string Sha256Directory(string root)
    {
        if (!Directory.Exists(root))
            return Sha256Entries(Array.Empty<(string Name, byte[] Content)>());
        var entries = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(file => (Name: Path.GetRelativePath(root, file), Content: File.ReadAllBytes(file)))
            .ToList();
        return Sha256Entries(entries);
    }

    public static string Sha256Entries(IEnumerable<(string Name, byte[] Content)> entries)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach ((string name, byte[] content) in entries.OrderBy(e => EvalPath.Normalize(e.Name), StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(EvalPath.Normalize(name) + "\n"));
            hash.AppendData(content);
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }
}
