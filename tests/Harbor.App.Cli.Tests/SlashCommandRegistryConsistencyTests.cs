using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Tui;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Tui.CellForge.Host.Commands;
using Harbor.Application.Configuration;
using Harbor.Application.Permissions;
using Harbor.TestKit;
using Harbor.Ui.Framework.Commands;
using Harbor.Ui.App.Commands;
using Harbor.Ui.Framework.Rendering.Widgets;
using Microsoft.Extensions.Logging.Abstractions;

using Harbor.Ui.App.State;
namespace Harbor.App.Cli.Tests;

/// <summary>
/// Issue #462 — the anti-drift gate. <see cref="SlashCommandDispatcher" /> is the only
/// place that can run a slash command, and <see cref="SlashCommandCatalog" /> is what every
/// palette/autocomplete/help surface advertises. When the two disagree the user is offered a
/// command that fails with "Unknown: /x". These tests fail if they ever disagree again —
/// including for a command added to the catalog without a handler, which the dispatcher
/// itself now rejects at construction time.
/// </summary>
public class SlashCommandRegistryConsistencyTests
{
    /// <summary>
    ///     <see cref="FakeAgent" /> needs a bound agent definition; none of the commands
    ///     exercised here read it, so a minimal one is enough.
    /// </summary>
    private static FakeAgent CreateAgent() => new(
        AgentState.Idle(
            "test-session",
            new AgentDefinition(
                Name: AgentName.Create("code"),
                DisplayName: "Code",
                Description: "default coding agent",
                Model: "test-model",
                ProviderId: "test-provider",
                Permission: PermissionRuleset.Default)));

    private static SlashCommandDispatcher CreateDispatcher()
    {
        var configStore = new JsonConfigStore();
        var agents = new FakeAgentRegistry();
        return new SlashCommandDispatcher(
            NullLogger<SlashCommandDispatcher>.Instance,
            new FakeToolRegistry(),
            new FakeSessionStore(),
            new OnboardingWizard(configStore, new AuthStore(configStore)),
            new PermissionService(agents, NullLogger<PermissionService>.Instance));
    }

    /// <summary>
    /// The dispatcher's construction-time check is the real guarantee; this proves it did
    /// not throw and produced a registry covering the whole catalog.
    /// </summary>
    [Test]
    public async Task Dispatcher_Constructs_AndCoversEveryCatalogCommand()
    {
        var dispatcher = CreateDispatcher();
        var advertised = dispatcher.GetRegisteredCommands();

        await Assert.That(advertised.Count).IsEqualTo(SlashCommandCatalog.All.Count);
    }

    /// <summary>
    /// Every advertised command carries a real description. The old adapter returned
    /// <c>""</c>, so the palette rendered a detail column of blanks.
    /// </summary>
    [Test]
    public async Task EveryAdvertisedCommand_HasNonEmptyDescription()
    {
        foreach (ISlashCommand cmd in CreateDispatcher().GetRegisteredCommands())
        {
            await Assert.That(cmd.Description.Length).IsGreaterThan(0);
            await Assert.That(cmd.Usage).IsEqualTo("/" + cmd.Name);
        }
    }

    /// <summary>
    /// The autocomplete vocabulary the reducer offers is the catalog, not a private list —
    /// this is what previously let <c>/clear</c> (which nothing dispatches) be suggested.
    /// </summary>
    [Test]
    public async Task AutocompleteVocabulary_EqualsCatalogInvocations()
    {
        await Assert.That(ChatCommands.Slash.ToArray())
            .IsEquivalentTo(SlashCommandCatalog.Invocations.ToArray());
    }

    /// <summary>
    /// The bug this issue reported, as a regression test. The dispatcher's own
    /// construction-time check already proves every catalog entry has a handler, so this
    /// pins the user-visible half: the non-interactive commands reach their handler instead
    /// of falling through to the "Unknown command" branch. The interactive ones
    /// (<c>/setup</c>, <c>/auth</c>, <c>/model</c>, <c>/agent</c>, <c>/config</c>,
    /// <c>/fork</c>) read stdin and are covered by their own suites; <c>/exit</c> quits.
    /// </summary>
    [Test]
    public async Task NonInteractiveCommands_DispatchInsteadOfReportingUnknown()
    {
        var dispatcher = CreateDispatcher();
        var session = Session.Create("/tmp/harbor-tests", "code", "test-provider", "test-model");
        var agent = CreateAgent();
        var agents = new FakeAgentRegistry();
        var config = new JsonConfigStore();
        var auth = new AuthStore(config);
        var providers = new FakeProviderRegistry(new ScriptedLlmClient());

        string[] nonInteractive =
        [
            "/new", "/providers", "/sessions", "/tree", "/skills",
        ];

        foreach (string invocation in nonInteractive)
        {
            var written = new List<string>();
            SlashCommandOutcome outcome = await dispatcher.DispatchAsync(
                invocation,
                line => written.Add(line),
                _ => Task.FromResult(string.Empty),
                agent, agents, config, auth, providers, session);

            await Assert.That(outcome.ShouldQuit).IsFalse();
            await Assert.That(written.Any(l => l.StartsWith("Unknown:", StringComparison.Ordinal)))
                .IsFalse()
                .Because($"{invocation} is advertised by the palette but the dispatcher cannot run it.");
        }
    }

    /// <summary>
    /// <c>/help</c> is derived from the registry, so it can no longer advertise a command the
    /// dispatcher cannot run — and it now hides palette-only commands from the slash surface.
    /// </summary>
    [Test]
    public async Task Help_ListsEverySlashScopedCatalogCommand()
    {
        var dispatcher = CreateDispatcher();
        var written = new List<string>();

        await dispatcher.DispatchAsync(
            "/help",
            line => written.Add(line),
            _ => Task.FromResult(string.Empty),
            CreateAgent(),
            new FakeAgentRegistry(),
            new JsonConfigStore(),
            new AuthStore(new JsonConfigStore()),
            new FakeProviderRegistry(new ScriptedLlmClient()),
            Session.Create("/tmp/harbor-tests", "code", "test-provider", "test-model"),
            enforceSurface: false);

        string commandsLine = written.Single(line => line.StartsWith("Commands:", StringComparison.Ordinal));
        string interactiveLine = written.Single(line =>
            line.StartsWith("Interactive CellForge REPL only:", StringComparison.Ordinal));
        string help = string.Join("\n", written);
        foreach (SlashCommandDefinition def in SlashCommandCatalog.All)
        {
            if (!def.Allows(CommandSurface.Slash))
            {
                await Assert.That(help).DoesNotContain(def.Invocation)
                    .Because($"/{def.Name} is palette-only and must not be advertised by slash /help.");
            }
            else if (def.IsInteractiveOnly)
            {
                await Assert.That(commandsLine).DoesNotContain(def.Invocation)
                    .Because($"/{def.Name} cannot run in plain/ANSI and must not be advertised as runnable.");
                await Assert.That(interactiveLine).Contains(def.Invocation);
            }
            else
            {
                await Assert.That(commandsLine).Contains(def.Invocation);
                await Assert.That(interactiveLine).DoesNotContain(def.Invocation);
            }
        }
    }

    /// <summary>
    /// #2686 Q06: /help shows each command's provenance from the registry, so a
    /// provider- or skill-sourced command would be labelled instead of passing as
    /// a builtin. Every shipped command is a builtin today, hence the builtin tag.
    /// </summary>
    [Test]
    public async Task Help_LabelsEverySlashCommandWithItsSource()
    {
        var dispatcher = CreateDispatcher();
        var written = new List<string>();

        await dispatcher.DispatchAsync(
            "/help",
            line => written.Add(line),
            _ => Task.FromResult(string.Empty),
            CreateAgent(),
            new FakeAgentRegistry(),
            new JsonConfigStore(),
            new AuthStore(new JsonConfigStore()),
            new FakeProviderRegistry(new ScriptedLlmClient()),
            Session.Create("/tmp/harbor-tests", "code", "test-provider", "test-model"),
            enforceSurface: false);

        string commandsLine = written.Single(line => line.StartsWith("Commands:", StringComparison.Ordinal));
        foreach (SlashCommandDefinition def in SlashCommandCatalog.All)
        {
            if (def.Allows(CommandSurface.Slash) && !def.IsInteractiveOnly)
            {
                await Assert.That(commandsLine)
                    .Contains($"{def.Invocation}[{CommandNameHumanizer.Humanize(def.SourceLabel)}]");
            }
        }
    }

    [Test]
    public async Task InteractiveOnlyCommands_PrintCellForgePointer()
    {
        var dispatcher = CreateDispatcher();
        var session = Session.Create("/tmp/harbor-tests", "code", "test-provider", "test-model");
        var agent = CreateAgent();
        var agents = new FakeAgentRegistry();
        var config = new JsonConfigStore();
        var auth = new AuthStore(config);
        var providers = new FakeProviderRegistry(new ScriptedLlmClient());

        SlashCommandDefinition[] interactiveOnly =
            [.. SlashCommandCatalog.All.Where(static def => def.IsInteractiveOnly)];
        await Assert.That(interactiveOnly.Length).IsEqualTo(17);

        foreach (SlashCommandDefinition def in interactiveOnly)
        {
            var written = new List<string>();
            SlashCommandOutcome outcome = await dispatcher.DispatchAsync(
                def.Invocation,
                line => written.Add(line),
                _ => Task.FromResult(string.Empty),
                agent, agents, config, auth, providers, session,
                enforceSurface: false);

            await Assert.That(outcome.ShouldQuit).IsFalse();
            await Assert.That(written)
                .IsEquivalentTo(new[] { $"Use /{def.Name} in the interactive CellForge REPL." });
        }
    }

    /// <summary>
    /// The same invariant from the user's side: an unknown command is the one thing the
    /// dispatcher will now never say about a command it advertises.
    /// </summary>
    [Test]
    public async Task UnknownCommand_StillReportsUnknown()
    {
        var dispatcher = CreateDispatcher();
        var written = new List<string>();

        SlashCommandOutcome outcome = await dispatcher.DispatchAsync(
            "/definitely-not-a-command",
            line => written.Add(line),
            _ => Task.FromResult(string.Empty),
            CreateAgent(),
            new FakeAgentRegistry(),
            new JsonConfigStore(),
            new AuthStore(new JsonConfigStore()),
            new FakeProviderRegistry(new ScriptedLlmClient()),
            Session.Create("/tmp/harbor-tests", "code", "test-provider", "test-model"));

        await Assert.That(outcome.ShouldQuit).IsFalse();
        await Assert.That(written.Any(l => l.StartsWith("Unknown:", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task InteractivePipeline_PaletteOnlyCatalogCommand_RedirectsToCtrlP()
    {
        using var rig = ReplTestRig.Create();

        await rig.Runner.Pipeline.SubmitSlashAsync("/config", CancellationToken.None);

        await Assert.That(rig.Runner._palette.State.Visible).IsFalse();
        bool redirected = false;
        for (int i = rig.Runner._timeline.Count - 1; i >= 0; i--)
        {
            if (rig.Runner._timeline.BlockAt(i) is SystemBlock block
                && block.RawText().Contains("Ctrl+P", StringComparison.OrdinalIgnoreCase))
            {
                redirected = true;
                break;
            }
        }

        await Assert.That(redirected).IsTrue();
    }

    [Test]
    public async Task LegacyDispatcher_PaletteOnlyCommands_RedirectToCtrlP()
    {
        var dispatcher = CreateDispatcher();
        var session = Session.Create("/tmp/harbor-tests", "code", "test-provider", "test-model");
        var agent = CreateAgent();
        var agents = new FakeAgentRegistry();
        var config = new JsonConfigStore();
        var auth = new AuthStore(config);
        var providers = new FakeProviderRegistry(new ScriptedLlmClient());

        foreach (string invocation in new[] { "/panels", "/config", "/help", "/setup", "/permissions" })
        {
            var written = new List<string>();
            SlashCommandOutcome outcome = await dispatcher.DispatchAsync(
                invocation,
                line => written.Add(line),
                _ => Task.FromResult(string.Empty),
                agent, agents, config, auth, providers, session);

            await Assert.That(outcome.ShouldQuit).IsFalse();
            await Assert.That(written.Any(line => line.Contains("Ctrl+P", StringComparison.Ordinal))).IsTrue()
                .Because($"{invocation} is palette-only and must redirect instead of executing on the legacy path.");
        }
    }

    [Test]
    public async Task ArgSuggestions_ComeFromTheCatalog()
    {
        var dispatcher = CreateDispatcher();

        await Assert.That(dispatcher.GetArgSuggestions("skills"))
            .IsEquivalentTo(new[] { "refresh", "update" });
        await Assert.That(dispatcher.GetArgSuggestions("/tui")).IsNotNull();
        await Assert.That(dispatcher.GetArgSuggestions("/help")).IsNull();
        await Assert.That(dispatcher.GetArgSuggestions(string.Empty)).IsNull();
    }

}
