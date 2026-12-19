namespace Harbor.Application.Filesystem;

/// <summary>
///     Shared path comparison and confinement rules for Harbor.Application.
/// </summary>
internal static class ApplicationPath
{
    /// <summary>Platform path comparison: case-insensitive on Windows, ordinal elsewhere.</summary>
    public static StringComparison Comparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>Platform path comparer matching <see cref="Comparison" />.</summary>
    public static StringComparer Comparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>Normalize <paramref name="path" />, refusing paths the platform cannot resolve.</summary>
    public static bool TryGetFullPath(string path, out string fullPath, out Exception? error)
    {
        try
        {
            fullPath = Path.GetFullPath(path);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            fullPath = string.Empty;
            error = ex;
            return false;
        }
    }

    /// <summary>Return true when <paramref name="candidate" /> is inside <paramref name="directory" />.</summary>
    public static bool IsWithin(string candidate, string directory)
    {
        string prefix = directory.EndsWith(Path.DirectorySeparatorChar)
            ? directory
            : directory + Path.DirectorySeparatorChar;
        return candidate.StartsWith(prefix, Comparison);
    }
}
