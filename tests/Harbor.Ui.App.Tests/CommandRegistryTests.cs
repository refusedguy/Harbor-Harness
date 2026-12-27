using System.Collections.Immutable;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Ui.App.Commands;
using Harbor.Ui.App.Commands.Handlers;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.State;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Ui.App.Tests;

/// <summary>
///     ADR-088 S1: one metadata catalog drives /help, autocomplete, the palette and
///     the UiDebug gallery; renderer-neutral command handlers consume per-call
///     context and host ports instead of reaching into a renderer.
/// </summary>
public class CommandRegistryTests
{
    [Test]
    public async Task EveryDefinition_CarriesTitleScopeSurfaceAndGroup()
    {
        foreach (SlashCommandDefinition definition in SlashCommandCatalog.All)
        {
            await Assert.That(definition.DisplayTitle.Length).IsGreaterThan(0);
            await Assert.That(definition.Description.Length).IsGreaterThan(0);
            await Assert.That(definition.Group.Length).IsGreaterThan(0);
            await Assert.That(definition.Surface).IsNotEqualTo(CommandSurface.Both);
            if (definition.Surface == CommandSurface.Slash)
            {
                await Assert.That(definition.Scope is CommandScope.Prompt or CommandScope.Session).IsTrue();
            }
            else
            {
                await Assert.That(definition.Scope is CommandScope.Workspace or CommandScope.App).IsTrue();
            }
        }
    }

    [Test]
    public async Task SurfaceViews_PartitionTheCatalog()
    {
        var slash = SlashCommandCatalog.ForSurface(CommandSurface.Slash).Select(static d => d.Name).ToHashSet();
        var palette = SlashCommandCatalog.ForSurface(CommandSurface.Palette).Select(static d => d.Name).ToHashSet();

        await Assert.That(slash.Overlaps(palette)).IsFalse();
        await Assert.That(slash.Count + palette.Count).IsEqualTo(SlashCommandCatalog.All.Count);
        await Assert.That(SlashCommandCatalog.SlashCommands.Count).IsEqualTo(slash.Count);
        await Assert.That(SlashCommandCatalog.PaletteCommands.Count).IsEqualTo(palette.Count);
    }

    [Test]
    public async Task Require_ResolvesCanonicalAndAlias_AndRejectsUnknown()
    {
        await Assert.That(SlashCommandCatalog.Require("agents").Name).IsEqualTo("agent");
        await Assert.That(SlashCommandCatalog.Require("exit").QuitsLoop).IsTrue();

        bool threw = false;
        try
        {
            _ = SlashCommandCatalog.Require("no-such-command");
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }

        await Assert.That(threw).IsTrue();
    }

    [Test]
    public async Task CloseOtherTabs_DispatchesStoreEffectAndSwitchesSession()
    {
        HarborUiStore store = HarborAppReducer.CreateStore();
        _ = store.Dispatch(new HarborAppMsg.OpenTab(new SessionTab(SessionId.Create("a"), "Alpha")));
        _ = store.Dispatch(new HarborAppMsg.OpenTab(new SessionTab(SessionId.Create("b"), "Beta")));
        var ports = new RecordingPorts();
        var lines = new List<string>();

        await new CloseOtherTabsCommand().ExecuteAsync(
            new CommandContext(lines.Add, null, store, ports, "close-other-tabs"), CancellationToken.None);

        await Assert.That(store.State.Chat.TabStrip.Tabs.Length).IsEqualTo(1);
        await Assert.That(lines.Any(l => l.Contains("closed 1", StringComparison.Ordinal))).IsTrue();
        await Assert.That(ports.WakeUps).IsGreaterThan(0);
    }

    [Test]
    public async Task Diagnostics_DispatchesPanelFocus_AndReportsUnavailableHost()
    {
        var initialState = new HarborUiState
        {
            Ui = FrameworkUiState.Empty with
            {
                PanelStates = ImmutableDictionary<string, TuiPanelState>.Empty
                    .Add("diagnostics", TuiPanelState.Hidden)
            }
        };
        HarborUiStore store = HarborAppReducer.CreateStore(initialState);
        var ports = new RecordingPorts { PanelPresent = true, PanelEnabled = true };
        var lines = new List<string>();

        await new DiagnosticsCommand().ExecuteAsync(
            new CommandContext(lines.Add, null, store, ports, "diagnostics"), CancellationToken.None);

        await Assert.That(store.State.Ui.FocusedPanelId).IsEqualTo("diagnostics");
        await Assert.That(ports.HiddenPalettes).IsEqualTo(1);

        var missing = new RecordingPorts { PanelPresent = false };
        await new DiagnosticsCommand().ExecuteAsync(
            new CommandContext(lines.Add, null, store, missing, "diagnostics"), CancellationToken.None);
        await Assert.That(lines.Any(l => l.Contains("unavailable", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task ThinPortCommands_ForwardToHostPorts()
    {
        HarborUiStore store = HarborAppReducer.CreateStore();
        var ports = new RecordingPorts();
        var context = new CommandContext(_ => { }, null, store, ports, "help");

        await new HelpCommand().ExecuteAsync(context, CancellationToken.None);
        await new VimCommand().ExecuteAsync(context, CancellationToken.None);
        await new ThemeCommand().ExecuteAsync(context, CancellationToken.None);
        await new ToggleSidebarCommand().ExecuteAsync(context, CancellationToken.None);
        await new BoopCommand().ExecuteAsync(context, CancellationToken.None);
        await new QueueCommand().ExecuteAsync(context, CancellationToken.None);
        await new ContextCommand().ExecuteAsync(context, CancellationToken.None);
        await new EditorCommand().ExecuteAsync(context, CancellationToken.None);
        await new ExitCommand().ExecuteAsync(context, CancellationToken.None);
        await new SettingsCommand().ExecuteAsync(context, CancellationToken.None);
        await new SessionsCommand().ExecuteAsync(context, CancellationToken.None);
        await new ModelCommand().ExecuteAsync(context, CancellationToken.None);

        await Assert.That(ports.SlashPalettes).IsEqualTo(1);
        await Assert.That(ports.VimToggles).IsEqualTo(1);
        await Assert.That(ports.ThemeCycles).IsEqualTo(1);
        await Assert.That(ports.SidebarToggles).IsEqualTo(1);
        await Assert.That(ports.Boops).IsEqualTo(1);
        await Assert.That(ports.QueueOpens).IsEqualTo(1);
        await Assert.That(ports.ContextOpens).IsEqualTo(1);
        await Assert.That(ports.EditorOpens).IsEqualTo(1);
        await Assert.That(ports.SettingsOpens).IsEqualTo(1);
        await Assert.That(ports.SessionPickerOpens).IsEqualTo(1);
        await Assert.That(ports.ModelPickerOpens).IsEqualTo(1);
        await Assert.That(ports.ModelPaletteOpens).IsEqualTo(0);
        await Assert.That(ports.QuitCodes).IsEquivalentTo(new[] { 0 });
        await Assert.That(ports.HiddenPalettes).IsEqualTo(3);
    }

    [Test]
    public async Task ModelCommand_UsesFallbackPalettePortWhenHostHasNoPicker()
    {
        HarborUiStore store = HarborAppReducer.CreateStore();
        var ports = new RecordingPorts { HasModelPicker = false };
        var context = new CommandContext(_ => { }, null, store, ports, "model");

        await new ModelCommand().ExecuteAsync(context, CancellationToken.None);

        await Assert.That(ports.ModelPaletteOpens).IsEqualTo(1);
        await Assert.That(ports.ModelPickerOpens).IsEqualTo(0);
    }

    private sealed class RecordingPorts : ICommandPorts
    {
        public bool PanelPresent { get; init; }
        public bool PanelEnabled { get; init; }
        public int SlashPalettes { get; private set; }
        public int VimToggles { get; private set; }
        public int ThemeCycles { get; private set; }
        public int SidebarToggles { get; private set; }
        public int Boops { get; private set; }
        public int QueueOpens { get; private set; }
        public int ContextOpens { get; private set; }
        public int EditorOpens { get; private set; }
        public int ModelPickerOpens { get; private set; }
        public int ModelPaletteOpens { get; private set; }
        public int HiddenPalettes { get; private set; }
        public int SessionPickerOpens { get; private set; }
        public int WakeUps { get; private set; }
        public List<int> QuitCodes { get; } = [];
        public List<string> SwitchedSessions { get; } = [];

        public void OpenSlashPalette() => SlashPalettes++;
        public void ToggleVimMode() => VimToggles++;
        public bool CycleTheme() { ThemeCycles++; return true; }
        public bool ToggleSidebar() { SidebarToggles++; return true; }
        public bool BoopMascot() { Boops++; return true; }
        public bool OpenQueueDock() { QueueOpens++; return true; }
        public bool OpenContextBreakdown() { ContextOpens++; return true; }
        public Task<bool> OpenExternalEditorAsync(CancellationToken ct) { EditorOpens++; return Task.FromResult(true); }
        public void HidePalette() => HiddenPalettes++;
        public Task<bool> OpenSessionPickerAsync(CancellationToken ct)
        {
            SessionPickerOpens++;
            return Task.FromResult(SessionPickerOpens <= 1);
        }
        public bool HasSettingsOverlay { get; init; } = true;
        public int SettingsOpens { get; private set; }
        public void OpenSettings() => SettingsOpens++;
        public bool HasModelPicker { get; init; } = true;
        public Task OpenModelPickerAsync(CancellationToken ct) { ModelPickerOpens++; return Task.CompletedTask; }
        public Task ShowModelPaletteAsync(CancellationToken ct) { ModelPaletteOpens++; return Task.CompletedTask; }
        public void RequestQuit(int exitCode) => QuitCodes.Add(exitCode);
        public void WakeUp() => WakeUps++;
        public bool HasPanel(string panelId) => PanelPresent;
        public bool IsPanelEnabled(string panelId) => PanelEnabled;
        public Task SwitchToSessionAsync(string sessionId, CancellationToken ct)
        {
            SwitchedSessions.Add(sessionId);
            return Task.CompletedTask;
        }

        public Harbor.Ipc.IHarborSettingsClient? SettingsClient => null;
        public IReadOnlyList<Harbor.Ui.App.Auth.ProviderAuthPreset> ProviderAuthPresets =>
            Array.Empty<Harbor.Ui.App.Auth.ProviderAuthPreset>();
        public bool HasProviderAuthModal => false;
        public Task OpenProviderAuthModalAsync(string? providerId, CancellationToken ct) => Task.CompletedTask;
        public void ShowMenu(string title, string breadcrumb, IReadOnlyList<CommandMenuItem> items, Func<string, CancellationToken, Task> onCommit) { }
        public void ShowPromptInput(string title, string breadcrumb, string placeholder, Func<string, CancellationToken, Task> onSubmit) { }
        public Task OpenOnboardingAsync(CancellationToken ct) => Task.CompletedTask;
        public void OpenSetupChecklist() { }
    }
}
