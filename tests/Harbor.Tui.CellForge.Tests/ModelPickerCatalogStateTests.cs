using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.Tui.CellForge.Tests;

public sealed class ModelPickerCatalogStateTests
{
    private static readonly ModelPickerProviderInfo[] Providers =
    [
        new("openrouter", "OpenRouter", true, true, false),
        new("kilocode", "Kilo Code", true, true, false),
        new("ollama", "Ollama (local)", false, true, true),
        new("anthropic", "Anthropic", true, false, false),
    ];

    private static ModelPickerModel Row(
        string id,
        string provider,
        string? name = null,
        int context = 128_000,
        string price = "$1.25 / $10.00",
        bool free = false,
        bool local = false)
    {
        string displayName = name ?? id;
        string priceText = free ? "$0.00 / $0.00" : price;
        return new ModelPickerModel(id, provider, displayName, context, priceText, free, local);
    }

    private static ModelPickerModel[] StateCatalog()
    {
        var rows = new List<ModelPickerModel>
        {
            Row("stepfun/step-3.7-flash:free", "kilocode", "Stepfun 3.7 Flash", 256_000, free: true),
            Row("anthropic/claude-sonnet-4.5", "openrouter", "Claude Sonnet 4.5", 200_000, price: "$3.00 / $15.00"),
            Row("meta-llama/llama-4-maverick:free", "openrouter", "Llama 4 Maverick", 1_000_000, free: true),
            Row("qwen/qwen3-coder:free", "openrouter", "Qwen3 Coder", 256_000, free: true),
            Row("qwen3-coder:30b", "ollama", "Qwen3 Coder 30B", 256_000, free: true, local: true),
        };
        return [.. rows];
    }

    private static int ProviderRailIndex(ModelPickerCatalogState state, string providerId)
    {
        for (int i = 0; i < state.RailCount; i++)
        {
            ModelPickerRailItem item = state.Rail[i];
            if (item.Kind == ModelPickerRailKind.Provider
                && string.Equals(item.ProviderId, providerId, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        throw new InvalidOperationException($"provider rail entry '{providerId}' not found");
    }

    [Test]
    public async Task EntryFormatting_FallsBackForBlankFields_AndFormatsColumns()
    {
        var state = new ModelPickerCatalogState();
        state.Show(
            [
                new ModelPickerModel("m1", "openrouter", "  ", 128_000, "", false),
                new ModelPickerModel("m2", "openrouter", "Named", 1_040_000, "$1 / $2", true),
            ],
            []);

        ModelPickerEntry[] entries = [.. state.VisibleEntries];
        await Assert.That(entries.Length).IsEqualTo(2);
        await Assert.That(entries[0].DisplayName).IsEqualTo("m1");
        await Assert.That(entries[0].SearchText).IsEqualTo("m1 m1 openrouter");
        await Assert.That(entries[0].ContextText).IsEqualTo("128k");
        await Assert.That(entries[0].PriceText).IsEqualTo("$0.00 / $0.00");
        await Assert.That(entries[0].AccessText).IsEqualTo("paid");
        await Assert.That(entries[0].IsFree).IsFalse();
        await Assert.That(entries[1].DisplayName).IsEqualTo("Named");
        await Assert.That(entries[1].ContextText).IsEqualTo("1M");
        await Assert.That(entries[1].PriceText).IsEqualTo("$1 / $2");
        await Assert.That(entries[1].AccessText).IsEqualTo("FREE");
        await Assert.That(entries[1].IsFree).IsTrue();
    }

    [Test]
    public async Task Show_DiscoversProvidersFromModels_DeduplicatesAndPropagatesLocalFlag()
    {
        var state = new ModelPickerCatalogState();
        state.Show(
            [
                new ModelPickerModel("keep", "openrouter", "Keep", 128_000, "$1 / $2", false),
                new ModelPickerModel("local", "ollama", "Local", 128_000, "$0 / $0", true),
                new ModelPickerModel("remote", "acme", "Remote", 128_000, "$1 / $2", false),
                new ModelPickerModel("blank-provider", " ", "Blank", 128_000, "$1 / $2", false),
                new ModelPickerModel("", "openrouter", "No id", 128_000, "$1 / $2", false),
            ],
            [
                new ModelPickerProviderInfo("openrouter", "OpenRouter", true, true, false),
                new ModelPickerProviderInfo("openrouter", "Duplicate", true, true, false),
                new ModelPickerProviderInfo("ollama", "Ollama (local)", false, true, true),
                new ModelPickerProviderInfo("anthropic", "Anthropic", true, false, false),
                new ModelPickerProviderInfo(" ", "Blank provider", true, true, false),
            ]);

        await Assert.That(state.VisibleCount).IsEqualTo(3);
        await Assert.That(state.ScopeTotalCount).IsEqualTo(3);
        await Assert.That(state.ScopeFreeCount).IsEqualTo(1);
        await Assert.That(state.VisibleModels.Single(m => m.ModelId == "local").IsLocalProvider).IsTrue();
        await Assert.That(state.VisibleModels.Single(m => m.ModelId == "remote").IsLocalProvider).IsFalse();
        await Assert.That(state.RailCount).IsEqualTo(7);

        ModelPickerRailItem all = state.Rail[0];
        await Assert.That(all.Kind).IsEqualTo(ModelPickerRailKind.All);
        await Assert.That(all.Count).IsEqualTo(3);
        await Assert.That(state.Rail[1].Kind).IsEqualTo(ModelPickerRailKind.Recent);
        await Assert.That(state.Rail[2].Kind).IsEqualTo(ModelPickerRailKind.Favorites);
        await Assert.That(state.Rail[3].Label).IsEqualTo("openrouter");
        await Assert.That(state.Rail[3].Count).IsEqualTo(1);
        await Assert.That(state.Rail[4].Label).IsEqualTo("ollama");
        await Assert.That(state.Rail[4].Count).IsEqualTo(1);
        await Assert.That(state.Rail[5].Label).IsEqualTo("anthropic");
        await Assert.That(state.Rail[5].Count).IsEqualTo(0);
        await Assert.That(state.Rail[6].Label).IsEqualTo("acme");
        await Assert.That(state.Rail[6].Count).IsEqualTo(1);
    }

    [Test]
    public async Task RecentCache_TracksSelectionOrderLimitAndFreeCounts()
    {
        var providers = new List<ModelPickerProviderInfo>(10);
        var models = new List<ModelPickerModel>(10);
        for (int i = 0; i < 10; i++)
        {
            providers.Add(new ModelPickerProviderInfo($"p{i}", $"Provider {i}", true, true, false));
            models.Add(Row($"m{i}", $"p{i}", $"Model {i}", free: i % 2 == 0));
        }

        var state = new ModelPickerCatalogState();
        for (int i = 0; i < 10; i++)
        {
            state.Show(models, providers);
            state.SelectRailAt(ProviderRailIndex(state, $"p{i}"));
            Maybe<ModelPickerModel> chosen = state.CommitSelected();
            await Assert.That(chosen.HasValue).IsTrue();
            await Assert.That(chosen.Value.ProviderId).IsEqualTo($"p{i}");
        }

        state.Show(models, providers);
        state.SelectRailAt(1);
        await Assert.That(state.Scope).IsEqualTo(ModelPickerScope.Recent);
        await Assert.That(state.Rail[1].Count).IsEqualTo(8);
        await Assert.That(state.ScopeTotalCount).IsEqualTo(8);
        await Assert.That(state.ScopeFreeCount).IsEqualTo(4);
        await Assert.That(state.VisibleModels.Select(static m => m.ProviderId).ToArray())
            .IsEquivalentTo(new[] { "p9", "p8", "p7", "p6", "p5", "p4", "p3", "p2" });

        state.SelectRailAt(ProviderRailIndex(state, "p5"));
        _ = state.CommitSelected();
        state.Show(models, providers);
        state.SelectRailAt(1);
        await Assert.That(state.VisibleModels.Select(static m => m.ProviderId).ToArray())
            .IsEquivalentTo(new[] { "p5", "p9", "p8", "p7", "p6", "p4", "p3", "p2" });

        state.ToggleFreeOnly();
        await Assert.That(state.FreeOnly).IsTrue();
        await Assert.That(state.ScopeTotalCount).IsEqualTo(8);
        await Assert.That(state.ScopeFreeCount).IsEqualTo(4);
        await Assert.That(state.VisibleCount).IsEqualTo(4);
        await Assert.That(state.SummaryText).IsEqualTo("4 free of 8");
    }

    [Test]
    public async Task FavoritesCache_RebuildsOnChange_TrimsDuplicatesAndCatchesLateProviders()
    {
        var state = new ModelPickerCatalogState();
        state.SetFavoriteProviders([" kilocode ", "", "  ", "KILOCODE", "future"]);
        state.Show(StateCatalog(), Providers);

        await Assert.That(state.Rail[2].Count).IsEqualTo(1);
        state.SelectRailAt(2);
        await Assert.That(state.Scope).IsEqualTo(ModelPickerScope.Favorites);
        await Assert.That(state.VisibleCount).IsEqualTo(1);
        await Assert.That(state.VisibleModels[0].ProviderId).IsEqualTo("kilocode");

        state.SetFavoriteProviders(["openrouter"]);
        await Assert.That(state.Scope).IsEqualTo(ModelPickerScope.Favorites);
        await Assert.That(state.Rail[2].Count).IsEqualTo(3);
        await Assert.That(state.VisibleCount).IsEqualTo(3);
        await Assert.That(state.SelectedIndex).IsEqualTo(0);
        await Assert.That(state.VisibleModels.All(static m => m.ProviderId == "openrouter")).IsTrue();

        state.Show(
            [
                Row("kilocode-a", "kilocode", free: true),
                Row("kilocode-b", "kilocode"),
                Row("future-a", "future", free: true),
                Row("openrouter-a", "openrouter"),
            ],
            [new ModelPickerProviderInfo("kilocode", "Kilocode", true, true, false)]);
        state.SetFavoriteProviders(["future"]);
        state.SelectRailAt(2);
        await Assert.That(state.VisibleCount).IsEqualTo(1);
        await Assert.That(state.VisibleModels[0].ProviderId).IsEqualTo("future");
        await Assert.That(state.Rail.Any(static r => r.ProviderId == "future" && r.Count == 1)).IsTrue();
    }

    [Test]
    public async Task Filtering_FreeOnlyQueryAndScopes_UpdateCountsSelectionAndEmptyText()
    {
        var state = new ModelPickerCatalogState();
        state.Show(StateCatalog(), Providers);

        await Assert.That(state.SummaryText).IsEqualTo("5 models · 4 free");
        await Assert.That(state.PositionText).IsEqualTo("1 / 5");
        state.MoveSelection(1);
        await Assert.That(state.SelectedIndex).IsEqualTo(1);

        state.SelectRailAt(ProviderRailIndex(state, "openrouter"));
        await Assert.That(state.Scope).IsEqualTo(ModelPickerScope.Provider);
        await Assert.That(state.ActiveProviderId).IsEqualTo("openrouter");
        await Assert.That(state.VisibleCount).IsEqualTo(3);
        await Assert.That(state.ScopeTotalCount).IsEqualTo(3);
        await Assert.That(state.ScopeFreeCount).IsEqualTo(2);

        state.ToggleFreeOnly();
        await Assert.That(state.FreeOnly).IsTrue();
        await Assert.That(state.VisibleCount).IsEqualTo(2);
        await Assert.That(state.SummaryText).IsEqualTo("2 free of 3");
        await Assert.That(state.EmptyTitle).IsEqualTo(string.Empty);

        foreach (char c in "claude")
        {
            state.AppendQuery(new Rune(c));
        }

        await Assert.That(state.Query).IsEqualTo("claude");
        await Assert.That(state.VisibleCount).IsEqualTo(0);
        await Assert.That(state.SelectedIndex).IsEqualTo(0);
        await Assert.That(state.SummaryText).IsEqualTo("2 free of 3");
        await Assert.That(state.EmptyTitle).IsEqualTo("No models match \"claude\"");
        await Assert.That(state.EmptyHint).IsEqualTo("Esc clears search");

        state.ClearQuery();
        await Assert.That(state.Query).IsEmpty();
        await Assert.That(state.VisibleCount).IsEqualTo(2);
        state.ClearFreeOnly();
        await Assert.That(state.FreeOnly).IsFalse();
        await Assert.That(state.VisibleCount).IsEqualTo(3);

        state.SelectRailAt(0);
        await Assert.That(state.Scope).IsEqualTo(ModelPickerScope.All);
        await Assert.That(state.VisibleCount).IsEqualTo(5);
        state.MoveSelection(3);
        foreach (char c in "claude")
        {
            state.AppendQuery(new Rune(c));
        }

        await Assert.That(state.VisibleCount).IsEqualTo(1);
        await Assert.That(state.SelectedIndex).IsEqualTo(0);
        await Assert.That(state.SelectedModel.Value.ModelId).IsEqualTo("anthropic/claude-sonnet-4.5");
        await Assert.That(state.SummaryText).IsEqualTo("1 of 5 models");
        state.RemoveLastQueryChar();
        await Assert.That(state.Query).IsEqualTo("claud");
        await Assert.That(state.VisibleCount).IsEqualTo(1);

        foreach (char c in "zzz")
        {
            state.AppendQuery(new Rune(c));
        }

        await Assert.That(state.VisibleCount).IsEqualTo(0);
        await Assert.That(state.SummaryText).IsEqualTo("0 of 5 models");
        await Assert.That(state.SelectedModel.HasNoValue).IsTrue();
        state.ClearQuery();

        state.SelectRailAt(ProviderRailIndex(state, "anthropic"));
        await Assert.That(state.EmptyTitle).IsEqualTo("No API key for anthropic");
        await Assert.That(state.EmptyHint).IsEqualTo("Run /providers to set a key");
        state.SelectRailAt(ProviderRailIndex(state, "ollama"));
        await Assert.That(state.VisibleCount).IsEqualTo(1);
        await Assert.That(state.VisibleModels[0].ProviderId).IsEqualTo("ollama");
    }

    [Test]
    public async Task PhaseTransitions_ResetViewAndExposeLoadingAndErrorReadouts()
    {
        var state = new ModelPickerCatalogState();
        state.ShowLoading(Providers, "openrouter", "anthropic/claude-sonnet-4.5");

        await Assert.That(state.Phase).IsEqualTo(ModelPickerPhase.Loading);
        await Assert.That(state.Query).IsEmpty();
        await Assert.That(state.FreeOnly).IsFalse();
        await Assert.That(state.Scope).IsEqualTo(ModelPickerScope.All);
        await Assert.That(state.VisibleCount).IsEqualTo(0);
        await Assert.That(state.SummaryText).IsEqualTo("loading…");
        await Assert.That(state.PositionText).IsEqualTo("0 / 0");
        await Assert.That(state.EmptyTitle).IsEqualTo("Loading models…");
        await Assert.That(state.EmptyHint).IsEqualTo("Fetching the provider catalogue");
        await Assert.That(state.CurrentProviderId).IsEqualTo("openrouter");
        await Assert.That(state.CurrentModelId).IsEqualTo("anthropic/claude-sonnet-4.5");
        await Assert.That(state.RailCount).IsEqualTo(7);

        state.ShowError("  network down  ", Providers);
        await Assert.That(state.Phase).IsEqualTo(ModelPickerPhase.Error);
        await Assert.That(state.ErrorMessage).IsEqualTo("network down");
        await Assert.That(state.SummaryText).IsEqualTo("error");
        await Assert.That(state.EmptyTitle).IsEqualTo("Failed to load models");
        await Assert.That(state.EmptyHint).IsEqualTo("network down · Enter or R to retry");

        state.ShowError("   ", Providers);
        await Assert.That(state.ErrorMessage).IsEqualTo("Unknown error");
        await Assert.That(state.EmptyHint).IsEqualTo("Unknown error · Enter or R to retry");

        state.Show(StateCatalog(), Providers, "kilocode", "stepfun/step-3.7-flash:free");
        await Assert.That(state.Phase).IsEqualTo(ModelPickerPhase.Ready);
        await Assert.That(state.ErrorMessage).IsEmpty();
        await Assert.That(state.VisibleCount).IsEqualTo(5);
        await Assert.That(state.CurrentProviderId).IsEqualTo("kilocode");
        await Assert.That(state.CurrentModelId).IsEqualTo("stepfun/step-3.7-flash:free");

        state.SetCurrentModel("openrouter", "anthropic/claude-sonnet-4.5");
        await Assert.That(state.CurrentProviderId).IsEqualTo("openrouter");
        await Assert.That(state.CurrentModelId).IsEqualTo("anthropic/claude-sonnet-4.5");
        await Assert.That(state.VisibleCount).IsEqualTo(5);

        state.Hide();
        await Assert.That(state.VisibleCount).IsEqualTo(0);
        await Assert.That(state.SelectedIndex).IsEqualTo(0);
        await Assert.That(state.Offset).IsEqualTo(0);
        await Assert.That(state.PositionText).IsEqualTo("0 / 0");
        await Assert.That(state.SelectedModel.HasNoValue).IsTrue();
    }

    [Test]
    public async Task SelectionAndScroll_ClampOffsetAcrossViewportAndPaging()
    {
        var models = new List<ModelPickerModel>(30);
        for (int i = 0; i < 30; i++)
        {
            models.Add(Row($"m{i:00}", "openrouter", $"Model {i:00}"));
        }

        var state = new ModelPickerCatalogState();
        state.Show(models, Providers);
        state.SetViewportRows(5);
        state.EnsureVisible();
        await Assert.That(state.Offset).IsEqualTo(0);
        await Assert.That(state.LastVisibleRows).IsEqualTo(5);
        await Assert.That(state.PositionText).IsEqualTo("1 / 30");

        state.MoveSelection(1);
        await Assert.That(state.SelectedIndex).IsEqualTo(1);
        await Assert.That(state.Offset).IsEqualTo(0);
        state.MoveSelection(-5);
        await Assert.That(state.SelectedIndex).IsEqualTo(0);

        state.MoveSelectionTo(6);
        state.EnsureVisible();
        await Assert.That(state.SelectedIndex).IsEqualTo(6);
        await Assert.That(state.Offset).IsEqualTo(2);

        state.MoveSelectionPage(1);
        await Assert.That(state.SelectedIndex).IsEqualTo(11);
        await Assert.That(state.Offset).IsEqualTo(7);
        state.MoveSelectionPage(-1);
        await Assert.That(state.SelectedIndex).IsEqualTo(6);
        await Assert.That(state.Offset).IsEqualTo(6);

        state.MoveSelectionTo(1000);
        await Assert.That(state.SelectedIndex).IsEqualTo(29);
        await Assert.That(state.Offset).IsEqualTo(25);
        await Assert.That(state.PositionText).IsEqualTo("30 / 30");
        state.MoveSelectionTo(-10);
        await Assert.That(state.SelectedIndex).IsEqualTo(0);
        await Assert.That(state.Offset).IsEqualTo(0);
        state.MoveSelection(1);
        await Assert.That(state.SelectedIndex).IsEqualTo(1);
        state.SetViewportRows(0);
        await Assert.That(state.LastVisibleRows).IsEqualTo(1);

        state.AppendQuery(new Rune('z'));
        await Assert.That(state.VisibleCount).IsEqualTo(0);
        await Assert.That(state.SelectedIndex).IsEqualTo(0);
        await Assert.That(state.Offset).IsEqualTo(0);
    }

    [Test]
    public async Task SelectionAndScroll_RailWrapsAndKeepsActiveEntryVisible()
    {
        ModelPickerProviderInfo[] providers =
        [
            new("p0", "P0"), new("p1", "P1"), new("p2", "P2"), new("p3", "P3"), new("p4", "P4"),
        ];
        ModelPickerModel[] models =
        [
            Row("m0", "p0"), Row("m1", "p1"), Row("m2", "p2"), Row("m3", "p3"), Row("m4", "p4"),
        ];

        var state = new ModelPickerCatalogState();
        state.Show(models, providers);
        await Assert.That(state.RailCount).IsEqualTo(8);
        await Assert.That(state.ActiveRailIndex).IsEqualTo(0);

        state.MoveRail(-1);
        await Assert.That(state.ActiveRailIndex).IsEqualTo(7);
        await Assert.That(state.Scope).IsEqualTo(ModelPickerScope.Provider);
        await Assert.That(state.ActiveProviderId).IsEqualTo("p4");
        state.EnsureRailVisible(3);
        await Assert.That(state.RailOffset).IsEqualTo(5);

        state.MoveRail(1);
        await Assert.That(state.ActiveRailIndex).IsEqualTo(0);
        await Assert.That(state.Scope).IsEqualTo(ModelPickerScope.All);
        state.EnsureRailVisible(3);
        await Assert.That(state.RailOffset).IsEqualTo(0);

        state.SelectRailAt(-1);
        state.SelectRailAt(99);
        await Assert.That(state.Scope).IsEqualTo(ModelPickerScope.All);
    }

    [Test]
    public async Task CommitSelected_ReturnsNoneWhenEmpty_AndSupportsRowIndexPick()
    {
        var state = new ModelPickerCatalogState();
        Maybe<ModelPickerModel> empty = state.CommitSelected();
        await Assert.That(empty.HasNoValue).IsTrue();

        state.Show(StateCatalog(), Providers);
        state.MoveSelection(1);
        Maybe<ModelPickerModel> chosen = state.CommitSelected();
        await Assert.That(chosen.HasValue).IsTrue();
        await Assert.That(chosen.Value.CanonicalId).IsEqualTo("openrouter/anthropic/claude-sonnet-4.5");
        await Assert.That(state.VisibleCount).IsEqualTo(0);
        await Assert.That(state.SelectedModel.HasNoValue).IsTrue();

        state.Show(StateCatalog(), Providers);
        Maybe<ModelPickerModel> row = state.CommitSelected(2);
        await Assert.That(row.HasValue).IsTrue();
        await Assert.That(row.Value.ModelId).IsEqualTo("meta-llama/llama-4-maverick:free");

        state.Show(StateCatalog(), Providers);
        state.SelectRailAt(1);
        await Assert.That(state.VisibleCount).IsEqualTo(3);
        await Assert.That(state.VisibleModels.All(static m => m.ProviderId == "openrouter")).IsTrue();
    }
}
