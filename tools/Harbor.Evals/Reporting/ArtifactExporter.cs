using CSharpFunctionalExtensions;
using Harbor.Evals.Validation;

namespace Harbor.Evals.Reporting;

internal static class ArtifactExporter
{
    private static readonly string[] CompactBatchFiles =
    [
        "summary.json",
        "SUMMARY.md",
        "comparison.json",
        "COMPARISON.md",
        "pricing-snapshot.json",
        "evaluation-plan.json",
        "batch-metadata.json",
        "run-status.json",
        ReportingConstants.ReportJsonFileName,
        ReportingConstants.ReportMarkdownFileName,
    ];

    private static readonly string[] CompactAttemptFiles = ["usage.json", "trace-stats.json"];

    public static Result<IReadOnlyList<string>> ExportSummary(string batchDirectory, string outputDirectory)
    {
        if (string.IsNullOrWhiteSpace(batchDirectory))
            return Result.Failure<IReadOnlyList<string>>("Batch directory is empty.");
        if (string.IsNullOrWhiteSpace(outputDirectory))
            return Result.Failure<IReadOnlyList<string>>("Export output directory is empty.");

        string batchFull;
        string outputFull;
        try
        {
            batchFull = Path.GetFullPath(batchDirectory);
            outputFull = Path.GetFullPath(outputDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Result.Failure<IReadOnlyList<string>>($"Invalid export path: {ex.Message}");
        }

        if (!Directory.Exists(batchFull))
            return Result.Failure<IReadOnlyList<string>>($"Batch directory not found: {batchFull}");
        if (!File.Exists(Path.Combine(batchFull, "summary.json")))
            return Result.Failure<IReadOnlyList<string>>($"Batch summary not found: {Path.Combine(batchFull, "summary.json")}");
        if (EvalPath.IsWithin(batchFull, outputFull))
            return Result.Failure<IReadOnlyList<string>>("Summary export output directory must be outside the batch directory.");

        try
        {
            Directory.CreateDirectory(outputFull);
            var copied = new List<string>();
            foreach (string file in CompactBatchFiles)
            {
                string source = Path.Combine(batchFull, file);
                if (!File.Exists(source))
                    continue;
                File.Copy(source, Path.Combine(outputFull, file), overwrite: true);
                copied.Add(file);
            }

            var nested = new List<string>();
            foreach (string name in CompactAttemptFiles)
            {
                nested.AddRange(Directory.EnumerateFiles(batchFull, name, SearchOption.AllDirectories));
            }

            foreach (string source in nested.Distinct(StringComparer.Ordinal)
                         .OrderBy(path => EvalPath.Normalize(Path.GetRelativePath(batchFull, path)), StringComparer.Ordinal))
            {
                string relative = EvalPath.Normalize(Path.GetRelativePath(batchFull, source));
                if (relative.Contains("/.infrastructure/", StringComparison.Ordinal)
                    || relative.StartsWith(".infrastructure/", StringComparison.Ordinal))
                    continue;
                string destination = Path.Combine(outputFull, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(source, destination, overwrite: true);
                copied.Add(relative);
            }

            copied.Sort(StringComparer.Ordinal);
            return Result.Success<IReadOnlyList<string>>(copied);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return Result.Failure<IReadOnlyList<string>>($"Cannot export compact summary artifacts: {ex.Message}");
        }
    }
}
