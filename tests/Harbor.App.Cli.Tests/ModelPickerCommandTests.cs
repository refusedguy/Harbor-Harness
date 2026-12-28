using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Application.Configuration;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.ModelPicker;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Input;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.App.Cli.Tests;

public class ModelPickerCommandTests
{
    private static readonly ModelInfo[] Models =
    [
        new("stepfun/step-3.7-flash:free", "kilocode", "Stepfun 3.7 Flash", 256_000, 4096, false, false, true, new Pricing(0m, 0m), "openai"),
        new("claude-sonnet-4.5", "openrouter", "Claude Sonnet 4.5", 200_000, 4096, false, false, true, new Pricing(3m, 15m), "openai"),
        new("qwen3-coder:30b", "ollama", "Qwen3 Coder 30B", 256_000, 4096, false, false, true, Pricing.Unknown, "openai"),
    ];

    private static KeyEvent Key(char c, KeyModifiers mods = KeyModifiers.None) =>
        KeyEvent.Char(new Rune(c), mods);

    [Test]
    public async Task SlashModel_OpensUnifiedPickerInGlobalView_AndPaintsThroughOverlay()
    {
        using var rig = ReplTestRig.Create(providerRegistry: new CatalogRegistry(Models));
        await rig.Runner.Pipeline.SubmitSlashAsync("/model", CancellationToken.None);

        ModelPickerOverlay picker = rig.Runner.Overlays.ModelPicker.Overlay;
        await Assert.That(picker.Visible).IsTrue();
        await Assert.That(picker.State.Scope).IsEqualTo(ModelPickerScope.All);
        await Assert.That(picker.State.ActiveProviderId).IsEmpty();
        await Assert.That(picker.State.FreeOnly).IsFalse();
        await Assert.That(picker.State.VisibleCount).IsEqualTo(3);
        await Assert.That(picker.State.ScopeFreeCount).IsEqualTo(2);
        await Assert.That(rig.Runner._palette.State.Visible).IsFalse();

        var renderer = new ReplFrameRenderer(rig.Runner);
        await renderer.RenderFrameAsync(CancellationToken.None);
        string art = TestRender.Art(rig.ScreenSession.PaintBuffer);
        await Assert.That(art).Contains("PROVIDERS");
        await Assert.That(art).Contains("All providers");
        await Assert.That(art).Contains("openrouter");
        await Assert.That(art).Contains("kilocode");
        await Assert.That(art).Contains("Claude Sonnet 4.5");
        await Assert.That(art).Contains("$3.00 / $15.00");
        await Assert.That(art).Contains("FREE");
    }

    [Test]
    public async Task CtrlM_OpensPicker_AndKeysStayInsideTheModal()
    {
        using var rig = ReplTestRig.Create(providerRegistry: new CatalogRegistry(Models));
        await rig.Runner.Input.HandleKeyAsync(Key('m', KeyModifiers.Ctrl), CancellationToken.None);

        ModelPickerOverlay picker = rig.Runner.Overlays.ModelPicker.Overlay;
        await Assert.That(picker.Visible).IsTrue();
        await Assert.That(picker.State.Scope).IsEqualTo(ModelPickerScope.All);
        await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEmpty();

        await rig.Runner.Input.HandleKeyAsync(Key('c'), CancellationToken.None);
        await rig.Runner.Input.HandleKeyAsync(Key('l'), CancellationToken.None);
        await Assert.That(picker.State.Query).IsEqualTo("cl");
        await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEmpty();

        await rig.Runner.Input.HandleKeyAsync(Key('F', KeyModifiers.Shift), CancellationToken.None);
        await Assert.That(picker.State.FreeOnly).IsTrue();

        await rig.Runner.Input.HandleKeyAsync(KeyEvent.Simple(KeyCode.Escape), CancellationToken.None);
        await Assert.That(picker.State.Query).IsEmpty();
        await Assert.That(picker.State.FreeOnly).IsTrue();

        await rig.Runner.Input.HandleKeyAsync(KeyEvent.Simple(KeyCode.Escape), CancellationToken.None);
        await Assert.That(picker.State.FreeOnly).IsFalse();

        await rig.Runner.Input.HandleKeyAsync(KeyEvent.Simple(KeyCode.Escape), CancellationToken.None);
        await Assert.That(picker.Visible).IsFalse();
    }

    [Test]
    public async Task SelectingRow_AppliesSessionModelSwitch_AndClosesPicker()
    {
        var config = new RecordingConfigStore();
        using var rig = ReplTestRig.Create(configStore: config, providerRegistry: new CatalogRegistry(Models));
        await rig.Runner.Pipeline.SubmitSlashAsync("/model", CancellationToken.None);

        ModelPickerOverlay picker = rig.Runner.Overlays.ModelPicker.Overlay;
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Down));
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Enter));

        await Assert.That(picker.Visible).IsFalse();
        for (int i = 0; i < 50 && config.Current.Provider != "openrouter"; i++)
        {
            await Task.Delay(10);
        }

        await Assert.That(config.Current.Provider).IsEqualTo("openrouter");
        await Assert.That(config.Current.Model).IsEqualTo("openrouter/claude-sonnet-4.5");
    }

    private sealed class CatalogRegistry(IReadOnlyList<ModelInfo> models) : IProviderRegistry
    {
        public IReadOnlyList<ProviderId> GetRegisteredProviderIds() =>
            models.Select(static m => ProviderId.Create(m.ProviderId)).Distinct().ToArray();

        public Result<ILlmClient> GetClient(ProviderId providerId) =>
            Result.Failure<ILlmClient>("not needed by the model picker");

        public Task<Result<IReadOnlyList<ModelInfo>>> GetAllModelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success(models));

        public Task<Result<IReadOnlyList<ModelInfo>>> GetModelsCachedAsync(
            ProviderId providerId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<ModelInfo>>(
                models.Where(m => string.Equals(m.ProviderId, providerId.Value, StringComparison.OrdinalIgnoreCase)).ToArray()));

        public void Register(ProviderId providerId, Func<ILlmClient> factory)
        {
        }

        public Result Unregister(ProviderId providerId) => Result.Failure("unsupported");
    }

    private sealed class RecordingConfigStore : IConfigStore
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
            Task.FromResult(Result.Failure<string>("not set"));
    }
}
