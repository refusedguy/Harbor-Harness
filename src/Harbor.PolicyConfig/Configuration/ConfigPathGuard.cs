// ConfigPathGuard.cs: #2679 F020. Public facade over the protected-path
// classifier. The implementation lives in Harbor.Permissions so the
// permission service can enforce the persist guard without referencing
// Harbor.PolicyConfig back; the public namespace and enum stay here.
using Harbor.Application.Permissions;

namespace Harbor.Application.Configuration;

/// <summary>
///     Why a path was classified as protected from a permanent Allow (#2679 F020).
/// </summary>
public enum ConfigPathProtection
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
public static class ConfigPathGuard
{
    /// <summary>The directory name Harbor uses for global and project settings.</summary>
    public const string SettingsDirectoryName = ProtectedConfigPathClassifier.SettingsDirectoryName;

    /// <summary>
    ///     Returns why <paramref name="path" /> is protected, or
    ///     <see cref="ConfigPathProtection.None" /> when it is an ordinary path.
    /// </summary>
    /// <param name="path">A path spelled by a user, an agent or a config store.</param>
    public static ConfigPathProtection Classify(string? path) =>
        ProtectedConfigPathClassifier.Classify(path) switch
        {
            ProtectedConfigPathKind.HarborSettingsDirectory => ConfigPathProtection.HarborSettingsDirectory,
            ProtectedConfigPathKind.KnownConfigFileName => ConfigPathProtection.KnownConfigFileName,
            ProtectedConfigPathKind.DirectoryEscape => ConfigPathProtection.DirectoryEscape,
            _ => ConfigPathProtection.None,
        };

    /// <summary>
    ///     Returns <see langword="true" /> when an approval for this path must be
    ///     scoped to the current session.
    /// </summary>
    /// <param name="path">The path to classify.</param>
    public static bool IsProtected(string? path) => ProtectedConfigPathClassifier.IsProtected(path);

    /// <summary>
    ///     Returns <see langword="true" /> when an approval for this path may be
    ///     saved as an "always" rule. The exact inverse of <see cref="IsProtected" />.
    /// </summary>
    /// <param name="path">The path to classify.</param>
    public static bool CanPersistAlways(string? path) => ProtectedConfigPathClassifier.CanPersistAlways(path);

    /// <summary>
    ///     Returns <see cref="ConfigPathProtection.DirectoryEscape" /> when the
    ///     path contains a parent-directory (<c>..</c>) segment, or
    ///     <see cref="ConfigPathProtection.None" /> otherwise.
    /// </summary>
    /// <param name="path">The config path a caller wants to read or write.</param>
    public static ConfigPathProtection ClassifyContainment(string? path) =>
        ProtectedConfigPathClassifier.ClassifyContainment(path) == ProtectedConfigPathKind.DirectoryEscape
            ? ConfigPathProtection.DirectoryEscape
            : ConfigPathProtection.None;
}
