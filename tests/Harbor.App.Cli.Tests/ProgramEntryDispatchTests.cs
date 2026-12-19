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
}
