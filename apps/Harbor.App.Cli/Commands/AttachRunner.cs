using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Env;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Extensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Providers;
using Harbor.App.Cli.Repl;
using Harbor.Application.Configuration;
using Harbor.Ipc;
using Harbor.Terminal.Abstractions;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Projection;
using Harbor.Ui.Framework.Rendering.Widgets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Harbor.App.Cli.Commands;

/// <summary>
///     <c>harbor attach</c>: connect the full-screen CellForge REPL to a running
///     Harbor daemon over the existing <see cref="IHarborClient" /> seam.
/// </summary>
internal static class AttachRunner
{
    internal static async Task<int> RunAsync(
        TextWriter output,
        TextWriter error,
        IServiceProvider services,
        AttachOptions options,
        CancellationToken ct = default)
    {
        Ensure.NotNull(output);
        Ensure.NotNull(error);
        Ensure.NotNull(services);
        Ensure.NotNull(options);

        ILoggerFactory loggerFactory = services.GetRequiredService<ILoggerFactory>();
        ILogger logger = loggerFactory.CreateLogger("Harbor.App.Cli.Attach");
        IHarborClient client = services.GetRequiredService<IHarborClient>();
        if (!await ConnectAsync(error, client, ct).ConfigureAwait(false))
            return 1;

        var reconnecting = new ReconnectingHarborClient(
            client, loggerFactory.CreateLogger<ReconnectingHarborClient>());
        IConfigStore configStore = services.GetRequiredService<IConfigStore>();
        Result<HarborConfig> configResult = await configStore.LoadAsync(ct).ConfigureAwait(false);
        HarborConfig config = configResult.IsSuccess ? configResult.Value : HarborConfig.Default;
        ApplyModelOverride(config, HarborEnv.Get(HarborEnv.Model), logger);
        Result<ModelRef> modelRefResult = ModelRef.TryParse(config.EffectiveModel);
        if (modelRefResult.IsFailure)
        {
            error.WriteLine($"attach: {modelRefResult.Error}");
            return 1;
        }

        ModelRef modelRef = modelRefResult.Value;

        Result<Session> sessionResult = await ResolveSessionAsync(
            reconnecting,
            options.SessionId,
            Environment.CurrentDirectory,
            config.Agent,
            modelRef.ProviderId.Value,
            modelRef.ModelId,
            ct).ConfigureAwait(false);
        if (sessionResult.IsFailure)
        {
            error.WriteLine($"attach: {sessionResult.Error}");
            return 1;
        }

        Session session = sessionResult.Value;
        IAgentRegistry agentRegistry = services.GetRequiredService<IAgentRegistry>();
        Result<AgentDefinition> agentResult = agentRegistry.ResolveAgent(session.Agent);
        AgentDefinition agentDefinition;
        if (agentResult.IsSuccess)
        {
            agentDefinition = agentResult.Value;
        }
        else
        {
            Result<AgentName> nameResult = AgentName.TryCreate(session.Agent);
            if (nameResult.IsFailure)
            {
                error.WriteLine($"attach: session '{session.Id}' names an invalid agent: {nameResult.Error}");
                return 1;
            }

            agentDefinition = new AgentDefinition(
                nameResult.Value,
                session.Agent,
                "Attached session agent",
                session.Model,
                session.ProviderId,
                PermissionRuleset.Default);
        }
        Result bind = await reconnecting.StartAgentAsync(session.Id, agentDefinition.Name.Value, ct).ConfigureAwait(false);
        if (bind.IsFailure)
        {
            error.WriteLine($"attach: failed to bind agent to session '{session.Id}': {bind.Error}");
            return 1;
        }

        var eventBus = new IpcEventBus(
            reconnecting, session.Id, loggerFactory.CreateLogger<IpcEventBus>());
        var remoteAgent = new RemoteAgent(
            reconnecting, eventBus, loggerFactory.CreateLogger<RemoteAgent>());
        CellForgeScreens? screens = null;
        try
        {
            var sessionStore = new RemoteSessionStore(reconnecting);
            remoteAgent.Initialize(session, agentDefinition);

            screens = BuildScreens(services, eventBus);
            LegacySlashRunner legacySlash = CliInfrastructure.CreateLegacySlashRunner(services, sessionStore);
            var runner = new CellForgeReplRunner(
                new CellForgeCoreServices(
                    configStore,
                    services.GetRequiredService<IProviderRegistry>(),
                    agentRegistry,
                    services.GetRequiredService<AuthStore>(),
                    eventBus,
                    remoteAgent,
                    legacySlash,
                    loggerFactory.CreateLogger<CellForgeReplRunner>()),
                CliInfrastructure.CreateCellForgeOptionalServices(services, sessionStore),
                screens,
                session,
                TerminalModeControllers.CreateForCurrentPlatform());

            runner.ApplyConnectionStatus(reconnecting.Status);
            EventHandler<ReconnectStatusEventArgs> connectionHandler =
                (_, args) => runner.ApplyConnectionStatus(args.Status);
            reconnecting.StatusChanged += connectionHandler;
            AttachRunnerLog.Attached(logger, session.Id, agentDefinition.Name.Value);
            try
            {
                return await runner.RunAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                reconnecting.StatusChanged -= connectionHandler;
            }
        }
        finally
        {
            screens?.Bridge.Dispose();
            remoteAgent.Dispose();
            eventBus.Dispose();
            await client.DisconnectAsync(CancellationToken.None).ConfigureAwait(false);
            await reconnecting.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    ///     Connect the client and report authentication or connection failures
    ///     without throwing. Returns false after writing a user-facing message.
    /// </summary>
    internal static async Task<bool> ConnectAsync(
        TextWriter error, IHarborClient client, CancellationToken ct = default)
    {
        Ensure.NotNull(error);
        Ensure.NotNull(client);
        try
        {
            await client.ConnectAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (IsAuthenticationFailure(ex))
                error.WriteLine($"attach: authentication failed: {ex.Message}");
            else if (ex.Message.Contains("handshake", StringComparison.OrdinalIgnoreCase))
                error.WriteLine($"attach: handshake failed: {ex.Message}");
            else
                error.WriteLine($"attach: unable to connect to the Harbor daemon: {ex.Message}");
            error.WriteLine("attach: start one with `harbor serve` or `systemctl --user start harbor.service`.");
            return false;
        }

        if (!client.IsConnected)
        {
            error.WriteLine("attach: unable to connect to the Harbor daemon (is one running? start it with `harbor serve` or `systemctl --user start harbor.service`).");
            return false;
        }

        return true;
    }

    /// <summary>
    ///     Resolve the session to attach to: the named session when given, or a
    ///     fresh session created on the daemon.
    /// </summary>
    internal static async Task<Result<Session>> ResolveSessionAsync(
        IHarborClient client,
        string? sessionId,
        string directory,
        string agent,
        string provider,
        string model,
        CancellationToken ct = default)
    {
        Ensure.NotNull(client);
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            Result<Session> existing = await client.GetSessionAsync(sessionId, ct).ConfigureAwait(false);
            return existing.MapError(error => $"session '{sessionId}' not found: {error}");
        }

        return await client.CreateSessionAsync(directory, agent, provider, model, ct).ConfigureAwait(false);
    }

    internal static Result ApplyModelOverride(HarborConfig config, string? envModel, ILogger logger)
    {
        if (string.IsNullOrEmpty(envModel))
        {
            return Result.Success();
        }

        Result result = config.TrySetModel(envModel);
        if (result.IsFailure)
        {
            AttachRunnerLog.ModelOverrideRejected(logger, envModel, result.Error);
        }

        return result;
    }

    private static bool IsAuthenticationFailure(Exception ex) =>
        ex.Message.Contains("PSK", StringComparison.OrdinalIgnoreCase)
        || ex.Message.Contains("authentication", StringComparison.OrdinalIgnoreCase);

    private static CellForgeScreens BuildScreens(IServiceProvider services, IEventBus eventBus)
    {
        ChatScreen chatScreen = services.GetRequiredService<ChatScreen>();
        chatScreen.Status.ProjectedSkills = services.GetService<SkillFreshnessModel>();
        StatusViewModel status = services.GetRequiredService<StatusViewModel>();
        IApprovalCoordinator coordinator = services.GetRequiredService<IApprovalCoordinator>();
        var bridge = new ChatScreenBridge(
            eventBus,
            chatScreen.Timeline,
            status,
            autoSubscribe: false,
            coordinator: coordinator);
        return new CellForgeScreens(
            services.GetRequiredService<ScreenSession>(),
            chatScreen,
            bridge,
            services.GetRequiredService<TerminalInputSource>(),
            services.GetRequiredService<ITerminalBackend>(),
            coordinator);
    }
}

internal static partial class AttachRunnerLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Attached to daemon session {SessionId} (agent {Agent})")]
    public static partial void Attached(ILogger logger, string sessionId, string agent);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "HARBOR_MODEL '{Model}' was rejected: {Reason}. Using the configured model instead.")]
    public static partial void ModelOverrideRejected(ILogger logger, string model, string reason);
}
