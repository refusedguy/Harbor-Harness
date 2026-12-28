using Harbor.Abstractions.Models;
using Harbor.Application.Models;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.App.Cli.Tests;

public class ModelCatalogDisplayTests
{
    private static ModelInfo Model(
        string id,
        string provider,
        decimal input,
        decimal output,
        int context = 128_000) =>
        new(id, provider, id, context, 4096, false, false, true, new Pricing(input, output), "openai");

    [Test]
    public async Task Project_FormatsPublishedRatesAndMarksFreeModels()
    {
        ModelCatalogDisplayRow paid = ModelCatalogDisplay.Project(
            Model("claude", "anthropic", 3m, 15m, 200_000), isLocalProvider: false);
        ModelCatalogDisplayRow zero = ModelCatalogDisplay.Project(
            Model("zero", "openrouter", 0m, 0m, 1_040_000), isLocalProvider: false);
        ModelCatalogDisplayRow suffix = ModelCatalogDisplay.Project(
            Model("meta/llama:free", "openrouter", 2m, 4m), isLocalProvider: false);
        ModelCatalogDisplayRow local = ModelCatalogDisplay.Project(
            Model("llama3.2", "ollama", 1m, 2m), isLocalProvider: true);
        ModelCatalogDisplayRow small = ModelCatalogDisplay.Project(
            Model("deepseek", "deepseek", 0.14m, 0.28m), isLocalProvider: false);

        await Assert.That(paid.IsFree).IsFalse();
        await Assert.That(paid.PriceText).IsEqualTo("$3.00 / $15.00");
        await Assert.That(paid.ContextWindow).IsEqualTo(200_000);
        await Assert.That(zero.IsFree).IsTrue();
        await Assert.That(zero.PriceText).IsEqualTo("$0.00 / $0.00");
        await Assert.That(suffix.IsFree).IsTrue();
        await Assert.That(suffix.PriceText).IsEqualTo("$0.00 / $0.00");
        await Assert.That(local.IsFree).IsTrue();
        await Assert.That(local.PriceText).IsEqualTo("$0.00 / $0.00");
        await Assert.That(local.IsLocalProvider).IsTrue();
        await Assert.That(small.IsFree).IsFalse();
        await Assert.That(small.PriceText).IsEqualTo("$0.14 / $0.28");
    }

    [Test]
    public async Task Project_PreservesCatalogueIdentityAndDisplayName()
    {
        var source = new ModelInfo(
            "tencent/hy3:free", "kilocode", "Hy3 Free", 256_000, 4096, false, false, true, new Pricing(0m, 0m), "openai");

        ModelCatalogDisplayRow row = ModelCatalogDisplay.Project(source, isLocalProvider: false);

        await Assert.That(row.ModelId).IsEqualTo("tencent/hy3:free");
        await Assert.That(row.ProviderId).IsEqualTo("kilocode");
        await Assert.That(row.DisplayName).IsEqualTo("Hy3 Free");
        await Assert.That(row.ContextWindow).IsEqualTo(256_000);
    }
}
