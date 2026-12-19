using Harbor.Abstractions.Env;
using Harbor.Application.Configuration;
using Harbor.Registries.Events;
using Harbor.Desktop.Abstractions.Configuration;
// #534: the two config STORES moved here from Harbor.Desktop.Abstractions (a
// published Presentation-labelled package). The ports and DTOs above are still
// the leaf's; only the persistence came down here.
using Harbor.Hosting.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using CSharpFunctionalExtensions;

namespace Harbor.Hosting;

// DI014/DI016: config is loaded synchronously at composition time by explicit
// construction — no temporary BuildServiceProvider anywhere in Hosting.
#pragma warning disable RS0030

internal static class ConfigurationModule
{
    /// <summary>
    ///     Loads CommonConfig and HarborConfig exactly once into the context,
    ///     registers the config stores, constructs the event bus explicitly
    ///     (middlewares from options), and applies HARBOR_MODEL env override.
    /// </summary>
    internal static HarborCompositionContext AddHarborConfiguration(
        this IServiceCollection services,
        HarborComposeOptions options)
    {
        var loggerFactory = options.BootstrapLoggerFactory?.Invoke()
            ?? LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Warning));
        var ctx = new HarborCompositionContext(options, loggerFactory);

        // ---- stores -------------------------------------------------------
        // Both stores must target the same file: options.ConfigPath when
        // supplied, otherwise <HarborDir>/config.json (which honors HARBOR_HOME
        // through the default HarborDir).
        string harborConfigPath = options.ConfigPath ?? Path.Combine(options.HarborDir, "config.json");
        services.AddSingleton<IConfigStore>(sp => new JsonConfigStore(
            harborConfigPath,
            logger: sp.GetRequiredService<ILogger<JsonConfigStore>>()));
        // #1615: the Permissions subdomain binds its own narrow seam
        // (IPermissionConfigStore) rather than the whole-config IConfigStore —
        // the adapter projects the permissions section down.
        services.AddSingleton<IPermissionConfigStore>(sp => new PermissionConfigStoreAdapter(
            sp.GetRequiredService<IConfigStore>()));
        if (options.RegisterCommonConfigStore)
        {
            services.AddSingleton<ICommonConfigStore>(sp => new JsonCommonConfigStore(
                new CommonConfig { ConfigDirectory = options.HarborDir },
                sp.GetRequiredService<ILogger<JsonCommonConfigStore>>()));
        }

        // ---- eager loads: exactly one read per file ------------------------
        // Scoped to options.HarborDir (NOT the process-wide ~/HarborHome) so
        // embedded hosts and tests get a hermetic config graph.
        var commonStore = new JsonCommonConfigStore(
            new CommonConfig { ConfigDirectory = options.HarborDir },
            loggerFactory.CreateLogger<JsonCommonConfigStore>());
        ctx.Common = LoadOrDefault(
            () => commonStore.LoadAsync().GetAwaiter().GetResult(),
            new CommonConfig(), "CommonConfig", ctx);

        var harborStore = new JsonConfigStore(
            harborConfigPath,
            loggerFactory.CreateLogger<JsonConfigStore>());
        ctx.Harbor = LoadOrDefault(
            () => harborStore.LoadAsync().GetAwaiter().GetResult(),
            new HarborConfig(), "HarborConfig", ctx);

        string? envModel = HarborEnv.Get(HarborEnv.Model);
        if (!string.IsNullOrEmpty(envModel))
        {
            // #2568: the property setter discarded TrySetModel's parse reason,
            // so a bad HARBOR_MODEL silently fell back to the loaded model. The
            // fallback stays the same; the refusal is now reported.
            var overrideResult = ctx.Harbor.TrySetModel(envModel);
            if (overrideResult.IsFailure)
            {
                loggerFactory.CreateLogger("Harbor.Hosting.ConfigurationModule").LogWarning(
                    "HARBOR_MODEL '{Model}' was rejected: {Reason}. Using the configured model instead.",
                    envModel, overrideResult.Error);
            }
        }

        // App hook (desktop overrides ctx.Common with its async-loaded instance).
        options.AfterConfiguration?.Invoke(ctx);

        // #63: single registration, AFTER the hook — the pre-hook AddSingleton
        // was a duplicate (harmless: last wins) that hid the override intent.
        // The value registered here is final, hook override included.
        services.AddSingleton(ctx.Common);

        // ---- event bus: constructed explicitly, registered as instance -----
        // #562: assigned through the set-once door, so a context that never ran
        // this module hands out a named error on read instead of a null bus.
        var middlewares = options.EventBusMiddlewares?.Invoke(loggerFactory) ?? Array.Empty<IEventBusMiddleware>();
        var eventBusLogger = loggerFactory.CreateLogger<InMemoryEventBus>();
        ctx.SetEventBus(options.EventBusScrollback is { } scrollback
            ? new InMemoryEventBus(eventBusLogger, maxScrollback: scrollback, middlewares.ToArray())
            : new InMemoryEventBus(eventBusLogger));

        return ctx;
    }

    /// <summary>
    ///     rop-final-mile L7 / §4.6: one load→warn→default shape for every
    ///     eager config store; the next store is a single call, not a copy of
    ///     the ten-line block.
    /// </summary>
    private static T LoadOrDefault<T>(Func<Result<T>> load, T fallback, string name, HarborCompositionContext ctx)
    {
        Result<T> result = load();
        if (result.IsFailure) // §4.6-ok: единственная проверка формы load→default.
            ConfigurationModuleLog.LoadFailedUsingDefaults(ctx.Logger, name, result.Error);
        return result.IsSuccess ? result.Value : fallback;
    }
}

/// <summary>
///     SG4: BCL <c>[LoggerMessage]</c> delegates for <see cref="ConfigurationModule" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class ConfigurationModuleLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Failed to load {Name}, using defaults: {Error}")]
    public static partial void LoadFailedUsingDefaults(ILogger logger, string name, string error);
}
