using Harbor.App.Cli.Commands;
using Harbor.App.Cli.Hosting;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     #2669: acceptance for <c>harbor completions &lt;shell&gt;</c>. The help
///     usage line and every generated script are projected from the same
///     <c>CliVerbCatalog</c>, so this suite pins that they stay in sync:
///     every verb help advertises must be completable in every shell.
/// </summary>
/// <remarks>
///     <c>NotInParallel</c> is load-bearing: the CAF arm swaps the
///     process-wide console, as the other <c>Caf*Tests</c> classes do.
/// </remarks>
[NotInParallel]
public class CompletionVerbsTests : CafVerbTestBase
{
    private static readonly string[] Shells = ["bash", "zsh", "fish", "powershell"];

    [Test]
    public async Task HelpUsage_IsProjectedFromCatalog()
    {
        string help = CaptureOut(() => HelpVerbs.PrintHelp());

        // The whole enumeration must come from the catalog, not a hand-written
        // second copy in the help text.
        await Assert.That(help).Contains(CliVerbCatalog.FormatUsageVerbs());
        foreach (string verb in CliVerbCatalog.All)
            await Assert.That(help).Contains(verb);
    }

    [Test]
    public async Task EachCompletionScript_ContainsEveryCatalogVerb()
    {
        string wordList = CliVerbCatalog.CompletionWordList();
        foreach (string shell in Shells)
        {
            string script = CompletionVerbs.Generate(shell);
            await Assert.That(script).IsNotEmpty();
            await Assert.That(script).Contains(wordList);
            foreach (string verb in CliVerbCatalog.All)
                await Assert.That(script).Contains(verb);
        }
    }

    [Test]
    public async Task UnsupportedShell_ProducesNoScript()
    {
        await Assert.That(CompletionVerbs.Generate("tcsh")).IsEmpty();
    }

    [Test]
    public async Task CompletionsVerb_PrintsScriptForEveryShell()
    {
        string wordList = CliVerbCatalog.CompletionWordList();
        foreach (string shell in Shells)
        {
            var (exit, output, error) = await RunCafAsync("completions", [shell]);
            await Assert.That(exit).IsEqualTo(0);
            await Assert.That(error).IsEmpty();
            await Assert.That(output).Contains(wordList);
        }
    }

    [Test]
    public async Task CompletionsVerb_UnsupportedShell_FailsClosed()
    {
        var (exit, _, error) = await RunCafAsync("completions", ["tcsh"]);
        await Assert.That(exit).IsEqualTo(2);
        await Assert.That(error).Contains("unsupported shell");
    }

    [Test]
    public async Task Catalog_IncludesEveryDispatchedVerb()
    {
        string[] expected =
        [
            "daemon", "status", "ide", "attach", "plugin", "skill", "headless",
            "run", "mcp", "catalog", "import-rules", "prompt", "tools",
            "pr", "project", "handoff", "issue", "completions", "task",
        ];

        foreach (string verb in expected)
        {
            await Assert.That(CliVerbCatalog.All.Contains(verb)).IsTrue()
                .Because($"'{verb}' is dispatched by the entry point and must be advertised");
        }
    }

    [Test]
    public async Task EntryDispatch_ResolvesEveryCatalogVerbAndAlias()
    {
        foreach (string verb in CliVerbCatalog.All)
        {
            bool resolved = global::Harbor.App.Cli.Program.TryResolveEntryVerb(verb, out string verbName);
            await Assert.That(resolved).IsTrue()
                .Because($"entry dispatch must route catalog verb '{verb}' to its handler");
            await Assert.That(verbName).IsEqualTo(verb);
        }

        (string Token, string Expected)[] aliases =
        [
            ("-x", "ask"),
            ("--demo", "demo"),
            ("--headless", "headless"),
            ("--providers", "providers"),
            ("--help", "help"),
            ("-h", "help"),
            ("--version", "version"),
            ("-v", "version"),
            ("TASK", "task"),
        ];
        foreach ((string token, string expected) in aliases)
        {
            bool resolved = global::Harbor.App.Cli.Program.TryResolveEntryVerb(token, out string verbName);
            await Assert.That(resolved).IsTrue();
            await Assert.That(verbName).IsEqualTo(expected);
        }

        await Assert.That(global::Harbor.App.Cli.Program.TryResolveEntryVerb("not-a-verb", out _)).IsFalse();
    }

    [Test]
    public async Task TuiMode_ClassifiesEveryCatalogVerbAsOneShot()
    {
        foreach (string verb in CliVerbCatalog.All)
        {
            if (verb == "attach")
            {
                await Assert.That(TuiMode.IsInteractiveCommand([verb])).IsTrue()
                    .Because("attach launches the full-screen CellForge REPL and must suppress console logging");
                continue;
            }

            await Assert.That(TuiMode.IsInteractiveCommand([verb])).IsFalse()
                .Because($"one-shot verb '{verb}' must not suppress console logging as an interactive TUI");
        }

        await Assert.That(TuiMode.IsInteractiveCommand([])).IsTrue();
        await Assert.That(TuiMode.IsInteractiveCommand(["not-a-verb"])).IsTrue();
        await Assert.That(TuiMode.IsInteractiveCommand(["--log-level", "Warning", "task"])).IsFalse();
        await Assert.That(TuiMode.IsInteractiveCommand(["--help"])).IsFalse();
    }

    [Test]
    public async Task CafRegistration_CoversEveryCatalogVerb()
    {
        foreach (string verb in CliVerbCatalog.All)
        {
            string[] rest = verb switch
            {
                "pr" => ["guide", "--help"],
                "project" => ["add", "--help"],
                "dsl" => ["check", "--help"],
                _ => ["--help"],
            };
            var (exit, output, _) = await RunCafAsync(verb, rest);
            await Assert.That(exit).IsEqualTo(0)
                .Because($"catalog verb '{verb}' must be registered with the ConsoleAppFramework builder");
            await Assert.That(output).Contains("Usage")
                .Because($"catalog verb '{verb}' must produce framework help");
        }
    }
}
