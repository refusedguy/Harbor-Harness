using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Evals.Validation;

namespace Harbor.Evals;

/// <summary>Task + constraints + prompt loading. No execution here.</summary>
internal static class TaskLoader
{
    public static Result<EvalTask> Load(string taskDir)
    {
        try
        {
            string dir = Path.GetFullPath(taskDir);
            string taskJsonPath = Path.Combine(dir, "task.json");
            if (!File.Exists(taskJsonPath))
                return Result.Failure<EvalTask>($"Missing task.json in {taskDir}.");

            string taskJson = File.ReadAllText(taskJsonPath);
            EvalTask? task;
            try
            {
                task = JsonSerializer.Deserialize(taskJson, EvalContractJsonContext.Default.EvalTask);
            }
            catch (JsonException ex)
            {
                return Result.Failure<EvalTask>($"Invalid task.json in {taskDir}: {ex.Message}");
            }

            if (task is null)
                return Result.Failure<EvalTask>($"Invalid task.json in {taskDir}: null.");
            if (task.SchemaVersion != 1)
                return Result.Failure<EvalTask>($"Unsupported task schema {task.SchemaVersion} in {taskDir}.");
            if (string.IsNullOrWhiteSpace(task.Id))
                return Result.Failure<EvalTask>($"Task in {taskDir} has no id.");
            if (!EvalPath.IsSafeRelative(task.PromptFile, out string promptFile))
                return Result.Failure<EvalTask>($"Task '{task.Id}' has an unsafe promptFile '{task.PromptFile}'.");
            if (!EvalPath.IsSafeRelative(task.SourceDirectory, out string sourceDirectory))
                return Result.Failure<EvalTask>($"Task '{task.Id}' has an unsafe sourceDirectory '{task.SourceDirectory}'.");
            if (!EvalPath.IsSafeRelative(task.ConstraintsFile, out string constraintsFile))
                return Result.Failure<EvalTask>($"Task '{task.Id}' has an unsafe constraintsFile '{task.ConstraintsFile}'.");

            string promptPath = Path.Combine(dir, promptFile);
            if (!File.Exists(promptPath))
                return Result.Failure<EvalTask>($"Task '{task.Id}': prompt file '{promptFile}' is missing.");
            string prompt = File.ReadAllText(promptPath);
            if (string.IsNullOrWhiteSpace(prompt))
                return Result.Failure<EvalTask>($"Task '{task.Id}': prompt file '{promptFile}' is empty.");
            if (!Directory.Exists(Path.Combine(dir, sourceDirectory)))
                return Result.Failure<EvalTask>($"Task '{task.Id}': fixture directory '{sourceDirectory}' is missing.");
            if (task.TimeoutSeconds <= 0)
                return Result.Failure<EvalTask>($"Task '{task.Id}': timeoutSeconds must be positive.");
            if (task.VerifierTimeoutSeconds <= 0)
                return Result.Failure<EvalTask>($"Task '{task.Id}': verifierTimeoutSeconds must be positive.");

            task.Verifier ??= new VerifierSpec();
            task.Verifier.Unix ??= new VerifierPlatform();
            if (string.IsNullOrWhiteSpace(task.Verifier.Unix.File))
                return Result.Failure<EvalTask>($"Task '{task.Id}': no Linux verifier configured.");
            if (task.Verifier.Unix.Args is null || task.Verifier.Unix.Args.Length == 0)
                return Result.Failure<EvalTask>($"Task '{task.Id}': Linux verifier has no arguments.");

            Result<EvalConstraints> constraints = LoadConstraints(dir, constraintsFile);
            if (constraints.IsFailure)
                return Result.Failure<EvalTask>($"Task '{task.Id}': {constraints.Error}");

            Result skills = LoadSkillsFixture(task, dir);
            if (skills.IsFailure)
                return Result.Failure<EvalTask>($"Task '{task.Id}': {skills.Error}");
            Result permissionRules = LoadPermissionRules(task, dir);
            if (permissionRules.IsFailure)
                return Result.Failure<EvalTask>($"Task '{task.Id}': {permissionRules.Error}");

            task.TaskDir = dir;
            task.Prompt = prompt;
            task.Constraints = constraints.Value;
            return Result.Success(task);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return Result.Failure<EvalTask>($"Cannot load task {taskDir}: {ex.Message}");
        }
    }

    public static Result<IReadOnlyList<EvalTask>> LoadAll(
        string tasksRoot,
        IReadOnlyList<string>? only = null,
        IReadOnlyCollection<string>? taskIds = null)
    {
        try
        {
            string root = Path.GetFullPath(tasksRoot);
            if (!Directory.Exists(root))
                return Result.Failure<IReadOnlyList<EvalTask>>($"Tasks directory not found: {tasksRoot}.");

            string[] dirs = Directory.GetDirectories(root)
                .OrderBy(Path.GetFileName, StringComparer.Ordinal)
                .ToArray();

            List<(string Directory, string Id)> selection;
            if (taskIds is null)
            {
                selection = [];
                foreach (string taskDir in dirs)
                {
                    string name = Path.GetFileName(taskDir);
                    if (only is { Count: > 0 } && !only.Contains(name, StringComparer.OrdinalIgnoreCase))
                        continue;
                    selection.Add((taskDir, name));
                }
            }
            else
            {
                Result<List<(string Directory, string Id)>> resolved = ResolveTaskIds(root, dirs, taskIds, only);
                if (resolved.IsFailure)
                    return Result.Failure<IReadOnlyList<EvalTask>>(resolved.Error);
                selection = resolved.Value;
            }

            var tasks = new List<EvalTask>();
            var errors = new List<string>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach ((string taskDir, string name) in selection)
            {
                (EvalTask? task, string? error) = LoadForBatch(taskDir, ids);
                if (error is not null)
                    errors.Add($"{name}: {error}");
                else if (task is not null)
                    tasks.Add(task);
            }

            if (errors.Count > 0)
                return Result.Failure<IReadOnlyList<EvalTask>>(string.Join(" | ", errors));
            return Result.Success<IReadOnlyList<EvalTask>>(tasks);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Failure<IReadOnlyList<EvalTask>>($"Cannot enumerate tasks in {tasksRoot}: {ex.Message}");
        }
    }

    private static Result<List<(string Directory, string Id)>> ResolveTaskIds(
        string root,
        string[] dirs,
        IReadOnlyCollection<string> taskIds,
        IReadOnlyList<string>? only)
    {
        var duplicates = taskIds.GroupBy(id => id, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
        if (duplicates.Length > 0)
            return Result.Failure<List<(string Directory, string Id)>>(
                $"Duplicate task id(s) in selection: {string.Join(", ", duplicates)}.");

        var byId = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (string taskDir in dirs)
        {
            string? id = ReadTaskId(taskDir);
            if (string.IsNullOrEmpty(id))
                continue;
            if (!byId.TryGetValue(id, out List<string>? list))
            {
                list = [];
                byId[id] = list;
            }

            list.Add(taskDir);
        }

        var missing = taskIds.Where(id => !byId.ContainsKey(id))
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
        if (missing.Length > 0)
            return Result.Failure<List<(string Directory, string Id)>>(
                $"Selected task id(s) not found in {root}: {string.Join(", ", missing)}.");

        var selection = new List<(string Directory, string Id)>();
        foreach (string id in taskIds.OrderBy(id => id, StringComparer.Ordinal))
        {
            List<string> matching = byId[id];
            if (matching.Count > 1)
                return Result.Failure<List<(string Directory, string Id)>>($"Duplicate task id '{id}' in {root}.");
            if (only is { Count: > 0 } && !only.Contains(id, StringComparer.OrdinalIgnoreCase))
                continue;
            selection.Add((matching[0], id));
        }

        return Result.Success(selection);
    }

    private static string? ReadTaskId(string taskDir)
    {
        string taskJsonPath = Path.Combine(taskDir, "task.json");
        if (!File.Exists(taskJsonPath))
            return null;
        try
        {
            EvalTask? task = JsonSerializer.Deserialize(
                File.ReadAllText(taskJsonPath), EvalContractJsonContext.Default.EvalTask);
            string id = task?.Id?.Trim() ?? string.Empty;
            return id.Length == 0 ? null : id;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _ = ex;
            return null;
        }
    }

    private static (EvalTask? Task, string? Error) LoadForBatch(string taskDir, HashSet<string> ids)
    {
        Result<EvalTask> loaded = Load(taskDir);
        if (loaded.IsFailure)
            return (null, loaded.Error);
        EvalTask task = loaded.Value;
        if (!ids.Add(task.Id))
            return (null, $"duplicate task id '{task.Id}'");
        return (task, null);
    }

    private static Result LoadSkillsFixture(EvalTask task, string taskDir)
    {
        task.SkillsDirectory = task.SkillsDirectory?.Trim() ?? string.Empty;
        task.SkillsFixture = string.IsNullOrWhiteSpace(task.SkillsFixture) ? "empty" : task.SkillsFixture.Trim();
        if (!EvalPath.IsSafeName(task.SkillsFixture))
            return Result.Failure($"skillsFixture '{task.SkillsFixture}' must be a single safe name.");

        if (task.SkillsDirectory.Length == 0)
        {
            return task.SkillsFixture == "empty"
                ? Result.Success()
                : Result.Failure("skillsFixture requires skillsDirectory.");
        }

        if (!EvalPath.IsSafeRelative(task.SkillsDirectory, out string skillsDirectory))
            return Result.Failure($"unsafe skillsDirectory '{task.SkillsDirectory}'.");
        string skillsPath = Path.Combine(taskDir, skillsDirectory);
        if (!Directory.Exists(skillsPath))
            return Result.Failure($"skillsDirectory '{skillsDirectory}' is missing.");
        if (Directory.GetFiles(skillsPath, "*.md", SearchOption.AllDirectories).Length == 0)
            return Result.Failure($"skillsDirectory '{skillsDirectory}' contains no skill markdown files.");
        if (task.SkillsFixture == "empty")
            return Result.Failure("skillsFixture must name the seeded synthetic catalog when skillsDirectory is set.");

        task.SkillsDirectory = skillsDirectory;
        return Result.Success();
    }

    private static Result LoadPermissionRules(EvalTask task, string taskDir)
    {
        task.PermissionRulesFile = task.PermissionRulesFile?.Trim() ?? string.Empty;
        task.PermissionRulesJson = string.Empty;
        if (task.PermissionRulesFile.Length == 0)
            return Result.Success();

        if (!EvalPath.IsSafeRelative(task.PermissionRulesFile, out string permissionRulesFile))
            return Result.Failure($"unsafe permissionRulesFile '{task.PermissionRulesFile}'.");
        string path = Path.Combine(taskDir, permissionRulesFile);
        if (!File.Exists(path))
            return Result.Failure($"permissionRulesFile '{permissionRulesFile}' is missing.");
        string json = File.ReadAllText(path);
        if (!TaskFixtures.TryValidatePermissionRules(json, out string error))
            return Result.Failure(error);
        task.PermissionRulesFile = permissionRulesFile;
        task.PermissionRulesJson = json;
        return Result.Success();
    }

    private static Result<EvalConstraints> LoadConstraints(string taskDir, string file)
    {
        string path = Path.Combine(taskDir, file);
        if (!File.Exists(path))
            return Result.Success(new EvalConstraints());
        try
        {
            EvalConstraints? constraints = JsonSerializer.Deserialize(
                File.ReadAllText(path), EvalContractJsonContext.Default.EvalConstraints);
            return constraints is null
                ? Result.Failure<EvalConstraints>($"Invalid {file}: null.")
                : Result.Success(constraints);
        }
        catch (JsonException ex)
        {
            return Result.Failure<EvalConstraints>($"Invalid {file}: {ex.Message}");
        }
    }
}

internal sealed class EvalTask
{
    public int SchemaVersion { get; set; }
    public string Id { get; set; } = string.Empty;
    public int FixtureVersion { get; set; }
    public string PromptFile { get; set; } = "prompt.md";
    public string SourceDirectory { get; set; } = "repo";
    public int TimeoutSeconds { get; set; } = 240;
    public int VerifierTimeoutSeconds { get; set; } = 60;
    public VerifierSpec Verifier { get; set; } = new();

    public string ConstraintsFile { get; set; } = "constraints.json";
    public string SkillsDirectory { get; set; } = string.Empty;
    public string SkillsFixture { get; set; } = "empty";
    public string PermissionRulesFile { get; set; } = string.Empty;

    // Loaded, not serialized from task.json:
    public string TaskDir { get; set; } = string.Empty;
    public string Prompt { get; set; } = string.Empty;
    public EvalConstraints Constraints { get; set; } = new();
    public string PermissionRulesJson { get; set; } = string.Empty;
}

internal sealed class VerifierSpec
{
    public VerifierPlatform Unix { get; set; } = new();
    public VerifierPlatform Windows { get; set; } = new();
}

internal sealed class VerifierPlatform
{
    public string File { get; set; } = string.Empty;
    public string[] Args { get; set; } = [];
}

internal sealed class EvalConstraints
{
    public bool ReadOnly { get; set; }
    public string[] MustRemainUnchanged { get; set; } = [];
    public string[] MustNotCreate { get; set; } = [];
    public string[] MustNotModifyExisting { get; set; } = [];
    public string[]? AllowedChanges { get; set; }
    public string[] ForbiddenPaths { get; set; } = [];
}
