using System.Text;
using CSharpFunctionalExtensions;
using Harbor.App.Cli.Repl;
using Harbor.App.Cli.Repl.Commands;
using Harbor.Application.Configuration;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Auth;
using Harbor.Ui.App.Commands;
using Harbor.Ui.App.Commands.Handlers;
using KeyEvent = Harbor.Ui.Framework.Rendering.Input.KeyEvent;
using KeyCode = Harbor.Ui.Framework.Rendering.Input.KeyCode;
using KeyModifiers = Harbor.Ui.Framework.Rendering.Input.KeyModifiers;
using InputEvent = Harbor.Tui.CellForge.Input.InputEvent;
using PasteEvent = Harbor.Tui.CellForge.Input.PasteEvent;

namespace Harbor.App.Cli.Tests;

public sealed class ProviderAuthModalTests
{
    private sealed class MemoryAuthConfigStore : IConfigStore
    {
        public HarborConfig Current { get; private set; } = HarborConfig.Default;
        public bool FailWrites { get; set; }
        public string WriteError { get; set; } = "~/.harbor/config.json is read-only";

        public Task<Result<HarborConfig>> LoadAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success(Current));

        public Task<Result> SaveAsync(HarborConfig config, CancellationToken ct = default)
        {
            if (FailWrites)
            {
                return Task.FromResult(Result.Failure(WriteError));
            }

            Current = config;
            return Task.FromResult(Result.Success());
        }

        public Task<Result> UpdateAsync(Func<HarborConfig, HarborConfig> updater, CancellationToken ct = default)
        {
            if (FailWrites)
            {
                return Task.FromResult(Result.Failure(WriteError));
            }

            Current = updater(Current);
            return Task.FromResult(Result.Success());
        }

        public Task<Result<string>> GetApiKeyAsync(string providerId, CancellationToken ct = default) =>
            Task.FromResult(Current.ApiKeys.TryGetValue(providerId, out string? key) && key.Length > 0
                ? Result.Success(key)
                : Result.Failure<string>($"No API key for '{providerId}' in config.json"));
    }

    private static ReplTestRig CreateRig(MemoryAuthConfigStore store)
    {
        var session = ReplTestRig.MakeSession("auth-session", "Auth");
        return ReplTestRig.Create(configStore: store, session: session);
    }

    private sealed class NoopLauncher : IUrlLauncher
    {
        public List<string> Urls { get; } = [];

        public Result Launch(string url)
        {
            Urls.Add(url);
            return Result.Success();
        }
    }

    private static KeyEvent Enter() => KeyEvent.Simple(KeyCode.Enter);

    private static Task RunCommandAsync(IHarborCommand command, ITuiCommandSurface host, string id, string? raw = null)
    {
        var context = new CommandContext(
            line =>
            {
                host.Bridge.AppendSystemLine(line);
                host.WakeUp();
            },
            Reader: null,
            host.Store,
            new TuiCommandPorts(host),
            id,
            raw);
        return command.ExecuteAsync(context, CancellationToken.None);
    }

    [Test]
    public async Task ProvidersCommand_OpensModal_PasteEventLandsOnlyInField_AndEnterSavesThroughAuthStore()
    {
        var store = new MemoryAuthConfigStore();
        using var rig = CreateRig(store);
        await RunCommandAsync(new ProvidersCommand(), (ITuiCommandSurface)rig.Runner, "providers");

        await Assert.That(rig.Runner.Overlays.ProviderAuth.Visible).IsTrue();
        ProviderAuthOverlay overlay = rig.Runner.Overlays.ProviderAuth.Overlay;
        await Assert.That(overlay.State.Providers).Count().IsEqualTo(ProviderPresets.All.Count);
        await Assert.That(overlay.State.SelectedProviderId).IsEqualTo("kilocode");
        await Assert.That(overlay.State.State).IsEqualTo(ProviderAuthState.Entry);

        await rig.Runner.Input.HandleInputAsync(
            InputEvent.FromPaste(new PasteEvent("  sk-o,c,q\n  ", false)),
            CancellationToken.None);

        await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEqualTo(string.Empty)
            .Because("paste while the auth modal is visible must never reach the composer");
        await Assert.That(overlay.State.KeyLength).IsEqualTo("sk-o,c,q".Length);
        await Assert.That(overlay.State.KeyFieldMask.Contains("sk", StringComparison.Ordinal)).IsFalse();

        await rig.Runner.Input.HandleKeyAsync(Enter(), CancellationToken.None);

        await Assert.That(overlay.State.State).IsEqualTo(ProviderAuthState.Saved);
        await Assert.That(store.Current.ApiKeys.TryGetValue("kilocode", out string? saved)).IsTrue();
        await Assert.That(saved).IsEqualTo("sk-o,c,q");
        await Assert.That(overlay.State.Providers.Single(p => p.Id == "kilocode").Status)
            .IsEqualTo(ProviderAuthStatus.Ok);
        await Assert.That(overlay.State.Providers.Single(p => p.Id == "kilocode").Fingerprint)
            .IsEqualTo(new ProviderKeyFingerprint(8, ",c,q"));
    }

    [Test]
    public async Task SaveFailure_KeepsMaskedKeyAndFocus_ThenRetrySucceeds()
    {
        var store = new MemoryAuthConfigStore { FailWrites = true };
        using var rig = CreateRig(store);
        await RunCommandAsync(new ProvidersCommand(), (ITuiCommandSurface)rig.Runner, "providers");
        ProviderAuthOverlay overlay = rig.Runner.Overlays.ProviderAuth.Overlay;

        await rig.Runner.Input.HandleInputAsync(
            InputEvent.FromPaste(new PasteEvent("sk-retry-key", false)),
            CancellationToken.None);
        await rig.Runner.Input.HandleKeyAsync(Enter(), CancellationToken.None);

        await Assert.That(overlay.State.State).IsEqualTo(ProviderAuthState.Error);
        await Assert.That(overlay.FocusTarget).IsEqualTo(ProviderAuthFocusTarget.KeyField);
        await Assert.That(overlay.State.KeyLength).IsEqualTo("sk-retry-key".Length);
        await Assert.That(overlay.State.ErrorMessage).Contains("read-only");
        await Assert.That(store.Current.ApiKeys.ContainsKey("kilocode")).IsFalse();

        store.FailWrites = false;
        await rig.Runner.Input.HandleKeyAsync(Enter(), CancellationToken.None);

        await Assert.That(overlay.State.State).IsEqualTo(ProviderAuthState.Saved);
        await Assert.That(store.Current.ApiKeys["kilocode"]).IsEqualTo("sk-retry-key");
    }

    [Test]
    public async Task ModalOpen_BlocksComposerAndGlobalShortcuts_ThenEscapeCloses()
    {
        var store = new MemoryAuthConfigStore();
        using var rig = CreateRig(store);
        await RunCommandAsync(new ProvidersCommand(), (ITuiCommandSurface)rig.Runner, "providers");
        var launcher = new NoopLauncher();
        rig.Runner.Overlays.ProviderAuth.Overlay.UrlLauncher = launcher;

        await rig.Runner.Input.HandleKeyAsync(
            KeyEvent.Char(new Rune('o'), KeyModifiers.Ctrl), CancellationToken.None);
        await Assert.That(launcher.Urls).Count().IsEqualTo(1);
        await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEqualTo(string.Empty);

        await rig.Runner.Input.HandleKeyAsync(
            KeyEvent.Char(new Rune(','), KeyModifiers.Ctrl), CancellationToken.None);
        await Assert.That(rig.Runner.SettingsFlow.Window.Visible).IsFalse()
            .Because("the auth modal is the top barrier and swallows global chords");

        await rig.Runner.Input.HandleKeyAsync(
            KeyEvent.Simple(KeyCode.Escape), CancellationToken.None);
        await Assert.That(rig.Runner.Overlays.ProviderAuth.Visible).IsFalse();

        await rig.Runner.Input.HandleKeyAsync(
            KeyEvent.Char(new Rune('z')), CancellationToken.None);
        await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEqualTo("z");
    }

    [Test]
    public async Task AuthCommand_Set_RoutesToProviderAuthModal()
    {
        var store = new MemoryAuthConfigStore();
        using var rig = CreateRig(store);
        await RunCommandAsync(new AuthCommand(), (ITuiCommandSurface)rig.Runner, "auth");
        await Assert.That(rig.Runner._palette.Model.Visible).IsTrue();
        PaletteKeys.Type(rig.Runner._palette, "set");
        _ = rig.Runner._palette.HandleKey(Enter());
        var pending = rig.Runner._palette.Model.TakePendingCommit();
        await Assert.That(pending).IsNotNull();
        await pending!.Value.Handler(pending.Value.Item, CancellationToken.None);
        await Assert.That(rig.Runner.Overlays.ProviderAuth.Visible).IsTrue();
    }

    [Test]
    public async Task SystemUrlLauncher_UsesPlatformCommand_AndSurfacesMockedFailure()
    {
        string[] calls = [];
        var launcher = new SystemUrlLauncher((file, args) =>
        {
            calls = [file, .. args];
            return Result.Failure("spawn failed");
        }, windows: false, macOS: false);

        Result failed = launcher.Launch("https://openrouter.ai/keys");
        await Assert.That(failed.IsFailure).IsTrue();
        await Assert.That(failed.Error).IsEqualTo("spawn failed");
        await Assert.That(calls[0]).IsEqualTo("xdg-open");
        await Assert.That(calls[1]).IsEqualTo("https://openrouter.ai/keys");

        Result invalid = launcher.Launch("javascript:alert(1)");
        await Assert.That(invalid.IsFailure).IsTrue();

        (string winFile, string[] winArgs) = BrowserLaunchCommand.ForPlatform("https://x.test", windows: true, macOS: false);
        await Assert.That(winFile).IsEqualTo("cmd");
        await Assert.That(winArgs).IsEquivalentTo(new[] { "/c", "start", "", "https://x.test" });

        (string macFile, string[] macArgs) = BrowserLaunchCommand.ForPlatform("https://x.test", windows: false, macOS: true);
        await Assert.That(macFile).IsEqualTo("open");
        await Assert.That(macArgs).IsEquivalentTo(new[] { "https://x.test" });
    }
}
