#if HARBOR_WITH_DAEMON
using Harbor.Abstractions.Env;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Permissions;
using Harbor.App.Cli.Commands;
using Harbor.App.Cli.Logging;
using Harbor.Application.Configuration;
using Harbor.Application.Permissions;
using Harbor.Ipc;
using Harbor.Ui.Framework.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// DI014: ClientHost owns the root provider and disposes it through IAsyncDisposable.
// DI032: the root is always disposed asynchronously, so IpcHarborClient's
// IAsyncDisposable-only contract is honored (the sync IHost path drains async too).
#pragma warning disable DI014, DI032

namespace Harbor.App.Cli.Hosting;

/// <summary>
///     Minimal attach client host. It carries logging, client config, the IPC
///     client/reconnect pair, CellForge screens and the approval presentation
///     bridge; daemon runtime services stay out of this container.
/// </summary>
internal sealed class ClientHost(ServiceProvider provider) : IHost, IAsyncDisposable
{
    public IServiceProvider Services => provider;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public void Dispose() => provider.DisposeAsync().AsTask().GetAwaiter().GetResult();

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
        ConfigureClientLogging(services, args);
        StartupProbe.Checkpoint("client-logging");

        services.AddSingleton<IConfigStore>(sp => new JsonConfigStore(
            logger: sp.GetRequiredService<ILogger<JsonConfigStore>>()));
        services.AddSingleton<AuthStore>(sp => new AuthStore(
            sp.GetRequiredService<IConfigStore>(),
            sp.GetRequiredService<ILogger<AuthStore>>()));

        if (harborClient is null)
        {
            string pipeName = HarborEnv.Get(HarborEnv.IpcPipe) ?? "harbor-ipc";
            services.AddSingleton<IHarborClient>(sp => new IpcHarborClient(
                pipeName,
                sp.GetRequiredService<ILoggerFactory>().CreateLogger<IpcHarborClient>()));
        }
        else
        {
            services.AddSingleton(harborClient);
        }

        services.AddSingleton<AttachClientRuntime>(sp => new AttachClientRuntime(
            sp.GetRequiredService<IHarborClient>(),
            sp.GetRequiredService<ILoggerFactory>()));
        services.AddSingleton<IEventBus>(sp => sp.GetRequiredService<AttachClientRuntime>().EventBus);
        services.AddSingleton<IApprovalCoordinator>(sp => new ApprovalCoordinator(
            sp.GetRequiredService<ILogger<ApprovalCoordinator>>()));
        services.AddCellForgeThin(TryReadCellForgeUi());
        configure?.Invoke(services);
        StartupProbe.Checkpoint("client-compose");

        var provider = services.BuildServiceProvider();
        return new ClientHost(provider);
    }

    private static void ConfigureClientLogging(IServiceCollection services, string[] args)
    {
        var logLevel = Program.ResolveLogLevel(args);
        bool interactiveTui = TuiMode.WillEnterInteractiveTui(args);
        var panel = interactiveTui ? DiagnosticsSink.Initialize() : null;
        if (panel is not null)
        {
            services.AddSingleton<IDiagnosticsPanel>(panel);
        }

        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            var fileProvider = HarborLogManager.Current;
            if (fileProvider is not null)
            {
                builder.AddProvider(fileProvider);
            }

            if (panel is not null)
            {
                builder.AddProvider(new DiagnosticsPanelLoggerProvider(panel));
            }
            else if (logLevel <= LogLevel.Information)
            {
                builder.AddSimpleConsole(o =>
                {
                    o.SingleLine = true;
                    o.TimestampFormat = "HH:mm:ss ";
                });
            }

            builder.SetMinimumLevel(logLevel);
        });
    }
}
#endif
