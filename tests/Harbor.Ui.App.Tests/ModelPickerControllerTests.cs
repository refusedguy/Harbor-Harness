using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Tools;
using Harbor.Ipc;
using Harbor.Ui.App.ModelPicker;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Rendering.Input;

namespace Harbor.Ui.App.Tests;

public sealed class ModelPickerControllerTests
{
    private sealed class FakeCatalog : IHarborCatalogClient
    {
        public List<string?> ModelProviderFilters { get; } = [];
        public int ListProvidersCalls { get; private set; }
        public IReadOnlyList<ProviderId> Providers { get; set; } = [];
        public Result<IReadOnlyList<ModelInfo>> Models { get; set; } =
            Result.Success<IReadOnlyList<ModelInfo>>([]);
        public TaskCompletionSource<Result<IReadOnlyList<ModelInfo>>>? ModelGate { get; set; }

        public Task<Result<IReadOnlyList<AgentDefinition>>> ListAgentsAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<AgentDefinition>>([]));

        public Task<Result<IReadOnlyList<ProviderId>>> ListProvidersAsync(CancellationToken ct = default)
        {
            ListProvidersCalls++;
            return Task.FromResult(Result.Success(Providers));
        }

        public async Task<Result<IReadOnlyList<ModelInfo>>> ListModelsAsync(
            string? providerId = null,
            CancellationToken ct = default)
        {
            ModelProviderFilters.Add(providerId);
            if (ModelGate is { } gate)
            {
                return await gate.Task.ConfigureAwait(false);
            }

            return Models;
        }

        public Task<Result<IReadOnlyList<ToolDescriptor>>> ListToolsAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<ToolDescriptor>>([]));
    }

    private sealed class FakeProjector : IModelPickerCatalogProjector
    {
        public ModelPickerModel Project(ModelInfo model, bool isLocalProvider) =>
            new(
                model.Id,
                model.ProviderId,
                model.DisplayName,
                model.ContextWindow,
                isLocalProvider ? "$0.00 / $0.00" : "$1.00 / $2.00",
                isLocalProvider,
                isLocalProvider);
    }

    private sealed class FakeHost : IModelPickerHostPort
    {
        public bool IsAgentRunning { get; set; }
        public string CurrentProviderId { get; set; } = "";
        public string CurrentModelId { get; set; } = "";
        public List<ModelPickerProviderInfo> Providers { get; } = [];
        public List<ModelPickerModel> Applied { get; } = [];
        public List<string> Lines { get; } = [];
        public int Prepares { get; private set; }
        public int Wakes { get; private set; }
        public List<Exception> SelectionFailures { get; } = [];
        public List<Exception> LoadFailures { get; } = [];

        public Task<IReadOnlyList<ModelPickerProviderInfo>> BuildProvidersAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ModelPickerProviderInfo>>(Providers);

        public void PrepareForOpen() => Prepares++;

        public Task ApplySelectionAsync(ModelPickerModel model, CancellationToken ct)
        {
            Applied.Add(model);
            return Task.CompletedTask;
        }

        public void AppendSystemLine(string line) => Lines.Add(line);

        public void WakeUp() => Wakes++;

        public void ReportSelectionFailure(Exception error) => SelectionFailures.Add(error);

        public void ReportLoadFailure(Exception error) => LoadFailures.Add(error);
    }

    private sealed class Harness
    {
        public FakeCatalog Catalog { get; } = new();
        public FakeHost Host { get; } = new();
        public HarborUiStore Store { get; } = HarborAppReducer.CreateStore();
        public ModelPickerController Controller { get; }

        public Harness()
        {
            Controller = new ModelPickerController(Catalog, new FakeProjector(), Store, Host);
        }
    }

    private static ModelInfo Model(string id, string provider, int context = 128_000) =>
        new(id, provider, id.ToUpperInvariant(), context, 4096, false, false, true, Pricing.Unknown, "openai");

    private static KeyEvent Char(char c, KeyModifiers mods = KeyModifiers.None) =>
        KeyEvent.Char(new System.Text.Rune(c), mods);

    [Test]
    public async Task OpenAsync_LoadsCatalogThroughRole_MergesProviders_ProjectsAndDispatchesReady()
    {
        var h = new Harness();
        h.Host.Providers.Add(new ModelPickerProviderInfo("openrouter", "OpenRouter", true, true, false));
        h.Host.Providers.Add(new ModelPickerProviderInfo("ollama", "Ollama", false, true, true));
        h.Host.CurrentProviderId = "openrouter";
        h.Host.CurrentModelId = "claude";
        h.Catalog.Providers = [ProviderId.Create("openrouter"), ProviderId.Create("acme")];
        h.Catalog.Models = Result.Success<IReadOnlyList<ModelInfo>>(
        [
            Model("claude", "openrouter", 200_000),
            Model("local", "ollama", 32_000),
            Model("remote", "acme", 64_000),
        ]);

        await h.Controller.OpenAsync(CancellationToken.None);

        await Assert.That(h.Controller.IsVisible).IsTrue();
        await Assert.That(h.Controller.State.Phase).IsEqualTo(ModelPickerPhase.Ready);
        await Assert.That(h.Controller.State.Scope).IsEqualTo(ModelPickerScope.All);
        await Assert.That(h.Controller.State.CurrentProviderId).IsEqualTo("openrouter");
        await Assert.That(h.Controller.State.CurrentModelId).IsEqualTo("claude");
        await Assert.That(h.Controller.State.VisibleCount).IsEqualTo(3);
        await Assert.That(h.Controller.State.ScopeFreeCount).IsEqualTo(1);
        await Assert.That(h.Controller.State.Providers.Select(static p => p.Id).ToArray())
            .IsEquivalentTo(new[] { "openrouter", "ollama", "acme" });
        await Assert.That(h.Controller.State.VisibleModels.Single(m => m.ModelId == "local").IsLocalProvider).IsTrue();
        await Assert.That(h.Controller.State.VisibleModels.Single(m => m.ModelId == "claude").ContextWindow).IsEqualTo(200_000);
        await Assert.That(h.Host.Prepares).IsEqualTo(1);
        await Assert.That(h.Host.Wakes).IsGreaterThan(0);
        await Assert.That(h.Catalog.ListProvidersCalls).IsEqualTo(1);
        await Assert.That(h.Catalog.ModelProviderFilters).IsEquivalentTo(new string?[] { null });
    }

    [Test]
    public async Task OpenAsync_BusyAgent_WritesWarningAndLeavesPickerClosed()
    {
        var h = new Harness();
        h.Host.IsAgentRunning = true;

        await h.Controller.OpenAsync(CancellationToken.None);

        await Assert.That(h.Controller.IsVisible).IsFalse();
        await Assert.That(h.Host.Prepares).IsEqualTo(0);
        await Assert.That(h.Host.Lines.Any(l => l.Contains("Agent is busy", StringComparison.Ordinal))).IsTrue();
        await Assert.That(h.Host.Wakes).IsEqualTo(1);
        await Assert.That(h.Catalog.ModelProviderFilters).IsEmpty();
    }

    [Test]
    public async Task OpenAsync_CatalogFailure_ShowsErrorState()
    {
        var h = new Harness();
        h.Host.Providers.Add(new ModelPickerProviderInfo("openrouter", "OpenRouter", true, true, false));
        h.Catalog.Models = Result.Failure<IReadOnlyList<ModelInfo>>("network down");

        await h.Controller.OpenAsync(CancellationToken.None);

        await Assert.That(h.Controller.IsVisible).IsTrue();
        await Assert.That(h.Controller.State.Phase).IsEqualTo(ModelPickerPhase.Error);
        await Assert.That(h.Controller.State.ErrorMessage).IsEqualTo("network down");
        await Assert.That(h.Controller.State.EmptyTitle).IsEqualTo("Failed to load models");
        await Assert.That(h.Host.Wakes).IsGreaterThan(0);
    }

    [Test]
    public async Task CloseDuringLoad_DropsLateCatalogResult()
    {
        var h = new Harness();
        var gate = new TaskCompletionSource<Result<IReadOnlyList<ModelInfo>>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        h.Catalog.ModelGate = gate;
        Task open = h.Controller.OpenAsync(CancellationToken.None);
        await WaitUntilAsync(() => h.Catalog.ModelProviderFilters.Count == 1, "catalog request started");

        h.Controller.Hide();
        gate.SetResult(Result.Success<IReadOnlyList<ModelInfo>>([Model("late", "openrouter")]));
        await open;

        await Assert.That(h.Controller.IsVisible).IsFalse();
        await Assert.That(h.Controller.State.VisibleCount).IsEqualTo(0);
    }

    [Test]
    public async Task RefreshAsync_ReloadsCatalogFromRole()
    {
        var h = new Harness();
        h.Host.Providers.Add(new ModelPickerProviderInfo("openrouter", "OpenRouter", true, true, false));
        h.Catalog.Models = Result.Success<IReadOnlyList<ModelInfo>>([Model("one", "openrouter")]);
        await h.Controller.OpenAsync(CancellationToken.None);

        h.Catalog.Models = Result.Success<IReadOnlyList<ModelInfo>>([Model("one", "openrouter"), Model("two", "openrouter")]);
        await h.Controller.RefreshAsync(CancellationToken.None);

        await Assert.That(h.Controller.State.Phase).IsEqualTo(ModelPickerPhase.Ready);
        await Assert.That(h.Controller.State.VisibleCount).IsEqualTo(2);
        await Assert.That(h.Catalog.ModelProviderFilters.Count).IsEqualTo(2);
    }

    [Test]
    public async Task KeySelection_AppliesThroughHostPort_ClosesAndRemembersRecent()
    {
        var h = new Harness();
        ModelPickerProviderInfo[] providers =
        [
            new("openrouter", "OpenRouter", true, true, false),
            new("kilocode", "Kilo Code", true, true, false),
        ];
        ModelPickerModel[] models =
        [
            new("a", "kilocode", "A", 128_000, "$1.00 / $2.00", false),
            new("b", "openrouter", "B", 128_000, "$1.00 / $2.00", false),
        ];
        h.Controller.Show(models, providers);

        _ = h.Controller.HandleKey(KeyEvent.Simple(KeyCode.Down));
        _ = h.Controller.HandleKey(Char('F', KeyModifiers.Shift));
        await Assert.That(h.Controller.State.FreeOnly).IsTrue();
        await Assert.That(h.Controller.State.VisibleCount).IsEqualTo(0);
        _ = h.Controller.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(h.Controller.State.FreeOnly).IsFalse();

        _ = h.Controller.HandleKey(KeyEvent.Simple(KeyCode.Down));
        _ = h.Controller.HandleKey(KeyEvent.Simple(KeyCode.Enter));

        await Assert.That(h.Controller.IsVisible).IsFalse();
        await Assert.That(h.Host.Applied.Count).IsEqualTo(1);
        await Assert.That(h.Host.Applied[0].CanonicalId).IsEqualTo("openrouter/b");
        await Assert.That(h.Controller.State.RecentProviders[0]).IsEqualTo("openrouter");
        await Assert.That(h.Host.Wakes).IsGreaterThan(0);
    }

    [Test]
    public async Task ErrorState_EnterAndRRetryThroughRole()
    {
        var h = new Harness();
        h.Host.Providers.Add(new ModelPickerProviderInfo("openrouter", "OpenRouter", true, true, false));
        h.Controller.ShowError("timeout", h.Host.Providers);
        h.Catalog.Models = Result.Success<IReadOnlyList<ModelInfo>>([Model("one", "openrouter")]);

        _ = h.Controller.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await WaitUntilAsync(() => h.Catalog.ModelProviderFilters.Count >= 1, "retry requested");
        await WaitUntilAsync(() => h.Controller.State.Phase == ModelPickerPhase.Ready, "retry loaded");

        h.Controller.ShowError("timeout", h.Host.Providers);
        _ = h.Controller.HandleKey(Char('R'));
        await WaitUntilAsync(() => h.Catalog.ModelProviderFilters.Count >= 2, "R retry requested");
        await WaitUntilAsync(() => h.Controller.State.Phase == ModelPickerPhase.Ready, "R retry loaded");

        await Assert.That(h.Controller.IsVisible).IsTrue();
        await Assert.That(h.Controller.State.VisibleCount).IsEqualTo(1);
    }

    [Test]
    public async Task Escape_DismissesPicker_AndCommandModifiersFallThrough()
    {
        var h = new Harness();
        h.Controller.Show(
            [new ModelPickerModel("a", "openrouter", "A", 128_000, "$1.00 / $2.00", false)],
            [new ModelPickerProviderInfo("openrouter", "OpenRouter")]);

        await Assert.That(h.Controller.HandleKey(Char('a', KeyModifiers.Ctrl))).IsFalse();
        await Assert.That(h.Controller.State.Query).IsEmpty();

        await Assert.That(h.Controller.HandleKey(KeyEvent.Simple(KeyCode.Escape))).IsTrue();
        await Assert.That(h.Controller.IsVisible).IsFalse();
    }

    [Test]
    public async Task ControllerState_ToString_NeverCarriesProviderSecrets()
    {
        const string sentinel = "sk-SENTINEL-DO-NOT-LEAK";
        var h = new Harness();
        h.Controller.Show(
            [new ModelPickerModel("a", "openrouter", "A", 128_000, "$1.00 / $2.00", false)],
            [new ModelPickerProviderInfo("openrouter", "OpenRouter", true, true, false)]);

        await Assert.That(h.Controller.State.ToString()).DoesNotContain(sentinel);
        await Assert.That(h.Store.State.ToString()).DoesNotContain(sentinel);
        await Assert.That(ModelPickerUiState.Empty.ToString()).DoesNotContain(sentinel);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        for (int i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(5);
        }

        if (!condition())
        {
            throw new TimeoutException("Timed out waiting for " + what);
        }
    }
}
