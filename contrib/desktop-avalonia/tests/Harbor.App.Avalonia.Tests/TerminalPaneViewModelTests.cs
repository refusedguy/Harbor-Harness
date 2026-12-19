using CSharpFunctionalExtensions;
using Harbor.Abstractions.Terminal;
using Harbor.App.Avalonia.ViewModels.Terminal;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.App.Avalonia.Tests;

/// <summary>
///     V11-19: the terminal pane default shell is platform-aware while an
///     explicit shell or SHELL environment value still wins.
/// </summary>
public class TerminalPaneViewModelTests
{
    [Test]
    public async Task ResolveShell_ExplicitOverrideWins()
    {
        await Assert.That(TerminalPaneViewModel.ResolveShell("/bin/zsh", "/bin/bash", isWindows: true))
            .IsEqualTo("/bin/zsh");
    }

    [Test]
    public async Task ResolveShell_EnvironmentShellWinsOverPlatformDefault()
    {
        await Assert.That(TerminalPaneViewModel.ResolveShell(null, "/bin/fish", isWindows: true))
            .IsEqualTo("/bin/fish");
    }

    [Test]
    public async Task ResolveShell_UsesPlatformDefaultWhenUnset()
    {
        await Assert.That(TerminalPaneViewModel.ResolveShell(null, null, isWindows: true))
            .IsEqualTo("cmd.exe");
        await Assert.That(TerminalPaneViewModel.ResolveShell("", "", isWindows: false))
            .IsEqualTo("/bin/sh");
    }

    [Test]
    public async Task PaneLaunch_PassesResolvedShellToLauncher()
    {
        var launcher = new CapturingLauncher();
        var pane = new TerminalPaneViewModel(
            new TestDispatcherAdapter(),
            NullLogger<TerminalPaneViewModel>.Instance,
            launcher,
            workingDirectory: Path.GetTempPath(),
            shell: "/bin/zsh");

        await Assert.That(launcher.Request).IsNotNull();
        await Assert.That(launcher.Request!.Shell).IsEqualTo("/bin/zsh");
        await Assert.That(pane.IsClosed).IsTrue()
            .Because("the capturing launcher refuses without spawning a process; refusal is non-fatal");
    }

    private sealed class CapturingLauncher : ITerminalPaneLauncher
    {
        public TerminalPaneRequest? Request { get; private set; }

        public Result<ITerminalPane> Launch(TerminalPaneRequest request, CancellationToken cancellationToken = default)
        {
            Request = request;
            return Result.Failure<ITerminalPane>("terminal-denied: test refusal");
        }
    }
}
