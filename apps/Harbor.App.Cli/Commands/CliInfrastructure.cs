using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Env;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.App.Cli.Hosting;
using Harbor.App.Cli.Repl;
using Harbor.Application.Configuration;
using Harbor.Ipc;
using Harbor.Ipc.Protocol;
using Harbor.Terminal.Abstractions;
using Harbor.Tui.AnsiPlain;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Projection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Harbor.App.Cli.Commands;

/// <summary>
///     Shared host/IPC/script composition for CLI verbs, extracted from
///     <c>Program</c> (#176). Every verb runner builds its host via
///     <see cref="Harbor.App.Cli.Hosting.HostBuilder" /> and composes the REPL graph here — the
///     runner itself never touches the container twice.
/// </summary>
internal static class CliInfrastructure
{
    /// <summary>
    ///     Registry snapshot for the <c>tools</c> verb (#2675 item 030). The
    ///     verb never resolves the container itself; this is the single CLI
    ///     composition point that already owns that resolution.
    /// </summary>
    internal static IReadOnlyList<ToolDescriptor> GetToolDescriptors(IServiceProvider services) =>
        services.GetRequiredService<IToolRegistry>().GetAllTools();

    /// <summary>
    ///     Composition root for the REPL graph (#63): every ReplRunner
    ///     singleton resolves HERE, once — the runner itself never touches
    ///     the container (except the host provider forwarded to interactive
    ///     renderers, whose public contract demands it).
    /// </summary>
    internal static ReplRunner CreateRunner(IServiceProvider services)
    {
        // Plugin hot-reload: resolving the FS watcher glue starts it.
        // Its disposal rides on the host container teardown.
        _ = services.GetService<Harbor.Hosting.PluginAutoReloader>();

        // Deferred CellForge screens (see CellForgeScreens): stdin/screens
        // resolve only when CellForge mode is actually entered.
        CellForgeScreens Screens()
        {
            var chatScreen = services.GetRequiredService<ChatScreen>();
            // #384: default-on skill-freshness aggregate in the status line. The
            // detail panel stays opt-in (HARBOR_SKILL_FRESHNESS=1) so the pinned
            // 9-panel Alt+1..9 slot order is untouched; the pill lives in the
            // footer row, which has no slot order. The panel polls the model by
            // revision, so `/skills update` updates it in place.
            chatScreen.Status.ProjectedSkills = services.GetService<SkillFreshnessModel>();
            return new(
                services.GetRequiredService<ScreenSession>(),
                chatScreen,
                services.GetRequiredService<ChatScreenBridge>(),
                services.GetRequiredService<TerminalInputSource>(),
                services.GetRequiredService<ITerminalBackend>(),
                services.GetRequiredService<IApprovalCoordinator>());
        }

        // #486: the ONE construction site of the slash layer. All nine of the
        // dispatcher's collaborators are registered services, and this is the
        // method that has the container in scope to resolve them — so this is
        // where they are resolved. ReplRunner used to build its own dispatcher
        // from four of its twenty-one constructor parameters, and
        // LegacySlashRunner.FromServices built a SECOND one through
        // services.GetRequiredService that nothing ever called. Two wirings of one
        // type: one dead, one a service locator (#470's shape, third file).
        LegacySlashRunner legacySlash = CreateLegacySlashRunner(
            services, services.GetRequiredService<ISessionStore>());
        SlashCommandDispatcher slashes = legacySlash.Dispatcher;

        return new ReplRunner(
            services.GetRequiredService<ILogger<ReplRunner>>(),
            services.GetRequiredService<IConfigStore>(),
            services.GetRequiredService<AuthStore>(),
            services.GetRequiredService<OnboardingWizard>(),
            services.GetRequiredService<ITuiRenderer>(),
            services.GetRequiredService<IEventBus>(),
            services.GetRequiredService<IAgent>(),
            services.GetRequiredService<ISessionStore>(),
            services.GetRequiredService<IAgentRegistry>(),
            services.GetRequiredService<IProviderRegistry>(),
            slashes,
            legacySlash,
            services.GetRequiredService<ILoggerFactory>(),
            services.GetService<Harbor.Hosting.PluginReloadService>(),
            services.GetService<Harbor.Hosting.Rendering.IRendererPipeline>(),
            services.GetService<ITokenTracker>(),
            Screens,
            services,
            services.GetService<IProviderHealthCheck>());
    }

    /// <summary>
    ///     Build the slash layer once, in the composition root, for the given
    ///     session store. Reused by the in-process REPL and by <c>harbor attach</c>.
    /// </summary>
    internal static LegacySlashRunner CreateLegacySlashRunner(IServiceProvider services, ISessionStore sessionStore)
    {
        SlashCommandDispatcher slashes = CreateSlashDispatcher(
            services.GetRequiredService<ILogger<SlashCommandDispatcher>>(),
            services.GetRequiredService<IToolRegistry>(),
            sessionStore,
            services.GetRequiredService<OnboardingWizard>(),
            services.GetRequiredService<IPermissionService>(),
            services.GetService<Harbor.Hosting.PluginReloadService>(),
            services.GetService<Harbor.Hosting.Rendering.IRendererPipeline>(),
            SkillFreshnessStartup.RefreshCommand(services),
            SkillFreshnessStartup.UpdateCommand(services));
        return CreateLegacySlashRunner(
            slashes,
            services.GetRequiredService<IAgentRegistry>(),
            services.GetRequiredService<IConfigStore>(),
            services.GetRequiredService<AuthStore>(),
            services.GetRequiredService<IProviderRegistry>());
    }

    /// <summary>
    ///     Thin attach composition: the same slash layer over client-side
    ///     adapters, without registering daemon registries in the container.
    /// </summary>
    internal static LegacySlashRunner CreateThinClientLegacySlashRunner(
        ILogger<SlashCommandDispatcher> logger,
        IToolRegistry tools,
        ISessionStore sessionStore,
        OnboardingWizard wizard,
        IPermissionService permissions,
        IAgentRegistry agents,
        IConfigStore config,
        AuthStore auth,
        IProviderRegistry providers)
    {
        SlashCommandDispatcher slashes = CreateSlashDispatcher(
            logger, tools, sessionStore, wizard, permissions,
            pluginReload: null, rendererPipeline: null, skillRefresh: null, skillUpdate: null);
        return CreateLegacySlashRunner(slashes, agents, config, auth, providers);
    }

    private static SlashCommandDispatcher CreateSlashDispatcher(
        ILogger<SlashCommandDispatcher> logger,
        IToolRegistry tools,
        ISessionStore sessionStore,
        OnboardingWizard wizard,
        IPermissionService permissions,
        Harbor.Hosting.PluginReloadService? pluginReload,
        Harbor.Hosting.Rendering.IRendererPipeline? rendererPipeline,
        Func<IReadOnlyList<Harbor.Ui.Framework.Projection.SkillFreshnessEntry>>? skillRefresh,
        Func<IReadOnlyList<string>, Task<Harbor.Application.Skills.SkillUpdateReport>>? skillUpdate) =>
        new SlashCommandDispatcher(
            logger,
            tools,
            sessionStore,
            wizard,
            permissions,
            pluginReload,
            rendererPipeline,
            skillRefresh,
            skillUpdate);

    private static LegacySlashRunner CreateLegacySlashRunner(
        SlashCommandDispatcher slashes,
        IAgentRegistry agents,
        IConfigStore config,
        AuthStore auth,
        IProviderRegistry providers) =>
        new LegacySlashRunner(slashes, agents, config, auth, providers);

    /// <summary>
    ///     Build the optional CellForge services bundle from the host container.
    /// </summary>
    internal static CellForgeOptionalServices CreateCellForgeOptionalServices(
        IServiceProvider services, ISessionStore? sessionStore) => new(
        sessionStore,
        services.GetService<Harbor.Hosting.Rendering.IRendererPipeline>(),
        services.GetService<ITokenTracker>(),
        services.GetService<Harbor.Hosting.PluginReloadService>(),
        services.GetService<IProviderHealthCheck>(),
        services.GetService<Harbor.Ui.Framework.Panels.IPanelRegistry>(),
        services.GetService<Harbor.Application.Diagnostics.DiagnosticsAggregator>(),
        services.GetService<Harbor.Abstractions.Git.IGitQuery>())
    {
        TurnChanges = services.GetService<Harbor.Application.Observability.TurnChangeOracle>(),
        UpdateService = Harbor.App.Cli.Update.UpdateService.CreateDefault(),
    };

    /// <summary>
    ///     Start the IPC layer based on the active HARBOR_MODE:
    ///     <list type="bullet">
    ///         <item><c>inprocess</c> — no-op (InProcessHarborClient has no transport).</item>
    ///         <item><c>ipc-server</c> — bind <c>IHarborServer</c> and start accepting clients.</item>
    ///         <item><c>ipc-client</c> — call <c>IHarborClient.ConnectAsync</c> to open the pipe/socket.</item>
    ///     </list>
    ///     Silently skips when the relevant service is not registered (e.g. tests
    ///     that build a partial host).
    /// </summary>
    internal static async Task StartIpcAsync(IServiceProvider services, ILogger logger)
    {
        string mode = HarborEnv.Get(HarborEnv.Mode) ?? "inprocess";
        if (string.Equals(mode, "ipc-server", StringComparison.OrdinalIgnoreCase))
        {
            // Every registered server starts: the local pipe/UDS listener and
            // — when HARBOR_LISTEN is configured — the networked TCP one.
            foreach (var server in services.GetServices<IHarborServer>())
            {
                CliInfrastructureLog.StartingIpcServer(logger, server.Endpoint);
                await server.StartAsync().ConfigureAwait(false);
            }
            StartupProbe.Checkpoint("ipc-bind");
        }
        else if (string.Equals(mode, "ipc-client", StringComparison.OrdinalIgnoreCase))
        {
            var client = services.GetService<IHarborClient>();
            if (client is not null)
            {
                CliInfrastructureLog.ConnectingIpcClient(logger);
                await client.ConnectAsync().ConfigureAwait(false);
            }
            StartupProbe.Checkpoint("ipc-connect");
        }
    }

    /// <summary>
    ///     Stop the IPC layer (mirror of <see cref="StartIpcAsync" />).
    /// </summary>
    internal static async Task StopIpcAsync(IServiceProvider services, ILogger logger)
    {
        string mode = HarborEnv.Get(HarborEnv.Mode) ?? "inprocess";
        if (string.Equals(mode, "ipc-server", StringComparison.OrdinalIgnoreCase))
        {
            // Mirror StartIpcAsync: stop every registered server (local pipe/UDS
            // listener and, when HARBOR_LISTEN is set, the networked TCP one).
            foreach (var server in services.GetServices<IHarborServer>())
            {
                CliInfrastructureLog.StoppingIpcServer(logger);
                await server.StopAsync().ConfigureAwait(false);
            }
        }
        else if (string.Equals(mode, "ipc-client", StringComparison.OrdinalIgnoreCase))
        {
            var client = services.GetService<IHarborClient>();
            if (client is not null)
            {
                CliInfrastructureLog.DisconnectingIpcClient(logger);
                await client.DisconnectAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    ///     Run a script file at startup. Scripting moved to contrib/scripting
    ///     (sprint 2) — the main CLI reports --script as unsupported.
    /// </summary>
    /// <returns>Success, or failure with an error message. Never throws for expected script failures.</returns>
    internal static async Task<Result> RunStartupScriptAsync(IServiceProvider services, string? scriptPath, ILogger logger)
    {
        if (string.IsNullOrEmpty(scriptPath))
        {
            return Result.Success();
        }

        // Scripting moved to contrib/scripting (sprint 2) — the main CLI no
        // longer ships Harbor.Scripting.*. --script is reported as unsupported
        // rather than silently ignored.
        _ = services;
        CliInfrastructureLog.ScriptFlagIgnored(logger);
        return CSharpFunctionalExtensions.Result.Failure(
            "Scripting is not available in this build. Build contrib/Contrib.slnx for the scripting-enabled projects.");
    }

    /// <summary>
    ///     When a networked listener is configured, print the pairing block:
    ///     the canonical harbor:// pairing code plus its QR (address follows
    ///     tailscale &gt; lan &gt; loopback priority, so peers outside the
    ///     LAN get the tailnet address — never eth0). Best-effort: a QR
    ///     failure never blocks daemon startup.
    /// </summary>
    internal static void PrintPairingBlock(IServiceProvider services, ILogger logger)
    {
        var pairing = services.GetService<DaemonPairingInfo>();
        if (pairing is null) return;

        Console.WriteLine();
        Console.WriteLine("Remote pairing:");
        Console.WriteLine($"  {pairing.Code}");
        Console.WriteLine($"  PSK file: {PskStore.DefaultPath}");
        try
        {
            Console.WriteLine(TerminalQrRenderer.Render(new Uri(pairing.Code)));
        }
        catch (Exception ex)
        {
            CliInfrastructureLog.QrRenderingFailed(logger, ex);
        }
    }
}

/// <summary>
///     SG6: BCL <c>[LoggerMessage]</c> delegates for <see cref="CliInfrastructure" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class CliInfrastructureLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Starting IPC server at {Endpoint}")]
    public static partial void StartingIpcServer(ILogger logger, string endpoint);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Connecting IPC client")]
    public static partial void ConnectingIpcClient(ILogger logger);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "Stopping IPC server")]
    public static partial void StoppingIpcServer(ILogger logger);

    [LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "Disconnecting IPC client")]
    public static partial void DisconnectingIpcClient(ILogger logger);

    [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "--script flag ignored: scripting lives in contrib/scripting and is not part of the main CLI build")]
    public static partial void ScriptFlagIgnored(ILogger logger);

    [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "QR rendering failed; the text pairing code above remains authoritative")]
    public static partial void QrRenderingFailed(ILogger logger, Exception ex);
}
