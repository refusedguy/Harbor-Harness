using Harbor.Abstractions.Env;
using Harbor.App.Cli.Hosting;
using Microsoft.Extensions.Logging;

namespace Harbor.App.Cli.Commands;

/// <summary>
///     <c>harbor attach</c>: open the full-screen CellForge REPL against a
///     running daemon. Defaults to <c>HARBOR_MODE=ipc-client</c>; an explicit
///     non-IPC mode falls back to the normal in-process REPL.
/// </summary>
internal static class AttachVerb
{
    internal static async Task<int> RunAsync(ILogger logger, string[] args)
    {
        if (!AttachOptions.TryParse(args, out AttachOptions? options, out string? parseError) || options is null)
        {
            Console.Error.WriteLine(parseError);
            AttachOptions.PrintUsage(Console.Out);
            return 2;
        }

        if (options.ShowHelp)
        {
            AttachOptions.PrintUsage(Console.Out);
            return 0;
        }

        if (string.IsNullOrEmpty(HarborEnv.Get(HarborEnv.Mode)))
            Environment.SetEnvironmentVariable(HarborEnv.Mode, "ipc-client");

        string mode = HarborEnv.Get(HarborEnv.Mode) ?? "inprocess";
        if (!string.Equals(mode, "ipc-client", StringComparison.OrdinalIgnoreCase))
        {
            return await InteractiveVerb.RunAsync(logger, [], null).ConfigureAwait(false);
        }

        // attach always runs the full-screen CellForge REPL, so the host must
        // suppress console logging even when the saved renderer is plain.
        Environment.SetEnvironmentVariable(HarborEnv.Tui, "cellforge");
        using var host = HostBuilder.Build([]);
        return await AttachRunner.RunAsync(Console.Out, Console.Error, host.Services, options).ConfigureAwait(false);
    }
}
