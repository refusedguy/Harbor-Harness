using System.IO;
using Harbor.App.Cli.Commands;

namespace Harbor.App.Cli.Tests;

// Swaps the process-wide Console.Out/Error like the other console-capture suites.
[NotInParallel]
public class CommandDispatchTests
{
    [Test]
    public async Task LogsCommand_HasCorrectName()
    {
        var cmd = new LogsCommand(Console.Out, Console.Error);
        await Assert.That(cmd.Name).IsEqualTo("logs");
    }

    [Test]
    public async Task DaemonCommand_HasCorrectName()
    {
        var cmd = new DaemonCommand(Console.Out, Console.Error);
        await Assert.That(cmd.Name).IsEqualTo("daemon");
    }

    [Test]
    public async Task Program_MainDispatch_UsesICommandArray()
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        try
        {
            var swOut = new StringWriter();
            var swErr = new StringWriter();
            Console.SetOut(swOut);
            Console.SetError(swErr);

            int exitCode = await global::Harbor.App.Cli.Program.Main(new[] { "logs" });
            await Assert.That(exitCode).IsEqualTo(0);
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }
}
