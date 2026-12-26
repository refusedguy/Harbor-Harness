using System.Runtime.InteropServices;
using Harbor.App.Cli.Commands;

namespace Harbor.App.Cli.Update;

/// <summary>
///     Single source of the About screen metadata: version from the compiled
///     assembly, repository/license facts from Directory.Build.props and
///     LICENSE, and the platform asset naming the release workflow publishes.
/// </summary>
internal static class AppInfo
{
    public const string Name = "Harbor";
    public const string Author = "Harbor Contributors";
    public const string License = "MIT";
    public const string RepositorySlug = "refusedguy/Harbor-Harness";
    public const string RepositoryUrl = "https://github.com/refusedguy/Harbor-Harness";
    public const string ReleasesUrl = RepositoryUrl + "/releases";
    public const string InstallSource = "GitHub Releases archive (dist/install.sh, dist/install.ps1)";
    public const string UnixInstallScriptName = "install.sh";
    public const string WindowsInstallScriptName = "install.ps1";

    /// <summary>Installed copy of the platform install/update script.</summary>
    public static string UpdaterScriptName =>
        OperatingSystem.IsWindows() ? WindowsInstallScriptName : UnixInstallScriptName;

    /// <summary>Running app version, formatted the same way <c>--version</c> prints it.</summary>
    public static string Version =>
        HelpVerbs.FormatAssemblyVersion(typeof(AppInfo).Assembly.GetName().Version);

    /// <summary>Runtime identifier used to pick the release archive for this machine.</summary>
    public static string DetectRid()
    {
        string rid = RuntimeInformation.RuntimeIdentifier;
        if (!string.IsNullOrWhiteSpace(rid))
        {
            return rid;
        }

        string os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        string arch = RuntimeInformation.OSArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.X64 => "x64",
            Architecture.X86 => "x86",
            _ => "unknown",
        };
        return os + "-" + arch;
    }

    /// <summary>Release asset name for a RID, or null when the RID is not a Harbor target.</summary>
    public static string? AssetNameForRid(string? rid)
    {
        if (string.IsNullOrWhiteSpace(rid))
        {
            return null;
        }

        string normalized = rid.Trim();
        if (normalized.StartsWith("win-", StringComparison.OrdinalIgnoreCase))
        {
            return "harbor-" + normalized + ".zip";
        }

        if (normalized.StartsWith("linux-", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("osx-", StringComparison.OrdinalIgnoreCase))
        {
            return "harbor-" + normalized + ".tar.gz";
        }

        return null;
    }

    /// <summary>Finds the platform archive in a release's asset list.</summary>
    public static ReleaseAsset? SelectAsset(ReleaseInfo release, string? rid)
    {
        string? name = AssetNameForRid(rid);
        if (name is null)
        {
            return null;
        }

        for (int i = 0; i < release.Assets.Count; i++)
        {
            if (string.Equals(release.Assets[i].Name, name, StringComparison.Ordinal))
            {
                return release.Assets[i];
            }
        }

        return null;
    }
}
