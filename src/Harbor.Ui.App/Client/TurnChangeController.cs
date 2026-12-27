namespace Harbor.Ui.App.Client;

/// <summary>Verdict for one workspace path reported by a turn-change feed.</summary>
public enum TurnChangeKind
{
    /// <summary>The path did not exist before the turn and exists after it.</summary>
    Created = 0,

    /// <summary>The path existed before the turn and its bytes differ now.</summary>
    Modified = 1,

    /// <summary>The path existed before the turn and is gone now.</summary>
    Deleted = 2,

    /// <summary>The path was declared by a mutating tool and its bytes are unchanged.</summary>
    Unchanged = 3,

    /// <summary>The harness could not read the path.</summary>
    Unverified = 4,
}

/// <summary>One workspace path and the verdict for it.</summary>
public sealed record TurnChangeFile(string Path, TurnChangeKind Kind);

/// <summary>What one turn changed in the workspace.</summary>
public sealed record TurnChangeReport(
    long Sequence,
    IReadOnlyList<TurnChangeFile> Files,
    IReadOnlyList<string> UnobservedTools);

/// <summary>
///     Turns per-turn change reports into one line each. The controller owns
///     only the sequence watermark and formatting; a host feeds reports from
///     its change oracle or panel-data role.
/// </summary>
public sealed class TurnChangeController
{
    private const int MaxNamedPaths = 5;
    private const string TaskToolName = "task";

    private long _lastSequence;

    /// <summary>The lines for the reports sealed since the last call, oldest first.</summary>
    public IReadOnlyList<string> TakeNewLines(IEnumerable<TurnChangeReport> reports)
    {
        ArgumentNullException.ThrowIfNull(reports);
        List<string> lines = [];
        foreach (TurnChangeReport report in reports)
        {
            if (report.Sequence <= _lastSequence)
            {
                continue;
            }

            _lastSequence = report.Sequence;
            if (!HasSomethingToSay(report))
            {
                continue;
            }

            lines.Add(Describe(report));
        }

        return lines;
    }

    private static bool HasSomethingToSay(TurnChangeReport report) =>
        report.Files.Count > 0 || CountReportedUnobservedTools(report) > 0;

    private static bool IsReportedUnobservedTool(string toolName) =>
        !string.Equals(toolName, TaskToolName, StringComparison.Ordinal);

    private static int CountReportedUnobservedTools(TurnChangeReport report)
    {
        int count = 0;
        for (int i = 0; i < report.UnobservedTools.Count; i++)
        {
            if (IsReportedUnobservedTool(report.UnobservedTools[i]))
                count++;
        }

        return count;
    }

    /// <summary>One line for one report.</summary>
    public static string Describe(TurnChangeReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        List<string> changed = [];
        List<string> unchanged = [];
        List<string> unverified = [];

        foreach (TurnChangeFile file in report.Files)
        {
            switch (file.Kind)
            {
                case TurnChangeKind.Created:
                case TurnChangeKind.Modified:
                case TurnChangeKind.Deleted:
                    changed.Add(file.Path);
                    break;
                case TurnChangeKind.Unchanged:
                    unchanged.Add(file.Path);
                    break;
                default:
                    unverified.Add(file.Path);
                    break;
            }
        }

        string line = changed.Count == 0
            ? "no file changes"
            : $"changed {changed.Count} file(s): {string.Join(", ", changed)}";

        List<string> notes = [];
        if (unchanged.Count > 0)
        {
            notes.Add($"declared but unchanged: {Join(unchanged)}");
        }

        if (unverified.Count > 0)
        {
            notes.Add($"unverified: {Join(unverified)}");
        }

        List<string> unobserved = [];
        foreach (string tool in report.UnobservedTools)
        {
            if (IsReportedUnobservedTool(tool))
            {
                unobserved.Add(tool);
            }
        }

        if (unobserved.Count > 0)
        {
            notes.Add($"unobserved: {string.Join(", ", unobserved)}");
        }

        return notes.Count == 0 ? line : $"{line}; {string.Join("; ", notes)}";
    }

    private static string Join(List<string> paths)
    {
        if (paths.Count <= MaxNamedPaths)
        {
            return string.Join(", ", paths);
        }

        return $"{string.Join(", ", paths.Take(MaxNamedPaths))}, +{paths.Count - MaxNamedPaths} more";
    }
}
