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

                           See docs/UI_AND_DESIGN.md for the full comparison.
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
        string uiDebugHelp = string.Empty;
#if HARBOR_WITH_UI_DEBUG
        uiDebugHelp =
            "ui-debug --list | --all --out DIR | --scenario ID|GLOB | --group NAME | --validate\n"
            + "                                            Headless CellForge UI debug/gallery driver (alias: ui, or `ui debug`).\n"
            + "                                            Renders every screen/state/panel/modal/settings category/layout/\n"
            + "                                            theme/size/interaction flow without an LLM to deterministic JSONL,\n"
            + "                                            ANSI, PNG screenshots, contact sheets, index.html and manifest.json.\n"
            + "                                            JSON scenario files keep working: ui-debug <scenario.json>\n"
            + "                                            [--present] [--output FILE].\n"
            + "                                            See docs/UI_DEBUG.md and docs/UI_ARTIFACTS.md.\n";
#endif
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

                          {uiDebugHelp}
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
        Console.WriteLine($"Harbor v{FormatAssemblyVersion(typeof(HelpVerbs).Assembly.GetName().Version)}");
        Console.WriteLine($".NET {Environment.Version}");
        return 0;
    }

    internal static string FormatAssemblyVersion(Version? version)
    {
        if (version is null)
        {
            return "0.0.0";
        }

        return version.Build >= 0
            ? $"{version.Major}.{version.Minor}.{version.Build}"
            : $"{version.Major}.{version.Minor}";
    }
}
