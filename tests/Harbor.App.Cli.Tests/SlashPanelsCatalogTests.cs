using System.Linq;
using Harbor.Tui.CellForge.Host.Commands;
using TUnit.Assertions;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     Slash-panels-first: the interactive catalog resolves
///     <c>/plugins</c>, <c>/providers</c> and <c>/tree</c> to palette
///     commands, so the consoleex REPL opens panels while the legacy
///     dispatcher keeps the textual non-interactive fallback.
/// </summary>
public class SlashPanelsCatalogTests
{
    [Test]
    public async Task Catalog_ResolvesTree_AsBranchTreePanel()
    {
        var catalog = ReplCommandCatalog.CreateDefault();

        bool found = catalog.TryResolve("tree", out var command);

        await Assert.That(found).IsTrue();
        await Assert.That(command).IsNotNull();
        await Assert.That(command!.Id).IsEqualTo("tree");
    }

    [Test]
    public async Task Catalog_ResolvesJump_AsWorktreePalettePanel()
    {
        // #857: Ctrl+J dispatches this by id through the same catalog the
        // palette commits and the slash submit use, so the resolution has to
        // be a registration, not a switch somewhere in the input loop.
        var catalog = ReplCommandCatalog.CreateDefault();

        bool found = catalog.TryResolve("jump", out var command);

        await Assert.That(found).IsTrue();
        await Assert.That(command).IsNotNull();
        await Assert.That(command!.Id).IsEqualTo("jump");
    }

    [Test]
    public async Task Catalog_ResolvesProviders_AsAuthStatusPanel()
    {
        var catalog = ReplCommandCatalog.CreateDefault();

        bool found = catalog.TryResolve("providers", out var command);

        await Assert.That(found).IsTrue();
        await Assert.That(command).IsNotNull();
        await Assert.That(command!.Id).IsEqualTo("providers");
    }

    [Test]
    public async Task Catalog_ResolvesPlugins_AndAlias_AsTogglePanel()
    {
        var catalog = ReplCommandCatalog.CreateDefault();

        bool found = catalog.TryResolve("plugins", out var command);
        bool aliasFound = catalog.TryResolve("plugin", out var alias);

        await Assert.That(found).IsTrue();
        await Assert.That(command).IsNotNull();
        await Assert.That(command!.Id).IsEqualTo("plugins");
        await Assert.That(aliasFound).IsTrue();
        await Assert.That(alias).IsNotNull();
        await Assert.That(alias!.Id).IsEqualTo("plugins");
    }

    [Test]
    public async Task Catalog_PaletteList_HasOneProvidersRow()
    {
        var catalog = ReplCommandCatalog.CreateDefault();

        int providers = catalog.GetAll().Count(c => c.Title == "Providers");

        await Assert.That(providers).IsEqualTo(1);
    }

    [Test]
    public async Task Catalog_UnknownCommand_DoesNotResolve()
    {
        var catalog = ReplCommandCatalog.CreateDefault();

        await Assert.That(catalog.TryResolve("zzz-no-such-command", out _)).IsFalse();
    }

    [Test]
    public async Task Catalog_ResolvesPanels_AndAlias()
    {
        var catalog = ReplCommandCatalog.CreateDefault();

        bool found = catalog.TryResolve("panels", out var command);
        bool aliasFound = catalog.TryResolve("panel", out var alias);

        await Assert.That(found).IsTrue();
        await Assert.That(command).IsNotNull();
        await Assert.That(command!.Id).IsEqualTo("panels");
        await Assert.That(aliasFound).IsTrue();
        await Assert.That(alias).IsNotNull();
        await Assert.That(alias!.Id).IsEqualTo("panels");
    }

    [Test]
    public async Task Catalog_ResolvesEverySlashCommandCatalogEntry()
    {
        var catalog = ReplCommandCatalog.CreateDefault();

        foreach (Harbor.Ui.App.Commands.SlashCommandDefinition definition in Harbor.Ui.App.Commands.SlashCommandCatalog.All)
        {
            await Assert.That(catalog.TryResolve(definition.Name, out var command)).IsTrue()
                .Because($"/{definition.Name} is advertised by the catalog and must resolve in the interactive host");
            await Assert.That(command).IsNotNull();
        }
    }
}
