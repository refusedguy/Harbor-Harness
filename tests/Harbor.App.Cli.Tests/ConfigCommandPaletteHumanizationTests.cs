using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Git;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Tui.CellForge.Host.Commands;
using Harbor.Application.Configuration;
using Harbor.Hosting.Rendering;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Panels;
using Harbor.Ui.Framework.Rendering.Input;
using Harbor.Ui.Framework.Rendering.Widgets;
using System.Linq;
using Harbor.Registries.Agents;
using Harbor.Registries.Providers;
using TUnit.Assertions;

using Harbor.Ui.App.State;
using Harbor.Ui.App.Palette;
namespace Harbor.App.Cli.Tests;

/// <summary>
///     Issue #3632: the REPL config palette shows humanized command/key names
///     while keeping raw ids for dispatch. "MaxSteps" becomes "Max Steps" in the
///     set-key palette, but the item id remains the config key.
/// </summary>
public class ConfigCommandPaletteHumanizationTests
{
    private sealed class FakeHost : ITuiCommandSurface
    {
        public Harbor.Tui.CellForge.Host.ReplHostPorts Ports => null!;
        public bool IsAgentRunning => false;
        public void InitializeAgent(Harbor.Abstractions.Models.Session session, Harbor.Abstractions.Agents.AgentDefinition agent) { }
        public Harbor.Tui.CellForge.Host.IReplConfigPort Config => null!;
        public Harbor.Tui.CellForge.Host.IReplCatalogPort Catalog => null!;
        public Harbor.Tui.CellForge.Host.IReplRendererPort? Renderer => null;
        public Harbor.Tui.CellForge.Host.IReplPluginsPort Plugins => null!;
        public Harbor.Tui.CellForge.Host.IReplUpdatePort Update => TestUpdatePort.Inert;

        public int OpenSettingsCalls { get; private set; }
        public int ToggleSettingsCalls { get; private set; }

        public bool HasSettingsOverlay => true;
        public void OpenSettings() => OpenSettingsCalls++;

        public void ToggleSettings() => ToggleSettingsCalls++;

        public Session SessionModel { get => null!; set { } }
        public ChatScreenBridge Bridge => null!;
        public HarborUiStore Store => null!;
        public CommandPaletteController Palette { get; } = new(HarborAppReducer.CreateStore());
        public StatusViewModel Status => null!;
        public ChatScreen Screen => null!;
        public SelectionEngine Selection => null!;
        public VirtualizedChatTimeline Timeline => null!;
        public ComposerController Composer => null!;
        public IPanelRegistry? PanelRegistry => null;
        public Harbor.Tui.CellForge.Host.ImageAttachmentStash? Attachments => null;
        public Harbor.Ipc.IHarborPanelDataClient? PanelData => null;
        public void WakeUp() { }
        public void OpenSlashPalette() { }
        public void ToggleVimMode() { }
        public void ScrollTimelineToEnd() { }
        public Task CopyToClipboardAsync(string text, CancellationToken ct) => Task.CompletedTask;
        public void RequestQuit(int exitCode) { }
        public Task SwitchToSessionAsync(string sessionId, CancellationToken ct) => Task.CompletedTask;
        public Task ExecutePaletteItemAsync(CommandItem item, CancellationToken ct) => Task.CompletedTask;
        public Task ExecuteInfoAsync(string text, CancellationToken ct) => Task.CompletedTask;
        public Task SyncSessionsToStoreAsync(CancellationToken ct) => Task.CompletedTask;
        public Task<int> ResolveContextWindowAsync(string providerId, string modelId, CancellationToken ct) => Task.FromResult(0);
        public bool HasProviderAuthModal => false;
        public Task OpenProviderAuthAsync(string? providerId, CancellationToken ct) => Task.CompletedTask;
        public bool HasModelPicker => false;
        public Task OpenModelPickerAsync(CancellationToken ct) => Task.CompletedTask;
        public string CurrentSessionId => string.Empty;
        public Task<bool> TryOpenSessionPickerAsync(CancellationToken ct) => Task.FromResult(false);
    }

    [Test]
    public async Task SetPalette_HumanizesKeyTitles_AndKeepsRawIds()
    {
        var host = new FakeHost();
        var command = new ConfigCommand();

        await command.ExecuteAsync(new TuiCommandContext(host, "config"), CancellationToken.None);

        // Menu frame: view / set / path. Select "Set Option" and commit it to
        // drill into the key list the same way the live palette does.
        var setRow = host.Palette.State.Results.Single(r => r.Id == "set");
        while (host.Palette.State.Results[host.Palette.State.SelectedIndex].Id != "set")
        {
            host.Palette.HandleKey(KeyEvent.Simple(KeyCode.Down));
        }

        await Assert.That(host.Palette.State.Results[host.Palette.State.SelectedIndex].Id).IsEqualTo("set");
        _ = host.Palette.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(await host.Palette.ExecutePendingAsync(CancellationToken.None)).IsTrue();

        var maxSteps = host.Palette.State.Results.Single(r => r.Id == "maxsteps");
        await Assert.That(maxSteps.Title).IsEqualTo("Max Steps");
        await Assert.That(maxSteps.Id).IsEqualTo("maxsteps");

        var costLimit = host.Palette.State.Results.Single(r => r.Id == "costlimit");
        await Assert.That(costLimit.Title).IsEqualTo("Cost Limit");
        await Assert.That(costLimit.Id).IsEqualTo("costlimit");
    }

    [Test]
    public async Task ConfigMenu_SettingsRow_OpensUnifiedSettingsWindow()
    {
        var host = new FakeHost();
        var command = new ConfigCommand();

        await command.ExecuteAsync(new TuiCommandContext(host, "config"), CancellationToken.None);

        var settingsRow = host.Palette.State.Results.Single(r => r.Id == "settings");
        await Assert.That(settingsRow.Title).IsEqualTo("Settings");
        while (host.Palette.State.Results[host.Palette.State.SelectedIndex].Id != "settings")
        {
            host.Palette.HandleKey(KeyEvent.Simple(KeyCode.Down));
        }

        _ = host.Palette.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(await host.Palette.ExecutePendingAsync(CancellationToken.None)).IsTrue();

        await Assert.That(host.OpenSettingsCalls).IsEqualTo(1);
    }
}
