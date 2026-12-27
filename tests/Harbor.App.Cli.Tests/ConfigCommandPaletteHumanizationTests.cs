using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Git;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.App.Cli.Repl.Commands;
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
        public int OpenSettingsCalls { get; private set; }
        public int ToggleSettingsCalls { get; private set; }

        public bool HasSettingsOverlay => true;
        public void OpenSettings() => OpenSettingsCalls++;

        public void ToggleSettings() => ToggleSettingsCalls++;

        public IAgent Agent => null!;
        public Session SessionModel { get => null!; set { } }
        public ChatScreenBridge Bridge => null!;
        public HarborUiStore Store => null!;
        public CommandPaletteView Palette { get; } = new();
        public StatusViewModel Status => null!;
        public ChatScreen Screen => null!;
        public SelectionEngine Selection => null!;
        public VirtualizedChatTimeline Timeline => null!;
        public ComposerController Composer => null!;
        public IConfigStore ConfigStore => null!;
        public IProviderRegistry ProviderRegistry => null!;
        public IAgentRegistry AgentRegistry => null!;
        public AuthStore AuthStore => null!;
        public ISessionStore? SessionStore => null;
        public IRendererPipeline? RendererPipeline => null;
        public IPanelRegistry? PanelRegistry => null;
        public Harbor.App.Cli.Repl.ImageAttachmentStash? Attachments => null;
        public Harbor.Hosting.PluginReloadService? PluginReload => null;
        public IProviderHealthCheck? HealthCheck => null;
        public IGitQuery? Git => null;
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
        public Harbor.App.Cli.Update.UpdateService Update => Harbor.App.Cli.Update.UpdateService.Inert;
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
        var setRow = host.Palette.Model.Results.Single(r => r.Id == "set");
        while (host.Palette.Model.Results[host.Palette.Model.SelectedIndex].Id != "set")
        {
            host.Palette.HandleKey(KeyEvent.Simple(KeyCode.Down));
        }

        await Assert.That(host.Palette.Model.Results[host.Palette.Model.SelectedIndex].Id).IsEqualTo("set");
        _ = host.Palette.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        var pending = host.Palette.Model.TakePendingCommit();
        await Assert.That(pending).IsNotNull();
        await pending!.Value.Handler(pending.Value.Item, CancellationToken.None);

        var maxSteps = host.Palette.Model.Results.Single(r => r.Id == "maxsteps");
        await Assert.That(maxSteps.Title).IsEqualTo("Max Steps");
        await Assert.That(maxSteps.Id).IsEqualTo("maxsteps");

        var costLimit = host.Palette.Model.Results.Single(r => r.Id == "costlimit");
        await Assert.That(costLimit.Title).IsEqualTo("Cost Limit");
        await Assert.That(costLimit.Id).IsEqualTo("costlimit");
    }

    [Test]
    public async Task ConfigMenu_SettingsRow_OpensUnifiedSettingsWindow()
    {
        var host = new FakeHost();
        var command = new ConfigCommand();

        await command.ExecuteAsync(new TuiCommandContext(host, "config"), CancellationToken.None);

        var settingsRow = host.Palette.Model.Results.Single(r => r.Id == "settings");
        await Assert.That(settingsRow.Title).IsEqualTo("Settings");
        while (host.Palette.Model.Results[host.Palette.Model.SelectedIndex].Id != "settings")
        {
            host.Palette.HandleKey(KeyEvent.Simple(KeyCode.Down));
        }

        _ = host.Palette.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        var pending = host.Palette.Model.TakePendingCommit();
        await Assert.That(pending).IsNotNull();
        await pending!.Value.Handler(pending.Value.Item, CancellationToken.None);

        await Assert.That(host.OpenSettingsCalls).IsEqualTo(1);
    }
}
