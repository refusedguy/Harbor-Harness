using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Filesystem;
using Harbor.Abstractions.Git;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.Application.Configuration;
using Harbor.Application.Diagnostics;
using Harbor.Application.Filesystem;
using Harbor.Application.Interaction;
using Harbor.Application.Observability;
using Harbor.Application.Permissions;
using Harbor.Ipc.Operations;
using Harbor.Ipc.Protocol;
using Harbor.Registries.Tools;
using Harbor.Storage.Memory;
using Harbor.Ui.Framework.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Harbor.Registries.Agents;
using Harbor.Registries.Providers;
using Harbor.Registries.Events;

namespace Harbor.Ipc.Tests;

/// <summary>
///     Test helpers: build a minimal in-process service provider wired
///     with all the application-layer services that IHarborClient needs.
/// </summary>
internal static class TestHost
{
    /// <summary>
    ///     Build a service provider with InMemorySessionStore, AgentRegistry,
    ///     ToolRegistry (empty), ProviderRegistry (empty), InMemoryEventBus,
    ///     a no-op IAgent stub and the shared daemon operations over all of
    ///     them. Used by tests that need a working IHarborClient without a
    ///     real LLM provider.
    /// </summary>
    public static IServiceProvider Build(Action<IServiceCollection>? configure = null, bool includeBroker = true)
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Debug));
        services.AddSingleton<IConfigStore, TestConfigStore>();
        services.AddSingleton<AuthStore>(sp => new AuthStore(
            sp.GetRequiredService<IConfigStore>(),
            sp.GetRequiredService<ILogger<AuthStore>>()));
        services.AddSingleton<ISessionStore, MemorySessionStore>();
        services.AddSingleton<IEventBus>(sp => new InMemoryEventBus(sp.GetRequiredService<ILogger<InMemoryEventBus>>()));
        services.AddSingleton<IAgentRegistry, AgentRegistry>();
        services.AddSingleton<IToolRegistry, ToolRegistry>();
        services.AddSingleton<IProviderRegistry>(sp => new ProviderRegistry(sp.GetRequiredService<ILogger<ProviderRegistry>>()));
        services.AddSingleton<IAgent, StubAgent>();
        services.AddSingleton<IProviderHealthCheck, StubProviderHealthCheck>();
        services.AddSingleton<IGitQuery, StubGitQuery>();
        services.AddSingleton<IDirectoryLister, SystemDirectoryLister>();
        services.AddSingleton<IFileTreePolicy, DefaultFileTreePolicy>();
        services.AddSingleton<IDiagnosticsPanel>(new InMemoryDiagnosticsPanel());
        services.AddSingleton(sp => new DiagnosticsAggregator(
            sp.GetRequiredService<IEventBus>(),
            null,
            sp.GetRequiredService<ILogger<DiagnosticsAggregator>>()));
        services.AddSingleton(sp => new TurnChangeOracle(
            sp.GetRequiredService<IEventBus>(),
            sp.GetRequiredService<ILogger<TurnChangeOracle>>()));
        services.AddSingleton(sp => new UserQuestionService(
            sp.GetRequiredService<ILogger<UserQuestionService>>()));
        services.AddSingleton<Harbor.Abstractions.Interaction.IUserQuestionService>(
            sp => sp.GetRequiredService<UserQuestionService>());
        services.AddSingleton(sp => new PermissionService(
            sp.GetRequiredService<IAgentRegistry>(),
            sp.GetRequiredService<ILogger<PermissionService>>()));
        services.AddSingleton<Harbor.Abstractions.Permissions.IPermissionService>(
            sp => sp.GetRequiredService<PermissionService>());
        configure?.Invoke(services);
        if (includeBroker)
        {
            services.AddSingleton(sp =>
            {
                var broker = new InteractionBroker(
                    sp.GetRequiredService<IAgent>(),
                    sp.GetRequiredService<ILogger<InteractionBroker>>());
                broker.AttachTo(
                    sp.GetRequiredService<PermissionService>(),
                    sp.GetRequiredService<UserQuestionService>());
                return broker;
            });
        }

        services.AddSingleton(sp => new HarborDaemonOperations(
            sp.GetRequiredService<IAgent>(),
            sp.GetRequiredService<IAgentRegistry>(),
            sp.GetRequiredService<ISessionStore>(),
            sp.GetRequiredService<IProviderRegistry>(),
            configStore: sp.GetService<IConfigStore>(),
            authStore: sp.GetService<AuthStore>(),
            healthCheck: sp.GetService<IProviderHealthCheck>(),
            diagnostics: sp.GetService<DiagnosticsAggregator>(),
            turnChanges: sp.GetService<TurnChangeOracle>(),
            git: sp.GetService<IGitQuery>(),
            directoryLister: sp.GetService<IDirectoryLister>(),
            fileTreePolicy: sp.GetService<IFileTreePolicy>(),
            logPanel: sp.GetService<IDiagnosticsPanel>()));
        return services.BuildServiceProvider();
    }

    public static HarborDaemonOperations Operations(IServiceProvider sp) =>
        sp.GetRequiredService<HarborDaemonOperations>();

    /// <summary>
    ///     Build the shipped request dispatcher over the test host's services.
    /// </summary>
    public static RequestDispatcher BuildDispatcher(
        IServiceProvider sp,
        ILogger<RequestDispatcher>? logger = null,
        bool includeBroker = true)
    {
        var leases = new SessionLeaseRegistry();
        var broadcaster = new EventBroadcaster(
            sp.GetRequiredService<IEventBus>(),
            new LoggerFactory().CreateLogger<EventBroadcaster>(),
            leases);
        InteractionBroker? broker = includeBroker ? sp.GetService<InteractionBroker>() : null;
        RequestHandlerRegistry registry = RequestHandlerRegistry.CreateDefault(
            sp.GetRequiredService<IAgent>(),
            sp.GetRequiredService<IAgentRegistry>(),
            sp.GetRequiredService<ISessionStore>(),
            sp.GetRequiredService<IProviderRegistry>(),
            sp.GetRequiredService<IToolRegistry>(),
            broadcaster,
            leases,
            operations: sp.GetService<HarborDaemonOperations>(),
            interactions: broker);
        return new RequestDispatcher(
            registry,
            leases,
            logger ?? new LoggerFactory().CreateLogger<RequestDispatcher>());
    }

    /// <summary>
    ///     Build a unique pipe name per test to avoid collisions when tests
    ///     run in parallel.
    /// </summary>
    /// <remarks>
    ///     The transport appends <c>.sock</c> and binds the name as a Unix
    ///     domain socket path under the OS temp dir. macOS caps socket paths
    ///     at 104 chars and its default TMPDIR already eats ~49, so the old
    ///     full 32-hex GUID suffix threw ArgumentOutOfRangeException on
    ///     macos-latest. An 8-hex suffix (4·10⁹ space) is collision-proof
    ///     for a test run.
    /// </remarks>
    public static string UniquePipeName(string prefix)
    {
        string id = Guid.NewGuid().ToString("N")[..8];
        return $"{prefix}-{id}".ToLowerInvariant();
    }
}

/// <summary>In-memory config store for IPC settings/auth tests.</summary>
internal sealed class TestConfigStore : IConfigStore
{
    private readonly Lock _lock = new();
    private HarborConfig _config;

    public TestConfigStore(HarborConfig? initial = null)
    {
        _config = initial ?? HarborConfig.Default;
    }

    public HarborConfig Snapshot
    {
        get
        {
            lock (_lock)
            {
                return _config;
            }
        }
    }

    public Task<Result<HarborConfig>> LoadAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            return Task.FromResult(Result.Success(_config));
        }
    }

    public Task<Result> SaveAsync(HarborConfig config, CancellationToken ct = default)
    {
        Result validation = config.Validate();
        if (validation.IsFailure)
        {
            return Task.FromResult(validation);
        }

        lock (_lock)
        {
            _config = config;
        }

        return Task.FromResult(Result.Success());
    }

    public Task<Result> UpdateAsync(Func<HarborConfig, HarborConfig> updater, CancellationToken ct = default)
    {
        lock (_lock)
        {
            HarborConfig candidate = updater(_config);
            Result validation = candidate.Validate();
            if (validation.IsFailure)
            {
                return Task.FromResult(validation);
            }

            _config = candidate;
            return Task.FromResult(Result.Success());
        }
    }

    public Task<Result<string>> GetApiKeyAsync(string providerId, CancellationToken ct = default)
    {
        lock (_lock)
        {
            return _config.ApiKeys.TryGetValue(providerId, out string? key) && !string.IsNullOrEmpty(key)
                ? Task.FromResult(Result.Success(key))
                : Task.FromResult(Result.Failure<string>($"No API key for '{providerId}'."));
        }
    }
}

/// <summary>Configurable provider health check double.</summary>
internal sealed class StubProviderHealthCheck : IProviderHealthCheck
{
    public Result<ProviderHealth> Health { get; set; } = Result.Success(new ProviderHealth(5, 1));

    public int Calls { get; private set; }

    public Task<Result<ProviderHealth>> CheckAsync(ProviderId providerId, CancellationToken cancellationToken = default)
    {
        Calls++;
        return Task.FromResult(Health);
    }
}

/// <summary>Configurable git query double.</summary>
internal sealed class StubGitQuery : IGitQuery
{
    public GitWorkspaceStatus Status { get; set; } = new("main", false, 0, "2 hours ago");

    public IReadOnlyList<GitWorktreeInfo> Worktrees { get; set; } =
    [
        new GitWorktreeInfo("/repo", "main", false),
    ];

    public GitWorkspaceStatus GetStatus(string directory, CancellationToken cancellationToken = default) => Status;

    public IReadOnlyList<GitWorktreeInfo> ListWorktrees(string directory, CancellationToken cancellationToken = default) =>
        Worktrees;
}
