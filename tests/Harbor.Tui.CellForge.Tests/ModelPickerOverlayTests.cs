using System.Text;
using Harbor.Abstractions.Models;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;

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
        decimal input = 1.25m,
        decimal output = 10m,
        bool local = false) =>
        new(id, provider, name ?? id, context, new Pricing(input, output), local);

    private static ModelPickerModel[] Catalog() =>
    [
        Model("stepfun/step-3.7-flash:free", "kilocode", "Stepfun 3.7 Flash", 256_000, 0m, 0m),
        Model("anthropic/claude-sonnet-4.5", "openrouter", "Claude Sonnet 4.5", 200_000, 3m, 15m),
        Model("meta-llama/llama-4-maverick:free", "openrouter", "Llama 4 Maverick", 1_000_000, 0m, 0m),
        Model("qwen/qwen3-coder:free", "openrouter", "Qwen3 Coder", 256_000, 0m, 0m),
        Model("qwen3-coder:30b", "ollama", "Qwen3 Coder 30B", 256_000, 0m, 0m, local: true),
    ];

    private static ModelPickerModel[] PaidOnlyOpenRouter() =>
    [
        Model("anthropic/claude-sonnet-4.5", "openrouter", "Claude Sonnet 4.5", 200_000, 3m, 15m),
        Model("openai/gpt-5-codex", "openrouter", "GPT-5 Codex", 400_000, 1.25m, 10m),
    ];

    private static KeyEvent Char(char c, KeyModifiers mods = KeyModifiers.None) =>
        KeyEvent.Char(new Rune(c), mods);

    private static string Paint(ModelPickerOverlay picker, int cols = 108, int rows = 34)
    {
        var buffer = TestRender.Buffer(cols, rows);
        picker.Paint(buffer, new Rect(0, 0, cols, rows));
        return TestRender.Art(buffer);
    }

    [Test]
    public async Task FormatRules_CoverFreeSuffixLocalProviderPriceAndContext()
    {
        ModelPickerModel paid = Model("claude", "anthropic", "Claude", 200_000, 3m, 15m);
        ModelPickerModel zero = Model("zero", "openrouter", "Zero", 1_040_000, 0m, 0m);
        ModelPickerModel suffix = Model("meta/llama:free", "openrouter", "Llama", 256_000, 2m, 4m);
        ModelPickerModel local = Model("llama3.2", "ollama", "Llama", 128_000, 0m, 0m, local: true);

        await Assert.That(paid.IsFree).IsFalse();
        await Assert.That(zero.IsFree).IsTrue();
        await Assert.That(suffix.IsFree).IsTrue();
        await Assert.That(local.IsFree).IsTrue();
        await Assert.That(ModelPickerFormat.FormatPrice(paid)).IsEqualTo("$3.00 / $15.00");
        await Assert.That(ModelPickerFormat.FormatPrice(zero)).IsEqualTo("$0.00 / $0.00");
        await Assert.That(ModelPickerFormat.FormatPrice(suffix)).IsEqualTo("$0.00 / $0.00");
        await Assert.That(ModelPickerFormat.FormatContextWindow(200_000)).IsEqualTo("200k");
        await Assert.That(ModelPickerFormat.FormatContextWindow(1_040_000)).IsEqualTo("1M");
        await Assert.That(ModelPickerFormat.FormatContextWindow(0)).IsEqualTo("-");
        await Assert.That(zero.CanonicalId).IsEqualTo("openrouter/zero");
    }

    [Test]
    public async Task Show_OpensGlobalFirst_WithCountsAndAllColumns()
    {
        var picker = new ModelPickerOverlay();
        picker.Show(Catalog(), Providers, "openrouter", "anthropic/claude-sonnet-4.5");

        await Assert.That(picker.Visible).IsTrue();
        await Assert.That(picker.Scope).IsEqualTo(ModelPickerScope.All);
        await Assert.That(picker.FreeOnly).IsFalse();
        await Assert.That(picker.VisibleCount).IsEqualTo(5);
        await Assert.That(picker.ScopeTotalCount).IsEqualTo(5);
        await Assert.That(picker.ScopeFreeCount).IsEqualTo(4);
        await Assert.That(picker.SummaryText).IsEqualTo("5 models · 4 free");
        await Assert.That(picker.PositionText).IsEqualTo("1 / 5");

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
        var picker = new ModelPickerOverlay();
        picker.Show(Catalog(), Providers);

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Right)); // Recent
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Right)); // Favorites
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Right)); // openrouter
        await Assert.That(picker.Scope).IsEqualTo(ModelPickerScope.Provider);
        await Assert.That(picker.ActiveProviderId).IsEqualTo("openrouter");
        await Assert.That(picker.VisibleCount).IsEqualTo(3);

        _ = picker.HandleKey(Char('F', KeyModifiers.Shift));
        await Assert.That(picker.FreeOnly).IsTrue();
        await Assert.That(picker.VisibleCount).IsEqualTo(2);
        await Assert.That(picker.SummaryText).IsEqualTo("2 free of 3");
        string art = Paint(picker);
        await Assert.That(art).Contains("[x] Free only");
        await Assert.That(art).Contains("2 free of 3");

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(picker.FreeOnly).IsFalse();
        await Assert.That(picker.Scope).IsEqualTo(ModelPickerScope.Provider);
        await Assert.That(picker.VisibleCount).IsEqualTo(3);

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(picker.Scope).IsEqualTo(ModelPickerScope.All);
        await Assert.That(picker.VisibleCount).IsEqualTo(5);

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(picker.Visible).IsFalse();
    }

    [Test]
    public async Task FreeOnly_ClickToggle_WorksInGlobalView()
    {
        var picker = new ModelPickerOverlay();
        picker.Show(Catalog(), Providers);
        var buffer = TestRender.Buffer(80, 24);
        picker.Paint(buffer, new Rect(0, 0, 80, 24));

        // Full-page box at 80 cols: rail 19 + separator + gap -> table starts at 23;
        // toggle text follows the 8-cell "Filter  " prefix on the filter row (y=2).
        await Assert.That(picker.TryHandleMouse(35, 2)).IsTrue();
        await Assert.That(picker.FreeOnly).IsTrue();
        await Assert.That(picker.Scope).IsEqualTo(ModelPickerScope.All);
        await Assert.That(picker.VisibleCount).IsEqualTo(4);
        await Assert.That(picker.SummaryText).IsEqualTo("4 free of 5");
    }

    [Test]
    public async Task EmptyStates_NoFreeInProvider_NoKeyProvider_NoProviders()
    {
        var picker = new ModelPickerOverlay();
        picker.Show(PaidOnlyOpenRouter(), Providers);
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Right));
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Right));
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Right));
        _ = picker.HandleKey(Char('F', KeyModifiers.Shift));

        await Assert.That(picker.ActiveProviderId).IsEqualTo("openrouter");
        await Assert.That(picker.VisibleCount).IsEqualTo(0);
        await Assert.That(picker.EmptyTitle).IsEqualTo("No free models in openrouter");
        await Assert.That(picker.EmptyHint).Contains("Free only");
        await Assert.That(Paint(picker)).Contains("No free models in openrouter");

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(picker.VisibleCount).IsEqualTo(2);

        var noKey = new ModelPickerOverlay();
        noKey.Show([], [new ModelPickerProviderInfo("anthropic", "Anthropic", true, false, false)]);
        _ = noKey.HandleKey(KeyEvent.Simple(KeyCode.Right));
        _ = noKey.HandleKey(KeyEvent.Simple(KeyCode.Right));
        _ = noKey.HandleKey(KeyEvent.Simple(KeyCode.Right));
        await Assert.That(noKey.Scope).IsEqualTo(ModelPickerScope.Provider);
        await Assert.That(noKey.ActiveProviderId).IsEqualTo("anthropic");
        await Assert.That(noKey.EmptyTitle).IsEqualTo("No API key for anthropic");
        await Assert.That(noKey.EmptyHint).Contains("/providers");

        var empty = new ModelPickerOverlay();
        empty.Show([], []);
        await Assert.That(empty.EmptyTitle).IsEqualTo("No providers connected");
        await Assert.That(empty.EmptyHint).Contains("/providers");
    }

    [Test]
    public async Task Search_FlattensAcrossProviders_ResetsSelection_AndReportsNoMatches()
    {
        var picker = new ModelPickerOverlay();
        picker.Show(Catalog(), Providers);
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Down));
        await Assert.That(picker.SelectedIndex).IsEqualTo(1);

        foreach (char c in "claude")
        {
            _ = picker.HandleKey(Char(c));
        }

        await Assert.That(picker.SelectedIndex).IsEqualTo(0);
        await Assert.That(picker.Query).IsEqualTo("claude");
        await Assert.That(picker.VisibleCount).IsEqualTo(1);
        await Assert.That(picker.SelectedModel.Value.ProviderId).IsEqualTo("openrouter");
        await Assert.That(picker.SummaryText).IsEqualTo("1 of 5 models");
        string art = Paint(picker);
        await Assert.That(art).Contains("Claude Sonnet 4.5");
        await Assert.That(art).Contains("openrouter");

        foreach (char c in "zzz")
        {
            _ = picker.HandleKey(Char(c));
        }

        await Assert.That(picker.VisibleCount).IsEqualTo(0);
        await Assert.That(picker.EmptyTitle).Contains("No models match");
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(picker.Query).IsEmpty();
        await Assert.That(picker.VisibleCount).IsEqualTo(5);
    }

    [Test]
    public async Task CurrentMarker_IsDistinctFromFocus_And_EnterSelectsAndCloses()
    {
        var picker = new ModelPickerOverlay();
        ModelPickerModel? selected = null;
        picker.OnSelect = model => selected = model;
        picker.Show(Catalog(), Providers, "openrouter", "anthropic/claude-sonnet-4.5");

        string initial = Paint(picker);
        string[] initialLines = initial.Split('\n');
        await Assert.That(initialLines.Any(l => l.Contains("▌", StringComparison.Ordinal) && l.Contains("Stepfun", StringComparison.Ordinal))).IsTrue();
        await Assert.That(initialLines.Any(l => l.Contains("●", StringComparison.Ordinal) && l.Contains("Claude Sonnet", StringComparison.Ordinal))).IsTrue();

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Down));
        string moved = Paint(picker);
        await Assert.That(moved.Split('\n').Any(l => l.Contains("▌●", StringComparison.Ordinal) && l.Contains("Claude Sonnet", StringComparison.Ordinal))).IsTrue();

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(picker.Visible).IsFalse();
        await Assert.That(selected).IsNotNull();
        await Assert.That(selected!.CanonicalId).IsEqualTo("openrouter/anthropic/claude-sonnet-4.5");

        // Recent populates after a selection and survives the next open.
        picker.Show(Catalog(), Providers);
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Right));
        await Assert.That(picker.Scope).IsEqualTo(ModelPickerScope.Recent);
        await Assert.That(picker.VisibleCount).IsEqualTo(3);
        await Assert.That(picker.SelectedModel.Value.ProviderId).IsEqualTo("openrouter");
    }

    [Test]
    public async Task Recent_AndFavorites_ScopesUseCatalogCounts()
    {
        var picker = new ModelPickerOverlay();
        picker.SetFavoriteProviders(["kilocode"]);
        picker.Show(Catalog(), Providers);

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Right)); // Recent
        await Assert.That(picker.Scope).IsEqualTo(ModelPickerScope.Recent);
        await Assert.That(picker.VisibleCount).IsEqualTo(0);
        await Assert.That(picker.EmptyTitle).IsEqualTo("No recent models");

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Right)); // Favorites
        await Assert.That(picker.Scope).IsEqualTo(ModelPickerScope.Favorites);
        await Assert.That(picker.VisibleCount).IsEqualTo(1);
        await Assert.That(picker.SelectedModel.Value.ProviderId).IsEqualTo("kilocode");

        // Esc leaves the scope, not the picker.
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(picker.Scope).IsEqualTo(ModelPickerScope.All);
        await Assert.That(picker.Visible).IsTrue();
    }

    [Test]
    public async Task Navigation_PagesHomeEnd_AndLargeCatalogReadoutWork()
    {
        var models = new List<ModelPickerModel>(600);
        for (int i = 0; i < 600; i++)
        {
            models.Add(Model($"model-{i:000}", i % 2 == 0 ? "openrouter" : "kilocode", $"Model {i:000}", 128_000, 0.5m, 1.5m));
        }

        var picker = new ModelPickerOverlay();
        picker.Show(models, Providers);
        _ = picker.Paint(TestRender.Buffer(108, 34), new Rect(0, 0, 108, 34));

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.PageDown));
        await Assert.That(picker.SelectedIndex).IsGreaterThan(0);
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.End));
        await Assert.That(picker.SelectedIndex).IsEqualTo(599);
        await Assert.That(picker.PositionText).IsEqualTo("600 / 600");
        string endArt = Paint(picker);
        await Assert.That(endArt).Contains("Model 599");
        await Assert.That(endArt).Contains("600 / 600");

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Home));
        await Assert.That(picker.SelectedIndex).IsEqualTo(0);
        await Assert.That(Paint(picker)).Contains("Model 000");
    }

    [Test]
    public async Task LoadingAndErrorStates_ExposeHintsAndRetry()
    {
        var picker = new ModelPickerOverlay();
        picker.ShowLoading(Providers);
        await Assert.That(picker.Phase).IsEqualTo(ModelPickerPhase.Loading);
        await Assert.That(picker.EmptyTitle).IsEqualTo("Loading models…");
        await Assert.That(Paint(picker)).Contains("Loading models");
        bool closed = false;
        picker.OnClose = () => closed = true;
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(closed).IsTrue();
        await Assert.That(picker.Visible).IsFalse();

        int retries = 0;
        picker.OnRetry = () => retries++;
        picker.ShowError("network down", Providers);
        await Assert.That(picker.Phase).IsEqualTo(ModelPickerPhase.Error);
        await Assert.That(picker.EmptyTitle).IsEqualTo("Failed to load models");
        await Assert.That(picker.EmptyHint).Contains("network down");
        await Assert.That(Paint(picker)).Contains("Enter or R retry");
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(retries).IsEqualTo(1);
        _ = picker.HandleKey(Char('R'));
        await Assert.That(retries).IsEqualTo(2);
        await Assert.That(picker.Visible).IsTrue();
    }
}
