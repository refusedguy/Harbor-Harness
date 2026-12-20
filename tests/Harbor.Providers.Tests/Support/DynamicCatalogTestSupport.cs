using System.Net;
using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Providers.OpenAiCompatible;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Providers.Tests;

internal static class DynamicCatalogTestSupport
{
    internal static string NewCacheDir() =>
        Path.Combine(Path.GetTempPath(), $"harbor-catalog-{Guid.NewGuid():N}");

    internal static async Task<Result<IReadOnlyList<ModelInfo>>> FetchModels(string json, ProviderConfig config)
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        });
        using var http = new HttpClient(handler);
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
}
