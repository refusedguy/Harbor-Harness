using System.Diagnostics;
using CSharpFunctionalExtensions;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.App.Cli.Repl;

/// <summary>Platform command selection for opening a URL in the default browser.</summary>
internal static class BrowserLaunchCommand
{
    /// <summary>Builds the launcher executable and argument list for the current platform.</summary>
    internal static (string FileName, string[] Arguments) ForPlatform(string url, bool windows, bool macOS)
    {
        if (windows)
        {
            return ("cmd", ["/c", "start", "", url]);
        }

        return macOS ? ("open", [url]) : ("xdg-open", [url]);
    }
}

/// <summary>
///     Opens provider key pages in the system browser. The Process.Start seam is
///     injectable so unit tests can verify success and failure without spawning.
/// </summary>
internal sealed class SystemUrlLauncher : IUrlLauncher
{
    private readonly Func<string, string[], Result>? _launch;
    private readonly bool? _windows;
    private readonly bool? _macOS;

    internal SystemUrlLauncher()
    {
    }

    internal SystemUrlLauncher(Func<string, string[], Result> launch, bool? windows = null, bool? macOS = null)
    {
        _launch = launch;
        _windows = windows;
        _macOS = macOS;
    }

    public Result Launch(string url)
    {
        Uri? parsed = null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out parsed)
            || parsed is null
            || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            return Result.Failure($"invalid browser URL '{url}'");
        }

        (string fileName, string[] args) = BrowserLaunchCommand.ForPlatform(
            url,
            _windows ?? OperatingSystem.IsWindows(),
            _macOS ?? OperatingSystem.IsMacOS());

        if (_launch is not null)
        {
            return _launch(fileName, args);
        }

        try
        {
            var startInfo = new ProcessStartInfo(fileName)
            {
                UseShellExecute = false,
                RedirectStandardOutput = false,
                RedirectStandardError = false,
            };
            for (int i = 0; i < args.Length; i++)
            {
                startInfo.ArgumentList.Add(args[i]);
            }

            using Process? process = Process.Start(startInfo);
            return process is null
                ? Result.Failure($"could not start {fileName}")
                : Result.Success();
        }
        catch (Exception ex) when (ex is InvalidOperationException
                                   or System.ComponentModel.Win32Exception
                                   or System.IO.IOException)
        {
            return Result.Failure(ex.Message);
        }
    }
}
