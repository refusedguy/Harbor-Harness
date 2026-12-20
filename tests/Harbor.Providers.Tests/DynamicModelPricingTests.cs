using System.Net;
using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Providers.OpenAiCompatible;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Providers.Tests;

/// <summary>
///     Dynamic model catalogs carry per-token pricing from providers such as
///     OpenRouter. The catalog converts it to per-million rates instead of
///     leaving every dynamic model permanently unpriced.
/// </summary>
public class DynamicModelPricingTests
{
    private static string NewCacheDir() =>
        Path.Combine(Path.GetTempPath(), $"harbor-pricing-{Guid.NewGuid():N}");

    private static async Task<Result<IReadOnlyList<ModelInfo>>> FetchModels(string json, ProviderConfig config)
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        });
        var http = new HttpClient(handler);
        string cacheDir = NewCacheDir();
        try
        {
            var catalog = new DynamicModelCatalog(http, cacheDir, NullLogger<DynamicModelCatalog>.Instance);
            return await catalog.GetModelsAsync(config);
        }
        finally
        {
            if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, true);
        }
    }

    private static ProviderConfig OpenRouterConfig() => new()
    {
        Id = "openrouter",
        DisplayName = "OpenRouter",
        BaseUrl = "https://openrouter.ai/api/v1",
        ModelsUrl = "https://openrouter.ai/api/v1/models",
        ModelsPath = "data"
    };

    [Test]
    public async Task GetModelsAsync_ParsesOpenRouterPricingPerMillion()
    {
        var result = await FetchModels(
            """
            {
              "data": [
                {
                  "id": "anthropic/claude-3.5-sonnet",
                  "name": "Claude 3.5 Sonnet",
                  "context_length": 200000,
                  "pricing": {
                    "prompt": "0.000003",
                    "completion": "0.000015",
                    "input_cache_read": "0.0000003",
                    "input_cache_write": "0.00000375"
                  }
                }
              ]
            }
            """,
            OpenRouterConfig());

        await Assert.That(result).IsSuccessful();
        Pricing pricing = result.Value[0].Pricing;
        await Assert.That(pricing.InputPerMillion).IsEqualTo(3m);
        await Assert.That(pricing.OutputPerMillion).IsEqualTo(15m);
        await Assert.That(pricing.CacheReadPerMillion).IsEqualTo(0.3m);
        await Assert.That(pricing.CacheWritePerMillion).IsEqualTo(3.75m);
        await Assert.That(pricing.IsUnknown).IsFalse();
    }

    [Test]
    public async Task GetModelsAsync_MissingPricing_StaysUnknown()
    {
        var result = await FetchModels(
            """
            {
              "data": [
                { "id": "unpriced", "name": "Unpriced", "context_length": 32000 }
              ]
            }
            """,
            OpenRouterConfig());

        await Assert.That(result).IsSuccessful();
        await Assert.That(result.Value[0].Pricing).IsEqualTo(Pricing.Unknown);
    }

    [Test]
    public async Task GetModelsAsync_ModelMappingPricing_ReadsCustomPaths()
    {
        var config = new ProviderConfig
        {
            Id = "custom",
            DisplayName = "Custom",
            BaseUrl = "https://api.example.com",
            ModelsUrl = "https://api.example.com/models",
            ModelsPath = "data",
            ModelMapping = new ModelMapping
            {
                Pricing = new Dictionary<string, string>
                {
                    ["input"] = "cost.in",
                    ["output"] = "cost.out"
                }
            }
        };

        var result = await FetchModels(
            """
            {
              "data": [
                {
                  "id": "m1",
                  "name": "M1",
                  "cost": { "in": "0.000001", "out": "0.000002" }
                }
              ]
            }
            """,
            config);

        await Assert.That(result).IsSuccessful();
        Pricing pricing = result.Value[0].Pricing;
        await Assert.That(pricing.InputPerMillion).IsEqualTo(1m);
        await Assert.That(pricing.OutputPerMillion).IsEqualTo(2m);
    }

    [Test]
    public async Task GetModelsAsync_NegativePricing_StaysUnknown()
    {
        var result = await FetchModels(
            """
            {
              "data": [
                {
                  "id": "variable",
                  "name": "Variable",
                  "pricing": { "prompt": "-1", "completion": "0" }
                }
              ]
            }
            """,
            OpenRouterConfig());

        await Assert.That(result).IsSuccessful();
        await Assert.That(result.Value[0].Pricing.IsUnknown).IsTrue();
    }
}
