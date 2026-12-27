using ConsoleAppFramework;

namespace Harbor.App.Cli.Commands;

/// <summary>
///     LB2 pilot (#1235) + CAF-A (#1286) + CAF-B (#1287) + CAF-D (#1289) + CAF-E (#1290) + CAF-C (#1288) + CAF-F (#1288):
///     ConsoleAppFramework (incremental source generator, AOT-first) on
///     <c>version</c>, <c>storage</c>, <c>sessions</c>, <c>run</c>,
///     <c>providers</c>, <c>models</c>, <c>auth</c>, <c>config</c>,
///     <c>daemon</c>, <c>status</c>, <c>serve</c>, <c>mcp</c>,
///     <c>setup</c>, <c>tui</c>, <c>demo</c>, <c>logs</c>, <c>ask</c>,
///     <c>events</c>, <c>headless</c>, <c>ide</c>, <c>plugin</c>, <c>prompt</c>,
///     <c>skill</c>, <c>doctor</c>, <c>issue</c>, <c>project</c>, <c>task</c>,
///     <c>import-rules</c> and <c>help</c>.
///     The hand-rolled dispatcher is gone:
///     <c>Program</c> keeps only the no-args/unknown → interactive fallback;
///     Spectre.Console.Cli / System.CommandLine stay forbidden.
/// </summary>
/// <remarks>
///     <para>
///         There is deliberately ONE <c>RunAsync</c> call site in this
///         assembly: the generator keys its emitted file
///         (<c>ConsoleApp.Run.g.cs</c>) without a per-site disambiguator, so
///         two single-command <c>ConsoleApp.RunAsync</c> sites collide with
///         CS8785 (duplicate hintName). One builder app registering all
///         verbs avoids that.
///     </para>
///     <para>
///         <c>Program</c> dispatches the verb first (global
///         <c>--script</c>/<c>--loglevel</c> stripping in
///         <c>Program.Main</c> runs unchanged), then re-attaches the verb so
///         the builder routes it; <c>-h|--help</c> and flag parsing come from
///         the framework. Handlers delegate to <see cref="HelpVerbs" /> — the
///         output text stays byte-for-byte identical to the manual path
///         (pilot handlers cover version — storage moved to
///         <c>CafStorageCommands</c> in CAF-F (#1288); CAF-A adds run —
///         sessions moved to <c>CafSessionCommands</c> in CAF-F with a typed
///         <c>--session</c> flag;
///         CAF-B adds providers/models/auth/config; CAF-D adds
///         daemon/status/serve/mcp; CAF-E adds setup/tui/demo — with typed
///         flags, since those verbs ARE flags — and slice 2 adds ask/events/
///         headless/ide/plugin/skill/prompt/help; CAF-C adds logs — with typed
///         flags, since that verb IS flags; CAF-F completes the issue's
///         title scope — sessions with a typed <c>--session</c> flag and
///         storage with an ignored positional tail).
///     </para>
///     <para>
///         Exit code: CAF sets <see cref="Environment.ExitCode" /> from the
///         handler's <c>int</c> return (1 on parse/validation failure); the
///         entry point threads that value back to the caller.
///     </para>
/// </remarks>
internal static class CafPilotVerbs
{
    internal static async Task<int> RunAsync(string verb, string[] rest)
    {
        Harbor.App.Cli.Hosting.StartupProbe.Checkpoint("caf-entry");
        var app = ConsoleApp.Create();
        app.Add("version", CafPilotCommands.Version);
        app.Add("storage", CafStorageCommands.Storage);
        app.Add("sessions", CafSessionCommands.Sessions);
        app.Add("run", CafRunCommands.Run);
        app.Add("providers", CafProviderCommands.Providers);
        app.Add("models", CafProviderCommands.Models);
        app.Add("models preflight", CafProviderOptionCommands.Preflight);
        app.Add("auth", CafAuthCommands.Auth);
        app.Add("config", CafConfigCommands.Config);
        app.Add("mascot", CafMascotCommands.Mascot);
        app.Add("daemon", CafDaemonCommands.Daemon);
#if HARBOR_WITH_DAEMON
        app.Add("status", CafStatusCommands.Status);
#endif
        app.Add("serve", CafServeCommands.Serve);
        app.Add("mcp", CafMcpCommands.Mcp);
        app.Add("setup", CafSetupCommands.Setup);
        app.Add("tui", CafTuiCommands.Tui);
#if HARBOR_WITH_DAEMON
        app.Add("attach", CafAttachCommands.Attach);
#endif
        app.Add("demo", CafDemoCommands.Demo);
        app.Add("catalog", CafCatalogCommands.Catalog); // #3087 S6: BCL-only catalog reference screen
        app.Add("logs", CafLogsCommands.Logs);
        app.Add("trace", CafTraceCommands.Trace);
        app.Add("import-rules", CafRuleImportCommands.ImportRules); // #3409: real consumer of RuleImporter
        app.Add("ask", CafAskCommands.Ask);
        app.Add("events", CafEventsCommands.Events);
        app.Add("headless", CafHeadlessCommands.Headless);
#if HARBOR_WITH_UI_DEBUG
        app.Add("ui-debug", CafUiDebugCommands.Cli);
#endif
#if HARBOR_WITH_DAEMON
        app.Add("ide", CafIdeCommands.Ide);
        app.Add("ipc-smoke", CafIpcSmokeCommands.IpcSmoke);
#endif
        app.Add("plugin", CafPluginCommands.Plugin);
        app.Add("skill", CafSkillCommands.Skill);
        app.Add("prompt", CafPromptCommands.Prompt);
        app.Add("tools", CafToolsCommands.Tools); // #2675 item 030
        app.Add("doctor", CafDoctorCommands.Doctor);
        app.Add("pr guide", CafPrCommands.Guide);
        app.Add("project add", CafProjectCommands.Add); // #2674 H12
        app.Add("handoff", CafHandoffCommands.Handoff);
        app.Add("issue", CafIssueCommands.Issue);
        app.Add("task", CafTaskCommands.TaskVerb); // #2674 G11
        app.Add("pr list", CafPrForgeCommands.List);
        app.Add("pr view", CafPrForgeCommands.View);
        app.Add("pr link", CafPrLinkCommands.Link);
        app.Add("pr links", CafPrLinkCommands.Links);
        app.Add("pr checks", CafPrWatchCommands.Checks);
        app.Add("pr watch", CafPrWatchCommands.Watch);
        app.Add("pr steer", CafPrSteerCommands.Steer); // #2666: watch steer contract
        app.Add("help", CafHelpCommands.Help);
        app.Add("completions", CafCompletionCommands.Completions);
#if HARBOR_WITH_DSL_DEV
        // #2432: nested dev verbs. Both registrations and their handlers are
        // compiled out of the AOT build together with this symbol.
        app.Add("dsl check", DslDevCommands.Check);
        app.Add("dsl types", DslDevCommands.Types);
        app.Add("dsl reload", DslDevCommands.Reload);
        // #2437: the dev-log producer and its reader, behind the same flag.
        app.Add("dsl watch", DslDevCommands.Watch);
        app.Add("dsl devlog", DslDevCommands.Devlog);
        // #2438: headless automation protocol (getTree, clock, testId).
        app.Add("dsl automation", DslAutomationCommands.Automation);
#endif
        await app.RunAsync([verb, ..rest]).ConfigureAwait(false);
        return Environment.ExitCode;
    }
}

/// <summary>
///     CAF command handler for the LB2 pilot. The XML doc comment becomes
///     the <c>--help</c> text (CAF reads documentation, not attributes).
///     (<c>storage</c> used to live here too; CAF-F (#1288) moved it to
///     <c>CafStorageCommands</c> with an ignored positional tail.)
/// </summary>
internal static class CafPilotCommands
{
    /// <summary>Print the Harbor version and the .NET runtime version.</summary>
    public static int Version() => HelpVerbs.PrintVersion();
}
