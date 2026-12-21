using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Application.Configuration;
using Harbor.Providers.Ollama;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Harbor.Registries.Providers;
#if HARBOR_WITH_ALL_PROVIDERS
using Harbor.Abstractions.Models;
using Harbor.Providers.Anthropic;
using Harbor.Providers.Internal;
using Harbor.Providers.OpenAI;
#endif

namespace Harbor.Hosting;

// Provider factories shared by every app. Auth resolution goes through
// ConfigAuthResolver (AuthStore-backed) — Avalonia swaps the resolver via its
// own auth path before these factories are used.

internal sealed record ProviderRegistryCreation(
    ProviderRegistry Registry,
    DeferredHttpClientFactory? DeferredHttpClientFactory);

internal static class ProviderFactories
{
    internal static ProviderRegistryCreation CreateProviderRegistry(
        HarborCompositionContext ctx,
        IServiceCollection services)
    {
        // The CLI flavor takes its provider clients from the factory; the desktop
        // flavor takes the clients of the providers it discovers in
        // providers/*.json from the same factory (#1854 — the desktop flavor used
        // to build one client per discovered file, each with a private connection
        // pool and no owner). Ollama is the one exception in the desktop flavor:
        // it owns a single process-wide client (see below).
        //
        // A caller-provided factory instance (desktop hosts and tests register
        // one before AddHarbor) is used directly. Otherwise the handle resolves
        // the host's own IHttpClientFactory once the container exists; no
        // temporary ServiceProvider is built here.
        IHttpClientFactory? explicitFactory = FindExplicitHttpClientFactory(services);
        DeferredHttpClientFactory? deferredFactory = null;
        IHttpClientFactory httpFactory;
        if (explicitFactory is not null)
        {
            httpFactory = explicitFactory;
        }
        else
        {
            deferredFactory = new DeferredHttpClientFactory();
            httpFactory = deferredFactory;
        }
        // Resolve OLLAMA_HOST once for both flavors. The client builds absolute
        // URLs from OllamaConfig.BaseUrl, so passing the snapshotted host into
        // the factory is what makes the setting effective (HC-40).
        string ollamaHost = Environment.GetEnvironmentVariable("OLLAMA_HOST") ?? "http://localhost:11434";

        AuthStore? cliAuthStore = null;
        IAuthResolver? keyResolver;
        if (ctx.Options.Providers == HarborProviderFlavor.Desktop)
        {
            keyResolver = ctx.Options.DesktopAuthResolver;
        }
        else
        {
            AuthStore store = CreateAuthStore(ctx, services);
            cliAuthStore = store;
            keyResolver = new ConfigAuthResolver(store, string.Empty);
        }

        Func<ProviderId, CancellationToken, Task<bool>>? providerConfigured = null;
        if (keyResolver is not null)
        {
            IAuthResolver configuredResolver = keyResolver;
            providerConfigured = (providerId, ct) =>
                IsProviderConfiguredAsync(configuredResolver, providerId, ct);
        }

        var registry = new ProviderRegistry(
            ctx.LoggerFactory.CreateLogger<ProviderRegistry>(),
            isProviderConfigured: providerConfigured);
        var pb = new ProviderRegistryBuilder(registry, ctx.LoggerFactory);

        if (ctx.Options.Providers == HarborProviderFlavor.Desktop)
        {
            // Ollama talks to a local daemon: ONE client for the whole process,
            // built HERE so the source handed to the factory only ever RETURNS
            // it. A client created inside that source would be minted per call —
            // a private connection pool per call, with its own DNS lifetime and
            // nobody to dispose it (#1854; the rule that forbids the shape is
            // HttpClientReuseRules in the architecture tests).
            var ollamaHttp = new HttpClient
            {
                BaseAddress = new Uri(ollamaHost),
                Timeout = TimeSpan.FromSeconds(10)
            };
            pb.AddProvider(new OllamaProviderFactory(() => ollamaHttp, ollamaHost));
            if (ctx.Options.DesktopAuthResolver is not null && ctx.Options.DesktopModelCatalog is not null)
            {
                JsonProviderDiscovery.RegisterDesktopProviders(
                    pb, ctx.Options.DesktopAuthResolver, ctx.Options.DesktopModelCatalog, httpFactory, ctx.LoggerFactory);
            }
        }
        else
        {
            // CLI flavor needs IHttpClientFactory named clients + AuthStore.
            AuthStore authStore = cliAuthStore
                ?? throw new InvalidOperationException("CLI provider composition requires AuthStore.");
            string cacheDir = Path.Combine(ctx.Options.HarborDir, "cache", "providers");

            // The ollama client comes from the factory's named "ollama" client:
            // the handler is pooled and rotated by the factory, and a client is
            // minted per call — which is what the factory is for. The resolved
            // host rides in OllamaConfig so CLI and desktop target the same daemon.
            pb.AddProvider(new OllamaProviderFactory(() => httpFactory.CreateClient("ollama"), ollamaHost));

            // JSON discovery runs in every CLI flavor (see JsonProviderDiscovery
            // NOTE) — providers/*.json is the documented "no code" provider path.
            JsonProviderDiscovery.RegisterJsonProviders(pb, httpFactory, loggerFactory: ctx.LoggerFactory, cacheDir, authStore);

#if HARBOR_WITH_ALL_PROVIDERS
            // #3801: the native client's catalogue is the model list from
            // providers/anthropic.json, loaded once here and handed to every
            // client the factory mints. No C# copy of that list remains.
            pb.AddProvider(new AnthropicProviderFactory(
                httpFactory, authStore, LoadNativeModelCatalog("anthropic", ctx.LoggerFactory)));
            pb.AddProvider(new OpenAiProviderFactory(httpFactory, authStore));
#endif
        }

        registry.Freeze();
        ctx.Options.StartupCheckpoint?.Invoke("provider-discovery");
        ProviderFactoriesLog.ProvidersRegistered(ctx.Logger, registry.GetRegisteredProviderIds().Count);
        return new ProviderRegistryCreation(registry, deferredFactory);
    }

    private static IHttpClientFactory? FindExplicitHttpClientFactory(IServiceCollection services)
    {
        for (int i = services.Count - 1; i >= 0; i--)
        {
            ServiceDescriptor descriptor = services[i];
            if (descriptor.ServiceType != typeof(IHttpClientFactory))
                continue;
            return descriptor.ImplementationInstance as IHttpClientFactory;
        }

        return null;
    }

    private static AuthStore CreateAuthStore(HarborCompositionContext ctx, IServiceCollection services)
    {
        IConfigStore? configStore = null;
        for (int i = services.Count - 1; i >= 0; i--)
        {
            ServiceDescriptor descriptor = services[i];
            if (descriptor.ServiceType != typeof(IConfigStore))
                continue;
            configStore = descriptor.ImplementationInstance as IConfigStore;
            break;
        }

        configStore ??= new JsonConfigStore(
            ctx.Options.ConfigPath ?? Path.Combine(ctx.Options.HarborDir, "config.json"),
            ctx.LoggerFactory.CreateLogger<JsonConfigStore>());
        return new AuthStore(configStore, ctx.LoggerFactory.CreateLogger<AuthStore>());
    }

    private static async Task<bool> IsProviderConfiguredAsync(
        IAuthResolver resolver,
        ProviderId providerId,
        CancellationToken ct)
    {
        ProviderPresets.Preset? preset = ProviderPresets.Find(providerId.Value);
        if (preset is { RequiresApiKey: false })
            return true;

        var key = await resolver.ResolveApiKeyAsync(providerId.Value, ct).ConfigureAwait(false);
        return key.IsSuccess;
    }

#if HARBOR_WITH_ALL_PROVIDERS
    /// <summary>
    ///     Build the catalogue a native provider answers <c>GetModelsAsync</c>
    ///     with, from the same <c>providers/&lt;id&gt;.json</c> JSON discovery
    ///     reads (#3801). A config that cannot be loaded is logged and yields an
    ///     empty catalogue: a broken JSON must not stop the provider from
    ///     registering, but it must also never be papered over with a hardcoded
    ///     C# model list.
    /// </summary>
    private static ConfiguredModelCatalog LoadNativeModelCatalog(string id, ILoggerFactory loggerFactory)
    {
        var config = JsonProviderDiscovery.LoadProviderConfig(id);
        if (config.IsFailure)
        {
            ProviderFactoriesLog.NativeCatalogUnavailable(
                loggerFactory.CreateLogger(typeof(ProviderFactories)), id, config.Error);
            return new ConfiguredModelCatalog(Array.Empty<ModelInfo>());
        }

        return new ConfiguredModelCatalog(config.Value.Models ?? Array.Empty<ModelInfo>());
    }
#endif
}

/// <summary>
///     Ollama — one factory for both flavors (#1501).
/// </summary>
/// <remarks>
///     <para>
///         The two flavors differ in ONE thing: where the HTTP client comes
///         from. The CLI flavor takes the named "ollama" client from
///         <see cref="IHttpClientFactory" /> (the handler is pooled and rotated
///         by the factory); the desktop flavor owns one process-wide client
///         built from OLLAMA_HOST. Everything else — the provider id, the
///         config, the retry seam — is the same, so the client SOURCE is the
///         parameter and the flavor choice stops being spread over two classes
///         that both claimed the same provider id.
///     </para>
///     <para>
///         The source is asked for a client once per
///         <see cref="CreateClient" /> call, and it must RETURN a client, never
///         build one: a delegate that creates a client is invoked per call, so
///         it would mint a client — and a private connection pool — per call
///         (#1854; the rule that forbids the shape is HttpClientReuseRules in
///         the architecture tests).
///     </para>
/// </remarks>
internal sealed class OllamaProviderFactory : IProviderFactory
{
    private readonly Func<HttpClient> _httpClientSource;
    private readonly string? _baseUrl;

    public OllamaProviderFactory(Func<HttpClient> httpClientSource)
        : this(httpClientSource, baseUrl: null)
    {
    }

    public OllamaProviderFactory(Func<HttpClient> httpClientSource, string? baseUrl)
    {
        _httpClientSource = httpClientSource;
        _baseUrl = baseUrl;
    }

    public ProviderId ProviderId => ProviderId.Create("ollama");

    // #1502: transient-retry at the provider seam (preflight = first event).
    public ILlmClient CreateClient(ILoggerFactory loggerFactory)
    {
        OllamaConfig config = _baseUrl is null ? new OllamaConfig() : new OllamaConfig { BaseUrl = _baseUrl };
        return new OllamaLlmClient(
            _httpClientSource(),
            config,
            loggerFactory.CreateLogger<OllamaLlmClient>()).WithTransientRetry(loggerFactory);
    }
}

#if HARBOR_WITH_ALL_PROVIDERS
/// <summary>
///     #1500: one factory for every native provider whose client has the
///     shared <c>(HttpClient, TConfig, IAuthResolver, ILogger&lt;TClient&gt;)</c>
///     shape. The HTTP client, config, auth resolver, logger and retry
///     decoration are wired here; a concrete factory only names its id,
///     client type, config type and constructor delegate.
/// </summary>
internal abstract class ParameterizedProviderFactory<TClient, TConfig> : IProviderFactory
    where TClient : class, ILlmClient
    where TConfig : new()
{
    private readonly string _providerId;
    private readonly IHttpClientFactory _httpFactory;
    private readonly AuthStore _authStore;
    private readonly Func<HttpClient, TConfig, IAuthResolver, ILogger<TClient>, TClient> _clientFactory;

    protected ParameterizedProviderFactory(
        string providerId,
        IHttpClientFactory httpFactory,
        AuthStore authStore,
        Func<HttpClient, TConfig, IAuthResolver, ILogger<TClient>, TClient> clientFactory)
    {
        _providerId = providerId;
        _httpFactory = httpFactory;
        _authStore = authStore;
        _clientFactory = clientFactory;
    }

    public ProviderId ProviderId => ProviderId.Create(_providerId);

    public ILlmClient CreateClient(ILoggerFactory loggerFactory) => _clientFactory(
        _httpFactory.CreateClient(_providerId),
        new TConfig(),
        new ConfigAuthResolver(_authStore, _providerId),
        loggerFactory.CreateLogger<TClient>())
        // #1502: transient-retry at the provider seam (preflight = first event).
        .WithTransientRetry(loggerFactory);
}

internal sealed class AnthropicProviderFactory : ParameterizedProviderFactory<AnthropicLlmClient, AnthropicConfig>
{
    public AnthropicProviderFactory(IHttpClientFactory httpFactory, AuthStore authStore, ConfiguredModelCatalog modelCatalog)
        : base("anthropic", httpFactory, authStore,
            (http, config, auth, logger) => new AnthropicLlmClient(http, config, auth, modelCatalog, logger))
    {
    }
}

internal sealed class OpenAiProviderFactory : ParameterizedProviderFactory<OpenAILlmClient, OpenAIConfig>
{
    public OpenAiProviderFactory(IHttpClientFactory httpFactory, AuthStore authStore)
        : base("openai", httpFactory, authStore,
            static (http, config, auth, logger) => new OpenAILlmClient(http, config, auth, logger))
    {
    }
}
#endif

/// <summary>
///     SG4: BCL <c>[LoggerMessage]</c> delegates for <see cref="ProviderFactories" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class ProviderFactoriesLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Registered providers: {Count}")]
    public static partial void ProvidersRegistered(ILogger logger, int count);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Native provider '{Provider}' model catalog unavailable: {Error}")]
    public static partial void NativeCatalogUnavailable(ILogger logger, string provider, string error);
}
