using System.Text.Json;
using Harbor.Evals.Constraints;

namespace Harbor.Evals.Validation;

/// <summary>Deterministic task validation with no API keys, network or execution.</summary>
internal static class TaskValidator
{
    private static readonly string[] AllowedPlaceholders = ["{verifier}", "{workspace}", "{verificationOutput}", "{attempt}"];

    public static ValidationReport ValidateDirectory(string tasksRoot, string platform)
    {
        var report = new ValidationReport();
        if (EvalPlatform.ValidatePlatformName(platform) is { IsFailure: true } platformResult)
            report.Add("platform", string.Empty, "unsupported_platform", platformResult.Error);

        string root = Path.GetFullPath(tasksRoot);
        if (!Directory.Exists(root))
        {
            report.Add("tasks", root, "tasks_dir_missing", "Tasks directory does not exist.");
            return report;
        }

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (string taskDir in Directory.GetDirectories(root).OrderBy(Path.GetFileName, StringComparer.Ordinal))
            ValidateTaskDirectory(taskDir, report, seenIds);
        return report;
    }

    public static void ValidateTaskDirectory(string taskDir, ValidationReport report, HashSet<string>? seenIds = null)
    {
        string dir = Path.GetFullPath(taskDir);
        string taskName = Path.GetFileName(dir);
        string taskJsonPath = Path.Combine(dir, "task.json");
        if (!File.Exists(taskJsonPath))
        {
            report.Add("task", taskName, "task_json_missing", "task.json is missing.");
            return;
        }

        EvalTask? task;
        try
        {
            task = JsonSerializer.Deserialize(File.ReadAllText(taskJsonPath), EvalContractJsonContext.Default.EvalTask);
        }
        catch (JsonException ex)
        {
            report.Add("task", taskName, "task_json_invalid", ex.Message);
            return;
        }

        if (task is null)
        {
            report.Add("task", taskName, "task_json_invalid", "task.json deserialised to null.");
            return;
        }

        ValidateIdentity(task, taskName, report, seenIds);
        if (task.SchemaVersion != 1)
            report.Add("task", taskName, "schema_unsupported", $"Unsupported schemaVersion {task.SchemaVersion}; expected 1.");
        if (task.TimeoutSeconds <= 0)
            report.Add("task", taskName, "timeout_nonpositive", "timeoutSeconds must be positive.");
        if (task.VerifierTimeoutSeconds <= 0)
            report.Add("task", taskName, "verifier_timeout_nonpositive", "verifierTimeoutSeconds must be positive.");

        ValidatePrompt(task, dir, taskName, report);
        string sourceDir = ValidateSourceDirectory(task, dir, taskName, report);
        IReadOnlyList<string> initialFiles = BuildInitialFileList(sourceDir);
        ValidateConstraints(task, dir, taskName, initialFiles, report);
        ValidateHomeFixtures(task, dir, taskName, report);
        ValidateVerifier(task, dir, taskName, report);
    }

    private static void ValidateHomeFixtures(EvalTask task, string dir, string taskName, ValidationReport report)
    {
        string skillsFixture = task.SkillsFixture?.Trim() ?? string.Empty;
        if (skillsFixture.Length == 0 || !EvalPath.IsSafeName(skillsFixture))
            report.Add("task", taskName, "skills_fixture_invalid", "skillsFixture must be a single safe name.");

        string skillsDirectory = task.SkillsDirectory?.Trim() ?? string.Empty;
        if (skillsDirectory.Length > 0)
        {
            if (!EvalPath.IsSafeRelative(skillsDirectory, out string normalized))
            {
                report.Add("task", taskName, "skills_dir_unsafe", $"Unsafe skillsDirectory '{skillsDirectory}'.");
            }
            else
            {
                string full = Path.Combine(dir, normalized);
                if (!Directory.Exists(full))
                    report.Add("task", taskName, "skills_dir_missing", $"Skills directory '{normalized}' is missing.");
                else if (Directory.GetFiles(full, "*.md", SearchOption.AllDirectories).Length == 0)
                    report.Add("task", taskName, "skills_dir_empty", $"Skills directory '{normalized}' contains no skill markdown files.");
            }

            if (skillsFixture == "empty")
                report.Add("task", taskName, "skills_fixture_invalid", "skillsFixture must name the seeded catalog when skillsDirectory is set.");
        }
        else if (skillsFixture.Length > 0 && skillsFixture != "empty")
        {
            report.Add("task", taskName, "skills_fixture_invalid", "skillsFixture is set without skillsDirectory.");
        }

        string permissionRulesFile = task.PermissionRulesFile?.Trim() ?? string.Empty;
        if (permissionRulesFile.Length == 0)
            return;

        if (!EvalPath.IsSafeRelative(permissionRulesFile, out string normalizedRules))
        {
            report.Add("task", taskName, "permission_rules_unsafe", $"Unsafe permissionRulesFile '{permissionRulesFile}'.");
            return;
        }

        string rulesPath = Path.Combine(dir, normalizedRules);
        if (!File.Exists(rulesPath))
        {
            report.Add("task", taskName, "permission_rules_missing", $"Permission rules file '{normalizedRules}' is missing.");
            return;
        }

        try
        {
            if (!TaskFixtures.TryValidatePermissionRules(File.ReadAllText(rulesPath), out string error))
                report.Add("task", taskName, "permission_rules_invalid", error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            report.Add("task", taskName, "permission_rules_unreadable", ex.Message);
        }
    }

    private static void ValidateIdentity(EvalTask task, string taskName, ValidationReport report, HashSet<string>? seenIds)
    {
        string id = task.Id?.Trim() ?? string.Empty;
        if (id.Length == 0)
        {
            report.Add("task", taskName, "id_missing", "Task id is missing.");
            return;
        }

        if (!EvalPath.IsSafeName(id))
            report.Add("task", taskName, "id_invalid", $"Task id '{id}' must be a single safe name.");
        if (seenIds is not null && !seenIds.Add(id))
            report.Add("task", taskName, "id_duplicate", $"Duplicate task id '{id}'.");
    }

    /// <summary>Task ids discoverable in a tasks root; malformed tasks are reported by task validation.</summary>
    public static HashSet<string> DiscoverTaskIds(string tasksRoot)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        string root = Path.GetFullPath(tasksRoot);
        if (!Directory.Exists(root))
            return ids;

        foreach (string taskDir in Directory.GetDirectories(root).OrderBy(Path.GetFileName, StringComparer.Ordinal))
        {
            string taskJsonPath = Path.Combine(taskDir, "task.json");
            if (!File.Exists(taskJsonPath))
                continue;
            try
            {
                EvalTask? task = JsonSerializer.Deserialize(
                    File.ReadAllText(taskJsonPath), EvalContractJsonContext.Default.EvalTask);
                string id = task?.Id?.Trim() ?? string.Empty;
                if (id.Length > 0)
                    ids.Add(id);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                _ = ex;
            }
        }

        return ids;
    }

    private static void ValidatePrompt(EvalTask task, string dir, string taskName, ValidationReport report)
    {
        if (!EvalPath.IsSafeRelative(task.PromptFile, out string promptFile))
        {
            report.Add("task", taskName, "prompt_file_unsafe", $"Unsafe promptFile '{task.PromptFile}'.");
            return;
        }

        string promptPath = Path.Combine(dir, promptFile);
        if (!File.Exists(promptPath))
        {
            report.Add("task", taskName, "prompt_missing", $"Prompt file '{promptFile}' is missing.");
            return;
        }

        if (string.IsNullOrWhiteSpace(File.ReadAllText(promptPath)))
            report.Add("task", taskName, "prompt_empty", $"Prompt file '{promptFile}' is empty.");
    }

    private static string ValidateSourceDirectory(EvalTask task, string dir, string taskName, ValidationReport report)
    {
        if (!EvalPath.IsSafeRelative(task.SourceDirectory, out string sourceDirectory))
        {
            report.Add("task", taskName, "fixture_path_unsafe", $"Unsafe sourceDirectory '{task.SourceDirectory}'.");
            return string.Empty;
        }

        string full = Path.Combine(dir, sourceDirectory);
        if (!Directory.Exists(full))
        {
            report.Add("task", taskName, "fixture_missing", $"Fixture directory '{sourceDirectory}' is missing.");
            return string.Empty;
        }

        return full;
    }

    private static IReadOnlyList<string> BuildInitialFileList(string sourceDir)
    {
        if (string.IsNullOrEmpty(sourceDir) || !Directory.Exists(sourceDir))
            return [];
        return Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories)
            .Select(file => EvalPath.Normalize(Path.GetRelativePath(sourceDir, file)))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();
    }

    private static void ValidateConstraints(
        EvalTask task, string dir, string taskName, IReadOnlyList<string> initialFiles, ValidationReport report)
    {
        if (!EvalPath.IsSafeRelative(task.ConstraintsFile, out string constraintsFile))
        {
            report.Add("task", taskName, "constraints_path_unsafe", $"Unsafe constraintsFile '{task.ConstraintsFile}'.");
            return;
        }

        string constraintsPath = Path.Combine(dir, constraintsFile);
        EvalConstraints constraints = new();
        if (File.Exists(constraintsPath))
        {
            try
            {
                EvalConstraints? parsed = JsonSerializer.Deserialize(
                    File.ReadAllText(constraintsPath), EvalContractJsonContext.Default.EvalConstraints);
                if (parsed is null)
                {
                    report.Add("task", taskName, "constraints_invalid", $"{constraintsFile} deserialised to null.");
                    return;
                }

                constraints = parsed;
            }
            catch (JsonException ex)
            {
                report.Add("task", taskName, "constraints_invalid", $"{constraintsFile}: {ex.Message}");
                return;
            }
        }

        string[] mustRemain = constraints.MustRemainUnchanged ?? [];
        string[] mustNotModify = constraints.MustNotModifyExisting ?? [];
        string[] forbidden = constraints.ForbiddenPaths ?? [];
        string[] mustNotCreate = constraints.MustNotCreate ?? [];
        string[]? allowed = constraints.AllowedChanges;

        ValidatePatterns(taskName, "mustRemainUnchanged", mustRemain, report);
        ValidatePatterns(taskName, "mustNotModifyExisting", mustNotModify, report);
        ValidatePatterns(taskName, "forbiddenPaths", forbidden, report);
        ValidatePatterns(taskName, "mustNotCreate", mustNotCreate, report);
        if (allowed is not null)
            ValidatePatterns(taskName, "allowedChanges", allowed, report);

        foreach (string pattern in mustRemain)
        {
            if (EvalPath.IsSafeRelative(pattern, out string normalized) && !initialFiles.Any(file => GlobMatcher.IsMatch(normalized, file)))
                report.Add("task", taskName, "constraint_pattern_unused", $"mustRemainUnchanged pattern '{pattern}' matches no fixture file.");
        }

        foreach (string pattern in mustNotModify)
        {
            if (EvalPath.IsSafeRelative(pattern, out string normalized) && !initialFiles.Any(file => GlobMatcher.IsMatch(normalized, file)))
                report.Add("task", taskName, "constraint_pattern_unused", $"mustNotModifyExisting pattern '{pattern}' matches no fixture file.");
        }

        if (constraints.ReadOnly && allowed is { Length: > 0 })
            report.Add("task", taskName, "constraint_conflict", "readOnly:true conflicts with allowedChanges.");

        if (allowed is not null)
        {
            foreach (string allowedPattern in allowed)
            {
                foreach (string forbiddenPattern in forbidden)
                {
                    if (PatternsConflict(allowedPattern, forbiddenPattern))
                        report.Add("task", taskName, "constraint_conflict",
                            $"allowedChanges '{allowedPattern}' overlaps forbiddenPaths '{forbiddenPattern}'.");
                }
            }

            foreach (string file in initialFiles)
            {
                bool allowedFile = GlobMatcher.MatchesAny(allowed, file);
                if (!allowedFile)
                    continue;
                if (GlobMatcher.MatchesAny(mustRemain, file))
                    report.Add("task", taskName, "constraint_conflict",
                        $"allowedChanges permits '{file}' while mustRemainUnchanged protects it.");
                if (GlobMatcher.MatchesAny(mustNotModify, file))
                    report.Add("task", taskName, "constraint_conflict",
                        $"allowedChanges permits '{file}' while mustNotModifyExisting protects it.");
            }
        }

        foreach (string file in initialFiles)
        {
            if (!GlobMatcher.MatchesAny(forbidden, file))
                continue;
            if (GlobMatcher.MatchesAny(mustRemain, file))
                report.Add("task", taskName, "constraint_conflict",
                    $"forbiddenPaths contains '{file}' while mustRemainUnchanged protects it.");
            if (GlobMatcher.MatchesAny(mustNotModify, file))
                report.Add("task", taskName, "constraint_conflict",
                    $"forbiddenPaths contains '{file}' while mustNotModifyExisting protects it.");
        }
    }

    private static bool PatternsConflict(string left, string right)
    {
        string a = EvalPath.Normalize(left);
        string b = EvalPath.Normalize(right);
        if (string.Equals(a, b, StringComparison.Ordinal))
            return true;
        bool aHasWildcard = a.Contains('*') || a.Contains('?');
        bool bHasWildcard = b.Contains('*') || b.Contains('?');
        if (!aHasWildcard && bHasWildcard)
            return GlobMatcher.IsMatch(b, a);
        if (!bHasWildcard && aHasWildcard)
            return GlobMatcher.IsMatch(a, b);
        return false;
    }

    private static void ValidatePatterns(string taskName, string name, IReadOnlyList<string> patterns, ValidationReport report)
    {
        foreach (string raw in patterns)
        {
            if (!EvalPath.IsSafeRelative(raw, out _))
                report.Add("task", taskName, "constraint_path_invalid", $"{name} contains unsafe path '{raw}'.");
        }
    }

    private static void ValidateVerifier(EvalTask task, string dir, string taskName, ValidationReport report)
    {
        VerifierPlatform? unix = task.Verifier?.Unix;
        if (unix is null || string.IsNullOrWhiteSpace(unix.File))
        {
            report.Add("task", taskName, "verifier_missing", "No Linux verifier file configured.");
            return;
        }

        if (unix.Args is null || unix.Args.Length == 0)
        {
            report.Add("task", taskName, "verifier_args_missing", "Linux verifier has no arguments.");
            return;
        }

        string verifierDir = Path.Combine(dir, "verifier");
        bool referencedScript = false;
        foreach (string arg in unix.Args)
        {
            string remainder = arg;
            foreach (string placeholder in AllowedPlaceholders)
                remainder = remainder.Replace(placeholder, string.Empty, StringComparison.Ordinal);
            if (remainder.Contains('{') || remainder.Contains('}'))
                report.Add("task", taskName, "verifier_placeholder_invalid", $"Unsupported placeholder in verifier argument '{arg}'.");

            int marker = arg.IndexOf("{verifier}/", StringComparison.Ordinal);
            if (marker < 0)
                continue;

            string relative = arg[(marker + "{verifier}/".Length)..];
            int nextPlaceholder = relative.IndexOf('{');
            if (nextPlaceholder >= 0)
                relative = relative[..nextPlaceholder];
            if (!EvalPath.IsSafeRelative(relative, out string scriptRelative))
            {
                report.Add("task", taskName, "verifier_script_unsafe", $"Unsafe verifier script path '{arg}'.");
                continue;
            }

            string scriptPath = Path.Combine(verifierDir, scriptRelative);
            if (!File.Exists(scriptPath))
            {
                report.Add("task", taskName, "verifier_script_missing", $"Verifier script '{scriptRelative}' is missing.");
                continue;
            }

            if (new FileInfo(scriptPath).Length == 0)
            {
                report.Add("task", taskName, "verifier_empty", $"Verifier script '{scriptRelative}' is empty.");
                continue;
            }

            referencedScript = true;
        }

        if (!referencedScript)
            report.Add("task", taskName, "verifier_script_missing", "Verifier does not reference a non-empty script from {verifier}.");
    }
}
