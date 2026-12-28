using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Tools;
using Harbor.Ipc;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.ModelPicker;
using Harbor.Ui.App.State;

namespace Harbor.Tui.CellForge.Tests;

public sealed class ModelPickerOverlayTests
{
    private static readonly ModelPickerProviderInfo[] Providers =
    [
        new("openrouter", "OpenRouter", true, true, false),
        new("kilocode", "Kilo Code", true, true, false),
        new("ollama", "Ollama (local)", false, true, true),
        new("anthropic", "Anthropic", true, false, false),
    ];

    private static ModelPickerModel Model(
        string id,
        string provider,
        string? name = null,
        int context = 128_000,
        string price = "$1.25 / $10.00",
        bool free = false,
        bool local = false) =>
        new(id, provider, name ?? id, context, free ? "$0.00 / $0.00" : price, free, local);

    private static ModelPickerModel[] Catalog() =>
    [
        Model("stepfun/step-3.7-flash:free", "kilocode", "Stepfun 3.7 Flash", 256_000, free: true),
        Model("anthropic/claude-sonnet-4.5", "openrouter", "Claude Sonnet 4.5", 200_000, price: "$3.00 / $15.00"),
        Model("meta-llama/llama-4-maverick:free", "openrouter", "Llama 4 Maverick", 1_000_000, free: true),
        Model("qwen/qwen3-coder:free", "openrouter", "Qwen3 Coder", 256_000, free: true),
        Model("qwen3-coder:30b", "ollama", "Qwen3 Coder 30B", 256_000, free: true, local: true),
    ];

    private static ModelPickerModel[] PaidOnlyOpenRouter() =>
    [
        Model("anthropic/claude-sonnet-4.5", "openrouter", "Claude Sonnet 4.5", 200_000, price: "$3.00 / $15.00"),
        Model("openai/gpt-5-codex", "openrouter", "GPT-5 Codex", 400_000, price: "$1.25 / $10.00"),
    ];

    private static KeyEvent Char(char c, KeyModifiers mods = KeyModifiers.None) =>
        KeyEvent.Char(new Rune(c), mods);

    private static string Paint(ModelPickerOverlay picker, int cols = 108, int rows = 34)
    {
        var buffer = TestRender.Buffer(cols, rows);
        picker.Paint(buffer, new Rect(0, 0, cols, rows));
        return TestRender.Art(buffer);
    }

    private sealed class PickerHarness(ModelPickerOverlay picker, ModelPickerController controller, RecordingHost host, RecordingCatalog catalog)
    {
        public ModelPickerOverlay Picker { get; } = picker;
        public ModelPickerController Controller { get; } = controller;
        public RecordingHost Host { get; } = host;
        public RecordingCatalog Catalog { get; } = catalog;
    }

    private static PickerHarness NewPicker()
    {
        HarborUiStore store = HarborAppReducer.CreateStore();
        var host = new RecordingHost();
        var catalog = new RecordingCatalog();
        var controller = new ModelPickerController(catalog, new RecordingProjector(), store, host);
        return new PickerHarness(new ModelPickerOverlay(controller), controller, host, catalog);
    }

    [Test]
    public async Task DisplayRules_CoverContextFormattingAndCanonicalId()
    {
        ModelPickerModel zero = Model("zero", "openrouter", "Zero", 1_040_000, free: true);

        await Assert.That(ModelPickerFormat.FormatContextWindow(200_000)).IsEqualTo("200k");
        await Assert.That(ModelPickerFormat.FormatContextWindow(1_040_000)).IsEqualTo("1M");
        await Assert.That(ModelPickerFormat.FormatContextWindow(0)).IsEqualTo("-");
        await Assert.That(zero.CanonicalId).IsEqualTo("openrouter/zero");
        await Assert.That(zero.IsFree).IsTrue();
        await Assert.That(zero.PriceText).IsEqualTo("$0.00 / $0.00");
    }

    [Test]
    public async Task Show_OpensGlobalFirst_WithCountsAndAllColumns()
    {
        PickerHarness h = NewPicker();
        ModelPickerOverlay picker = h.Picker;
        h.Controller.Show(Catalog(), Providers, "openrouter", "anthropic/claude-sonnet-4.5");

        await Assert.That(picker.Visible).IsTrue();
        await Assert.That(picker.State.Scope).IsEqualTo(ModelPickerScope.All);
        await Assert.That(picker.State.FreeOnly).IsFalse();
        await Assert.That(picker.State.VisibleCount).IsEqualTo(5);
        await Assert.That(picker.State.ScopeTotalCount).IsEqualTo(5);
        await Assert.That(picker.State.ScopeFreeCount).IsEqualTo(4);
        await Assert.That(picker.State.SummaryText).IsEqualTo("5 models · 4 free");
        await Assert.That(picker.State.PositionText).IsEqualTo("1 / 5");

        string art = Paint(picker);
        await Assert.That(art).Contains("PROVIDERS");
        await Assert.That(art).Contains("All providers");
        await Assert.That(art).Contains("Recent");
        await Assert.That(art).Contains("Favorites");
        await Assert.That(art).Contains("openrouter");
        await Assert.That(art).Contains("kilocode");
        await Assert.That(art).Contains("MODEL");
        await Assert.That(art).Contains("PROVIDER");
        await Assert.That(art).Contains("PRICE/1M");
        await Assert.That(art).Contains("FREE");
        await Assert.That(art).Contains("$0.00 / $0.00");
        await Assert.That(art).Contains("$3.00 / $15.00");
        await Assert.That(art).Contains("paid");
    }

    [Test]
    public async Task ProviderScope_AndFreeOnly_ToggleAndBackBehavior()
    {
        PickerHarness h = NewPicker();
        ModelPickerOverlay picker = h.Picker;
        h.Controller.Show(Catalog(), Providers);

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Right)); // Recent
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Right)); // Favorites
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Right)); // openrouter
        await Assert.That(picker.State.Scope).IsEqualTo(ModelPickerScope.Provider);
        await Assert.That(picker.State.ActiveProviderId).IsEqualTo("openrouter");
        await Assert.That(picker.State.VisibleCount).IsEqualTo(3);

        _ = picker.HandleKey(Char('F', KeyModifiers.Shift));
        await Assert.That(picker.State.FreeOnly).IsTrue();
        await Assert.That(picker.State.VisibleCount).IsEqualTo(2);
        await Assert.That(picker.State.SummaryText).IsEqualTo("2 free of 3");
        string art = Paint(picker);
        await Assert.That(art).Contains("[x] Free only");
        await Assert.That(art).Contains("2 free of 3");

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(picker.State.FreeOnly).IsFalse();
        await Assert.That(picker.State.Scope).IsEqualTo(ModelPickerScope.Provider);
        await Assert.That(picker.State.VisibleCount).IsEqualTo(3);

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(picker.State.Scope).IsEqualTo(ModelPickerScope.All);
        await Assert.That(picker.State.VisibleCount).IsEqualTo(5);

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(picker.Visible).IsFalse();
    }

    [Test]
    public async Task FreeOnly_ClickToggle_WorksInGlobalView()
    {
        PickerHarness h = NewPicker();
        ModelPickerOverlay picker = h.Picker;
        h.Controller.Show(Catalog(), Providers);
        var buffer = TestRender.Buffer(80, 24);
        picker.Paint(buffer, new Rect(0, 0, 80, 24));

        // Full-page box at 80 cols: rail 19 + separator + gap -> table starts at 23;
        // toggle text follows the 8-cell "Filter  " prefix on the filter row (y=2).
        await Assert.That(picker.TryHandleMouse(35, 2)).IsTrue();
        await Assert.That(picker.State.FreeOnly).IsTrue();
        await Assert.That(picker.State.Scope).IsEqualTo(ModelPickerScope.All);
        await Assert.That(picker.State.VisibleCount).IsEqualTo(4);
        await Assert.That(picker.State.SummaryText).IsEqualTo("4 free of 5");
    }

    [Test]
    public async Task EmptyStates_NoFreeInProvider_NoKeyProvider_NoProviders()
    {
        PickerHarness h = NewPicker();
        ModelPickerOverlay picker = h.Picker;
        h.Controller.Show(PaidOnlyOpenRouter(), Providers);
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Right));
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Right));
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Right));
        _ = picker.HandleKey(Char('F', KeyModifiers.Shift));

        await Assert.That(picker.State.ActiveProviderId).IsEqualTo("openrouter");
        await Assert.That(picker.State.VisibleCount).IsEqualTo(0);
        await Assert.That(picker.State.EmptyTitle).IsEqualTo("No free models in openrouter");
        await Assert.That(picker.State.EmptyHint).Contains("Free only");
        await Assert.That(Paint(picker)).Contains("No free models in openrouter");

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(picker.State.VisibleCount).IsEqualTo(2);

        PickerHarness noKeyHarness = NewPicker();
        ModelPickerOverlay noKey = noKeyHarness.Picker;
        noKeyHarness.Controller.Show([], [new ModelPickerProviderInfo("anthropic", "Anthropic", true, false, false)]);
        _ = noKey.HandleKey(KeyEvent.Simple(KeyCode.Right));
        _ = noKey.HandleKey(KeyEvent.Simple(KeyCode.Right));
        _ = noKey.HandleKey(KeyEvent.Simple(KeyCode.Right));
        await Assert.That(noKey.State.Scope).IsEqualTo(ModelPickerScope.Provider);
        await Assert.That(noKey.State.ActiveProviderId).IsEqualTo("anthropic");
        await Assert.That(noKey.State.EmptyTitle).IsEqualTo("No API key for anthropic");
        await Assert.That(noKey.State.EmptyHint).Contains("/providers");

        PickerHarness emptyHarness = NewPicker();
        ModelPickerOverlay empty = emptyHarness.Picker;
        emptyHarness.Controller.Show([], []);
        await Assert.That(empty.State.EmptyTitle).IsEqualTo("No providers connected");
        await Assert.That(empty.State.EmptyHint).Contains("/providers");
    }

    [Test]
    public async Task Search_FlattensAcrossProviders_ResetsSelection_AndReportsNoMatches()
    {
        PickerHarness h = NewPicker();
        ModelPickerOverlay picker = h.Picker;
        h.Controller.Show(Catalog(), Providers);
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Down));
        await Assert.That(picker.State.SelectedIndex).IsEqualTo(1);

        foreach (char c in "claude")
        {
            _ = picker.HandleKey(Char(c));
        }

        await Assert.That(picker.State.SelectedIndex).IsEqualTo(0);
        await Assert.That(picker.State.Query).IsEqualTo("claude");
        await Assert.That(picker.State.VisibleCount).IsEqualTo(1);
        await Assert.That(picker.State.SelectedModel.Value.ProviderId).IsEqualTo("openrouter");
        await Assert.That(picker.State.SummaryText).IsEqualTo("1 of 5 models");
        string art = Paint(picker);
        await Assert.That(art).Contains("Claude Sonnet 4.5");
        await Assert.That(art).Contains("openrouter");

        foreach (char c in "zzz")
        {
            _ = picker.HandleKey(Char(c));
        }

        await Assert.That(picker.State.VisibleCount).IsEqualTo(0);
        await Assert.That(picker.State.EmptyTitle).Contains("No models match");
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(picker.State.Query).IsEmpty();
        await Assert.That(picker.State.VisibleCount).IsEqualTo(5);
    }

    [Test]
    public async Task CurrentMarker_IsDistinctFromFocus_And_EnterSelectsAndCloses()
    {
        PickerHarness h = NewPicker();
        ModelPickerOverlay picker = h.Picker;
        h.Controller.Show(Catalog(), Providers, "openrouter", "anthropic/claude-sonnet-4.5");

        string initial = Paint(picker);
        string[] initialLines = initial.Split('\n');
        await Assert.That(initialLines.Any(l => l.Contains("▌", StringComparison.Ordinal) && l.Contains("Stepfun", StringComparison.Ordinal))).IsTrue();
        await Assert.That(initialLines.Any(l => l.Contains("●", StringComparison.Ordinal) && l.Contains("Claude Sonnet", StringComparison.Ordinal))).IsTrue();

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Down));
        string moved = Paint(picker);
        await Assert.That(moved.Split('\n').Any(l => l.Contains("▌●", StringComparison.Ordinal) && l.Contains("Claude Sonnet", StringComparison.Ordinal))).IsTrue();

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(picker.Visible).IsFalse();
        await Assert.That(h.Host.Applied.Count).IsEqualTo(1);
        await Assert.That(h.Host.Applied[0].CanonicalId).IsEqualTo("openrouter/anthropic/claude-sonnet-4.5");

        // Recent populates after a selection and survives the next open.
        h.Controller.Show(Catalog(), Providers);
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Right));
        await Assert.That(picker.State.Scope).IsEqualTo(ModelPickerScope.Recent);
        await Assert.That(picker.State.VisibleCount).IsEqualTo(3);
        await Assert.That(picker.State.SelectedModel.Value.ProviderId).IsEqualTo("openrouter");
    }

    [Test]
    public async Task Recent_AndFavorites_ScopesUseCatalogCounts()
    {
        PickerHarness h = NewPicker();
        ModelPickerOverlay picker = h.Picker;
        h.Controller.SetFavoriteProviders(["kilocode"]);
        h.Controller.Show(Catalog(), Providers);

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Right)); // Recent
        await Assert.That(picker.State.Scope).IsEqualTo(ModelPickerScope.Recent);
        await Assert.That(picker.State.VisibleCount).IsEqualTo(0);
        await Assert.That(picker.State.EmptyTitle).IsEqualTo("No recent models");

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Right)); // Favorites
        await Assert.That(picker.State.Scope).IsEqualTo(ModelPickerScope.Favorites);
        await Assert.That(picker.State.VisibleCount).IsEqualTo(1);
        await Assert.That(picker.State.SelectedModel.Value.ProviderId).IsEqualTo("kilocode");

        // Esc leaves the scope, not the picker.
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(picker.State.Scope).IsEqualTo(ModelPickerScope.All);
        await Assert.That(picker.Visible).IsTrue();
    }

    [Test]
    public async Task Navigation_PagesHomeEnd_AndLargeCatalogReadoutWork()
    {
        var models = new List<ModelPickerModel>(600);
        for (int i = 0; i < 600; i++)
        {
            models.Add(Model($"model-{i:000}", i % 2 == 0 ? "openrouter" : "kilocode", $"Model {i:000}", 128_000, price: "$0.50 / $1.50"));
        }

        PickerHarness h = NewPicker();
        ModelPickerOverlay picker = h.Picker;
        h.Controller.Show(models, Providers);
        picker.Paint(TestRender.Buffer(108, 34), new Rect(0, 0, 108, 34));

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.PageDown));
        await Assert.That(picker.State.SelectedIndex).IsGreaterThan(0);
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.End));
        await Assert.That(picker.State.SelectedIndex).IsEqualTo(599);
        await Assert.That(picker.State.PositionText).IsEqualTo("600 / 600");
        string endArt = Paint(picker);
        await Assert.That(endArt).Contains("Model 599");
        await Assert.That(endArt).Contains("600 / 600");

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Home));
        await Assert.That(picker.State.SelectedIndex).IsEqualTo(0);
        await Assert.That(Paint(picker)).Contains("Model 000");
    }

    [Test]
    public async Task Repaint_ReusesLayout_UntilSelectionChanges()
    {
        PickerHarness h = NewPicker();
        ModelPickerOverlay picker = h.Picker;
        h.Controller.Show(Catalog(), Providers);
        var buffer = TestRender.Buffer(108, 34);
        var viewport = new Rect(0, 0, 108, 34);

        picker.Paint(buffer, viewport);
        picker.Paint(buffer, viewport);
        await Assert.That(picker.LayoutBuildsForTests).IsEqualTo(1);

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Down));
        picker.Paint(buffer, viewport);
        await Assert.That(picker.LayoutBuildsForTests).IsEqualTo(2);
        picker.Paint(buffer, viewport);
        await Assert.That(picker.LayoutBuildsForTests).IsEqualTo(2);
    }

    [Test]
    public async Task LoadingAndErrorStates_ExposeHintsAndRetry()
    {
        PickerHarness h = NewPicker();
        ModelPickerOverlay picker = h.Picker;
        h.Controller.ShowLoading(Providers);
        await Assert.That(picker.State.Phase).IsEqualTo(ModelPickerPhase.Loading);
        await Assert.That(picker.State.EmptyTitle).IsEqualTo("Loading models…");
        await Assert.That(Paint(picker)).Contains("Loading models");
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(picker.Visible).IsFalse();

        h.Controller.ShowError("network down", Providers);
        await Assert.That(picker.State.Phase).IsEqualTo(ModelPickerPhase.Error);
        await Assert.That(picker.State.EmptyTitle).IsEqualTo("Failed to load models");
        await Assert.That(picker.State.EmptyHint).Contains("network down");
        await Assert.That(Paint(picker)).Contains("Enter or R retry");
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        for (int i = 0; i < 50 && h.Catalog.ListModelsCalls < 1; i++)
        {
            await Task.Delay(5);
        }

        await Assert.That(h.Catalog.ListModelsCalls).IsEqualTo(1);
        await Assert.That(picker.Visible).IsTrue();

        h.Controller.ShowError("network down", Providers);
        _ = picker.HandleKey(Char('R'));
        for (int i = 0; i < 50 && h.Catalog.ListModelsCalls < 2; i++)
        {
            await Task.Delay(5);
        }

        await Assert.That(h.Catalog.ListModelsCalls).IsEqualTo(2);
        await Assert.That(picker.Visible).IsTrue();
    }

    private sealed class RecordingCatalog : IHarborCatalogClient
    {
        public int ListModelsCalls { get; private set; }

        public Task<Result<IReadOnlyList<AgentDefinition>>> ListAgentsAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<AgentDefinition>>([]));

        public Task<Result<IReadOnlyList<ProviderId>>> ListProvidersAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<ProviderId>>([]));

        public Task<Result<IReadOnlyList<ModelInfo>>> ListModelsAsync(
            string? providerId = null,
            CancellationToken ct = default)
        {
            ListModelsCalls++;
            return Task.FromResult(Result.Success<IReadOnlyList<ModelInfo>>([]));
        }

        public Task<Result<IReadOnlyList<ToolDescriptor>>> ListToolsAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<ToolDescriptor>>([]));
    }

    private sealed class RecordingProjector : IModelPickerCatalogProjector
    {
        public ModelPickerModel Project(ModelInfo model, bool isLocalProvider)
        {
            string price = isLocalProvider ? "$0.00 / $0.00" : "$1.00 / $2.00";
            return new ModelPickerModel(
                model.Id,
                model.ProviderId,
                model.DisplayName,
                model.ContextWindow,
                price,
                isLocalProvider,
                isLocalProvider);
        }
    }

    private sealed class RecordingHost : IModelPickerHostPort
    {
        public List<ModelPickerModel> Applied { get; } = [];
        public int Wakes { get; private set; }
        public List<string> Lines { get; } = [];

        public bool IsAgentRunning { get; set; }

        public string CurrentProviderId => string.Empty;

        public string CurrentModelId => string.Empty;

        public Task<IReadOnlyList<ModelPickerProviderInfo>> BuildProvidersAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ModelPickerProviderInfo>>(Providers);

        public void PrepareForOpen()
        {
        }

        public Task ApplySelectionAsync(ModelPickerModel model, CancellationToken ct)
        {
            Applied.Add(model);
            return Task.CompletedTask;
        }

        public void AppendSystemLine(string line) => Lines.Add(line);

        public void WakeUp() => Wakes++;

        public void ReportSelectionFailure(Exception error)
        {
        }

        public void ReportLoadFailure(Exception error)
        {
        }
    }
}
