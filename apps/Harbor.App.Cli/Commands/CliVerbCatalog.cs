namespace Harbor.App.Cli.Commands;

/// <summary>One top-level CLI verb descriptor.</summary>
/// <param name="Name">Canonical verb name.</param>
/// <param name="Aliases">Accepted alternate spellings (for example <c>--help</c>).</param>
/// <param name="OneShot">True when the verb never enters the interactive TUI.</param>
internal sealed record CliVerb(string Name, string[] Aliases, bool OneShot = true);

/// <summary>
///     The single source of truth for the CLI's top-level verbs (#2669).
///     The <c>harbor help</c> usage line, generated shell completions,
///     <c>Program</c> entry dispatch and the TuiMode one-shot classification
///     are all projected from <see cref="Entries" />, so the lists cannot drift
///     apart. Plain data and string shaping only: no reflection, no NuGet
///     packages, no AOT-hostile constructs.
/// </summary>
/// <remarks>
///     Registration of the handler delegate still lives in <c>CafPilotVerbs</c>
///     because the ConsoleAppFramework source generator reads the literal
///     <c>app.Add</c> calls; the completion tests prove every catalog verb is
///     recognized by that builder. Adding a verb here wires entry dispatch,
///     help, completions and TuiMode classification in one edit.
/// </remarks>
internal static class CliVerbCatalog
{
    /// <summary>Top-level verbs and aliases, in the order <c>harbor help</c> advertises them.</summary>
    internal static readonly CliVerb[] Entries =
    [
        new("ask", ["-x"]),
        new("run", []),
        new("demo", ["--demo"]),
        new("catalog", []),
        new("setup", []),
        new("auth", []),
        new("config", []),
        new("mascot", []),
        new("doctor", []),
        new("pr", []),
        new("project", []),
        new("handoff", []),
        new("issue", []),
        new("task", []),
        new("providers", ["--providers"]),
        new("models", []),
        new("sessions", []),
        new("prompt", []),
        new("tools", []),
        new("mcp", []),
        new("serve", []),
        new("tui", []),
#if HARBOR_WITH_DAEMON
        new("attach", [], OneShot: false),
#endif
        new("events", []),
        new("storage", []),
        new("logs", []),
        new("trace", []),
        new("import-rules", []),
        new("daemon", []),
#if HARBOR_WITH_DAEMON
        new("status", []),
        new("ide", []),
        new("ipc-smoke", []),
#endif
        new("headless", ["--headless"]),
#if HARBOR_WITH_UI_DEBUG
        new("ui-debug", ["ui"]),
#endif
        new("plugin", []),
        new("skill", []),
        new("help", ["--help", "-h"]),
        new("version", ["--version", "-v"]),
        new("completions", []),
#if HARBOR_WITH_DSL_DEV
        new("dsl", []),
#endif
    ];

    /// <summary>Canonical top-level verb names.</summary>
    internal static readonly string[] All = Entries.Select(static verb => verb.Name).ToArray();

    /// <summary>
    ///     Resolve a command token (canonical name or documented alias,
    ///     case-insensitive) to its verb descriptor.
    /// </summary>
    internal static bool TryResolve(string? command, out CliVerb verb)
    {
        if (!string.IsNullOrWhiteSpace(command))
        {
            string trimmed = command.Trim();
            foreach (CliVerb entry in Entries)
            {
                if (string.Equals(entry.Name, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    verb = entry;
                    return true;
                }
                foreach (string alias in entry.Aliases)
                {
                    if (string.Equals(alias, trimmed, StringComparison.OrdinalIgnoreCase))
                    {
                        verb = entry;
                        return true;
                    }
                }
            }
        }

        verb = null!;
        return false;
    }

    /// <summary>
    ///     The bracketed verb enumeration used by the <c>harbor help</c>
    ///     usage line. The two verbs with arguments keep their documented
    ///     syntax; everything else is the bare name.
    /// </summary>
    internal static string FormatUsageVerbs() => string.Join("|", All.Select(static verb => verb switch
    {
        "ask" => "ask <prompt>",
        "run" => "run (task agent=<name> <prompt>|change agent=<name> \"<task>\" [--dry-run]|list)",
        _ => verb,
    }));

    /// <summary>Space-separated verb list embedded in every completion script.</summary>
    internal static string CompletionWordList() => string.Join(" ", All);
}
