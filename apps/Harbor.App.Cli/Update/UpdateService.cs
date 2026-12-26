using CSharpFunctionalExtensions;

namespace Harbor.App.Cli.Update;

/// <summary>
///     Background release check plus automatic/manual install state. All
///     failures are captured into <see cref="Snapshot" />; methods never throw
///     for network, JSON, or installer failures, and the automatic path runs
///     off the UI thread.
/// </summary>
internal sealed class UpdateService
{
    private readonly IReleaseClient _client;
    private readonly IUpdateInstaller _installer;
    private readonly UpdateOptions _options;
    private readonly object _gate = new();
    private UpdateSnapshot _snapshot;
    private int _autoCheckStarted;

    public UpdateService(IReleaseClient client, IUpdateInstaller installer, UpdateOptions options)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(installer);
        ArgumentNullException.ThrowIfNull(options);
        _client = client;
        _installer = installer;
        _options = options;
        _snapshot = new UpdateSnapshot(
            Phase: options.Inert ? UpdatePhase.Disabled : UpdatePhase.Idle,
            CurrentVersion: options.CurrentVersion,
            Note: options.Inert ? "Update checks are unavailable in this host." : null);
    }

    /// <summary>No-op service for tests and hosts without an update source.</summary>
    internal static UpdateService Inert { get; } = new(
        new UnavailableReleaseClient(),
        new UnavailableUpdateInstaller("update checks are unavailable in this host"),
        new UpdateOptions(
            CurrentVersion: AppInfo.Version,
            Rid: AppInfo.DetectRid(),
            InstallDir: AppContext.BaseDirectory,
            ScriptPath: null,
            AutoCheckEnabled: false,
            AutoApplyEnabled: false,
            InstallRootEligible: false,
            Inert: true));

    public UpdateOptions Options => _options;

    /// <summary>Latest immutable state; safe to read from any thread.</summary>
    public UpdateSnapshot Snapshot => Volatile.Read(ref _snapshot);

    /// <summary>Raised after every state transition (any thread).</summary>
    public event EventHandler? Changed;

    /// <summary>Builds the production service from the environment and process path.</summary>
    public static UpdateService CreateDefault()
    {
        UpdateOptions options = UpdateOptions.CreateDefault();
        var client = new GitHubReleaseClient(options.ApiUrl);
        IUpdateInstaller installer = string.IsNullOrWhiteSpace(options.ScriptPath)
            ? new UnavailableUpdateInstaller(
                "install script not found (" + AppInfo.UpdaterScriptName + "); reinstall from GitHub Releases")
            : new ScriptUpdateInstaller(options.ScriptPath);
        return new UpdateService(client, installer, options);
    }

    /// <summary>
    ///     Starts one non-blocking automatic check. Repeated calls (or a
    ///     disabled configuration) are no-ops. Failures land in the snapshot.
    /// </summary>
    public void StartAutomaticCheck()
    {
        if (_options.Inert || !_options.AutoCheckEnabled)
        {
            return;
        }

        if (Interlocked.Exchange(ref _autoCheckStarted, 1) != 0)
        {
            return;
        }

        _ = Task.Run(() => CheckAsync(auto: true, CancellationToken.None));
    }

    /// <summary>Manual re-check from the About view; always runs (unless inert).</summary>
    public Task CheckNowAsync(CancellationToken ct) => CheckAsync(auto: false, ct);

    /// <summary>Applies the available release on an explicit user action.</summary>
    public async Task<bool> ApplyAvailableAsync(CancellationToken ct)
    {
        if (_options.Inert)
        {
            return false;
        }

        UpdateSnapshot snapshot = Snapshot;
        if (snapshot.Phase == UpdatePhase.Checking
            || snapshot.Phase == UpdatePhase.Applying
            || string.IsNullOrEmpty(snapshot.AssetDownloadUrl)
            || string.IsNullOrEmpty(snapshot.LatestTag))
        {
            return false;
        }

        string? blocked = ManualApplyBlockedReason();
        if (blocked is not null)
        {
            Update(s => s with { Note = blocked, ApplyBlockedReason = blocked });
            return false;
        }

        return await ApplyCoreAsync(ct).ConfigureAwait(false);
    }

    internal async Task CheckAsync(bool auto, CancellationToken ct)
    {
        if (_options.Inert)
        {
            return;
        }

        Update(s => s with { Phase = UpdatePhase.Checking, Error = null });
        try
        {
            Result<ReleaseInfo> response = await _client.GetLatestAsync(ct).ConfigureAwait(false);
            if (response.IsFailure)
            {
                FailCheck("Release check failed: " + response.Error);
                return;
            }

            if (!UpdateVersion.TryParse(_options.CurrentVersion, out UpdateVersion current))
            {
                FailCheck("Current version '" + _options.CurrentVersion + "' is not x.y.z");
                return;
            }

            ReleaseInfo release = response.Value;
            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (release.Version > current)
            {
                ReleaseAsset? asset = AppInfo.SelectAsset(release, _options.Rid);
                if (asset is null)
                {
                    string reason = "no release asset matches " + _options.Rid;
                    Update(s => s with
                    {
                        Phase = UpdatePhase.Available,
                        LatestVersion = release.Version.ToString(),
                        LatestTag = release.Tag,
                        AssetName = null,
                        AssetDownloadUrl = null,
                        LastCheckAt = now,
                        Error = null,
                        Note = null,
                        ApplyBlockedReason = reason,
                        LastOutput = null,
                    });
                    return;
                }

                string? blocked = ManualApplyBlockedReason();
                string? note = blocked is null && !_options.AutoApplyEnabled
                    ? "Automatic install is disabled (HARBOR_UPDATE_AUTO_APPLY)."
                    : null;
                Update(s => s with
                {
                    Phase = UpdatePhase.Available,
                    LatestVersion = release.Version.ToString(),
                    LatestTag = release.Tag,
                    AssetName = asset.Name,
                    AssetDownloadUrl = asset.DownloadUrl,
                    LastCheckAt = now,
                    Error = null,
                    Note = note,
                    ApplyBlockedReason = blocked,
                    LastOutput = null,
                });

                if (auto && _options.AutoApplyEnabled && blocked is null)
                {
                    _ = await ApplyCoreAsync(ct).ConfigureAwait(false);
                }

                return;
            }

            Update(s => s with
            {
                Phase = UpdatePhase.UpToDate,
                LatestVersion = release.Version.ToString(),
                LatestTag = release.Tag,
                AssetName = null,
                AssetDownloadUrl = null,
                LastCheckAt = now,
                Error = null,
                Note = null,
                ApplyBlockedReason = null,
                LastOutput = null,
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            FailCheck("Update check cancelled.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            FailCheck("Release check failed: " + ex.Message);
        }
    }

    private void FailCheck(string message)
    {
        Update(s => s with
        {
            Phase = s.HasAvailableUpdate ? UpdatePhase.Available : UpdatePhase.Failed,
            LastCheckAt = DateTimeOffset.UtcNow,
            Error = message,
        });
    }

    private async Task<bool> ApplyCoreAsync(CancellationToken ct)
    {
        UpdateSnapshot snapshot = Snapshot;
        if (string.IsNullOrEmpty(snapshot.AssetDownloadUrl) || string.IsNullOrEmpty(snapshot.LatestTag))
        {
            return false;
        }

        Update(s => s with
        {
            Phase = UpdatePhase.Applying,
            Error = null,
            Note = "Installing v" + snapshot.LatestVersion + "…",
        });

        var request = new UpdateInstallRequest(
            _options.InstallDir,
            snapshot.LatestTag,
            _options.Rid,
            snapshot.AssetDownloadUrl,
            DeriveSumsUrl(snapshot.AssetDownloadUrl),
            _options.PreservePid);
        try
        {
            Result<string> applied = await _installer.ApplyAsync(request, ct).ConfigureAwait(false);
            if (applied.IsFailure)
            {
                Update(s => s with
                {
                    Phase = UpdatePhase.Failed,
                    Error = "Update failed: " + applied.Error,
                    Note = null,
                });
                return false;
            }

            string output = applied.Value.Trim();
            Update(s => s with
            {
                Phase = UpdatePhase.Installed,
                LatestVersion = snapshot.LatestVersion,
                LatestTag = snapshot.LatestTag,
                AssetName = null,
                AssetDownloadUrl = null,
                LastCheckAt = DateTimeOffset.UtcNow,
                Error = null,
                Note = "Updated to v" + snapshot.LatestVersion + ". Restart Harbor to use the new version.",
                ApplyBlockedReason = null,
                LastOutput = Truncate(output, 400),
            });
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Update(s => s with { Phase = UpdatePhase.Failed, Error = "Update cancelled.", Note = null });
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Update(s => s with { Phase = UpdatePhase.Failed, Error = "Update failed: " + ex.Message, Note = null });
            return false;
        }
    }

    private string? ManualApplyBlockedReason()
    {
        if (_options.Inert)
        {
            return "update checks are unavailable in this host";
        }

        if (!_options.InstallRootEligible)
        {
            return "this Harbor is not an installed release; update from GitHub Releases or source";
        }

        if (string.IsNullOrWhiteSpace(_options.ScriptPath) || !File.Exists(_options.ScriptPath))
        {
            return "install script not found (" + AppInfo.UpdaterScriptName + "); reinstall from GitHub Releases";
        }

        if (!UpdateOptions.IsParentDirectoryWritable(_options.InstallDir))
        {
            return "install directory is not writable; run with sudo or reinstall with dist/install.sh";
        }

        return null;
    }

    private UpdateSnapshot Update(Func<UpdateSnapshot, UpdateSnapshot> mutate)
    {
        UpdateSnapshot next;
        lock (_gate)
        {
            next = mutate(_snapshot) with { Revision = _snapshot.Revision + 1 };
            _snapshot = next;
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return next;
    }

    internal static string DeriveSumsUrl(string assetUrl)
    {
        int slash = assetUrl.LastIndexOf('/');
        return slash > 0
            ? assetUrl[..(slash + 1)] + "SHA256SUMS.txt"
            : assetUrl.TrimEnd('/') + "/SHA256SUMS.txt";
    }

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..max] + "…";
}
