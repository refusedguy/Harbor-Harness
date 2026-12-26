using Harbor.App.Cli.Repl.Commands;
using Harbor.Ui.Framework.Commands;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     Surface/scope metadata is the single classification for slash and Ctrl+P.
///     These tests keep every catalog command classified once, keep the two
///     surfaces disjoint, and fail on accidental duplicate membership.
/// </summary>
public class CommandSurfaceRegistryTests
{
    [Test]
    public async Task EveryCatalogCommand_HasASurfaceDescriptor()
    {
        ReplCommandCatalog local = ReplCommandCatalog.CreateDefault();
        var localIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (IReplCommand command in local.GetAll())
        {
            localIds.Add(command.Id);
            await Assert.That(ReplCommandRegistry.Find(command.Id)).IsNotNull()
                .Because($"{command.Id} is registered in ReplCommandCatalog without surface metadata.");
        }

        foreach (SlashCommandDefinition definition in SlashCommandCatalog.All)
        {
            await Assert.That(ReplCommandRegistry.Find(definition.Name)).IsNotNull()
                .Because($"/{definition.Name} is registered in SlashCommandCatalog without surface metadata.");
        }

        foreach (ReplCommandDescriptor descriptor in ReplCommandRegistry.All)
        {
            bool shared = SlashCommandCatalog.Find(descriptor.Id) is not null;
            await Assert.That(localIds.Contains(descriptor.Id) || shared).IsTrue()
                .Because($"{descriptor.Id} has metadata but no command implementation.");
        }
    }

    [Test]
    public async Task BothAllowlist_IsEmpty_AndNoDescriptorUsesBoth()
    {
        await Assert.That(ReplCommandRegistry.BothSurfaceAllowlist.Count).IsEqualTo(0);

        foreach (ReplCommandDescriptor descriptor in ReplCommandRegistry.All)
        {
            await Assert.That(descriptor.Surface).IsNotEqualTo(ReplCommandSurface.Both)
                .Because($"{descriptor.Id} must not silently appear on both surfaces.");
        }
    }

    [Test]
    public async Task SurfacesAreDisjoint_AndScopeMatchesSurface()
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var slash = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var palette = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (ReplCommandDescriptor descriptor in ReplCommandRegistry.All)
        {
            await Assert.That(ids.Add(descriptor.Id)).IsTrue()
                .Because($"duplicate command id {descriptor.Id}");

            if (descriptor.Surface == ReplCommandSurface.Slash)
            {
                await Assert.That(descriptor.Scope is ReplCommandScope.Prompt or ReplCommandScope.Session).IsTrue()
                    .Because($"slash command {descriptor.Id} is {descriptor.Scope}");
                slash.Add(descriptor.Id);
            }
            else if (descriptor.Surface == ReplCommandSurface.Palette)
            {
                await Assert.That(descriptor.Scope is ReplCommandScope.Workspace or ReplCommandScope.App).IsTrue()
                    .Because($"palette command {descriptor.Id} is {descriptor.Scope}");
                palette.Add(descriptor.Id);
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
        var slash = ReplCommandRegistry.ForSurface(ReplCommandSurface.Slash)
            .Select(static descriptor => descriptor.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (string expected in new[]
                 {
                     "model", "providers", "sessions", "agent", "undo", "clear", "attach", "skills",
                 })
        {
            await Assert.That(slash.Contains(expected)).IsTrue()
                .Because($"/{expected} must be on the slash surface.");
        }

        await Assert.That(ReplCommandRegistry.Find("agents")!.Id).IsEqualTo("agent");
        await Assert.That(SlashCommandCatalog.Find("agents")!.Name).IsEqualTo("agent");

        foreach (string paletteOnly in new[] { "panels", "settings", "theme", "help", "config", "exit", "new" })
        {
            await Assert.That(slash.Contains(paletteOnly)).IsFalse()
                .Because($"/{paletteOnly} is palette-only and must not enter the slash surface.");
        }
    }

    [Test]
    public async Task PaletteSurface_OwnsWorkspaceAndAppCommandsOnly()
    {
        var palette = ReplCommandRegistry.ForSurface(ReplCommandSurface.Palette)
            .Select(static descriptor => descriptor.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (string expected in new[]
                 {
                     "panels", "toggle-sidebar", "diagnostics", "new", "settings", "theme",
                     "keybindings", "help", "exit",
                 })
        {
            await Assert.That(palette.Contains(expected)).IsTrue()
                .Because($"{expected} must be on the Ctrl+P palette surface.");
        }

        foreach (string slashOnly in new[] { "model", "providers", "sessions", "agent", "undo", "clear" })
        {
            await Assert.That(palette.Contains(slashOnly)).IsFalse()
                .Because($"/{slashOnly} is slash-only and must not enter the palette.");
        }

        foreach (ReplCommandDescriptor descriptor in ReplCommandRegistry.ForSurface(ReplCommandSurface.Palette))
        {
            await Assert.That(descriptor.Group is "Workspace" or "App").IsTrue();
            await Assert.That(descriptor.Title.Length).IsGreaterThan(0);
            await Assert.That(descriptor.Description.Length).IsGreaterThan(0);
        }
    }
}
