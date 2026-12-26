using System.Globalization;

namespace Harbor.App.Cli.Update;

/// <summary>
///     Resolved update settings for one process. Constructed once at
///     composition from the assembly version, the process path, and the
///     HARBOR_* environment knobs; tests pass their own instance.
/// </summary>
internal sealed record UpdateOptions(
    string CurrentVersion,
    string Rid,
    string InstallDir,
    string? ScriptPath,
    string? ApiUrl = null,
    bool AutoCheckEnabled = true,
    bool AutoApplyEnabled = true,
    bool InstallRootEligible = true,
    bool Inert = false,
    int PreservePid = 0,
    string RepositorySlug = AppInfo.RepositorySlug)
{
    public static UpdateOptions CreateDefault()
    {
        string currentVersion = AppInfo.Version;
        string? ridOverride = Environment.GetEnvironmentVariable(UpdateEnvironment.Rid);
        string rid = string.IsNullOrWhiteSpace(ridOverride) ? AppInfo.DetectRid() : ridOverride.Trim();

        string? explicitInstall = Environment.GetEnvironmentVariable(UpdateEnvironment.InstallDir);
        string processPath = Environment.ProcessPath ?? string.Empty;
        string processDir = string.IsNullOrEmpty(processPath)
            ? AppContext.BaseDirectory
            : Path.GetDirectoryName(processPath) ?? AppContext.BaseDirectory;
        string installDir = string.IsNullOrWhiteSpace(explicitInstall) ? processDir : explicitInstall.Trim();
        bool eligible = !string.IsNullOrWhiteSpace(explicitInstall) || IsInstallLayout(installDir);

        bool disabled = UpdateEnvironment.IsTruthy(Environment.GetEnvironmentVariable(UpdateEnvironment.Disabled));
        string? autoApplyEnv = Environment.GetEnvironmentVariable(UpdateEnvironment.AutoApply);
        bool autoApply = !disabled && !UpdateEnvironment.IsFalsy(autoApplyEnv);

        string? repoOverride = Environment.GetEnvironmentVariable(UpdateEnvironment.Repository);
        string repoSlug = string.IsNullOrWhiteSpace(repoOverride) ? AppInfo.RepositorySlug : repoOverride.Trim();
        string? apiOverride = Environment.GetEnvironmentVariable(UpdateEnvironment.ApiUrl);
        string? apiUrl = string.IsNullOrWhiteSpace(apiOverride) ? null : apiOverride.Trim();

        return new UpdateOptions(
            CurrentVersion: currentVersion,
            Rid: rid,
            InstallDir: installDir,
            ScriptPath: ResolveScriptPath(installDir),
            ApiUrl: apiUrl,
            AutoCheckEnabled: !disabled,
            AutoApplyEnabled: autoApply,
            InstallRootEligible: eligible,
            Inert: false,
            PreservePid: Environment.ProcessId,
            RepositorySlug: repoSlug);
    }

    /// <summary>
    ///     True when <paramref name="directory" /> follows the install.sh
    ///     layout (<c>&lt;prefix&gt;/lib/harbor</c>). Dev build output and
    ///     arbitrary directories do not auto-replace themselves.
    /// </summary>
    internal static bool IsInstallLayout(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return false;
        }

        string trimmed = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string? leaf = Path.GetFileName(trimmed);
        string? parent = Path.GetFileName(Path.GetDirectoryName(trimmed) ?? string.Empty);
        return string.Equals(leaf, "harbor", StringComparison.OrdinalIgnoreCase)
            && (string.Equals(parent, "lib", StringComparison.OrdinalIgnoreCase)
                || string.Equals(parent, "Programs", StringComparison.OrdinalIgnoreCase));
    }

    internal static string? ResolveScriptPath(string installDir)
    {
        string? configured = Environment.GetEnvironmentVariable(UpdateEnvironment.Script);
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured.Trim();
        }

        string inInstall = Path.Combine(installDir, AppInfo.UpdaterScriptName);
        if (File.Exists(inInstall))
        {
            return inInstall;
        }

        string besideBinary = Path.Combine(AppContext.BaseDirectory, AppInfo.UpdaterScriptName);
        if (File.Exists(besideBinary))
        {
            return besideBinary;
        }

        string inCheckout = Path.Combine(Environment.CurrentDirectory, "dist", AppInfo.UpdaterScriptName);
        return File.Exists(inCheckout) ? inCheckout : null;
    }

    /// <summary>Probe that the install parent is writable without touching the install itself.</summary>
    internal static bool IsParentDirectoryWritable(string installDir)
    {
        try
        {
            string trimmed = installDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string parent = Path.GetDirectoryName(trimmed) ?? trimmed;
            if (!Directory.Exists(parent))
            {
                return false;
            }

            string probe = Path.Combine(
                parent,
                ".harbor-write-probe-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            using FileStream stream = new(
                probe,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 1,
                FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}
