using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Evals.Planning;
using Harbor.Evals.Telemetry;

namespace Harbor.Evals.Comparison;

internal sealed class AttemptArtifact
{
    public string AttemptDir { get; init; } = string.Empty;
    public string RelativePath { get; init; } = string.Empty;
    public string Task { get; init; } = string.Empty;
    public int Attempt { get; init; }
    public string? PairId { get; init; }
    public string? Arm { get; init; }
    public string? Profile { get; init; }
    public string? ProfileFingerprint { get; init; }
    public string? Model { get; init; }
    public string? Provider { get; init; }
    public string? HarborCommit { get; init; }
    public int? FixtureVersion { get; init; }
    public int? Seed { get; init; }
    public int? Workers { get; init; }
    public string? Ordering { get; init; }
    public string? Suite { get; init; }
    public int? SuiteVersion { get; init; }
    public double DurationS { get; init; }
    public bool Complete { get; init; }
    public string? IncompleteReason { get; init; }
    public string TaskOutcome { get; init; } = "inconclusive";
    public string ConstraintsOutcome { get; init; } = "not_evaluated";
    public string? PrimaryFailure { get; init; }
    public AttemptUsage Usage { get; init; } = new();
    public TraceStatsArtifact Trace { get; init; } = new();
}

internal sealed class BatchArtifacts
{
    public string Directory { get; init; } = string.Empty;
    public string BatchName { get; init; } = string.Empty;
    public EvaluationPlan? Plan { get; init; }
    public string? PlanSha256 { get; init; }
    public PricingSnapshot? PricingSnapshot { get; init; }
    public string? PricingSnapshotSha256 { get; init; }
    public List<AttemptArtifact> Attempts { get; init; } = [];
}

internal static class BatchArtifactsLoader
{
    public static Result<BatchArtifacts> Load(string batchDir)
    {
        if (string.IsNullOrWhiteSpace(batchDir))
            return Result.Failure<BatchArtifacts>("Batch directory is empty.");
        string fullDir;
        try
        {
            fullDir = Path.GetFullPath(batchDir);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Result.Failure<BatchArtifacts>($"Invalid batch directory '{batchDir}': {ex.Message}");
        }

        if (!Directory.Exists(fullDir))
            return Result.Failure<BatchArtifacts>($"Batch directory not found: {fullDir}.");

        EvaluationPlan? plan = null;
        string? planSha = null;
        if (EvaluationPlanStore.Exists(fullDir))
        {
            Result<EvaluationPlan> planResult = EvaluationPlanStore.LoadFromBatch(fullDir);
            if (planResult.IsFailure)
                return Result.Failure<BatchArtifacts>(planResult.Error);
            plan = planResult.Value;
            planSha = PlanHashing.Sha256File(EvaluationPlanStore.PlanPath(fullDir));
        }

        PricingSnapshot? snapshot = null;
        string? snapshotSha = null;
        string snapshotPath = Path.Combine(fullDir, PricingSnapshotStore.SnapshotFileName);
        if (File.Exists(snapshotPath))
        {
            Result<PricingSnapshot> snapshotResult = PricingSnapshotStore.LoadBatch(fullDir);
            if (snapshotResult.IsFailure)
                return Result.Failure<BatchArtifacts>(snapshotResult.Error);
            snapshot = snapshotResult.Value;
            snapshotSha = PlanHashing.Sha256File(snapshotPath);
        }

        var attempts = new List<AttemptArtifact>();
        try
        {
            foreach (string taskDir in Directory.GetDirectories(fullDir)
                         .OrderBy(Path.GetFileName, StringComparer.Ordinal))
            {
                foreach (string attemptDir in EnumerateAttemptDirectories(taskDir))
                {
                    attempts.Add(ReadAttempt(fullDir, taskDir, attemptDir, snapshot));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Failure<BatchArtifacts>($"Cannot enumerate batch {fullDir}: {ex.Message}");
        }

        attempts.Sort((left, right) =>
        {
            int byTask = string.Compare(left.Task, right.Task, StringComparison.Ordinal);
            if (byTask != 0)
                return byTask;
            int byAttempt = left.Attempt.CompareTo(right.Attempt);
            if (byAttempt != 0)
                return byAttempt;
            int byArm = string.Compare(left.Arm ?? string.Empty, right.Arm ?? string.Empty, StringComparison.Ordinal);
            return byArm != 0 ? byArm : string.Compare(left.RelativePath, right.RelativePath, StringComparison.Ordinal);
        });

        return Result.Success(new BatchArtifacts
        {
            Directory = fullDir,
            BatchName = Path.GetFileName(fullDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
            Plan = plan,
            PlanSha256 = planSha,
            PricingSnapshot = snapshot,
            PricingSnapshotSha256 = snapshotSha,
            Attempts = attempts,
        });
    }

    private static IEnumerable<string> EnumerateAttemptDirectories(string taskDir)
    {
        var dirs = new List<string>();
        dirs.AddRange(Directory.GetDirectories(taskDir, "attempt-*", SearchOption.TopDirectoryOnly));
        foreach (string childDir in Directory.GetDirectories(taskDir, "*", SearchOption.TopDirectoryOnly)
                     .Where(dir => !Path.GetFileName(dir).StartsWith("attempt-", StringComparison.Ordinal))
                     .OrderBy(Path.GetFileName, StringComparer.Ordinal))
        {
            dirs.AddRange(Directory.GetDirectories(childDir, "attempt-*", SearchOption.TopDirectoryOnly));
        }

        return dirs.OrderBy(
            dir => Path.GetRelativePath(taskDir, dir).Replace('\\', '/'),
            StringComparer.Ordinal);
    }

    private static AttemptArtifact ReadAttempt(
        string batchDir,
        string taskDir,
        string attemptDir,
        PricingSnapshot? snapshot)
    {
        string relative = Path.GetRelativePath(batchDir, attemptDir).Replace('\\', '/');
        string taskFromPath = Path.GetFileName(taskDir);
        int? attemptFromPath = AttemptNumberFromDirectory(Path.GetFileName(attemptDir));
        string? armFromPath = ArmFromPath(taskDir, attemptDir);

        JsonElement? attemptJson = TryReadObject(Path.Combine(attemptDir, "attempt.json"), out string? attemptError);
        JsonElement? verdictJson = TryReadObject(Path.Combine(attemptDir, "verdict.json"), out string? verdictError);

        string task = attemptJson is JsonElement a ? GetStringLoose(a, "task") ?? taskFromPath : taskFromPath;
        int attempt = attemptJson is JsonElement a2 ? GetIntLoose(a2, "attempt") ?? attemptFromPath ?? 0 : attemptFromPath ?? 0;
        string? arm = attemptJson is JsonElement a3 ? GetStringLoose(a3, "arm") ?? armFromPath : armFromPath;
        if (string.IsNullOrWhiteSpace(arm))
            arm = null;

        string? pairId = attemptJson is JsonElement a4 ? GetStringLoose(a4, "pair_id", "pairId") : null;
        if (string.IsNullOrWhiteSpace(pairId))
            pairId = !string.IsNullOrWhiteSpace(task) && attempt > 0 ? AttemptLayout.PairId(task, attempt) : null;

        string? model = attemptJson is JsonElement a5 ? GetStringLoose(a5, "model") : null;
        string? provider = attemptJson is JsonElement a6 ? GetStringLoose(a6, "provider") : null;

        bool complete = attemptJson is not null && verdictJson is not null;
        string? incompleteReason = null;
        if (attemptJson is null && verdictJson is null)
            incompleteReason = "missing_attempt_and_verdict";
        else if (attemptJson is null)
            incompleteReason = attemptError ?? "invalid_attempt_json";
        else if (verdictJson is null)
            incompleteReason = verdictError ?? "invalid_verdict_json";

        string outcome = verdictJson is JsonElement v
            ? NormalizeOutcome(GetStringLoose(v, "TaskOutcome", "taskOutcome", "task_outcome"))
            : "inconclusive";
        string constraints = verdictJson is JsonElement v2
            ? GetStringLoose(v2, "ConstraintsOutcome", "constraintsOutcome", "constraints_outcome") ?? "not_evaluated"
            : "not_evaluated";
        string? primaryFailure = verdictJson is JsonElement v3
            ? GetStringLoose(v3, "PrimaryFailure", "primaryFailure", "primary_failure")
            : null;

        AttemptUsage usage = new();
        TraceStatsArtifact trace = new();
        if (complete)
        {
            usage = LoadUsage(attemptDir, provider ?? string.Empty, model ?? string.Empty, snapshot);
            trace = LoadTrace(attemptDir);
        }

        return new AttemptArtifact
        {
            AttemptDir = attemptDir,
            RelativePath = relative,
            Task = task,
            Attempt = attempt,
            PairId = pairId,
            Arm = arm,
            Profile = attemptJson is JsonElement a7 ? GetStringLoose(a7, "profile") : null,
            ProfileFingerprint = attemptJson is JsonElement a8 ? GetStringLoose(a8, "profile_fingerprint", "profileFingerprint") : null,
            Model = model,
            Provider = provider,
            HarborCommit = attemptJson is JsonElement a9 ? GetStringLoose(a9, "harbor_commit", "harborCommit") : null,
            FixtureVersion = attemptJson is JsonElement a10 ? GetIntLoose(a10, "fixture") : null,
            Seed = attemptJson is JsonElement a11 ? GetIntLoose(a11, "seed") : null,
            Workers = attemptJson is JsonElement a12 ? GetIntLoose(a12, "workers") : null,
            Ordering = attemptJson is JsonElement a13 ? GetStringLoose(a13, "ordering") : null,
            Suite = attemptJson is JsonElement a14 ? GetStringLoose(a14, "suite") : null,
            SuiteVersion = attemptJson is JsonElement a15 ? GetIntLoose(a15, "suite_version") : null,
            DurationS = attemptJson is JsonElement a16 ? GetDoubleLoose(a16, "duration_s") ?? 0 : 0,
            Complete = complete,
            IncompleteReason = incompleteReason,
            TaskOutcome = outcome,
            ConstraintsOutcome = constraints,
            PrimaryFailure = primaryFailure,
            Usage = usage,
            Trace = trace,
        };
    }

    private static AttemptUsage LoadUsage(string attemptDir, string provider, string model, PricingSnapshot? snapshot)
    {
        string path = Path.Combine(attemptDir, "usage.json");
        if (File.Exists(path))
        {
            try
            {
                AttemptUsage? saved = JsonSerializer.Deserialize(File.ReadAllText(path), ArtifactJsonContext.Default.AttemptUsage);
                if (saved is not null)
                    return saved;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _ = ex;
            }
        }

        PricingSnapshot pricing = snapshot ?? PricingSnapshotStore.Unknown(model);
        return UsageAccumulator.Build(attemptDir, provider, model, pricing);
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

    private static string? ArmFromPath(string taskDir, string attemptDir)
    {
        string? parent = Path.GetDirectoryName(attemptDir);
        if (string.IsNullOrEmpty(parent))
            return null;
        return string.Equals(parent, taskDir, StringComparison.Ordinal) ? null : Path.GetFileName(parent);
    }

    private static int? AttemptNumberFromDirectory(string name)
    {
        const string prefix = "attempt-";
        if (!name.StartsWith(prefix, StringComparison.Ordinal))
            return null;
        return int.TryParse(name[prefix.Length..], out int attempt) ? attempt : null;
    }

    private static string NormalizeOutcome(string? outcome) =>
        outcome is "solved" or "failed" or "inconclusive" ? outcome : "inconclusive";

    private static JsonElement? TryReadObject(string path, out string? error)
    {
        error = null;
        if (!File.Exists(path))
        {
            error = path.EndsWith("attempt.json", StringComparison.Ordinal) ? "missing_attempt_json" : "missing_verdict_json";
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = path.EndsWith("attempt.json", StringComparison.Ordinal) ? "invalid_attempt_json" : "invalid_verdict_json";
                return null;
            }

            return document.RootElement.Clone();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            error = path.EndsWith("attempt.json", StringComparison.Ordinal) ? "invalid_attempt_json" : "invalid_verdict_json";
            return null;
        }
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
}
