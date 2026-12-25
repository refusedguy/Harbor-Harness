using System.Reflection;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Providers;
using Harbor.Application.Configuration;
using Harbor.Providers.OpenAiCompatible;
using Harbor.Providers.OpenAiCompatible.Compat;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Harbor.Hosting;

/// <summary>
///     Json-provider discovery (providers/*.json): user config first, then
///     bundled directories, then embedded resources. Shared by CLI and desktop.
/// </summary>
internal static class JsonProviderDiscovery
{
    internal static IEnumerable<(string Name, string Content)> LoadEmbeddedProviders(
        Assembly? assembly = null,
        ISet<string>? skipIds = null)
    {
        IReadOnlyList<Assembly> assemblies = assembly is null ? EmbeddedProviderAssemblies() : new[] { assembly };
        var yielded = new HashSet<string>(StringComparer.Ordinal);
        foreach (Assembly candidate in assemblies)
        {
            foreach (string name in FilterEmbeddedProviderNames(candidate.GetManifestResourceNames(), skipIds))
            {
                string shortName = name.Substring(name.LastIndexOf("providers.", StringComparison.Ordinal) + "providers.".Length);
                if (!yielded.Add(shortName)) continue;
                using var stream = candidate.GetManifestResourceStream(name);
                if (stream is null) continue;
                using var reader = new StreamReader(stream);
                string content = reader.ReadToEnd();
                yield return (shortName, content);
            }
        }
    }

    /// <summary>
    ///     The assemblies that carry the <c>&lt;EmbedProviders&gt;</c> resource glob:
    ///     the entry assembly (the CLI embeds them itself) and the PolicyConfig
    ///     assembly whose <c>ProviderPresetCatalog</c> reads the same files, plus
    ///     Harbor.Hosting in case a host embeds them there. Searching only
    ///     Harbor.Hosting here was why a published binary without a sibling
    ///     <c>providers/</c> directory registered ollama alone.
    /// </summary>
    private static IReadOnlyList<Assembly> EmbeddedProviderAssemblies()
    {
        var assemblies = new List<Assembly>(3);
        var seen = new HashSet<Assembly>();
        void Add(Assembly? assembly)
        {
            if (assembly is not null && seen.Add(assembly))
                assemblies.Add(assembly);
        }

        Add(Assembly.GetEntryAssembly());
        Add(typeof(ProviderPresets).Assembly);
        Add(typeof(JsonProviderDiscovery).Assembly);
        return assemblies;
    }

    internal static IEnumerable<string> FilterEmbeddedProviderNames(
        IEnumerable<string> resourceNames,
        ISet<string>? skipIds)
    {
        foreach (string name in resourceNames)
        {
            if (!name.Contains("providers.", StringComparison.Ordinal)
                || !name.EndsWith(".json", StringComparison.Ordinal))
            {
                continue;
            }

            string shortName = name.Substring(name.LastIndexOf("providers.", StringComparison.Ordinal) + "providers.".Length);
            if (skipIds is not null
                && skipIds.Contains(Path.GetFileNameWithoutExtension(shortName)))
            {
                continue;
            }

            yield return name;
        }
    }

    /// <summary>
    ///     Enumerate every candidate providers directory in precedence order.
    ///     Delegates to <see cref="ProviderPresetCatalog" /> so provider
    ///     <i>registration</i> (here) and the onboarding preset catalog
    ///     (<see cref="ProviderPresets.All" />, #580) can never walk different sets
    ///     of directories — one walk, one precedence order.
    /// </summary>
    public static IEnumerable<string> FindProvidersDirectories() =>
        ProviderPresetCatalog.FindProvidersDirectories();

    /// <summary>
    ///     Load one provider config from the same sources this discovery walks:
    ///     user config first, then directories next to/above the app, then the
    ///     configs embedded in the entry assembly (a published single-file app
    ///     has no loose <c>providers/</c> directory). Native clients use this to
    ///     get the model list their own JSON declares instead of a second C#
    ///     copy that has to be synced by hand (#3801).
    /// </summary>
    public static Result<ProviderConfig> LoadProviderConfig(string id)
    {
        foreach (string dir in FindProvidersDirectories())
        {
            string candidate = Path.Combine(dir, id + ".json");
            if (!File.Exists(candidate)) continue;

            var loaded = ProviderConfig.LoadFromFile(candidate);
            if (loaded.IsSuccess && string.Equals(loaded.Value.Id, id, StringComparison.Ordinal))
                return loaded;
        }

        foreach ((string _, string content) in LoadEmbeddedProviders())
        {
            var loaded = ProviderConfig.LoadFromJson(content);
            if (loaded.IsSuccess && string.Equals(loaded.Value.Id, id, StringComparison.Ordinal))
                return loaded;
        }

        return Result.Failure<ProviderConfig>($"Provider config '{id}' was not found.");
    }

    /// <summary>
    ///     Desktop flavor: OpenAI-compatible providers only (apiType filter),
    ///     resolver + catalog injected by the app (async-loaded config).
    ///     Mirrors the former Avalonia ProviderRegistration.RegisterJsonProviders.
    /// </summary>
    /// <param name="pb">Registry builder the discovered providers are added to.</param>
    /// <param name="authResolver">Auth resolver (desktop flavor).</param>
    /// <param name="modelCatalog">Model catalog (desktop flavor).</param>
    /// <param name="httpClientFactory">
    ///     The client factory the discovered providers speak over (#1854). The
    ///     desktop flavor used to build one <see cref="HttpClient" /> per
    ///     discovered <c>providers/*.json</c> — a private connection pool each,
    ///     never disposed and never re-resolving DNS — while the CLI flavor
    ///     already took its clients from this factory. Same shape now, both
    ///     flavors.
    /// </param>
    /// <param name="loggerFactory">Logger factory.</param>
    public static void RegisterDesktopProviders(
        IProviderRegistryBuilder pb,
        Harbor.Abstractions.Providers.IAuthResolver authResolver,
        Harbor.Providers.OpenAiCompatible.IModelCatalog modelCatalog,
        IHttpClientFactory httpClientFactory,
        ILoggerFactory loggerFactory)
    {
        var seenIds = new HashSet<string>(StringComparer.Ordinal) { "ollama" };
        var logger = loggerFactory.CreateLogger(typeof(JsonProviderDiscovery).FullName ?? "JsonProviderDiscovery");

        foreach (string dir in FindProvidersDirectories())
        {
            if (!Directory.Exists(dir)) continue;
            foreach (string file in Directory.EnumerateFiles(dir, "*.json"))
            {
                try
                {
                    var result = Harbor.Providers.OpenAiCompatible.ProviderConfig.LoadFromFile(file);
                    if (result.IsFailure) // §4.6-ok: discovery-резильенс — skip-and-log, битый файл не валид discovery.
                    {
                        JsonProviderDiscoveryLog.SkippingProviderConfig(logger, file, result.Error);
                        continue;
                    }
                    #pragma warning disable CFE0001
                    // CFE0001 false positive. Baseline: the CFE0001 census in CfeValueBaselineTests.
                    // Guard upstream is an loop-continue guard.
                    var config = result.Value;
                    #pragma warning restore CFE0001
                    if (config.ApiType != "openai-compatible")
                    {
                        JsonProviderDiscoveryLog.SkippingNonCompatProvider(logger, config.Id, config.ApiType);
                        continue;
                    }
                    if (!seenIds.Add(config.Id))
                    {
                        JsonProviderDiscoveryLog.SkippingDuplicateProvider(logger, config.Id, file);
                        continue;
                    }

                    // #1854: the client comes from the factory, like every other
                    // provider client in the product (the CLI flavor below does
                    // the same). One handler per provider, pooled and rotated by
                    // the factory — instead of one private connection pool per
                    // providers/*.json file, each with its own DNS lifetime and
                    // no owner to dispose it. A deferred factory is not attached
                    // until the container exists, so that flavor mints the client
                    // on first resolution instead of here.
                    HttpClient? eagerHttp = httpClientFactory is DeferredHttpClientFactory
                        ? null
                        : CreateProviderClient(httpClientFactory, config.Id, config.Timeout);
                    // #195: configs are immutable — attach quirks via a sealed copy.
                    var configRef = config.WithQuirks(Harbor.Providers.OpenAiCompatible.Compat.ProviderCompatFlags.For(config.GetProviderId()));
                    pb.AddProvider(config.Id, () =>
                    {
                        HttpClient http = eagerHttp
                            ?? CreateProviderClient(httpClientFactory, config.Id, config.Timeout);
                        return new Harbor.Providers.OpenAiCompatible.OpenAiCompatibleLlmClient(
                            http, configRef, authResolver, modelCatalog,
                            loggerFactory.CreateLogger<Harbor.Providers.OpenAiCompatible.OpenAiCompatibleLlmClient>())
                            // #1502: transient-retry at the provider seam (preflight = first event).
                            .WithTransientRetry(loggerFactory);
                    });
                    JsonProviderDiscoveryLog.ProviderRegistered(logger, config.Id, file);
                }
                catch (Exception ex)
                {
                    JsonProviderDiscoveryLog.LoadProviderConfigFailed(logger, ex, file);
                }
            }
        }
    }

// NOTE: JSON-provider discovery is NOT gated behind HARBOR_WITH_ALL_PROVIDERS.
// providers/*.json ("no code" provider path, docs/EXAMPLES §9) and the embedded
// bundled configs must work in every CLI flavor, including HARBOR_MINIMAL —
// OpenAiCompatible is a baseline ProjectReference of Harbor.Hosting. Only the
// native Anthropic/OpenAI factories stay behind the flag. (CE-5 PTY-suite
// finding: plain slnx builds produced an app that registered ollama only,
// so every scenarios-2..8 test failed with "Provider 'mock' is not registered".)
public static void RegisterJsonProviders(
        IProviderRegistryBuilder builder,
        IHttpClientFactory httpClientFactory,
        ILoggerFactory loggerFactory,
        string cacheDir,
        AuthStore authStore)
    {
        IModelCatalog modelCatalog = httpClientFactory is DeferredHttpClientFactory deferred
            ? new DeferredModelCatalog(deferred, cacheDir, loggerFactory.CreateLogger<DynamicModelCatalog>())
            : new DynamicModelCatalog(
                httpClientFactory.CreateClient("providers"),
                cacheDir,
                loggerFactory.CreateLogger<DynamicModelCatalog>());
        var logger = loggerFactory.CreateLogger(typeof(JsonProviderDiscovery).FullName ?? "JsonProviderDiscovery");

        // Discover providers from EVERY candidate directory (user config first,
        // then bundled). Tracked-registered ids guard against duplicates.
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (string dir in FindProvidersDirectories())
        {
            if (!Directory.Exists(dir)) continue;
            foreach (string file in Directory.EnumerateFiles(dir, "*.json"))
                RegisterOne(file, builder, httpClientFactory, authStore, modelCatalog, loggerFactory, seenIds);
        }

        // Embedded providers — skip reading a resource whose id was already
        // discovered from a providers/ directory (the installed layout).
        foreach ((string name, string content) in LoadEmbeddedProviders(skipIds: seenIds))
        {
            try
            {
                string embeddedId = Path.GetFileNameWithoutExtension(name);
                if (seenIds.Contains(embeddedId))
                    continue;

                var loaded = ProviderConfig.LoadFromJson(content);
                if (loaded.IsFailure)
                {
                    JsonProviderDiscoveryLog.EmbeddedProviderConfigInvalid(logger, name, loaded.Error);
                    continue;
                }

                #pragma warning disable CFE0001
                // CFE0001 false positive. Baseline: the CFE0001 census in CfeValueBaselineTests.
                // Guard upstream is an loop-continue guard.
                var config = loaded.Value;
                #pragma warning restore CFE0001
                if (config is null || string.IsNullOrEmpty(config.Id)) continue;
                if (config.Id is "anthropic" or "openai" or "ollama") continue;
                if (!seenIds.Add(config.Id)) continue;

                // §OOP-002 (RESOLVED): attach provider-specific compat flags
                // (Strategy pattern) so the client can apply them without hardcoding
                // provider ids. #195: via a sealed copy — configs are immutable.
                ProviderConfig sealedConfig = config.WithQuirks(ProviderCompatFlags.For(config.GetProviderId()));
                string providerId = sealedConfig.Id;
                builder.AddProvider(providerId, () =>
                {
                    // The registry wraps this factory in Lazy<T>, so the HTTP
                    // client is minted once and only when the provider is used.
                    HttpClient http = httpClientFactory.CreateClient($"provider:{providerId}");
                    http.Timeout = TimeSpan.FromSeconds(sealedConfig.Timeout);
                    return new OpenAiCompatibleLlmClient(
                        http, sealedConfig,
                        new ConfigAuthResolver(authStore, providerId),
                        modelCatalog,
                        loggerFactory.CreateLogger<OpenAiCompatibleLlmClient>())
                        // #1502: transient-retry at the provider seam (preflight = first event).
                        .WithTransientRetry(loggerFactory);
                });
            }
            catch (Exception ex)
            {
                JsonProviderDiscoveryLog.EmbeddedProviderLoadFailed(logger, ex, name);
            }
        }
    }

    private static HttpClient CreateProviderClient(IHttpClientFactory factory, string providerId, int timeoutSeconds)
    {
        HttpClient http = factory.CreateClient($"provider:{providerId}");
        http.Timeout = TimeSpan.FromSeconds(timeoutSeconds);
        return http;
    }

    private static void RegisterOne(
        string file, IProviderRegistryBuilder builder,
        IHttpClientFactory httpClientFactory, AuthStore authStore,
        IModelCatalog modelCatalog, ILoggerFactory loggerFactory,
        HashSet<string> seenIds)
    {
        var logger = loggerFactory.CreateLogger(typeof(JsonProviderDiscovery).FullName ?? "JsonProviderDiscovery");
        try
        {
            var config = ProviderConfig.LoadFromFile(file);
            if (config.IsFailure)
            {
                // §4.6-ok: skip-and-log discovery. A broken config is not a
                // crash, but the reason it vanished must reach the log.
                JsonProviderDiscoveryLog.SkippingProviderConfig(logger, file, config.Error);
                return;
            }
            var loaded = config.Value;
            if (loaded.Id is "anthropic" or "openai" or "ollama") return;
            if (!seenIds.Add(loaded.Id)) return;

            // #195: configs are immutable — attach quirks via a sealed copy.
            var sealedConfig = loaded.WithQuirks(ProviderCompatFlags.For(loaded.GetProviderId()));
            builder.AddProvider(sealedConfig.Id, () =>
            {
                // One client per provider, built on first use (ProviderRegistry
                // holds the factory in Lazy<T>), not for every provider at boot.
                HttpClient http = CreateProviderClient(httpClientFactory, sealedConfig.Id, sealedConfig.Timeout);
                return new OpenAiCompatibleLlmClient(
                    http, sealedConfig,
                    new ConfigAuthResolver(authStore, sealedConfig.Id),
                    modelCatalog,
                    loggerFactory.CreateLogger<OpenAiCompatibleLlmClient>())
                    // #1502: transient-retry at the provider seam (preflight = first event).
                    .WithTransientRetry(loggerFactory);
            });
        }
        catch (Exception ex)
        {
            JsonProviderDiscoveryLog.LoadProviderConfigFailed(logger, ex, file);
        }
    }
}

/// <summary>
///     Model catalogue that creates its HTTP client on first use, after the
///     host container has attached the deferred factory. The explicit-factory
///     path keeps the eager client; a headless/default composition pays no
///     provider client until a model list is actually requested.
/// </summary>
internal sealed class DeferredModelCatalog(
    DeferredHttpClientFactory factory,
    string cacheDir,
    ILogger<DynamicModelCatalog> logger) : IModelCatalog
{
    private readonly Lazy<DynamicModelCatalog> _inner = new(
        () => new DynamicModelCatalog(factory.CreateClient("providers"), cacheDir, logger),
        LazyThreadSafetyMode.ExecutionAndPublication);

    public Task<Result<IReadOnlyList<ModelInfo>>> GetModelsAsync(
        ProviderConfig config,
        CancellationToken ct = default) => _inner.Value.GetModelsAsync(config, ct);
}

/// <summary>
///     SG4: BCL <c>[LoggerMessage]</c> delegates for <see cref="JsonProviderDiscovery" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class JsonProviderDiscoveryLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Skipping provider config '{File}': {Error}")]
    public static partial void SkippingProviderConfig(ILogger logger, string file, string error);

    [LoggerMessage(EventId = 2, Level = LogLevel.Debug, Message = "Skipping provider '{Id}' (apiType={Type}, not openai-compatible)")]
    public static partial void SkippingNonCompatProvider(ILogger logger, string id, string type);

    [LoggerMessage(EventId = 3, Level = LogLevel.Debug, Message = "Skipping duplicate provider '{Id}' from '{File}'")]
    public static partial void SkippingDuplicateProvider(ILogger logger, string id, string file);

    [LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "Registered OpenAI-compatible provider '{Id}' from '{File}'")]
    public static partial void ProviderRegistered(ILogger logger, string id, string file);

    [LoggerMessage(EventId = 5, Level = LogLevel.Error, Message = "Failed to load provider config '{File}'")]
    public static partial void LoadProviderConfigFailed(ILogger logger, Exception ex, string file);

    [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "Skipping embedded provider '{Name}': {Error}")]
    public static partial void EmbeddedProviderConfigInvalid(ILogger logger, string name, string error);

    [LoggerMessage(EventId = 7, Level = LogLevel.Error, Message = "Failed to load embedded provider '{Name}'")]
    public static partial void EmbeddedProviderLoadFailed(ILogger logger, Exception ex, string name);
}
