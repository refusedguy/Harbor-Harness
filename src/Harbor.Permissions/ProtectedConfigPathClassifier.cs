// Protected-path classifier shared by the permission persist guard and the
// config store facade. It lives in Harbor.Permissions because that assembly
// must refuse to persist "always" rules for Harbor's own settings paths while
// Harbor.PolicyConfig depends on Harbor.Permissions, not the reverse.
using System.Collections.Frozen;

namespace Harbor.Application.Permissions;

/// <summary>
///     Why a path was classified as protected from a permanent Allow (#2679 F020).
/// </summary>
public enum ProtectedConfigPathKind
{
    /// <summary>The path is not one of Harbor's own settings.</summary>
    None,

    /// <summary>The path lies under a <c>.harbor</c> settings directory.</summary>
    HarborSettingsDirectory,

    /// <summary>The path names a known Harbor config file in the current directory.</summary>
    KnownConfigFileName,

    /// <summary>The path walks up with a <c>..</c> segment and leaves its directory.</summary>
    DirectoryEscape,
}

/// <summary>
///     Detects paths that point at Harbor's own configuration (#2679 F020).
/// </summary>
/// <remarks>
///     Pure, stateless and thread-safe. A write to a protected path may be
///     approved for the current request only, never recorded as an "always"
///     rule: persisting that approval would let a tool rewrite the rules and
///     credentials that gate it.
/// </remarks>
public static class ProtectedConfigPathClassifier
{
    /// <summary>The directory name Harbor uses for global and project settings.</summary>
    public const string SettingsDirectoryName = ".harbor";

    private static readonly FrozenSet<string> KnownConfigFileNames = System.Collections.Frozen.FrozenSet.ToFrozenSet(
        new[]
        {
            "config.json",
            "config.jsonc",
            "tui.json",
            "hooks.json",
            "mcp.json",
            "hosts.json",
            "daemon.psk",
        },
        StringComparer.OrdinalIgnoreCase);

    /// <summary>Returns why <paramref name="path" /> is protected, or None.</summary>
    /// <param name="path">A path spelled by a user, an agent or a config store.</param>
    public static ProtectedConfigPathKind Classify(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return ProtectedConfigPathKind.None;

        string value = path.Trim();
        if (HasSegment(value, SettingsDirectoryName)) return ProtectedConfigPathKind.HarborSettingsDirectory;
        if (!HasDirectorySegment(value) && KnownConfigFileNames.Contains(LastSegment(value)))
            return ProtectedConfigPathKind.KnownConfigFileName;

        return ProtectedConfigPathKind.None;
    }

    /// <summary>Returns true when an approval for this path must not become an "always" rule.</summary>
    /// <param name="path">The path to classify.</param>
    public static bool IsProtected(string? path) => Classify(path) != ProtectedConfigPathKind.None;

    /// <summary>Exact inverse of <see cref="IsProtected" />.</summary>
    /// <param name="path">The path to classify.</param>
    public static bool CanPersistAlways(string? path) => !IsProtected(path);

    /// <summary>
    ///     Returns <see cref="ProtectedConfigPathKind.DirectoryEscape" /> when the
    ///     path contains a parent-directory (<c>..</c>) segment, or None otherwise.
    /// </summary>
    /// <param name="path">The config path a caller wants to read or write.</param>
    public static ProtectedConfigPathKind ClassifyContainment(string? path)
        => HasParentSegment(path) ? ProtectedConfigPathKind.DirectoryEscape : ProtectedConfigPathKind.None;

    private static bool HasParentSegment(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        string value = path.Trim();
        int segmentStart = 0;
        for (int i = 0; i <= value.Length; i++)
        {
            bool isSeparator = i == value.Length || value[i] == '/' || value[i] == '\\';
            if (!isSeparator)
                continue;

            if (i - segmentStart == 2 && value[segmentStart] == '.' && value[segmentStart + 1] == '.')
                return true;

            segmentStart = i + 1;
        }
        return false;
    }

    private static bool HasSegment(string path, string segment)
    {
        int start = 0;
        for (int i = 0; i <= path.Length; i++)
        {
            if (i < path.Length && path[i] != '/' && path[i] != '\\') continue;
            int length = i - start;
            if (length == segment.Length && string.Compare(path, start, segment, 0, length, StringComparison.OrdinalIgnoreCase) == 0)
                return true;
            start = i + 1;
        }
        return false;
    }

    private static bool HasDirectorySegment(string path)
    {
        int last = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
        if (last < 0) return false;

        int start = 0;
        for (int i = 0; i <= last; i++)
        {
            if (i < last && path[i] != '/' && path[i] != '\\') continue;
            int length = i - start;
            if (length > 0 && !(length == 1 && path[start] == '.')) return true;
            start = i + 1;
        }
        return false;
    }

    private static string LastSegment(string path)
    {
        int last = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
        return last < 0 ? path : path[(last + 1)..];
    }
}
