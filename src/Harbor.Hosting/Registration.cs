using Harbor.Ui.App.Client;
using Microsoft.Extensions.DependencyInjection;
namespace Harbor.Hosting;

/// <summary>
///     ЕДИНСТВЕННАЯ точка сборки DI-графа Harbor. Приложения не содержат
///     регистраций: они вызывают AddHarbor и передают специфику через
///     HarborComposeOptions. Порядок вызовов фиксирован (di-design §3.5):
///     конфигурация → ядро → реестры (+плагины, Freeze до публикации) →
///     intelligence → http-clients → storage → TUI → IPC.
/// </summary>
public static partial class Registration
{
    public static HarborCompositionContext AddHarbor(
        this IServiceCollection services,
        HarborComposeOptions options)
    {
        var ctx = services.AddHarborConfiguration(options);

        RegistrationLog.FeatureFlags(ctx.Logger, ctx.Options.Features.Plugins, ctx.Options.Features.SpectreTui, ctx.Options.Features.AllProviders);
        options.StartupCheckpoint?.Invoke("harbor-config");

        services.AddHarborTelemetry(ctx)
                .AddHarborCore(ctx);
        options.StartupCheckpoint?.Invoke("harbor-core");
        services.AddHarborHttpClients(ctx);
        options.StartupCheckpoint?.Invoke("http-clients");
        services.AddHarborRegistries(ctx);
        options.StartupCheckpoint?.Invoke("registries");
        services.AddHarborIntelligence(ctx);
        options.StartupCheckpoint?.Invoke("intelligence");
        services.AddHarborStorage(ctx);
        options.StartupCheckpoint?.Invoke("storage");
        services.AddHarborTui(ctx);
        options.StartupCheckpoint?.Invoke("tui");
        services.AddHarborIpc(ctx);
        services.AddHarborClient();
        options.StartupCheckpoint?.Invoke("ipc-module");

        // #562: the two state members a module owns (EventBus, Registries) refuse
        // to be read before they are assigned, which catches a reader that moved
        // ahead of its owner. This catches the other half of a bad edit here —
        // an owner that was dropped from the chain, or moved after every reader,
        // in which case nothing read the hole during composition and the process
        // would only discover it on first use.
        ctx.AssertFullyInitialized();

        return ctx;
    }
}

/// <summary>
///     SG4: BCL <c>[LoggerMessage]</c> delegates for <see cref="Registration" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class RegistrationLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Feature flags: plugins={Plugins}, spectre-tui={SpectreTui}, all-providers={AllProviders}")]
    public static partial void FeatureFlags(ILogger logger, bool plugins, bool spectreTui, bool allProviders);
}
