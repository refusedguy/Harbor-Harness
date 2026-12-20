using System.Net;
using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Application.Configuration;
using Harbor.Providers.OpenAiCompatible;
using Harbor.TestKit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Hosting.Tests;

/// <summary>
///     Startup must not mint HTTP clients or request model catalogs for
///     providers the active model does not use. The active provider is still
///     fetched lazily when its catalog is needed, and an explicit request for
///     another provider still reaches that provider.
/// </summary>
[NotInParallel("hosting")]
public class LazyProviderDiscoveryTests
{
    [Test]
    public async Task JsonDiscovery_DefersProviderHttpClientsUntilTheProviderIsResolved()
    {
        var handler = new StubHttpMessageHandler(_ => ModelsResponse());
        var factory = new HandlerHttpClientFactory(handler);
        var builder = new CapturingBuilder();
        var authStore = new AuthStore(new JsonConfigStore(
            Path.Combine(Path.GetTempPath(), $"harbor-lazy-auth-{Guid.NewGuid():N}.json")));
        string cacheDir = Path.Combine(Path.GetTempPath(), $"harbor-lazy-cache-{Guid.NewGuid():N}");

        JsonProviderDiscovery.RegisterJsonProviders(
            builder,
            factory,
            NullLoggerFactory.Instance,
            cacheDir,
            authStore);

        await Assert.That(builder.Factories.Keys)
            .Contains("openrouter");
        await Assert.That(factory.Names.Any(name => name.StartsWith("provider:", StringComparison.Ordinal)))
            .IsFalse()
            .Because("provider discovery registers factories; it must not create an HTTP client for every provider at startup");
        await Assert.That(handler.Calls).IsEqualTo(0);

        ILlmClient client = builder.Factories["openrouter"]();

        await Assert.That(client.ProviderId.Value).IsEqualTo("openrouter");
        await Assert.That(factory.Names.Contains("provider:openrouter")).IsTrue()
            .Because("resolving the active provider mints its client lazily");
        await Assert.That(factory.Names.Count(name => name.StartsWith("provider:", StringComparison.Ordinal)))
            .IsEqualTo(1);
        await Assert.That(handler.Calls).IsEqualTo(0)
            .Because("creating a provider client must not issue a model-catalog request");
    }

    [Test]
    public async Task StartupWithActiveOpenRouter_DoesNotContactAnyProviderCatalog()
    {
        string harborDir = Path.Combine(Path.GetTempPath(), $"harbor-lazy-startup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(harborDir);
        var handler = new StubHttpMessageHandler(_ => ModelsResponse());
        var factory = new HandlerHttpClientFactory(handler);
        try
        {
            var services = new ServiceCollection();
            services.AddSingleton<IHttpClientFactory>(factory);
            Result modelSet = Result.Failure("not configured");
            services.AddHarbor(new HarborComposeOptions
            {
                HarborDir = harborDir,
                ConfigPath = Path.Combine(harborDir, "config.json"),
                DefaultStorageBackend = "memory",
                DefaultTuiRenderer = "plain",
                AfterConfiguration = ctx =>
                {
                    modelSet = ctx.Harbor.TrySetModel("openrouter/test-model");
                },
            });

            using ServiceProvider sp = services.BuildServiceProvider();

            await Assert.That(modelSet.IsSuccess).IsTrue();
            await Assert.That(factory.Names).Contains("providers")
                .Because("the fake IHttpClientFactory must be the one the composed host resolves");
            await Assert.That(handler.Calls).IsEqualTo(0)
                .Because("building the host with an active openrouter model must not fetch any model catalog");
            await Assert.That(factory.Names.Any(name => name.StartsWith("provider:", StringComparison.Ordinal)))
                .IsFalse()
                .Because("no provider HTTP client is minted during startup");

            IProviderRegistry registry = sp.GetRequiredService<IProviderRegistry>();
            Result<IReadOnlyList<ModelInfo>> openRouter = await registry.GetModelsCachedAsync(
                ProviderId.Create("openrouter"));
            await Assert.That(openRouter.IsSuccess).IsTrue();
            await Assert.That(handler.Calls).IsEqualTo(1);
            await Assert.That(handler.CapturedRequests[0].RequestUri!.Host).IsEqualTo("openrouter.ai");
            await Assert.That(factory.Names.Contains("provider:openrouter")).IsTrue();
            await Assert.That(factory.Names.Any(name => name.Contains("kilocode", StringComparison.Ordinal)))
                .IsFalse();

            Result<IReadOnlyList<ModelInfo>> kilo = await registry.GetModelsCachedAsync(
                ProviderId.Create("kilocode"));
            await Assert.That(kilo.IsSuccess).IsTrue();
            await Assert.That(handler.Calls).IsEqualTo(2)
                .Because("an explicit catalog request for another provider still fetches lazily");
            await Assert.That(handler.CapturedRequests[1].RequestUri!.Host).IsEqualTo("api.kilo.ai");
        }
        finally
        {
            if (Directory.Exists(harborDir))
            {
                Directory.Delete(harborDir, recursive: true);
            }
        }
    }

    private static HttpResponseMessage ModelsResponse()
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"data":[{"id":"test-model","name":"test-model","context_length":8192}]}""",
                Encoding.UTF8,
                "application/json"),
        };
        return response;
    }

    private sealed class HandlerHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public List<string> Names { get; } = new();

        public HttpClient CreateClient(string name)
        {
            Names.Add(name);
            return new HttpClient(handler, disposeHandler: false);
        }
    }

    private sealed class CapturingBuilder : IProviderRegistryBuilder
    {
        public Dictionary<string, Func<ILlmClient>> Factories { get; } = new(StringComparer.Ordinal);

        public void AddProvider(Func<ILlmClient> factory)
        {
            ILlmClient client = factory();
            Factories[client.ProviderId.Value] = factory;
        }

        public void AddProvider(ProviderId providerId, Func<ILlmClient> factory) =>
            Factories[providerId.Value] = factory;

        public void AddProvider(string providerId, Func<ILlmClient> factory) =>
            Factories[providerId] = factory;

        public void AddProvider(IProviderFactory factory) =>
            Factories[factory.ProviderId.Value] = () => factory.CreateClient(NullLoggerFactory.Instance);
    }
}
