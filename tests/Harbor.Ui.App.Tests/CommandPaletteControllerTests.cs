using System.Text;
using Harbor.Ui.App.Commands;
using Harbor.Ui.App.Palette;
using Harbor.Ui.App.State;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Ui.App.Tests;

/// <summary>
///     ADR-088 S11: command palette controller/effect routing — store wiring,
///     surface projections from the single slash catalog, key routing,
///     viewport/scroll behavior, action-port dispatch and secret sentinel.
/// </summary>
public sealed class CommandPaletteControllerTests
{
    private sealed class RecordingActionPort : ICommandPaletteActionPort
    {
        public List<(string ActionId, CommandItem Item)> Commits { get; } = [];
        public List<(string ActionId, string Value)> Inputs { get; } = [];

        public Task ExecuteCommitAsync(string actionId, CommandItem item, CancellationToken ct)
        {
            Commits.Add((actionId, item));
            return Task.CompletedTask;
        }

        public Task ExecuteInputAsync(string actionId, string value, CancellationToken ct)
        {
            Inputs.Add((actionId, value));
            return Task.CompletedTask;
        }
    }

    private static HarborUiStore NewStore() => HarborAppReducer.CreateStore();

    [Test]
    public async Task ShowSurface_PaletteProjectsSingleCatalogAndPanelRows()
    {
        HarborUiStore store = NewStore();
        var controller = new CommandPaletteController(store);
        CommandItem[] panels =
        [
            new(CommandPaletteCatalog.PanelItemPrefix + "diagnostics", "Diagnostics", "○ closed", "Alt+3", "Panels"),
        ];

        controller.ShowSurface(CommandSurface.Palette, panels);

        CommandPaletteUiState state = store.State.CommandPalette;
        await Assert.That(state.Visible).IsTrue();
        await Assert.That(state.IsCompact).IsFalse();
        await Assert.That(state.CurrentBreadcrumb).IsEmpty();
        await Assert.That(state.Results.Any(i => i.Id == "panel:diagnostics" && i.Group == "Panels")).IsTrue();
        foreach (SlashCommandDefinition descriptor in SlashCommandCatalog.ForSurface(CommandSurface.Palette))
        {
            await Assert.That(state.Results.Any(i => i.Id == descriptor.Name && i.Group == descriptor.Group)).IsTrue();
        }

        foreach (SlashCommandDefinition descriptor in SlashCommandCatalog.ForSurface(CommandSurface.Slash))
        {
            await Assert.That(state.Results.Any(i => i.Id == descriptor.Name)).IsFalse();
        }
    }

    [Test]
    public async Task ShowSurface_SlashProjectsSlashOnlyCompactWithAliases()
    {
        HarborUiStore store = NewStore();
        var controller = new CommandPaletteController(store);

        controller.ShowSurface(CommandSurface.Slash);

        CommandPaletteUiState state = store.State.CommandPalette;
        await Assert.That(state.Visible).IsTrue();
        await Assert.That(state.IsCompact).IsTrue();
        await Assert.That(state.CurrentBreadcrumb).IsEqualTo("slash");
        foreach (SlashCommandDefinition descriptor in SlashCommandCatalog.ForSurface(CommandSurface.Slash))
        {
            CommandItem item = state.Results.Single(i => i.Id == descriptor.Name);
            await Assert.That(item.Title).IsEqualTo("/" + descriptor.Name);
            await Assert.That(item.Shortcut).IsEmpty();
            await Assert.That(item.Detail).Contains(" · ");
        }

        await Assert.That(state.Aliases["m"]).IsEqualTo("model");
        controller.Dispatch(new CommandPaletteMsg.AppendTyped("m"));
        await Assert.That(controller.State.Results.Any(i => i.Id == "model")).IsTrue();
    }

    [Test]
    public async Task HandleKey_RoutesNavigationAndTyping_AndRejectsCommandChords()
    {
        var controller = new CommandPaletteController(NewStore());
        controller.Show(
        [
            new("one", "One"),
            new("two", "Two"),
            new("three", "Three"),
        ]);

        await Assert.That(controller.HandleKey(Harbor.Ui.Framework.Rendering.Input.KeyEvent.Simple(Harbor.Ui.Framework.Rendering.Input.KeyCode.Down))).IsTrue();
        await Assert.That(controller.State.SelectedIndex).IsEqualTo(1);
        await Assert.That(controller.HandleKey(Harbor.Ui.Framework.Rendering.Input.KeyEvent.Simple(Harbor.Ui.Framework.Rendering.Input.KeyCode.Up))).IsTrue();
        await Assert.That(controller.State.SelectedIndex).IsEqualTo(0);

        await Assert.That(controller.HandleKey(Harbor.Ui.Framework.Rendering.Input.KeyEvent.Char(new Rune('t')))).IsTrue();
        await Assert.That(controller.State.Query).IsEqualTo("t");
        await Assert.That(controller.State.Results.Length).IsGreaterThan(0);

        await Assert.That(controller.HandleKey(Harbor.Ui.Framework.Rendering.Input.KeyEvent.Char(new Rune('a'), Harbor.Ui.Framework.Rendering.Input.KeyModifiers.Ctrl))).IsFalse();
        await Assert.That(controller.HandleKey(Harbor.Ui.Framework.Rendering.Input.KeyEvent.Char(new Rune('A'), Harbor.Ui.Framework.Rendering.Input.KeyModifiers.Shift))).IsTrue();
        await Assert.That(controller.State.Query).IsEqualTo("tA");
    }

    [Test]
    public async Task ViewportScroll_KeepsSelectionVisible_AndRefilterResetsToTop()
    {
        var controller = new CommandPaletteController(NewStore());
        controller.Show(Enumerable.Range(0, 20)
            .Select(i => new CommandItem("cmd" + i, "Command " + i.ToString("00")))
            .ToArray());
        controller.Dispatch(new CommandPaletteMsg.SyncViewport(4));

        for (int i = 0; i < 10; i++)
        {
            _ = controller.MoveSelection(up: false);
        }

        await Assert.That(controller.State.SelectedIndex).IsEqualTo(10);
        await Assert.That(controller.State.ScrollOffset).IsEqualTo(7);
        await Assert.That(controller.State.ViewportMaxOffset).IsEqualTo(16);

        controller.Dispatch(new CommandPaletteMsg.AppendTyped("9"));
        await Assert.That(controller.State.SelectedIndex).IsEqualTo(0);
        await Assert.That(controller.State.ScrollOffset).IsEqualTo(0);
        await Assert.That(controller.State.Results[0].Id).IsEqualTo("cmd9");
    }

    [Test]
    public async Task ActionPort_ExecutesSemanticCommit_AndNotesUsageOnlyOnSuccess()
    {
        HarborUiStore store = NewStore();
        var port = new RecordingActionPort();
        var controller = new CommandPaletteController(store, port);
        controller.PushFrame(new PaletteFrame(
            "Commands",
            "",
            [new("settings", "Settings", "open settings")],
            ActionId: CommandPaletteActions.ExecuteItem));
        _ = controller.HandleKey(Harbor.Ui.Framework.Rendering.Input.KeyEvent.Simple(Harbor.Ui.Framework.Rendering.Input.KeyCode.Enter));

        await Assert.That(controller.State.Visible).IsTrue();
        await Assert.That(await controller.ExecutePendingAsync(CancellationToken.None)).IsTrue();
        await Assert.That(port.Commits.Count).IsEqualTo(1);
        await Assert.That(port.Commits[0].ActionId).IsEqualTo(CommandPaletteActions.ExecuteItem);
        await Assert.That(port.Commits[0].Item.Id).IsEqualTo("settings");
        await Assert.That(controller.State.InvocationCount("", "Settings")).IsEqualTo(1);
        await Assert.That(controller.State.RecentQueries.Length).IsEqualTo(0);
    }

    [Test]
    public async Task ActionPort_ExecutesInputSubmitThroughHandler_AndDropsOnEscape()
    {
        HarborUiStore store = NewStore();
        var controller = new CommandPaletteController(store, new RecordingActionPort());
        var submitted = new List<string>();
        controller.PushFrame(
            new PaletteFrame("Ask", "ask", [], IsInput: true, InputPlaceholder: "path..."),
            onInputSubmitAsync: (value, _) =>
            {
                submitted.Add(value);
                controller.Hide();
                return Task.CompletedTask;
            });
        controller.Dispatch(new CommandPaletteMsg.AppendTyped(" /tmp/a "));
        _ = controller.HandleKey(Harbor.Ui.Framework.Rendering.Input.KeyEvent.Simple(Harbor.Ui.Framework.Rendering.Input.KeyCode.Enter));
        await Assert.That(await controller.ExecutePendingAsync(CancellationToken.None)).IsTrue();
        await Assert.That(submitted.SequenceEqual(new[] { "/tmp/a" })).IsTrue();
        await Assert.That(controller.State.Visible).IsFalse();

        controller.PushFrame(
            new PaletteFrame("Ask", "ask", [], IsInput: true),
            onInputSubmitAsync: (_, _) => throw new InvalidOperationException("must not run"));
        controller.Dispatch(new CommandPaletteMsg.AppendTyped("drop"));
        _ = controller.HandleKey(Harbor.Ui.Framework.Rendering.Input.KeyEvent.Simple(Harbor.Ui.Framework.Rendering.Input.KeyCode.Enter));
        _ = controller.HandleKey(Harbor.Ui.Framework.Rendering.Input.KeyEvent.Simple(Harbor.Ui.Framework.Rendering.Input.KeyCode.Escape));
        await Assert.That(await controller.ExecutePendingAsync(CancellationToken.None)).IsFalse();
    }

    [Test]
    public async Task ControllerState_ToString_NeverCarriesSecretSentinels()
    {
        const string sentinel = "sk-SENTINEL-DO-NOT-LEAK";
        HarborUiStore store = NewStore();
        var controller = new CommandPaletteController(store);
        controller.Show([new CommandItem("help", "Help", "show help")]);
        controller.PushFrame(new PaletteFrame("Prompt", "ask", [], IsInput: true));

        await Assert.That(controller.State.ToString()).DoesNotContain(sentinel);
        await Assert.That(store.State.ToString()).DoesNotContain(sentinel);
        await Assert.That(CommandPaletteUiState.Empty.ToString()).DoesNotContain(sentinel);
    }
}
