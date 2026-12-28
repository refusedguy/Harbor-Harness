using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Application.Configuration;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Auth;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Input;
using Harbor.Ui.Framework.Rendering.Widgets;
using TUnit.Assertions;
using InputEvent = Harbor.Tui.CellForge.Input.InputEvent;
using PasteEvent = Harbor.Tui.CellForge.Input.PasteEvent;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Overlays;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     WP3d: <see cref="ReplOverlayHost" /> owns the host-side overlay
///     controllers, the shared visibility/mouse barriers and the ordered
///     overlay-stack sync; <see cref="ReplFilePickerController" /> owns open,
///     commit and preview reads; <see cref="ReplQueuedDockController" /> owns
///     dock creation/open; and <see cref="CellForgeProviderAuthController" />
///     owns provider-auth update draining.
/// </summary>
public class ReplOverlayOwnershipTests
{
    private sealed class MemoryAuthConfigStore : IConfigStore
    {
        public HarborConfig Current { get; private set; } = HarborConfig.Default;

        public Task<Result<HarborConfig>> LoadAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success(Current));

        public Task<Result> SaveAsync(HarborConfig config, CancellationToken ct = default)
        {
            Current = config;
            return Task.FromResult(Result.Success());
        }

        public Task<Result> UpdateAsync(Func<HarborConfig, HarborConfig> updater, CancellationToken ct = default)
        {
            Current = updater(Current);
            return Task.FromResult(Result.Success());
        }

        public Task<Result<string>> GetApiKeyAsync(string providerId, CancellationToken ct = default) =>
            Task.FromResult(Current.ApiKeys.TryGetValue(providerId, out string? key) && key.Length > 0
                ? Result.Success(key)
                : Result.Failure<string>($"No API key for '{providerId}' in config.json"));
    }

    private sealed class ImmediateHealthCheck : IProviderHealthCheck
    {
        public int Calls { get; private set; }

        public Task<Result<ProviderHealth>> CheckAsync(ProviderId providerId, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(Result.Success(new ProviderHealth(12, 3)));
        }
    }

    [Test]
    public async Task OverlayHost_OwnsLazyControllers_AndSyncsVisibleLayersInOrder()
    {
        using var rig = ReplTestRig.Create();
        rig.Screen.Tree.Overlays.Clear();
        ReplOverlayHost overlays = rig.Runner.Overlays;

        await Assert.That(rig.Runner.Overlays).IsSameReferenceAs(overlays);
        await Assert.That(overlays.ProviderAuth).IsSameReferenceAs(overlays.ProviderAuth);
        await Assert.That(overlays.FilePicker).IsSameReferenceAs(overlays.FilePicker);
        await Assert.That(overlays.QueuedDock).IsSameReferenceAs(overlays.QueuedDock);
        await Assert.That(overlays.ModelPicker).IsSameReferenceAs(overlays.ModelPicker);
        await Assert.That(overlays.SessionPicker).IsSameReferenceAs(overlays.SessionPicker);
        await Assert.That(overlays.ContextBreakdown).IsSameReferenceAs(overlays.ContextBreakdown);

        overlays.ProviderAuth.Overlay.Show([]);
        overlays.ModelPicker.Controller.ShowLoading([], "test", "test-model");
        overlays.SessionPicker.Overlay.Show([]);
        rig.Composer.EnqueueQueued("waiting");
        overlays.QueuedDock.Open();
        overlays.ContextBreakdown.Overlay.Show(new ContextBreakdownData());
        overlays.FilePicker.Picker.Show([new FilePickerItem("src/App.cs")]);

        await Assert.That(overlays.HasNonInputOverlay()).IsTrue();
        await Assert.That(overlays.HasModalBarrierForMouse()).IsTrue();

        overlays.Sync(new Rect(0, 0, 100, 29), new Rect(0, 0, 100, 30));

        await Assert.That(rig.Screen.Tree.Overlays.Count).IsEqualTo(6);
        await Assert.That(rig.Screen.Tree.Overlays.Layers[0].Id).IsEqualTo(ProviderAuthOverlayLayer.LayerId);
        await Assert.That(rig.Screen.Tree.Overlays.Layers[1].Id).IsEqualTo(ModelPickerOverlayLayer.LayerId);
        await Assert.That(rig.Screen.Tree.Overlays.Layers[2].Id).IsEqualTo(SessionPickerOverlayLayer.LayerId);
        await Assert.That(rig.Screen.Tree.Overlays.Layers[3].Id).IsEqualTo(QueuedPromptDockLayer.LayerId);
        await Assert.That(rig.Screen.Tree.Overlays.Layers[4].Id).IsEqualTo(ContextBreakdownLayer.LayerId);
        await Assert.That(rig.Screen.Tree.Overlays.Layers[5].Id).IsEqualTo(FilePickerOverlayLayer.LayerId);

        overlays.CloseProviderAuthIfVisible();
        await Assert.That(overlays.ProviderAuth.Visible).IsFalse();
        overlays.ModelPicker.Controller.Hide();
        overlays.SessionPicker.Overlay.Hide();
        overlays.QueuedDock.Dock.Close();
        overlays.ContextBreakdown.Overlay.Hide();
        overlays.FilePicker.Picker.Hide();
        overlays.Sync(new Rect(0, 0, 100, 29), new Rect(0, 0, 100, 30));

        await Assert.That(rig.Screen.Tree.Overlays.IsEmpty).IsTrue();
        await Assert.That(overlays.HasNonInputOverlay()).IsFalse();
        await Assert.That(overlays.HasModalBarrierForMouse()).IsFalse();
    }

    [Test]
    public async Task FilePickerController_OwnsTriggerRangeCommitAndPreviewRead()
    {
        string root = Path.Combine(Path.GetTempPath(), "harbor-file-picker-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "hello.txt"), "line one\nline two\n");
            var session = ReplTestRig.MakeSession("picker-session", "Picker") with { Directory = root };
            using var rig = ReplTestRig.Create(session: session);
            _ = rig.Composer.Buffer.InsertText("@");
            ReplFilePickerController filePicker = rig.Runner.Overlays.FilePicker;

            await filePicker.OpenAsync(CancellationToken.None);

            await Assert.That(filePicker.Visible).IsTrue();
            filePicker.Picker.Show([new FilePickerItem("hello.txt", "1 line")]);
            await Assert.That(string.Join("\n", filePicker.Picker.SelectedPreview))
                .IsEqualTo("line one\nline two");

            _ = filePicker.Picker.HandleKey(KeyEvent.Simple(KeyCode.Enter));

            await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEqualTo("@hello.txt ");
            await Assert.That(rig.Runner._replStore.State.Workspace.Input.Text).IsEqualTo("@hello.txt ");
            await Assert.That(filePicker.Visible).IsFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task QueuedDockController_OwnsOpenEmptyNoticeAndClose()
    {
        using var rig = ReplTestRig.Create();
        ReplQueuedDockController dock = rig.Runner.Overlays.QueuedDock;

        await Assert.That(dock.IsOpen).IsFalse();
        dock.Open();
        await Assert.That(dock.IsOpen).IsFalse();
        bool emptyNotice = false;
        for (int i = 0; i < rig.Runner._timeline.Count && !emptyNotice; i++)
        {
            emptyNotice = rig.Runner._timeline.BlockAt(i) is SystemBlock block
                && block.RawText().Contains("queue is empty", StringComparison.Ordinal);
        }

        await Assert.That(emptyNotice).IsTrue();

        rig.Composer.EnqueueQueued("first");
        rig.Composer.EnqueueQueued("second");
        dock.Open();

        await Assert.That(dock.IsOpen).IsTrue();
        await Assert.That(dock.Dock.SelectedIndex).IsEqualTo(1);
        await Assert.That(dock.Dock.HandleKey(KeyEvent.Simple(KeyCode.Escape))).IsTrue();
        await Assert.That(dock.IsOpen).IsFalse();
    }

    [Test]
    public async Task ProviderAuthController_OwnsUpdateDrainBeforeOverlaySync()
    {
        var store = new MemoryAuthConfigStore();
        var health = new ImmediateHealthCheck();
        using var rig = ReplTestRig.Create(configStore: store, healthCheck: health);
        CellForgeProviderAuthController auth = rig.Runner.Overlays.ProviderAuth;

        await auth.OpenAsync("kilocode", CancellationToken.None);
        await rig.Runner.Input.HandleInputAsync(
            InputEvent.FromPaste(new PasteEvent("sk-drain-key", false)),
            CancellationToken.None);
        await rig.Runner.Input.HandleKeyAsync(KeyEvent.Simple(KeyCode.Enter), CancellationToken.None);

        await Assert.That(health.Calls).IsEqualTo(1);
        ProviderAuthProvider provider = auth.Overlay.State.Providers.Single(p => p.Id == "kilocode");
        await Assert.That(provider.LiveCheck).IsEqualTo("checking…")
            .Because("the background probe result waits in the controller queue until the frame drains it");

        rig.Runner.Overlays.Sync(new Rect(0, 0, 100, 29), new Rect(0, 0, 100, 30));

        provider = auth.Overlay.State.Providers.Single(p => p.Id == "kilocode");
        await Assert.That(provider.LiveCheck).IsEqualTo("ok · 3 model(s) reachable (12 ms)");
        await Assert.That(rig.Screen.Tree.Overlays.Get(ProviderAuthOverlayLayer.LayerId)).IsNotNull();
    }

    [Test]
    public async Task SettingsHints_ApplyThroughOverlayHost_AndNewOverlaysReadCurrentValue()
    {
        using var rig = ReplTestRig.Create();
        _ = rig.Runner.SettingsFlow.Controller.Update(UiSettings.Default with { Hints = false });

        _ = rig.Runner.Overlays.ModelPicker.Overlay;
        _ = rig.Runner.Overlays.SessionPicker.Overlay;
        await Assert.That(rig.Runner.Overlays.ModelPicker.Overlay.ShowHints).IsFalse();
        await Assert.That(rig.Runner.Overlays.SessionPicker.Overlay.ShowHints).IsFalse();

        _ = rig.Runner.SettingsFlow.Controller.Update(rig.Runner.SettingsFlow.Controller.Current with { Hints = true });

        await Assert.That(rig.Runner.Overlays.ModelPicker.Overlay.ShowHints).IsTrue();
        await Assert.That(rig.Runner.Overlays.SessionPicker.Overlay.ShowHints).IsTrue();
    }
}
