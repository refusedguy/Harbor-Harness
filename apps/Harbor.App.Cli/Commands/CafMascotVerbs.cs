using ConsoleAppFramework;

namespace Harbor.App.Cli.Commands;

/// <summary>CAF handler for the <c>mascot</c> verb.</summary>
internal static class CafMascotCommands
{
    /// <summary>Validate, list, or render custom mascot packs.</summary>
    /// <param name="args">Positional tail (subcommand and arguments).</param>
    public static async Task<int> Mascot([Argument] params string[] args) =>
        await new MascotCommand(Console.Out, Console.Error).ExecuteAsync(args).ConfigureAwait(false);
}
