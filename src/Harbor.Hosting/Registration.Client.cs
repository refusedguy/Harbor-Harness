using Harbor.Abstractions.Env;
using Harbor.Application.Configuration;
using Harbor.Hosting.Configuration;
using Harbor.Ipc;
using Harbor.Ui.App.Client;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.State;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Hosting;

/// <summary>
///     Shared client-side composition: registers the renderer-neutral
///     <see cref="HarborClientHost" /> over the active <see cref="IHarborClient" />
///     role facade for both the full local host and thin remote/attach hosts.
/// </summary>
public static partial class Registration
{
    /// <summary>
    ///     Register the client host, shared UI store, event-bus bridge, approval
    ///     coordinator and client preferences over the already registered
    ///     <see cref="IHarborClient" />. When no client is registered yet and the
    ///     daemon feature is compiled in, the remote IPC transport with reconnect
    ///     is registered here.
    /// </summary>
    public static IServiceCollection AddHarborClient(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!services.Any(static descriptor => descriptor.ServiceType == typeof(IHarborClient)))
        {
            RegisterDefaultRemoteClient(services, pipeName: null);
        }

        return AddHarborClientCore(services);
    }

    /// <summary>
    ///     Register the shared client services over <paramref name="client" />,
    ///     wrapped in <c>ReconnectingHarborClient</c> for remote callers.
    /// </summary>
    public static IServiceCollection AddHarborClient(this IServiceCollection services, IHarborClient client)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(client);
        services.AddSingleton<IHarborClient>(sp => WrapReconnecting(client, sp));
        return AddHarborClientCore(services);
    }

    private static IServiceCollection AddHarborClientCore(this IServiceCollection services)
    {
        services.TryAddSingleton<IConfigStore>(sp => new JsonConfigStore(
            logger: sp.GetService<ILogger<JsonConfigStore>>()));
        services.TryAddSingleton(sp => new AuthStore(
            sp.GetRequiredService<IConfigStore>(),
            sp.GetService<ILogger<AuthStore>>()));
        bool serverMode = string.Equals(
            HarborEnv.Get(HarborEnv.Mode)?.Trim(),
            "ipc-server",
            StringComparison.OrdinalIgnoreCase);
        if (!serverMode)
        {
            services.TryAddSingleton(_ => HarborAppReducer.CreateStore());
        }
        services.AddHarborClientHost(sp => CreateClientHost(sp));
        services.TryAddSingleton<IEventBus>(sp => sp.GetRequiredService<HarborClientHost>());
        services.TryAddSingleton<IApprovalCoordinator>(sp => new ApprovalCoordinator(
            sp.GetService<ILogger<ApprovalCoordinator>>() ?? NullLogger<ApprovalCoordinator>.Instance));
        services.TryAddSingleton<IClientPreferencesStore>(sp =>
            new ConfigSettingsStore(sp.GetRequiredService<IConfigStore>()));
        return services;
    }

    private static HarborClientHost CreateClientHost(IServiceProvider sp)
    {
        IHarborClient client = sp.GetRequiredService<IHarborClient>();
#if HARBOR_WITH_DAEMON
        if (client is ReconnectingHarborClient reconnecting)
        {
            return new HarborClientHost(
                client,
                sp.GetService<HarborUiStore>(),
                sp.GetService<ILoggerFactory>(),
                cachedHistory: reconnecting.GetCachedHistory,
                historyGeneration: () => reconnecting.HistoryGeneration,
                localFileTreeFallback: sp.GetService<IFileTreeLoader>());
        }
#endif
        return new HarborClientHost(
            client,
            sp.GetService<HarborUiStore>(),
            sp.GetService<ILoggerFactory>(),
            localFileTreeFallback: sp.GetService<IFileTreeLoader>());
    }

    private static void RegisterDefaultRemoteClient(IServiceCollection services, string? pipeName)
    {
#if HARBOR_WITH_DAEMON
        string pipe = pipeName ?? HarborEnv.Get(HarborEnv.IpcPipe) ?? "harbor-ipc";
        services.UseIpcHarborClient(pipe);
#else
        _ = pipeName;
        services.AddSingleton<IHarborClient>(_ => throw new InvalidOperationException(
            "Remote Harbor client composition requires the daemon feature (HARBOR_WITH_DAEMON)."));
#endif
    }

    private static IHarborClient WrapReconnecting(IHarborClient client, IServiceProvider sp)
    {
#if HARBOR_WITH_DAEMON
        if (client is ReconnectingHarborClient)
        {
            return client;
        }

        ILoggerFactory loggerFactory = sp.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance;
        return new ReconnectingHarborClient(
            client,
            loggerFactory.CreateLogger<ReconnectingHarborClient>());
#else
        _ = sp;
        return client;
#endif
    }
}
