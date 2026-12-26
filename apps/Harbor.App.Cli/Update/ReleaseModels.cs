using CSharpFunctionalExtensions;

namespace Harbor.App.Cli.Update;

/// <summary>One downloadable file attached to a GitHub Release.</summary>
internal sealed record ReleaseAsset(string Name, string DownloadUrl);

/// <summary>Latest release facts parsed from the GitHub Releases API.</summary>
internal sealed record ReleaseInfo(
    string Tag,
    UpdateVersion Version,
    IReadOnlyList<ReleaseAsset> Assets);

/// <summary>Release metadata source (fake in tests, GitHub API in the app).</summary>
internal interface IReleaseClient
{
    Task<Result<ReleaseInfo>> GetLatestAsync(CancellationToken ct);
}

/// <summary>Applies an already-selected release asset to the local install.</summary>
internal interface IUpdateInstaller
{
    Task<Result<string>> ApplyAsync(UpdateInstallRequest request, CancellationToken ct);
}

/// <summary>Everything the installer script needs to replace the local install.</summary>
internal sealed record UpdateInstallRequest(
    string InstallDir,
    string Tag,
    string Rid,
    string AssetUrl,
    string SumsUrl,
    int PreservePid);

/// <summary>Progress and outcome reported by <see cref="UpdateService" />.</summary>
internal enum UpdatePhase : byte
{
    Idle,
    Checking,
    UpToDate,
    Available,
    Applying,
    Installed,
    Failed,
    Disabled,
}

/// <summary>Immutable update status rendered by the About view and the indicator.</summary>
internal sealed record UpdateSnapshot(
    UpdatePhase Phase = UpdatePhase.Idle,
    string CurrentVersion = "",
    string LatestVersion = "",
    string LatestTag = "",
    string? AssetName = null,
    string? AssetDownloadUrl = null,
    DateTimeOffset? LastCheckAt = null,
    string? Error = null,
    string? Note = null,
    string? ApplyBlockedReason = null,
    string? LastOutput = null,
    int Revision = 0)
{
    /// <summary>True while a newer release with a matching asset is waiting, installing, or ready to retry.</summary>
    public bool HasAvailableUpdate =>
        (Phase is UpdatePhase.Available or UpdatePhase.Applying or UpdatePhase.Failed)
        && !string.IsNullOrEmpty(AssetDownloadUrl)
        && LatestVersion.Length > 0;

    /// <summary>Version shown by the sidebar/rail indicator, or null when hidden.</summary>
    public string? IndicatorVersion =>
        HasAvailableUpdate && LatestVersion.Length > 0 ? LatestVersion : null;
}
