using Harbor.App.Cli.Hosting;
using Harbor.Hosting;

namespace Harbor.App.Cli.Commands;

/// <summary>
///     Help/version/storage informational verbs, extracted from
///     <c>Program</c> (#176). Output text is byte-for-byte identical to the
///     former <c>Program.Print*</c> methods.
/// </summary>
internal static class HelpVerbs
{
    internal static void PrintTuiOptions()
    {
        var ids = TuiBackendRegistry.Build().Values
            .Select(static factory => factory.BackendId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static id => id, StringComparer.Ordinal)
            .ToArray();
        string fallback = TuiBackendRegistry.FallbackBackendId;
        string labels = string.Join(", ", ids.Select(id =>
            string.Equals(id, fallback, StringComparison.OrdinalIgnoreCase)
                ? id + " (fallback)"
                : string.Equals(id, TuiMode.CellForgeId, StringComparison.OrdinalIgnoreCase)
                    ? id + " (canonical interactive)"
                    : id));
        Console.WriteLine($"""
                           TUI renderers (set HARBOR_TUI):
                             Compiled in this build: {labels}
                             Alias accepted: consoleex (cellforge)
                             Other desktop/web renderers are contrib-only and require a custom build.

                           See docs/ALTERNATIVE_UIS.md for the full comparison.
                           """);
    }

    internal static int PrintStorageOptions()
    {
        Console.WriteLine("Storage: jsonl (default), memory, sqlite");
        return 0;
    }

    internal static int PrintHelp()
    {
        string usageVerbs = CliVerbCatalog.FormatUsageVerbs();
        Console.WriteLine($"""
                          Harbor — modular AI coding agent.
                          Usage: harbor [{usageVerbs}] [--script <path>]

                          run change      Verified-change chain (S9, #397): pin, isolate, freeze, checks, report (ends Reported).
                                            Exits: 0 reported, all checks passed; 1 reported, a check failed; 2 bad usage; 3 pre-flight conflict; 4 named-stage failure.
                          run report      Render the verification report for a Checked run (S5, #379); advances Checked -> Reported.
                                            Exits: 0 all checks passed; 1 a check failed; 2 bad usage / cannot produce.
                          run accept      Apply the frozen patch behind the base-unchanged gate (S6, #382).
                                            Lands as uncommitted staged changes — no commit, no branch, no stash.
                                            Exits: 0 applied/cancelled; 2 bad usage; 3 base moved/dirty; 4 named-stage failure.
                          run reject      Drop the patch, delete the worktree, or list what cannot be undone (S7, #385).
                                            One mode flag is required: --patch, --worktree, --all-effects, --undo-apply.
                                            Exits: 2 bad usage; 4 named-stage failure; 5 out-of-reach inventory (--all-effects).

                          demo [--scene hero|markdown|approval|all] [--tui ansi|plain|cellforge]
                                            Scripted demo with an in-process mock LLM — no API keys.
                                            The GIF recorder (tests/Harbor.E2E.Framework/TuiDemoRecorder)
                                            and the VHS tapes (demo/*.tape) drive this command.

                          --script <path>   Run a .js or .ts script at startup (registers tools via Harbor.registerTool).
                                            See docs/SCRIPTING.md for the full comparison of CS / Jint / SharpTS / MCP.
                          --loglevel <lvl>  Console log level (Trace/Debug/Information/Warning/Error/Critical).
                                            Defaults to Debug under debugger, Information otherwise.
                                            File log always captures down to Debug.
                          """);
        return 0;
    }

    internal static int PrintVersion()
    {
        Console.WriteLine("Harbor v0.4.0-alpha");
        Console.WriteLine($".NET {Environment.Version}");
        return 0;
    }

    /// <summary>
    ///     <c>harbor logs</c> — view/manage the per-run log files under
    ///     <c>~/.harbor/logs/</c>. Subcommands: <c>--list</c> (default),
    ///     <c>--last</c> (print the latest file), <c>--follow</c> (tail -f),
    ///     <c>--clean</c> (delete all log files).
    /// </summary>
    /// <remarks>
    ///     Retained for parity with the former <c>Program</c> dispatch:
    ///     live dispatch reaches <c>logs</c> through the ConsoleAppFramework
    ///     builder in <c>CafPilotVerbs</c> (CAF-C, #1288), not through this
    ///     helper.
    /// </remarks>
    internal static async Task<int> RunLogsCommand(string[] args)
    {
        var cmd = new LogsCommand(Console.Out, Console.Error);
        return await cmd.ExecuteAsync(args).ConfigureAwait(false);
    }

    /// <summary>
    ///     <c>harbor daemon</c> — manage the background daemon
    ///     (<c>start</c>/<c>stop</c>/<c>status</c>).
    /// </summary>
    /// <remarks>
    ///     Retained for parity with the former <c>Program</c> dispatch:
    ///     live dispatch reaches <c>daemon</c> through the ConsoleAppFramework
    ///     builder in <c>CafPilotVerbs</c> (CAF-D, #1289), not through this
    ///     helper.
    /// </remarks>
    internal static async Task<int> RunDaemonCommand(string[] args)
    {
        var cmd = new DaemonCommand(Console.Out, Console.Error);
        return await cmd.ExecuteAsync(args).ConfigureAwait(false);
    }

#if HARBOR_WITH_DAEMON
    /// <summary>
    ///     <c>harbor status</c> — discovery lite over the IPC layer.
    /// </summary>
    /// <remarks>
    ///     Retained for parity with the former <c>Program</c> dispatch:
    ///     live dispatch reaches <c>status</c> through the ConsoleAppFramework
    ///     builder in <c>CafPilotVerbs</c> (CAF-D, #1289), not through this
    ///     helper. Daemon-gated like the registration (Slice A, #1144).
    /// </remarks>
    internal static async Task<int> RunStatusCommand(string[] args)
    {
        var cmd = new StatusCommand(Console.Out, Console.Error);
        return await cmd.ExecuteAsync(args).ConfigureAwait(false);
    }
#endif

    /// <summary>
    ///     <c>harbor mcp</c> — remote MCP server OAuth
    ///     (<c>list</c>/<c>login</c>/<c>logout</c>).
    /// </summary>
    /// <remarks>
    ///     Retained for parity with the former <c>Program</c> dispatch:
    ///     live dispatch reaches <c>mcp</c> through the ConsoleAppFramework
    ///     builder in <c>CafPilotVerbs</c> (CAF-D, #1289), not through this
    ///     helper.
    /// </remarks>
    internal static async Task<int> RunMcpCommand(string[] args) =>
        await McpLoginRunner.RunAsync(Console.Out, Console.Error, args).ConfigureAwait(false);

    /// <summary>
    ///     <c>harbor tui</c> — attach to a live daemon and stream its events.
    /// </summary>
    /// <remarks>
    ///     Retained for parity with the former <c>Program</c> dispatch:
    ///     live dispatch reaches <c>tui</c> through the ConsoleAppFramework
    ///     builder in <c>CafPilotVerbs</c> (CAF-E, #1290), not through this
    ///     helper.
    /// </remarks>
    internal static async Task<int> RunTuiCommand(string[] args) =>
        await TuiAttachVerb.RunAsync(args).ConfigureAwait(false);

    /// <summary>
    ///     <c>harbor demo</c> — scripted showcase with an in-process mock LLM.
    /// </summary>
    /// <remarks>
    ///     Retained for parity with the former <c>Program</c> dispatch:
    ///     live dispatch reaches <c>demo</c> through the ConsoleAppFramework
    ///     builder in <c>CafPilotVerbs</c> (CAF-E, #1290), not through this
    ///     helper.
    /// </remarks>
    internal static async Task<int> RunDemoCommand(string[] args)
    {
        var cmd = new DemoCommand(Console.Out, Console.Error);
        return await cmd.ExecuteAsync(args).ConfigureAwait(false);
    }
}
