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
    internal enum AttachMode
    {
        ThinClient,
        InProcessRepl,
    }

    internal static AttachMode ResolveMode(string? configuredMode)
    {
        if (string.IsNullOrEmpty(configuredMode))
        {
            return AttachMode.ThinClient;
        }

        return string.Equals(configuredMode, "ipc-client", StringComparison.OrdinalIgnoreCase)
            ? AttachMode.ThinClient
            : AttachMode.InProcessRepl;
    }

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

        string? configuredMode = HarborEnv.Get(HarborEnv.Mode);
        AttachMode mode = ResolveMode(configuredMode);
        if (string.IsNullOrEmpty(configuredMode))
            Environment.SetEnvironmentVariable(HarborEnv.Mode, "ipc-client");

        if (mode == AttachMode.InProcessRepl)
        {
            return await InteractiveVerb.RunAsync(logger, [], null).ConfigureAwait(false);
        }

        // attach always runs the full-screen CellForge REPL, so the host must
        // suppress console logging even when the saved renderer is plain.
        Environment.SetEnvironmentVariable(HarborEnv.Tui, "cellforge");
        await using ClientHost host = HostBuilder.BuildClient([]);
        return await AttachRunner.RunAsync(Console.Out, Console.Error, host.Services, options).ConfigureAwait(false);
    }
}
