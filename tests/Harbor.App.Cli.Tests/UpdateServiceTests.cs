using CSharpFunctionalExtensions;
using Harbor.App.Cli.Update;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.App.Cli.Tests;

public class UpdateServiceTests
{
    internal sealed class FakeReleaseClient : IReleaseClient
    {
        public ReleaseInfo? Release { get; set; }
        public string Error { get; set; } = "offline";
        public int Calls { get; private set; }

        public Task<Result<ReleaseInfo>> GetLatestAsync(CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(Release is not null
                ? Result.Success(Release)
                : Result.Failure<ReleaseInfo>(Error));
        }
    }

    internal sealed class FakeInstaller : IUpdateInstaller
    {
        public UpdateInstallRequest? LastRequest { get; private set; }
        public bool Succeed { get; set; } = true;
        public string Output { get; set; } = "harbor update: updated to v0.9.2";
        public int Calls { get; private set; }

        public Task<Result<string>> ApplyAsync(UpdateInstallRequest request, CancellationToken ct)
        {
            Calls++;
            LastRequest = request;
            return Task.FromResult(Succeed
                ? Result.Success(Output)
                : Result.Failure<string>("installer failed"));
        }
    }

    internal sealed class TempRoot : IDisposable
    {
        public TempRoot()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "harbor-update-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    internal static ReleaseInfo Release(string tag, params string[] assetNames)
    {
        if (!UpdateVersion.TryParse(tag, out UpdateVersion version))
        {
            throw new InvalidOperationException("expected a parseable release tag");
        }

        string baseUrl = "https://github.com/refusedguy/Harbor-Harness/releases/download/" + tag + "/";
        var assets = new List<ReleaseAsset>(assetNames.Length);
        foreach (string name in assetNames)
        {
            assets.Add(new ReleaseAsset(name, baseUrl + name));
        }

        return new ReleaseInfo(tag, version, assets);
    }

    internal static (UpdateOptions Options, TempRoot Root) MakeOptions(
        string current = "0.9.1",
        string rid = "linux-x64",
        bool autoApply = false,
        bool eligible = true,
        string? scriptOverride = null,
        string? installDirOverride = null)
    {
        var root = new TempRoot();
        string installDir = installDirOverride ?? Path.Combine(root.Path, "lib", "harbor");
        Directory.CreateDirectory(installDir);
        string script = scriptOverride ?? Path.Combine(root.Path, "install.sh");
        if (scriptOverride is null)
        {
            File.WriteAllText(script, "#!/bin/sh\nexit 0\n");
        }

        var options = new UpdateOptions(
            CurrentVersion: current,
            Rid: rid,
            InstallDir: installDir,
            ScriptPath: script,
            AutoCheckEnabled: true,
            AutoApplyEnabled: autoApply,
            InstallRootEligible: eligible,
            PreservePid: 4242);
        return (options, root);
    }

    [Test]
    public async Task UpdateVersion_ParsesSemverTags_AndOrdersNumerically()
    {
        await Assert.That(UpdateVersion.TryParse("v0.9.2", out UpdateVersion tagged)).IsTrue();
        await Assert.That(tagged.ToString()).IsEqualTo("0.9.2");
        await Assert.That(UpdateVersion.TryParse("0.10.0", out UpdateVersion bare)).IsTrue();
        await Assert.That(bare > tagged).IsTrue();
        await Assert.That(tagged < bare).IsTrue();
        await Assert.That(UpdateVersion.TryParse("1.0.0", out UpdateVersion one)).IsTrue();
        await Assert.That(one > bare).IsTrue();
        await Assert.That(UpdateVersion.TryParse("0.9.2", out UpdateVersion same)).IsTrue();
        await Assert.That(same.CompareTo(tagged)).IsEqualTo(0);

        await Assert.That(UpdateVersion.TryParse("0.9", out _)).IsFalse();
        await Assert.That(UpdateVersion.TryParse("v0.9.x", out _)).IsFalse();
        await Assert.That(UpdateVersion.TryParse("", out _)).IsFalse();
        await Assert.That(UpdateVersion.TryParse(null, out _)).IsFalse();
    }

    [Test]
    public async Task AppInfo_MetadataAndPlatformAssetSelection()
    {
        await Assert.That(AppInfo.Name).IsEqualTo("Harbor");
        await Assert.That(AppInfo.Author).IsEqualTo("Harbor Contributors");
        await Assert.That(AppInfo.License).IsEqualTo("MIT");
        await Assert.That(AppInfo.RepositoryUrl).IsEqualTo("https://github.com/refusedguy/Harbor-Harness");
        await Assert.That(AppInfo.ReleasesUrl).IsEqualTo("https://github.com/refusedguy/Harbor-Harness/releases");
        await Assert.That(AppInfo.Version).IsEqualTo(
            Harbor.App.Cli.Commands.HelpVerbs.FormatAssemblyVersion(typeof(AppInfo).Assembly.GetName().Version));

        await Assert.That(AppInfo.AssetNameForRid("linux-x64")).IsEqualTo("harbor-linux-x64.tar.gz");
        await Assert.That(AppInfo.AssetNameForRid("osx-arm64")).IsEqualTo("harbor-osx-arm64.tar.gz");
        await Assert.That(AppInfo.AssetNameForRid("win-arm64")).IsEqualTo("harbor-win-arm64.zip");
        await Assert.That(AppInfo.AssetNameForRid("freebsd-x64")).IsNull();

        ReleaseInfo release = Release("v0.9.2", "harbor-linux-x64.tar.gz", "harbor-win-x64.zip", "SHA256SUMS.txt");
        ReleaseAsset? linux = AppInfo.SelectAsset(release, "linux-x64");
        await Assert.That(linux).IsNotNull();
        await Assert.That(linux!.Name).IsEqualTo("harbor-linux-x64.tar.gz");
        await Assert.That(linux.DownloadUrl).EndsWith("/harbor-linux-x64.tar.gz");
        await Assert.That(AppInfo.SelectAsset(release, "win-x64")!.Name).IsEqualTo("harbor-win-x64.zip");
        await Assert.That(AppInfo.SelectAsset(release, "osx-arm64")).IsNull();
    }

    [Test]
    public async Task GitHubReleaseClient_ParsesLatestReleasePayload_AndRejectsBadShapes()
    {
        const string json = """
            {
              "tag_name": "v0.9.2",
              "name": "Harbor v0.9.2",
              "assets": [
                { "name": "harbor-linux-x64.tar.gz", "browser_download_url": "https://example.test/v0.9.2/harbor-linux-x64.tar.gz" },
                { "name": "SHA256SUMS.txt", "browser_download_url": "https://example.test/v0.9.2/SHA256SUMS.txt" },
                { "name": "no-url" }
              ]
            }
            """;
        Result<ReleaseInfo> parsed = GitHubReleaseClient.ParseLatestRelease(json);
        await Assert.That(parsed.IsSuccess).IsTrue();
        await Assert.That(parsed.Value.Tag).IsEqualTo("v0.9.2");
        await Assert.That(parsed.Value.Version.ToString()).IsEqualTo("0.9.2");
        await Assert.That(parsed.Value.Assets.Count).IsEqualTo(2);
        await Assert.That(parsed.Value.Assets[0].DownloadUrl).IsEqualTo("https://example.test/v0.9.2/harbor-linux-x64.tar.gz");

        await Assert.That(GitHubReleaseClient.ParseLatestRelease("not json").IsFailure).IsTrue();
        await Assert.That(GitHubReleaseClient.ParseLatestRelease("[]").IsFailure).IsTrue();
        await Assert.That(GitHubReleaseClient.ParseLatestRelease("""{"assets":[]}""").IsFailure).IsTrue();
        await Assert.That(GitHubReleaseClient.ParseLatestRelease("""{"tag_name":"nightly"}""").IsFailure).IsTrue();
    }

    [Test]
    public async Task UpdateService_NewerReleaseWithMatchingAsset_IsReportedAvailable()
    {
        (UpdateOptions options, TempRoot root) = MakeOptions(autoApply: false);
        using (root)
        {
            var client = new FakeReleaseClient
            {
                Release = Release("v0.9.2", "harbor-linux-x64.tar.gz", "SHA256SUMS.txt"),
            };
            var installer = new FakeInstaller();
            var service = new UpdateService(client, installer, options);

            await service.CheckNowAsync(CancellationToken.None);

            UpdateSnapshot snapshot = service.Snapshot;
            await Assert.That(snapshot.Phase).IsEqualTo(UpdatePhase.Available);
            await Assert.That(snapshot.HasAvailableUpdate).IsTrue();
            await Assert.That(snapshot.LatestVersion).IsEqualTo("0.9.2");
            await Assert.That(snapshot.LatestTag).IsEqualTo("v0.9.2");
            await Assert.That(snapshot.AssetName).IsEqualTo("harbor-linux-x64.tar.gz");
            await Assert.That(snapshot.IndicatorVersion).IsEqualTo("0.9.2");
            await Assert.That(snapshot.LastCheckAt).IsNotNull();
            await Assert.That(snapshot.Error).IsNull();
            await Assert.That(snapshot.Note ?? string.Empty).Contains("disabled");
            await Assert.That(installer.Calls).IsEqualTo(0);
            await Assert.That(client.Calls).IsEqualTo(1);
        }
    }

    [Test]
    public async Task UpdateService_SameOrOlderRelease_ReportsUpToDate_AndHidesIndicator()
    {
        foreach (string tag in new[] { "v0.9.1", "v0.9.0" })
        {
            (UpdateOptions options, TempRoot root) = MakeOptions(current: "0.9.1", autoApply: false);
            using (root)
            {
                var client = new FakeReleaseClient { Release = Release(tag, "harbor-linux-x64.tar.gz") };
                var service = new UpdateService(client, new FakeInstaller(), options);

                await service.CheckNowAsync(CancellationToken.None);

                await Assert.That(service.Snapshot.Phase).IsEqualTo(UpdatePhase.UpToDate);
                await Assert.That(service.Snapshot.HasAvailableUpdate).IsFalse();
                await Assert.That(service.Snapshot.IndicatorVersion).IsNull();
                await Assert.That(service.Snapshot.LatestVersion).IsEqualTo(tag[1..]);
                await Assert.That(service.Snapshot.LastCheckAt).IsNotNull();
            }
        }
    }

    [Test]
    public async Task UpdateService_OfflineFailure_IsNonFatal_AndKeepsVersion()
    {
        (UpdateOptions options, TempRoot root) = MakeOptions(autoApply: true);
        using (root)
        {
            var client = new FakeReleaseClient { Error = "curl: (6) Could not resolve host" };
            var service = new UpdateService(client, new FakeInstaller(), options);

            await service.CheckNowAsync(CancellationToken.None);

            UpdateSnapshot snapshot = service.Snapshot;
            await Assert.That(snapshot.Phase).IsEqualTo(UpdatePhase.Failed);
            await Assert.That(snapshot.CurrentVersion).IsEqualTo("0.9.1");
            await Assert.That(snapshot.Error ?? string.Empty).Contains("Could not resolve host");
            await Assert.That(snapshot.HasAvailableUpdate).IsFalse();
            await Assert.That(snapshot.IndicatorVersion).IsNull();
            await Assert.That(snapshot.LastCheckAt).IsNotNull();
        }
    }

    [Test]
    public async Task UpdateService_AutomaticCheck_InstallsWhenEligible()
    {
        (UpdateOptions options, TempRoot root) = MakeOptions(autoApply: true);
        using (root)
        {
            var client = new FakeReleaseClient
            {
                Release = Release("v0.9.2", "harbor-linux-x64.tar.gz", "SHA256SUMS.txt"),
            };
            var installer = new FakeInstaller();
            var service = new UpdateService(client, installer, options);

            await service.CheckAsync(auto: true, CancellationToken.None);

            UpdateSnapshot snapshot = service.Snapshot;
            await Assert.That(snapshot.Phase).IsEqualTo(UpdatePhase.Installed);
            await Assert.That(snapshot.HasAvailableUpdate).IsFalse();
            await Assert.That(snapshot.IndicatorVersion).IsNull();
            await Assert.That(snapshot.Note ?? string.Empty).Contains("Restart Harbor");
            await Assert.That(snapshot.LastOutput ?? string.Empty).Contains("harbor update");
            await Assert.That(installer.Calls).IsEqualTo(1);
            UpdateInstallRequest request = installer.LastRequest!;
            await Assert.That(request.InstallDir).IsEqualTo(options.InstallDir);
            await Assert.That(request.Tag).IsEqualTo("v0.9.2");
            await Assert.That(request.Rid).IsEqualTo("linux-x64");
            await Assert.That(request.AssetUrl).EndsWith("/harbor-linux-x64.tar.gz");
            await Assert.That(request.SumsUrl).EndsWith("/SHA256SUMS.txt");
            await Assert.That(request.PreservePid).IsEqualTo(4242);
        }
    }

    [Test]
    public async Task UpdateService_ManualApply_WorksWhenAutoApplyDisabled_AndRetriesAfterFailure()
    {
        (UpdateOptions options, TempRoot root) = MakeOptions(autoApply: false);
        using (root)
        {
            var client = new FakeReleaseClient { Release = Release("v0.9.2", "harbor-linux-x64.tar.gz") };
            var installer = new FakeInstaller { Succeed = false };
            var service = new UpdateService(client, installer, options);

            await service.CheckNowAsync(CancellationToken.None);
            await Assert.That(service.Snapshot.Phase).IsEqualTo(UpdatePhase.Available);

            bool firstApplied = await service.ApplyAvailableAsync(CancellationToken.None);
            await Assert.That(firstApplied).IsFalse();
            await Assert.That(service.Snapshot.Phase).IsEqualTo(UpdatePhase.Failed);
            await Assert.That(service.Snapshot.Error ?? string.Empty).Contains("installer failed");
            await Assert.That(service.Snapshot.HasAvailableUpdate).IsTrue();
            await Assert.That(service.Snapshot.IndicatorVersion).IsEqualTo("0.9.2");

            installer.Succeed = true;
            bool retried = await service.ApplyAvailableAsync(CancellationToken.None);
            await Assert.That(retried).IsTrue();
            await Assert.That(service.Snapshot.Phase).IsEqualTo(UpdatePhase.Installed);
            await Assert.That(installer.Calls).IsEqualTo(2);
        }
    }

    [Test]
    public async Task UpdateService_BlockedOrMissingAsset_ReportsReasonWithoutCallingInstaller()
    {
        (UpdateOptions notEligible, TempRoot root1) = MakeOptions(autoApply: true, eligible: false);
        using (root1)
        {
            var client = new FakeReleaseClient { Release = Release("v0.9.2", "harbor-linux-x64.tar.gz") };
            var installer = new FakeInstaller();
            var service = new UpdateService(client, installer, notEligible);
            await service.CheckAsync(auto: true, CancellationToken.None);
            await Assert.That(service.Snapshot.Phase).IsEqualTo(UpdatePhase.Available);
            await Assert.That(service.Snapshot.ApplyBlockedReason ?? string.Empty).Contains("not an installed release");
            await Assert.That(service.Snapshot.HasAvailableUpdate).IsTrue();
            await Assert.That(installer.Calls).IsEqualTo(0);
            await Assert.That(await service.ApplyAvailableAsync(CancellationToken.None)).IsFalse();
            await Assert.That(installer.Calls).IsEqualTo(0);
        }

        (UpdateOptions missingScript, TempRoot root2) = MakeOptions(
            autoApply: false,
            scriptOverride: Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N") + ".sh"));
        using (root2)
        {
            var client = new FakeReleaseClient { Release = Release("v0.9.2", "harbor-linux-x64.tar.gz") };
            var installer = new FakeInstaller();
            var service = new UpdateService(client, installer, missingScript);
            await service.CheckNowAsync(CancellationToken.None);
            await Assert.That(service.Snapshot.ApplyBlockedReason ?? string.Empty).Contains("install script not found");
            await Assert.That(await service.ApplyAvailableAsync(CancellationToken.None)).IsFalse();
            await Assert.That(installer.Calls).IsEqualTo(0);
        }

        (UpdateOptions unwritable, TempRoot root3) = MakeOptions(autoApply: false);
        using (root3)
        {
            UpdateOptions noParent = unwritable with
            {
                InstallDir = Path.Combine(root3.Path, "missing-parent", "lib", "harbor"),
            };
            var client = new FakeReleaseClient { Release = Release("v0.9.2", "harbor-linux-x64.tar.gz") };
            var installer = new FakeInstaller();
            var service = new UpdateService(client, installer, noParent);
            await service.CheckNowAsync(CancellationToken.None);
            await Assert.That(service.Snapshot.ApplyBlockedReason ?? string.Empty).Contains("not writable");
            await Assert.That(await service.ApplyAvailableAsync(CancellationToken.None)).IsFalse();
            await Assert.That(installer.Calls).IsEqualTo(0);
        }

        (UpdateOptions options, TempRoot root4) = MakeOptions(rid: "linux-x64", autoApply: true);
        using (root4)
        {
            var client = new FakeReleaseClient { Release = Release("v0.9.2", "harbor-osx-arm64.tar.gz") };
            var installer = new FakeInstaller();
            var service = new UpdateService(client, installer, options);
            await service.CheckAsync(auto: true, CancellationToken.None);
            await Assert.That(service.Snapshot.Phase).IsEqualTo(UpdatePhase.Available);
            await Assert.That(service.Snapshot.AssetDownloadUrl).IsNull();
            await Assert.That(service.Snapshot.ApplyBlockedReason ?? string.Empty).Contains("no release asset matches linux-x64");
            await Assert.That(service.Snapshot.HasAvailableUpdate).IsFalse();
            await Assert.That(service.Snapshot.IndicatorVersion).IsNull();
            await Assert.That(installer.Calls).IsEqualTo(0);
        }
    }

    [Test]
    public async Task UpdateOptions_InstallLayout_AndSumsUrlDerivation()
    {
        await Assert.That(UpdateOptions.IsInstallLayout("/home/u/.local/lib/harbor")).IsTrue();
        await Assert.That(UpdateOptions.IsInstallLayout("/home/u/.local/lib/harbor/")).IsTrue();
        await Assert.That(UpdateOptions.IsInstallLayout("/usr/local/lib/harbor")).IsTrue();
        await Assert.That(UpdateOptions.IsInstallLayout("/home/u/Programs/Harbor")).IsTrue();
        await Assert.That(UpdateOptions.IsInstallLayout("/tmp/build/bin/Release")).IsFalse();
        await Assert.That(UpdateOptions.IsInstallLayout("")).IsFalse();
        await Assert.That(UpdateService.DeriveSumsUrl("https://example.test/v0.9.2/harbor-linux-x64.tar.gz"))
            .IsEqualTo("https://example.test/v0.9.2/SHA256SUMS.txt");
        await Assert.That(UpdateEnvironment.IsTruthy("1")).IsTrue();
        await Assert.That(UpdateEnvironment.IsFalsy("0")).IsTrue();
        await Assert.That(UpdateEnvironment.IsTruthy("maybe")).IsFalse();

        var request = new UpdateInstallRequest(
            "/tmp/lib/harbor", "v0.9.2", "linux-x64",
            "https://example.test/v0.9.2/harbor-linux-x64.tar.gz",
            "https://example.test/v0.9.2/SHA256SUMS.txt", 77);
        (string unixProgram, string[] unixArgs) = ScriptUpdateInstaller.BuildInvocation(
            "/tmp/lib/harbor/install.sh", request, windows: false);
        await Assert.That(unixProgram).IsEqualTo("sh");
        await Assert.That(unixArgs[0]).IsEqualTo("/tmp/lib/harbor/install.sh");
        await Assert.That(unixArgs[1]).IsEqualTo("--update");
        await Assert.That(unixArgs.Contains("--install-dir")).IsTrue();
        await Assert.That(unixArgs.Contains("--asset-url")).IsTrue();
        await Assert.That(unixArgs.Contains("--sums-url")).IsTrue();
        await Assert.That(unixArgs[unixArgs.Length - 1]).IsEqualTo("77");

        (string winProgram, string[] winArgs) = ScriptUpdateInstaller.BuildInvocation(
            "C:\\Harbor\\install.ps1", request, windows: true);
        await Assert.That(winProgram).IsEqualTo("powershell");
        await Assert.That(winArgs.Contains("-Update")).IsTrue();
        await Assert.That(winArgs.Contains("-InstallDir")).IsTrue();
        await Assert.That(winArgs.Contains("-AssetUrl")).IsTrue();
        await Assert.That(winArgs.Contains("-SumsUrl")).IsTrue();
        await Assert.That(winArgs.Contains("-PreservePid")).IsTrue();
        await Assert.That(winArgs[winArgs.Length - 1]).IsEqualTo("77");
    }
}
