using Harbor.Tui.CellForge.Host.Commands;
using Harbor.Ui.App.Commands;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     Surface/scope metadata is the single classification for slash and Ctrl+P.
///     These tests keep the single catalog complete, keep the two surfaces disjoint,
///     and fail on accidental duplicate membership.
/// </summary>
public class CommandSurfaceRegistryTests
{
    [Test]
    public async Task EveryRegisteredCommand_IsInTheSingleCatalog()
    {
        ReplCommandCatalog local = ReplCommandCatalog.CreateDefault();
        foreach (IReplCommand command in local.GetAll())
        {
            await Assert.That(SlashCommandCatalog.Find(command.Id)).IsNotNull()
                .Because($"{command.Id} is registered in ReplCommandCatalog without catalog metadata.");
        }
    }

    [Test]
    public async Task ReplCommandCatalogMetadata_MatchesCatalog()
    {
        ReplCommandCatalog catalog = ReplCommandCatalog.CreateDefault();
        foreach (IReplCommand command in catalog.GetAll())
        {
            SlashCommandDefinition definition = SlashCommandCatalog.Require(command.Id);
            await Assert.That(command.Id).IsEqualTo(definition.Name);
            await Assert.That(command.Title).IsEqualTo(definition.DisplayTitle);
            await Assert.That(command.Description).IsEqualTo(definition.Description);
            await Assert.That(command.Group).IsEqualTo(definition.Group);
            await Assert.That(command.Shortcut).IsEqualTo(definition.Shortcut);
            await Assert.That(command.Aliases.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(definition.Aliases))
                .IsTrue()
                .Because($"{command.Id} aliases drifted from the catalog.");
        }
    }

    [Test]
    public async Task BothAllowlist_IsEmpty_AndNoDescriptorUsesBoth()
    {
        await Assert.That(SlashCommandCatalog.BothSurfaceAllowlist.Count).IsEqualTo(0);

        foreach (SlashCommandDefinition descriptor in SlashCommandCatalog.All)
        {
            await Assert.That(descriptor.Surface).IsNotEqualTo(CommandSurface.Both)
                .Because($"{descriptor.Name} must not silently appear on both surfaces.");
        }
    }

    [Test]
    public async Task SurfacesAreDisjoint_AndScopeMatchesSurface()
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var slash = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var palette = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (SlashCommandDefinition descriptor in SlashCommandCatalog.All)
        {
            await Assert.That(ids.Add(descriptor.Name)).IsTrue()
                .Because($"duplicate command id {descriptor.Name}");

            if (descriptor.Surface == CommandSurface.Slash)
            {
                await Assert.That(descriptor.Scope is CommandScope.Prompt or CommandScope.Session).IsTrue()
                    .Because($"slash command {descriptor.Name} is {descriptor.Scope}");
                slash.Add(descriptor.Name);
            }
            else if (descriptor.Surface == CommandSurface.Palette)
            {
                await Assert.That(descriptor.Scope is CommandScope.Workspace or CommandScope.App).IsTrue()
                    .Because($"palette command {descriptor.Name} is {descriptor.Scope}");
                palette.Add(descriptor.Name);
            }
        }

        await Assert.That(slash.Overlaps(palette)).IsFalse();
        foreach (string id in slash)
        {
            await Assert.That(palette.Contains(id)).IsFalse()
                .Because($"{id} belongs to both slash and palette.");
        }
    }

    [Test]
    public async Task SlashSurface_OwnsPromptAndSessionCommandsOnly()
    {
        var slash = SlashCommandCatalog.ForSurface(CommandSurface.Slash)
            .Select(static descriptor => descriptor.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (string expected in new[]
                 {
                     "model", "providers", "sessions", "agent", "new", "undo", "clear", "attach", "skills",
                 })
        {
            await Assert.That(slash.Contains(expected)).IsTrue()
                .Because($"/{expected} must be on the slash surface.");
        }

        await Assert.That(SlashCommandCatalog.Find("agents")!.Name).IsEqualTo("agent");

        foreach (string paletteOnly in new[] { "panels", "settings", "theme", "help", "config", "exit" })
        {
            await Assert.That(slash.Contains(paletteOnly)).IsFalse()
                .Because($"/{paletteOnly} is palette-only and must not enter the slash surface.");
        }
    }

    [Test]
    public async Task PaletteSurface_OwnsWorkspaceAndAppCommandsOnly()
    {
        var palette = SlashCommandCatalog.ForSurface(CommandSurface.Palette)
            .Select(static descriptor => descriptor.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (string expected in new[]
                 {
                     "panels", "toggle-sidebar", "diagnostics", "settings", "theme",
                     "keybindings", "help", "exit",
                 })
        {
            await Assert.That(palette.Contains(expected)).IsTrue()
                .Because($"{expected} must be on the Ctrl+P palette surface.");
        }

        foreach (string slashOnly in new[] { "model", "providers", "sessions", "agent", "new", "undo", "clear" })
        {
            await Assert.That(palette.Contains(slashOnly)).IsFalse()
                .Because($"/{slashOnly} is slash-only and must not enter the palette.");
        }

        foreach (SlashCommandDefinition descriptor in SlashCommandCatalog.ForSurface(CommandSurface.Palette))
        {
            await Assert.That(descriptor.Group is "Workspace" or "App").IsTrue();
            await Assert.That(descriptor.DisplayTitle.Length).IsGreaterThan(0);
            await Assert.That(descriptor.Description.Length).IsGreaterThan(0);
        }
    }
}
