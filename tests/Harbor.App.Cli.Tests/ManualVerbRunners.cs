using Harbor.App.Cli.Commands;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     Manual verb entry points used by the CAF parity tests as the oracle
///     for byte-for-byte comparison with the framework-routed commands.
/// </summary>
internal static class ManualVerbRunners
{
    public static async Task<int> RunLogsCommand(string[] args)
    {
        var cmd = new LogsCommand(Console.Out, Console.Error);
        return await cmd.ExecuteAsync(args).ConfigureAwait(false);
    }

    public static async Task<int> RunDaemonCommand(string[] args)
    {
        var cmd = new DaemonCommand(Console.Out, Console.Error);
        return await cmd.ExecuteAsync(args).ConfigureAwait(false);
    }

    public static async Task<int> RunStatusCommand(string[] args)
    {
        var cmd = new StatusCommand(Console.Out, Console.Error);
        return await cmd.ExecuteAsync(args).ConfigureAwait(false);
    }

    public static async Task<int> RunMcpCommand(string[] args) =>
        await McpLoginRunner.RunAsync(Console.Out, Console.Error, args).ConfigureAwait(false);

    public static async Task<int> RunTuiCommand(string[] args) =>
        await TuiAttachVerb.RunAsync(args).ConfigureAwait(false);

    public static async Task<int> RunDemoCommand(string[] args)
    {
        var cmd = new DemoCommand(Console.Out, Console.Error);
        return await cmd.ExecuteAsync(args).ConfigureAwait(false);
    }
}
