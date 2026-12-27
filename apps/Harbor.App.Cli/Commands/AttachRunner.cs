using System.Diagnostics;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Env;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Extensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Providers;
using Harbor.App.Cli.Hosting;
using Harbor.App.Cli.Repl;
using Harbor.App.Cli.Repl.Commands;
using Harbor.Application.Configuration;
using Harbor.Application.Permissions;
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
    /// <summary>Placeholder session id used only while the first attach connects.</summary>
    internal const string PlaceholderSessionId = "connecting";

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

        StartupProbe.BeginAttach();
        ILoggerFactory loggerFactory = services.GetRequiredService<ILoggerFactory>();
        ILogger logger = loggerFactory.CreateLogger("Harbor.App.Cli.Attach");
        IConfigStore configStore = services.GetRequiredService<IConfigStore>();
        AuthStore authStore = services.GetRequiredService<AuthStore>();
        IApprovalCoordinator coordinator = services.GetRequiredService<IApprovalCoordinator>();

        Result<HarborConfig> configResult = await configStore.LoadAsync(ct).ConfigureAwait(false);
        HarborConfig config = configResult.IsSuccess ? configResult.Value : HarborConfig.Default;
        ApplyModelOverride(config, HarborEnv.Get(HarborEnv.Model), logger);
        // Avoid config.EffectiveModel: it may consult ProviderPresets and read
        // providers/*.json. The thin client must not perform JSON discovery.
        Result<ModelRef> modelRefResult = ModelRef.TryParse(config.Model);
        if (modelRefResult.IsFailure)
        {
            error.WriteLine($"attach: {modelRefResult.Error}");
            return 1;
        }

        ModelRef modelRef = modelRefResult.Value;
        Session placeholderSession = BuildPlaceholderSession(config, modelRef);
        AttachClientRuntime runtime = services.GetService<AttachClientRuntime>()
            ?? new AttachClientRuntime(services.GetRequiredService<IHarborClient>(), loggerFactory);
        CellForgeScreens? screens = null;
        ThinAttachAgent? remoteAgent = null;
        Task<int>? runTask = null;
        Task? bootstrapTask = null;
        EventHandler<ConnectionStatusChangedEventArgs>? statusHandler = null;
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        try
        {
            var clientAgents = new ClientAgentRegistry(placeholderSession);
            var clientProviders = new ClientProviderRegistry(runtime.Reconnecting);
            var clientTools = new ClientToolRegistry();
            var sessionStore = new AttachSessionStore(
                new RemoteSessionStore(runtime.Reconnecting),
                runtime.Reconnecting);

            CellForgeScreens builtScreens = BuildScreens(services, runtime.EventBus);
            screens = builtScreens;
            var attachAgent = new ThinAttachAgent(new RemoteAgent(
                runtime.Reconnecting,
                runtime.EventBus,
                loggerFactory.CreateLogger<RemoteAgent>()));
            remoteAgent = attachAgent;
            attachAgent.Initialize(placeholderSession, BuildPlaceholderAgent(placeholderSession, modelRef));

            Func<PermissionRequest, CancellationToken, Task<PermissionResponse>>? userAsker = null;
            if (CellForgeModule.IsApprovalPromptAvailable())
            {
                var asker = new CellForgePermissionAsker(() => builtScreens.Bridge, coordinator);
                userAsker = asker.AskAsync;
            }

            var permissionService = new PermissionService(
                clientAgents,
                loggerFactory.CreateLogger<PermissionService>(),
                userAsker,
                workspaceRoot: Environment.CurrentDirectory,
                configStore: new PermissionConfigStoreAdapter(configStore),
                pathPolicies: null,
                safetyPolicies: null,
                overlay: new SessionPermissionOverlay());

            var onboarding = new OnboardingWizard(
                configStore,
                authStore,
                loggerFactory.CreateLogger<OnboardingWizard>(),
                healthCheck: null,
                providers: clientProviders,
                agents: clientAgents);

            LegacySlashRunner legacySlash = CliInfrastructure.CreateThinClientLegacySlashRunner(
                loggerFactory.CreateLogger<SlashCommandDispatcher>(),
                clientTools,
                sessionStore,
                onboarding,
                permissionService,
                clientAgents,
                configStore,
                authStore,
                clientProviders);

            ITerminalModeController modeController =
                services.GetService<ITerminalModeController>()
                ?? TerminalModeControllers.CreateForCurrentPlatform();

            var runner = new CellForgeReplRunner(
                new CellForgeCoreServices(
                    configStore,
                    clientProviders,
                    clientAgents,
                    authStore,
                    runtime.EventBus,
                    attachAgent,
                    legacySlash,
                    loggerFactory.CreateLogger<CellForgeReplRunner>()),
                CliInfrastructure.CreateCellForgeOptionalServices(services, sessionStore),
                builtScreens,
                placeholderSession,
                modeController);

            runtime.Reconnecting.BeginConnecting();
            runner.Connection.Apply(runtime.Reconnecting.ConnectionState);
            statusHandler = (_, args) => runner.Connection.Apply(args.Status);
            runtime.Reconnecting.ConnectionStateChanged += statusHandler;

            Task<int> activeRunTask = runner.RunAsync(linkedCts.Token);
            runTask = activeRunTask;
            Task firstFrameTask = StartupProbe.WaitForFirstFrameAsync(linkedCts.Token);
            Task completed = await Task.WhenAny(activeRunTask, firstFrameTask).ConfigureAwait(false);
            if (completed == firstFrameTask)
            {
                await firstFrameTask.ConfigureAwait(false);
                bootstrapTask = BootstrapAsync(
                    runtime,
                    options,
                    config,
                    modelRef,
                    clientAgents,
                    sessionStore,
                    attachAgent,
                    runner,
                    builtScreens,
                    logger,
                    linkedCts.Token);
            }

            return await activeRunTask.ConfigureAwait(false);
        }
        finally
        {
            linkedCts.Cancel();
            if (statusHandler is not null)
            {
                runtime.Reconnecting.ConnectionStateChanged -= statusHandler;
            }

            if (bootstrapTask is not null)
            {
                try
                {
                    await bootstrapTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    AttachRunnerLog.BootstrapFailed(logger, ex);
                }
            }

            if (runTask is not null)
            {
                try
                {
                    _ = await runTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    AttachRunnerLog.BootstrapFailed(logger, ex);
                }
            }

            screens?.Bridge.Dispose();
            remoteAgent?.Dispose();
            await runtime.DisposeAsync().ConfigureAwait(false);
            StartupProbe.EndAttach();
        }
    }

    private static async Task BootstrapAsync(
        AttachClientRuntime runtime,
        AttachOptions options,
        HarborConfig config,
        ModelRef modelRef,
        ClientAgentRegistry clientAgents,
        AttachSessionStore sessionStore,
        ThinAttachAgent remoteAgent,
        CellForgeReplRunner runner,
        CellForgeScreens screens,
        ILogger logger,
        CancellationToken ct)
    {
        var connectWatch = Stopwatch.StartNew();
        await runtime.Reconnecting.ConnectWithRetryAsync(ct).ConfigureAwait(false);
        if (ct.IsCancellationRequested)
        {
            return;
        }

        connectWatch.Stop();
        StartupProbe.RecordAttachConnect(connectWatch.Elapsed.TotalMilliseconds);
        var historyWatch = Stopwatch.StartNew();

        while (!ct.IsCancellationRequested)
        {
            try
            {
                Result<Session> sessionResult = await ResolveSessionAsync(
                    runtime.Reconnecting,
                    options.SessionId,
                    Environment.CurrentDirectory,
                    config.Agent,
                    modelRef.ProviderId.Value,
                    modelRef.ModelId,
                    options.NewSession,
                    ct).ConfigureAwait(false);
                if (sessionResult.IsFailure)
                {
                    AttachRunnerLog.SessionResolveFailed(logger, sessionResult.Error);
                    AppendSystemLine(screens, runner, $"attach: {sessionResult.Error}");
                    return;
                }

                Session session = sessionResult.Value;
                clientAgents.SetSession(session);
                AgentDefinition agentDefinition = ResolveAgentDefinition(session, clientAgents, logger);
                Result bind = await runtime.Reconnecting
                    .StartAgentAsync(session.Id, agentDefinition.Name.Value, ct)
                    .ConfigureAwait(false);
                if (bind.IsFailure)
                {
                    AttachRunnerLog.BindFailed(logger, bind.Error);
                    AppendSystemLine(screens, runner, $"attach: failed to bind agent to session '{session.Id}': {bind.Error}");
                    return;
                }

                sessionStore.MarkReady();
                await runner.PostFrameActionAsync(async token =>
                {
                    clientAgents.SetSession(session);
                    remoteAgent.Initialize(session, agentDefinition);
                    runtime.EventBus.Attach(session.Id);
                    await runner.Sessions.SwitchToSessionAsync(session.Id, token).ConfigureAwait(false);
                    runner._status.Model = $"{session.ProviderId}/{session.Model}";
                    historyWatch.Stop();
                    StartupProbe.RecordAttachHistoryLoad(historyWatch.Elapsed.TotalMilliseconds);
                    runner._wake.Writer.TryWrite(null);
                }, ct).ConfigureAwait(false);

                AttachRunnerLog.Attached(logger, session.Id, agentDefinition.Name.Value);
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (IsTransientConnectionFailure(ex))
            {
                AttachRunnerLog.ConnectionLost(logger, ex);
                await runtime.Reconnecting.DisconnectAndWaitForReconnectAsync(ct).ConfigureAwait(false);
                await runtime.Reconnecting.ConnectWithRetryAsync(ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested)
                {
                    return;
                }
            }
            catch (Exception ex)
            {
                AttachRunnerLog.BootstrapFailed(logger, ex);
                AppendSystemLine(screens, runner, $"attach: {ex.Message}");
                return;
            }
        }
    }

    private static Session BuildPlaceholderSession(HarborConfig config, ModelRef modelRef)
    {
        string dir = Environment.CurrentDirectory;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return Session.Rehydrate(
            id: PlaceholderSessionId,
            projectId: Session.ProjectIdFor(dir),
            directory: dir,
            title: "Connecting…",
            agent: config.Agent,
            model: modelRef.ModelId,
            providerId: modelRef.ProviderId.Value,
            createdAt: now,
            updatedAt: now,
            metadata: SessionMetadata.Empty);
    }

    private static AgentDefinition BuildPlaceholderAgent(Session session, ModelRef modelRef)
    {
        Result<AgentName> parsed = AgentName.TryCreate(session.Agent);
        AgentName name = parsed.IsSuccess ? parsed.Value : AgentName.Create(IdentityConfig.FallbackAgent);
        return new AgentDefinition(
            name,
            session.Agent,
            "Attached session agent",
            modelRef.ModelId,
            modelRef.ProviderId.Value,
            PermissionRuleset.Default);
    }

    private static AgentDefinition ResolveAgentDefinition(
        Session session, ClientAgentRegistry clientAgents, ILogger logger)
    {
        Result<AgentName> parsed = AgentName.TryCreate(session.Agent);
        if (parsed.IsSuccess)
        {
            Result<AgentDefinition> resolved = clientAgents.GetAgent(parsed.Value);
            if (resolved.IsSuccess)
            {
                return resolved.Value;
            }

            AttachRunnerLog.AgentResolveFailed(logger, session.Agent, resolved.Error);
        }

        AgentName name = parsed.IsSuccess ? parsed.Value : AgentName.Create(IdentityConfig.FallbackAgent);
        return new AgentDefinition(
            name,
            session.Agent,
            "Attached session agent",
            session.Model,
            session.ProviderId,
            PermissionRuleset.Default);
    }

    private static bool IsTransientConnectionFailure(Exception ex) =>
        ex is IOException or ObjectDisposedException
        || (ex is InvalidOperationException
            && ex.Message.Contains("not connected", StringComparison.OrdinalIgnoreCase));

    private static void AppendSystemLine(CellForgeScreens screens, CellForgeReplRunner runner, string line)
    {
        screens.Bridge.AppendSystemLine(line);
        runner._wake.Writer.TryWrite(null);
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
    ///     Resolve the session to attach to: the named session when given, the
    ///     most recent user session for the current directory unless
    ///     <paramref name="newSession" /> asks for a fresh one, otherwise a new
    ///     session created on the daemon.
    /// </summary>
    internal static async Task<Result<Session>> ResolveSessionAsync(
        IHarborClient client,
        string? sessionId,
        string directory,
        string agent,
        string provider,
        string model,
        bool newSession = false,
        CancellationToken ct = default)
    {
        Ensure.NotNull(client);
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            Result<Session> existing = await client.GetSessionAsync(sessionId, ct).ConfigureAwait(false);
            return existing.MapError(error => $"session '{sessionId}' not found: {error}");
        }

        if (!newSession)
        {
            Result<IReadOnlyList<Session>> listed = await client.ListSessionsAsync(ct).ConfigureAwait(false);
            if (!listed.IsSuccess)
            {
                return listed
                    .MapError(error => $"could not list sessions: {error}")
                    .ConvertFailure<Session>();
            }

            string normalizedDirectory = NormalizeDirectory(directory);
            Session? mostRecent = null;
            IReadOnlyList<Session> sessions = listed.Value;
            for (int i = 0; i < sessions.Count; i++)
            {
                Session candidate = sessions[i];
                if (candidate.IsSubagent()
                    || !string.Equals(NormalizeDirectory(candidate.Directory), normalizedDirectory, StringComparison.Ordinal))
                {
                    continue;
                }

                if (mostRecent is null || candidate.UpdatedAt > mostRecent.UpdatedAt)
                {
                    mostRecent = candidate;
                }
            }

            if (mostRecent is not null)
            {
                return Result.Success(mostRecent);
            }
        }

        return await client.CreateSessionAsync(directory, agent, provider, model, ct).ConfigureAwait(false);
    }

    private static string NormalizeDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return string.Empty;
        }

        string trimmed = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return trimmed.Length == 0 ? directory : trimmed;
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

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Attach session resolution failed: {Error}")]
    public static partial void SessionResolveFailed(ILogger logger, string error);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Attach agent bind failed: {Error}")]
    public static partial void BindFailed(ILogger logger, string error);

    [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "Attach connection dropped before attach completed; retrying")]
    public static partial void ConnectionLost(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 6, Level = LogLevel.Error, Message = "Attach bootstrap failed")]
    public static partial void BootstrapFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 7, Level = LogLevel.Warning, Message = "Attach agent '{Agent}' could not be resolved: {Error}. Using the placeholder definition.")]
    public static partial void AgentResolveFailed(ILogger logger, string agent, string error);
}
