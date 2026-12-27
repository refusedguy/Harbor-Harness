using Harbor.Ipc;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Harbor.Ui.App.Client;

/// <summary>
///     DI registrations for the renderer-neutral client host.
/// </summary>
public static class HarborClientHostServiceCollectionExtensions
{
    /// <summary>
    ///     Register one <see cref="HarborClientHost" /> singleton over the
    ///     registered <see cref="IHarborClient" /> role facade.
    /// </summary>
    public static IServiceCollection AddHarborClientHost(
        this IServiceCollection services,
        Func<IServiceProvider, HarborClientHost>? factory = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<HarborClientHost>(sp =>
            factory is not null
                ? factory(sp)
                : new HarborClientHost(
                    sp.GetRequiredService<IHarborClient>(),
                    sp.GetService<HarborUiStore>(),
                    sp.GetService<ILoggerFactory>(),
                    localFileTreeFallback: sp.GetService<IFileTreeLoader>()));
        services.TryAddSingleton<IPanelDataGateway>(sp => sp.GetRequiredService<HarborClientHost>().PanelData);
        return services;
    }
}
