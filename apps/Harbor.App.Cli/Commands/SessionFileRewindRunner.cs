using CSharpFunctionalExtensions;
using Harbor.Storage.Jsonl;

namespace Harbor.App.Cli.Commands;

/// <summary>
///     CLI face of <c>harbor sessions rewind --files</c> (#3108): reads the
///     session's append-only rewind journal and restores every recorded path
///     through <see cref="FileRewinder.RestoreAll" />.
/// </summary>
internal static class SessionFileRewindRunner
{
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    /// <summary>
    ///     Restores the session's recorded file pre-images under
    ///     <paramref name="workspaceRoot" />. Returns 0 when every selected path
    ///     restored, 1 when any path conflicted/rejected/failed to read.
    /// </summary>
    internal static Task<int> RunAsync(
        TextWriter output,
        TextWriter error,
        string workspaceRoot,
        string sessionId,
        string? pathFilter = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(workspaceRoot) || string.IsNullOrWhiteSpace(sessionId))
        {
            error.WriteLine("sessions rewind --files needs a session with a workspace directory.");
            return Task.FromResult(2);
        }

        string sessionRewind = Path.Combine(workspaceRoot, ".rewind", sessionId);
        Result<IReadOnlyList<FileRewindEntry>> read = new RewindJournal(sessionRewind).Read();
        if (read.IsFailure)
        {
            error.WriteLine($"Cannot restore files for session '{sessionId}': {read.Error}");
            return Task.FromResult(1);
        }

        IReadOnlyList<FileRewindEntry> entries = read.Value;
        if (!string.IsNullOrWhiteSpace(pathFilter))
        {
            string wanted = NormalizeFilterPath(pathFilter);
            entries = entries.Where(entry =>
                string.Equals(NormalizeFilterPath(entry.Path), wanted, PathComparison)).ToArray();
        }

        if (entries.Count == 0)
        {
            output.WriteLine(pathFilter is null
                ? $"No recorded files to restore for session {sessionId}."
                : $"No recorded file matches '{pathFilter}' in session {sessionId}.");
            return Task.FromResult(0);
        }

        var paths = new RewindTouchedPaths();
        foreach (FileRewindEntry entry in entries)
            paths.Track(entry);

        var rewinder = new FileRewinder(workspaceRoot, new RewindBlobStore(sessionRewind));
        IReadOnlyList<(string Path, RewindRestoreResult Result)> results = rewinder.RestoreAll(paths);

        bool failed = false;
        foreach ((string path, RewindRestoreResult result) in results)
        {
            if (result.IsRestored)
            {
                output.WriteLine($"Restored {path}");
            }
            else
            {
                failed = true;
                error.WriteLine($"Cannot restore {path}: {result.Outcome} ({result.Reason})");
            }
        }

        return Task.FromResult(failed ? 1 : 0);
    }

    private static string NormalizeFilterPath(string path)
    {
        string normalized = path.Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
            normalized = normalized[2..];
        return normalized.TrimStart('/');
    }
}
