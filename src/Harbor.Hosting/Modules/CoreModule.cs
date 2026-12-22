using Harbor.Application.Agents;
using Harbor.Application.Agents.Pipeline;
using Harbor.Application.Diagnostics;
using Harbor.Application.Hooks;
using Harbor.Application.Observability;
using Harbor.Application.Resilience;
using Harbor.Application.Sessions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.Diagnostics;
using Harbor.Tools.Builtin;
using Harbor.Registries.Scopes;
using Harbor.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Harbor.Hosting;

internal static class CoreModule
{
    /// <summary>
    ///     Core agent-loop services (TokenTracker → DefaultAgent) plus auth and
    ///     onboarding. App-specific app-config stores (CliConfig) stay with the
    ///     applications. The event bus instance comes from the context.
    /// </summary>
    internal static IServiceCollection AddHarborCore(
        this IServiceCollection services,
        HarborCompositionContext ctx)
    {
        CoreModuleLog.RegisteringCoreServices(ctx.Logger);

        services.AddSingleton<AuthStore>();
        // #582: the agent step of the wizard is a PROJECTION of the agent registry.
        // It used to hold its own copy of the set (three menu literals and a six-arm
        // switch), so a builtin agent registered below was absent from first-run
        // setup with nothing failing. The wizard's parameter is optional and
        // ActivatorUtilities fills it from the container when it is registered here —
        // which RegistriesModule does, later in the chain, as a singleton over the
        // SAME registry object the plugin pipeline writes into. Resolution is lazy, so
        // the later registration is the one seen.
        services.AddSingleton<OnboardingWizard>();
        // PROD-UI-0 З.2: cheap "test connection" probe shared by the CLI
        // wizard, the desktop onboarding VM and future model pickers.
        services.AddSingleton<Harbor.Abstractions.Providers.IProviderHealthCheck>(sp =>
            new Harbor.Application.Providers.ProviderHealthCheck(
                sp.GetRequiredService<Harbor.Abstractions.Providers.IProviderRegistry>(),
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>()
                    .CreateLogger<Harbor.Application.Providers.ProviderHealthCheck>()));
        services.AddSingleton<ITokenTracker>(sp => new TokenTracker(
            new HeuristicTokenEstimator(ctx.Harbor.ToolOutput.SpillMaxChars),
            sp.GetService<ILogger<TokenTracker>>())
        {
            ReserveTokens = ctx.Common.CompactionReserveTokens
        });
        // #3387: command receipts are a process-wide fact (one receipt per
        // command id), so the same instance the eager tool composition writes
        // through is the one every consumer resolves by interface.
        services.AddSingleton<ICommandReceiptStore>(ctx.CommandReceiptStore);
        services.AddSingleton<ISystemPromptBuilder>(sp => new SystemPromptBuilder(sp.GetRequiredService<ILogger<SystemPromptBuilder>>()));
        // #1523: the workspace snapshot cache is instance state behind this
        // interface; the static facade (TurnRunner's pre-DI path) forwards to
        // the same shared Instance, so both consumers read one cache.
        // #2230: give that one instance the bootstrap logger so context-budget
        // truncation warnings reach the log; identity stays the singleton.
        // #2591: this is a composition-time-only attachment (SetLogger publishes
        // via Volatile.Write); callers must not swap it on a live instance.
        // ctx.LoggerFactory is always present (AddHarborConfiguration creates it),
        // unlike ILogger<T> from DI, which bare ServiceCollections need not have.
        WorkspaceContextSource.Instance.SetLogger(
            ctx.LoggerFactory.CreateLogger<WorkspaceContextService>());
        services.AddSingleton<IWorkspaceContextSource>(_ => WorkspaceContextSource.Instance);
        // #1735: ISkillProvider and ISkillRegistry are registered by
        // RegistryFacade.Compose, which builds them eagerly (the skill tool
        // needs the registry while the tool registry is being built) and
        // publishes ONE instance of each. Registering them here as well would
        // have produced two providers and a doubled merge.
        // #1748: the converter is the CONTEXT BOUNDARY — the single choke point
        // between the domain transcript and the provider request — so it is
        // where the inline budget and the spill area are applied. The store is
        // resolved OPTIONALLY: a host that wires none keeps the historical
        // head + marker behaviour, and a tool output that does not fit is cut
        // rather than spilled.
        services.AddSingleton(sp => new MessageConverter(
            sp.GetService<IToolOutputSpillStore>(),
            ctx.Harbor.ToolOutput.SpillMaxChars));
        // #3407: the 3way merge-back service is stateless and store-generic.
        // It was added in #3057 with no production caller; the CLI's
        // `sessions merge-back` verb now resolves it from here.
        services.AddSingleton<SessionMergeBackService>();
        services.AddSingleton<IRetryPolicy, RetryPolicy>();
        services.AddSingleton<IToolRetryDecider, DefaultToolRetryDecider>();
        // PX4: user hooks (plain shell commands from ~/.harbor/hooks.json —
        // not plugins: no Roslyn, no Assembly.Load, no plugin machinery).
        // Optional for the dispatcher below: a host without this registration
        // keeps the hooks-free path (GetService, not GetRequiredService).
        services.AddSingleton<IHookRunner>(sp => new HookRunner(
            logger: sp.GetRequiredService<ILogger<HookRunner>>()));
        // ROP-C П.5: the loop depends on the IToolDispatcher seam; the concrete
        // dispatcher logs under its own category instead of borrowing the
        // AgentLoop's (ROP-C П.8).
        services.AddSingleton<IToolDispatcher>(sp => new ToolDispatcher(
            sp.GetRequiredService<IToolRegistry>(),
            sp.GetRequiredService<IPermissionService>(),
            sp.GetRequiredService<IEventBus>(),
            sp.GetRequiredService<ILogger<ToolDispatcher>>(),
            sp.GetRequiredService<IApprovalCoordinator>(),
            sp.GetRequiredService<IToolRetryDecider>(),
            hookRunner: sp.GetService<IHookRunner>(),
            metrics: sp.GetService<IMetrics>()));
        // #480 A10: the run's cross-cutting behaviours are the CONTAINER's list.
        // AgentLoop used to spell them out as a literal in its own constructor,
        // which made a third run-level concern reachable only by editing the
        // class that runs the agent — an extension point that existed and could
        // not be delivered. Registration order is pipeline order, outermost
        // first: logging wraps permission.
        //
        // Each behaviour takes its OWN typed logger rather than borrowing the
        // loop's, which is the same call made for IToolDispatcher above
        // (ROP-C П.8) and the reason the product log category for these two is
        // `...Pipeline.LoggingBehavior` instead of `...Agents.AgentLoop`.
        services.AddSingleton<IPipelineBehavior>(sp => new LoggingBehavior(
            sp.GetRequiredService<ILogger<LoggingBehavior>>()));
        services.AddSingleton<IPipelineBehavior>(sp => new PermissionCheckBehavior(
            sp.GetRequiredService<ILogger<PermissionCheckBehavior>>()));
        // #1736: the scope-aware provider resolver — the seam that lets one
        // agent run in a scope with its own LLM client while every other agent
        // keeps the process-wide one.
        //
        // The two tables it holds start EMPTY: no agent is bound to a scope and
        // no scope declares a client, so every lookup falls through to the
        // process-wide provider registry and the product's behaviour is exactly
        // what it was before scopes existed. A host, a plugin or a test declares
        // what it needs by binding into this resolver — the loop reads the scope
        // the running agent is declared in.
        //
        // Registered as the concrete type FIRST and forwarded to the interface
        // second, so a binder can resolve the concrete resolver and bind into
        // the very instance the loop reads.
        services.AddSingleton<ScopedProviderResolver>(sp => new ScopedProviderResolver(
            sp.GetRequiredService<IProviderRegistry>()));
        services.AddSingleton<IScopedProviderResolver>(sp => sp.GetRequiredService<ScopedProviderResolver>());
        // #3384: one process-wide agent-message board. The loop publishes the
        // run's Info/Result messages through IAgentBoard; the concrete board is
        // registered first so a consumer can resolve the same instance directly.
        services.AddSingleton<AgentBoard>();
        services.AddSingleton<IAgentBoard>(sp => sp.GetRequiredService<AgentBoard>());
        services.AddSingleton<IAgentLoop, AgentLoop>();
        services.AddSingleton<DefaultAgent>();
        // sprint3-C C1: IAgent consumers get the tracing proxy (agent.turn span,
        // turn metrics, ambient correlation scope); DefaultAgent stays resolvable
        // for code that must bypass telemetry.
        services.AddSingleton<IAgent>(sp => new TracingAgentProxy(
            sp.GetRequiredService<DefaultAgent>(),
            sp.GetRequiredService<IMetrics>(),
            sp.GetRequiredService<ITracer>()));
        // Forward IAgentRunner → IAgent (canonical MS DI interface-forwarding pattern).
        services.AddSingleton<IAgentRunner>(sp => sp.GetRequiredService<IAgent>());

        // One event bus for the whole process: the same instance is visible to
        // the eager registries/plugins AND to the final container (the old CLI
        // built a second bus inside its temp provider — unified here).
        services.AddSingleton(ctx.EventBus);

        // #674: the headless owner of every diagnostic, from both producers —
        // language servers (structured, via ILspService) and tool output
        // (pattern-detected, because no core API reports it). Registered as a
        // singleton so it is constructed ONCE per process: its snapshot is the
        // single answer every renderer draws from, and a second instance would
        // be a second, silent truth. ILspService is resolved optionally — a
        // minimal host without one still gets the tool-output half, which is
        // exactly why the rows carry their producer.
        services.AddSingleton(sp => new DiagnosticsAggregator(
            sp.GetRequiredService<IEventBus>(),
            sp.GetService<Harbor.Abstractions.Lsp.ILspService>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>()
                .CreateLogger<DiagnosticsAggregator>()));

        // #1745: the harness-side oracle of what a turn changed in the
        // workspace. A singleton for the same reason the aggregator is one: it
        // is ONE answer about the workspace, and a second instance would be a
        // second, silent truth. It subscribes to the bus in its constructor,
        // so a host that never resolves it never observes anything — the
        // resolution happens at the composition root, before the first turn.
        services.AddSingleton(sp => new TurnChangeOracle(
            sp.GetRequiredService<IEventBus>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>()
                .CreateLogger<TurnChangeOracle>()));

        return services;
    }
}

/// <summary>
///     SG4: BCL <c>[LoggerMessage]</c> delegates for <see cref="CoreModule" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class CoreModuleLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Registering core services")]
    public static partial void RegisteringCoreServices(ILogger logger);
}
