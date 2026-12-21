using System.Globalization;
using CSharpFunctionalExtensions;
using Harbor.Evals.Validation;

namespace Harbor.Evals.Reporting;

internal static class AttemptArchive
{
    public static Result<string> ArchiveIncomplete(string batchDirectory, string attemptRoot)
    {
        try
        {
            string relative = EvalPath.Normalize(Path.GetRelativePath(batchDirectory, attemptRoot));
            string safeName = relative.Replace('/', '_');
            string archiveRoot = Path.Combine(batchDirectory, ".infrastructure", "incomplete");
            Directory.CreateDirectory(archiveRoot);
            string stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture);
            string destination = Path.Combine(archiveRoot, $"{safeName}__{stamp}");
            int suffix = 1;
            while (Directory.Exists(destination))
            {
                destination = Path.Combine(archiveRoot, $"{safeName}__{stamp}-{suffix}");
                suffix++;
            }

            Directory.Move(attemptRoot, destination);
            return Result.Success(destination);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return Result.Failure<string>($"Cannot archive incomplete attempt '{attemptRoot}': {ex.Message}");
        }
    }
}
