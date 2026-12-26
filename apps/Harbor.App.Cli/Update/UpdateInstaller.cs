using System.Globalization;
using CSharpFunctionalExtensions;
using Harbor.App.Cli.Commands;

namespace Harbor.App.Cli.Update;

/// <summary>Runs <c>sh install.sh --update</c> through the shared process runner.</summary>
internal sealed class ScriptUpdateInstaller(string scriptPath) : IUpdateInstaller
{
    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(10);

    public Task<Result<string>> ApplyAsync(UpdateInstallRequest request, CancellationToken ct)
    {
        (string program, string[] arguments) = BuildInvocation(scriptPath, request, OperatingSystem.IsWindows());
        return GhProcessRunner.RunAsync(program, arguments, InstallTimeout, ct, allowEmptyStdout: true);
    }

    internal static (string Program, string[] Arguments) BuildInvocation(
        string scriptPath,
        UpdateInstallRequest request,
        bool windows)
    {
        string pid = request.PreservePid.ToString(CultureInfo.InvariantCulture);
        if (windows)
        {
            return ("powershell",
            [
                "-NoProfile",
                "-ExecutionPolicy",
                "Bypass",
                "-File",
                scriptPath,
                "-Update",
                "-InstallDir",
                request.InstallDir,
                "-Tag",
                request.Tag,
                "-Rid",
                request.Rid,
                "-AssetUrl",
                request.AssetUrl,
                "-SumsUrl",
                request.SumsUrl,
                "-PreservePid",
                pid,
            ]);
        }

        return ("sh",
        [
            scriptPath,
            "--update",
            "--install-dir",
            request.InstallDir,
            "--tag",
            request.Tag,
            "--rid",
            request.Rid,
            "--asset-url",
            request.AssetUrl,
            "--sums-url",
            request.SumsUrl,
            "--preserve-pid",
            pid,
        ]);
    }
}

/// <summary>Installer used when no script is available; reports the reason as a failure.</summary>
internal sealed class UnavailableUpdateInstaller(string reason) : IUpdateInstaller
{
    public Task<Result<string>> ApplyAsync(UpdateInstallRequest request, CancellationToken ct) =>
        Task.FromResult(Result.Failure<string>(reason));
}

/// <summary>Release client for hosts without an update service; never touches the network.</summary>
internal sealed class UnavailableReleaseClient : IReleaseClient
{
    public Task<Result<ReleaseInfo>> GetLatestAsync(CancellationToken ct) =>
        Task.FromResult(Result.Failure<ReleaseInfo>("update checks are unavailable in this host"));
}
