using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
namespace Harbor.Ipc.Client;
/// <summary>
///     DI extensions for registering <see cref="IpcHarborClient" /> as the
///     active <see cref="IHarborClient" />.
/// </summary>
public static class IpcHarborClientExtensions
{
    /// <summary>
    ///     Register <see cref="IpcHarborClient" /> wrapped in
    ///     <see cref="ReconnectingHarborClient" /> as a singleton
    ///     <see cref="IHarborClient" />. The caller must call
    ///     <see cref="IHarborClient.ConnectAsync" /> before using the client.
    /// </summary>
    /// <param name="services">The DI container.</param>
    /// <param name="pipeName">Pipe name (Windows) or socket basename (Unix). Default <c>harbor-ipc</c>.</param>
    /// <remarks>#63: composition-root factory lambda — resolving here is idiomatic MS DI, not service location.</remarks>
    public static IServiceCollection UseIpcHarborClient(this IServiceCollection services, string pipeName = "harbor-ipc")
    {
        services.AddSingleton<IHarborClient>(sp =>
        {
            ILoggerFactory? loggerFactory = sp.GetService<ILoggerFactory>();
            var inner = new IpcHarborClient(
                pipeName,
                loggerFactory?.CreateLogger<IpcHarborClient>() ?? NullLogger<IpcHarborClient>.Instance);
            return new ReconnectingHarborClient(
                inner,
                loggerFactory?.CreateLogger<ReconnectingHarborClient>()
                    ?? NullLogger<ReconnectingHarborClient>.Instance);
        });
        return services;
    }
}
