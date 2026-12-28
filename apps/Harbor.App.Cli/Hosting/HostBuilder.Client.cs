#if HARBOR_WITH_DAEMON
using Harbor.Hosting;
using Harbor.Ipc;
using Microsoft.Extensions.DependencyInjection;

// DI014: ClientHost owns the root provider and disposes it through IAsyncDisposable.
// DI032: the root is always disposed asynchronously, so IpcHarborClient's
// IAsyncDisposable-only contract is honored.
#pragma warning disable DI014, DI032

namespace Harbor.App.Cli.Hosting;

/// <summary>
///     Thin attach client host: logging, shared Harbor client composition,
///     CellForge screens and the approval presentation bridge; daemon runtime
///     services stay out of this container.
/// </summary>
internal sealed class ClientHost(ServiceProvider provider) : IAsyncDisposable
{
    public IServiceProvider Services => provider;

    public ValueTask DisposeAsync() => provider.DisposeAsync();
}

internal static partial class HostBuilder
{
    internal static ClientHost BuildClient(params string[] args) =>
        BuildClientCore(args, harborClient: null, configure: null);

    internal static ClientHost BuildClient(IHarborClient harborClient, string[] args) =>
        BuildClientCore(args, harborClient, configure: null);

    internal static ClientHost BuildClient(
        IHarborClient harborClient, string[] args, Action<IServiceCollection>? configure) =>
        BuildClientCore(args, harborClient, configure);

    private static ClientHost BuildClientCore(
        string[] args, IHarborClient? harborClient, Action<IServiceCollection>? configure)
    {
        var services = new ServiceCollection();
        ConfigureLogging(services, args);
        StartupProbe.Checkpoint("client-logging");

        if (harborClient is null)
        {
            services.AddHarborClient();
        }
        else
        {
            services.AddHarborClient(harborClient);
        }

        services.AddCellForgeThin(TryReadCellForgeUi());
        configure?.Invoke(services);
        StartupProbe.Checkpoint("client-compose");

        var provider = services.BuildServiceProvider();
        return new ClientHost(provider);
    }
}
#endif
