using System.Text.Json;
using Harbor.Evals.Suites;

namespace Harbor.Evals.Validation;

/// <summary>Deterministic suite validation against the task directory; no execution or network.</summary>
internal static class SuiteValidator
{
    public static ValidationReport ValidateDirectory(string suitesRoot, string tasksRoot)
    {
        var report = new ValidationReport();
        string root = Path.GetFullPath(suitesRoot);
        if (!Directory.Exists(root))
        {
            report.Add("suite", root, "suite_dir_missing", "Suites directory does not exist.");
            return report;
        }

        bool tasksRootExists = Directory.Exists(Path.GetFullPath(tasksRoot));
        HashSet<string> knownTaskIds = tasksRootExists ? TaskValidator.DiscoverTaskIds(tasksRoot) : [];

        string[] files = Directory.GetFiles(root, "*.json")
            .OrderBy(Path.GetFileName, StringComparer.Ordinal)
            .ToArray();
        if (files.Length == 0)
        {
            report.Add("suite", root, "suite_dir_empty", "No suite manifests found.");
            return report;
        }

        foreach (string file in files)
        {
            string suiteName = Path.GetFileNameWithoutExtension(file);
            SuiteManifest? manifest;
            try
            {
                manifest = JsonSerializer.Deserialize(
                    File.ReadAllText(file), EvalContractJsonContext.Default.SuiteManifest);
            }
            catch (JsonException ex)
            {
                report.Add("suite", suiteName, "suite_json_invalid", ex.Message);
                continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                report.Add("suite", suiteName, "suite_read_failed", ex.Message);
                continue;
            }

            if (manifest is null)
            {
                report.Add("suite", suiteName, "suite_json_invalid", "Suite manifest deserialised to null.");
                continue;
            }

            foreach (SuiteIssue issue in SuiteCatalog.ValidateShape(manifest, suiteName))
                report.Add("suite", suiteName, issue.Code, issue.Message);

            if (!tasksRootExists || manifest.Tasks is null)
                continue;

            var reportedUnknown = new HashSet<string>(StringComparer.Ordinal);
            foreach (string? raw in manifest.Tasks)
            {
                string reference = raw?.Trim() ?? string.Empty;
                if (!EvalPath.IsSafeName(reference))
                    continue;
                if (!knownTaskIds.Contains(reference) && reportedUnknown.Add(reference))
                    report.Add("suite", suiteName, "suite_task_unknown", $"Task reference '{reference}' does not exist in {Path.GetFullPath(tasksRoot)}.");
            }
        }

        return report;
    }
}
