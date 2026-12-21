namespace Harbor.App.Cli.Tests;

/// <summary>
///     Entry-point dispatch tests: a verb the catalog advertises must reach its
///     handler instead of falling through to the interactive REPL.
/// </summary>
/// <remarks>
///     <c>NotInParallel</c> is load-bearing: <c>Program.Main</c> installs the
///     process-wide console logger and these tests swap the console streams.
/// </remarks>
[NotInParallel]
public class ProgramEntryDispatchTests : CafVerbTestBase
{
    [Test]
    public async Task TaskVerb_EntryDispatch_ReachesTaskHandler()
    {
        var (exit, output, _) = await CaptureAsync(() =>
            global::Harbor.App.Cli.Program.Main(["task", "--help"]));

        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(output).Contains("Usage")
            .Because("task must dispatch to the framework handler, not the interactive REPL fallback");
        await Assert.That(output).Contains("task");
    }

    [Test]
    public async Task VersionVerb_PrintsAssemblyDerivedReleaseVersion()
    {
        var (exit, output, _) = await CaptureAsync(() =>
            global::Harbor.App.Cli.Program.Main(["--loglevel", "Warning", "--version"]));

        await Assert.That(exit).IsEqualTo(0);
        string[] lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        await Assert.That(lines.Length).IsEqualTo(2);
        Version assemblyVersion = typeof(global::Harbor.App.Cli.Program).Assembly.GetName().Version!;
        string expectedVersion = assemblyVersion.Build >= 0
            ? $"{assemblyVersion.Major}.{assemblyVersion.Minor}.{assemblyVersion.Build}"
            : $"{assemblyVersion.Major}.{assemblyVersion.Minor}";
        await Assert.That(lines[0]).IsEqualTo($"Harbor v{expectedVersion}")
            .Because("the release workflow injects the tag version into the assembly and --version reports that source");
        await Assert.That(lines[1]).StartsWith(".NET ");
        await Assert.That(output.Contains("0.4.0-alpha", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task LeadingLogLevelFlag_IsStrippedBeforeVerbDispatch()
    {
        string[][] cases =
        [
            ["--log-level", "Warning", "version"],
            ["--loglevel", "Warning", "version"],
            ["-ll", "Warning", "version"],
            ["--log-level=Warning", "version"],
            ["--loglevel=Warning", "version"],
        ];

        foreach (string[] args in cases)
        {
            var (exit, output, _) = await CaptureAsync(() =>
                global::Harbor.App.Cli.Program.Main(args));

            await Assert.That(exit).IsEqualTo(0);
            await Assert.That(output).Contains("Harbor v")
                .Because($"the verb after a leading log-level flag must dispatch instead of opening the REPL ({string.Join(' ', args)})");
        }
    }
}
