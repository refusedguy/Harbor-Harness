using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Evals.Validation;

namespace Harbor.Evals.Suites;

internal sealed record SuiteIssue(string Code, string Message);

/// <summary>Loads and validates suite manifests deterministically; no execution or network.</summary>
internal static class SuiteCatalog
{
    public const int SchemaVersion = 1;
    public const string DefaultDirectory = "evals/suites";

    public static Result<SuiteManifest> Load(string suitesRoot, string suiteId)
    {
        if (!EvalPath.IsSafeName(suiteId))
            return Result.Failure<SuiteManifest>($"Unsafe suite id '{suiteId}'.");

        string root = Path.GetFullPath(suitesRoot);
        if (!Directory.Exists(root))
            return Result.Failure<SuiteManifest>($"Suites directory not found: {suitesRoot}.");

        string path = Path.Combine(root, suiteId + ".json");
        if (!File.Exists(path))
        {
            string available = string.Join(", ", Directory.GetFiles(root, "*.json")
                .Select(file => Path.GetFileNameWithoutExtension(file))
                .OrderBy(name => name, StringComparer.Ordinal));
            if (available.Length == 0)
                available = "none";
            return Result.Failure<SuiteManifest>($"Suite '{suiteId}' not found in {suitesRoot}. Available: {available}.");
        }

        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Failure<SuiteManifest>($"Cannot read suite '{suiteId}': {ex.Message}");
        }

        SuiteManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize(json, EvalContractJsonContext.Default.SuiteManifest);
        }
        catch (JsonException ex)
        {
            return Result.Failure<SuiteManifest>($"Invalid suite manifest '{suiteId}': {ex.Message}");
        }

        if (manifest is null)
            return Result.Failure<SuiteManifest>($"Invalid suite manifest '{suiteId}': null.");

        IReadOnlyList<SuiteIssue> issues = ValidateShape(manifest, suiteId);
        if (issues.Count > 0)
        {
            string details = string.Join("; ", issues.Select(issue => $"{issue.Code}: {issue.Message}"));
            return Result.Failure<SuiteManifest>($"Invalid suite manifest '{suiteId}': {details}");
        }

        if (manifest.Tasks.Length == 0)
            return Result.Failure<SuiteManifest>($"Suite '{suiteId}' has no tasks.");

        return Result.Success(manifest);
    }

    public static IReadOnlyList<SuiteIssue> ValidateShape(SuiteManifest manifest, string expectedId)
    {
        var issues = new List<SuiteIssue>();
        if (manifest.SchemaVersion != SchemaVersion)
            issues.Add(new SuiteIssue("suite_schema_unsupported",
                $"Unsupported schemaVersion {manifest.SchemaVersion}; expected {SchemaVersion}."));

        string id = manifest.Id?.Trim() ?? string.Empty;
        if (id.Length == 0)
            issues.Add(new SuiteIssue("suite_id_missing", "Suite id is missing."));
        else if (!EvalPath.IsSafeName(id))
            issues.Add(new SuiteIssue("suite_id_invalid", $"Suite id '{id}' must be a single safe name."));
        else if (!string.Equals(id, expectedId, StringComparison.Ordinal))
            issues.Add(new SuiteIssue("suite_id_mismatch", $"Suite id '{id}' does not match file name '{expectedId}'."));

        if (manifest.Version <= 0)
            issues.Add(new SuiteIssue("suite_version_invalid", "Suite version must be positive."));

        string[] labels = manifest.Labels ?? [];
        if (labels.Length == 0)
            issues.Add(new SuiteIssue("suite_labels_missing", "labels must contain at least one label."));
        var seenLabels = new HashSet<string>(StringComparer.Ordinal);
        foreach (string? raw in labels)
        {
            string label = raw?.Trim() ?? string.Empty;
            if (!EvalPath.IsSafeName(label))
            {
                issues.Add(new SuiteIssue("suite_label_invalid", $"Invalid label '{raw}'."));
                continue;
            }

            if (!seenLabels.Add(label))
                issues.Add(new SuiteIssue("suite_label_duplicate", $"Duplicate label '{label}'."));
        }

        string[] tasks = manifest.Tasks ?? [];
        if (manifest.Tasks is null)
            issues.Add(new SuiteIssue("suite_tasks_missing", "tasks array is missing."));
        var seenTasks = new HashSet<string>(StringComparer.Ordinal);
        foreach (string? raw in tasks)
        {
            string reference = raw?.Trim() ?? string.Empty;
            if (!EvalPath.IsSafeName(reference))
            {
                issues.Add(new SuiteIssue("suite_task_invalid", $"Invalid task reference '{raw}'."));
                continue;
            }

            if (!seenTasks.Add(reference))
                issues.Add(new SuiteIssue("suite_task_duplicate", $"Duplicate task reference '{reference}'."));
        }

        return issues;
    }
}
