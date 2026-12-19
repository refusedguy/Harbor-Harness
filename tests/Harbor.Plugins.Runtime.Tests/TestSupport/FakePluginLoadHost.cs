using System.Collections.Concurrent;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.Plugins.Abstractions;
using Harbor.Terminal.Abstractions;
using Harbor.Terminal.Abstractions.Plugins;
using Harbor.Ui.Framework.Panels;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Harbor.Registries.Events;
namespace Harbor.Plugins.Runtime.Tests.TestSupport;
/// <summary>
///     In-memory <see cref="IPluginLoadHost" /> for tests. Captures all Register* calls
///     so tests can assert on them. Thread-safe via ConcurrentDictionary / locks.
/// </summary>
public sealed class FakePluginLoadHost : IPluginLoadHost, IReversiblePluginLoadHost
{
    private readonly ConcurrentDictionary<AgentName, AgentDefinition> _agents = new();
    private readonly List<IPanelProvider> _panelProviders = new();
    private readonly ConcurrentDictionary<ProviderId, Func<ILlmClient>> _providers = new();
    private readonly ConcurrentDictionary<string, Func<ISessionStore>> _sessionStores = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ITool> _tools = new();
    private readonly ConcurrentDictionary<string, (IReadOnlyList<string>? Aliases, Func<ITuiRenderer> Factory)> _tuiBackends =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ITuiPlugin> _tuiPlugins = new();

    /// <summary>Initialize the fake host with empty registries.</summary>
    public FakePluginLoadHost()
    {
        Services = new ServiceCollection();
        Configuration = new ConfigurationBuilder().Build();
        LoggerFactory = NullLoggerFactory.Instance;
    }

    /// <summary>All tools registered via <see cref="RegisterTool" />.</summary>
    public IReadOnlyList<ITool> RegisteredTools => _tools.Values.ToArray();

    /// <summary>All provider ids registered via <see cref="RegisterProvider" />.</summary>
    public IReadOnlyList<ProviderId> RegisteredProviderIds => _providers.Keys.ToArray();

    /// <summary>The factory registered for a provider, or <c>null</c> when absent.</summary>
    public Func<ILlmClient>? ProviderFactoryFor(ProviderId providerId) =>
        _providers.TryGetValue(providerId, out var factory) ? factory : null;

    /// <summary>All agents registered via <see cref="RegisterAgent" />.</summary>
    public IReadOnlyList<AgentDefinition> RegisteredAgents => _agents.Values.ToArray();

    /// <summary>All TUI plugins registered via <see cref="RegisterTuiPlugin" />.</summary>
    public IReadOnlyList<ITuiPlugin> RegisteredTuiPlugins
    {
        get
        {
            lock (_tuiPlugins) { return _tuiPlugins.ToArray(); }
        }
    }

    /// <summary>All panel providers registered via <see cref="RegisterPanelProvider" />.</summary>
    public IReadOnlyList<IPanelProvider> RegisteredPanelProviders
    {
        get
        {
            lock (_panelProviders) { return _panelProviders.ToArray(); }
        }
    }

    /// <inheritdoc />
    public IServiceCollection Services { get; }

    /// <inheritdoc />
    public IConfiguration Configuration { get; }

    /// <inheritdoc />
    public ILoggerFactory LoggerFactory { get; }

    /// <inheritdoc />
    public IEventBus EventBus
    {
        get;
    } = new InMemoryEventBus(NullLogger<InMemoryEventBus>.Instance);

    /// <inheritdoc />
    public Result RegisterTool(ITool tool)
    {
        return _tools.TryAdd(tool.Name.Value, tool)
            ? Result.Success()
            : Result.Failure($"Tool '{tool.Name}' already registered.");
    }

    /// <inheritdoc />
    public Result RegisterProvider(ProviderId providerId, Func<ILlmClient> factory)
    {
        _providers[providerId] = factory;
        return Result.Success();
    }

    /// <inheritdoc />
    public Result RegisterAgent(AgentDefinition agent)
    {
        return _agents.TryAdd(agent.Name, agent)
            ? Result.Success()
            : Result.Failure($"Agent '{agent.Name}' already registered.");
    }

    /// <inheritdoc />
    public Result RegisterTuiPlugin(ITuiPlugin plugin)
    {
        lock (_tuiPlugins) { _tuiPlugins.Add(plugin); }
        return Result.Success();
    }

    /// <inheritdoc />
    public Result RegisterPanelProvider(IPanelProvider panel)
    {
        lock (_panelProviders) { _panelProviders.Add(panel); }
        return Result.Success();
    }

    /// <inheritdoc />
    public Result RegisterSessionStore(string backendId, Func<ISessionStore> factory) =>
        string.IsNullOrWhiteSpace(backendId)
            ? Result.Failure("Session-store backend id must be a non-empty string.")
            : _sessionStores.TryAdd(backendId, factory)
                ? Result.Success()
                : Result.Failure($"Session store '{backendId}' already registered.");

    /// <inheritdoc />
    public Result RegisterTuiBackend(string backendId, IReadOnlyList<string>? aliases, Func<ITuiRenderer> factory) =>
        string.IsNullOrWhiteSpace(backendId)
            ? Result.Failure("TUI backend id must be a non-empty string.")
            : _tuiBackends.TryAdd(backendId, (aliases, factory))
                ? Result.Success()
                : Result.Failure($"TUI backend '{backendId}' already registered.");

    /// <summary>Backend ids registered via <see cref="RegisterSessionStore" />.</summary>
    public IReadOnlyList<string> RegisteredSessionStores => _sessionStores.Keys.ToArray();

    /// <summary>Backend ids registered via <see cref="RegisterTuiBackend" />.</summary>
    public IReadOnlyList<string> RegisteredTuiBackends => _tuiBackends.Keys.ToArray();

    // ── The undo half (#1737) ───────────────────────────────────────────────────
    //
    // The fake host can take a registration back, so a test can assert that a
    // stop removed EXACTLY what the plugin registered.

    /// <inheritdoc />
    public Result UnregisterTool(ToolName name)
    {
        return _tools.TryRemove(name.Value, out _)
            ? Result.Success()
            : Result.Failure($"Tool '{name.Value}' is not registered.");
    }

    /// <inheritdoc />
    public Result UnregisterProvider(ProviderId providerId)
    {
        return _providers.TryRemove(providerId, out _)
            ? Result.Success()
            : Result.Failure($"Provider '{providerId.Value}' is not registered.");
    }

    /// <inheritdoc />
    public Result UnregisterAgent(AgentName name)
    {
        return _agents.TryRemove(name, out _)
            ? Result.Success()
            : Result.Failure($"Agent '{name.Value}' is not registered.");
    }

    /// <inheritdoc />
    public Result UnregisterTuiPlugin(string name)
        => RemoveAndReport(_tuiPlugins, plugin => plugin.Name, name, "TUI plugin");

    /// <inheritdoc />
    public Result UnregisterPanelProvider(string panelId)
        => RemoveAndReport(_panelProviders, panel => panel.Id, panelId, "Panel");

    /// <summary>
    ///     Take the registration out and say whether it was there. The two
    ///     registrations a plugin can hold are the same rule over two lists, and
    ///     two copies of one rule are two places to fix the same bug.
    /// </summary>
    private static Result RemoveAndReport<T>(List<T> items, Func<T, string> keyOf, string key, string kind)
    {
        lock (items)
        {
            int removed = items.RemoveAll(item => string.Equals(keyOf(item), key, StringComparison.Ordinal));
            return removed == 0
                ? Result.Failure($"{kind} '{key}' is not registered.")
                : Result.Success();
        }
    }

    /// <inheritdoc />
    public Result UnregisterSessionStore(string backendId)
    {
        return _sessionStores.TryRemove(backendId, out _)
            ? Result.Success()
            : Result.Failure($"Session store '{backendId}' is not registered.");
    }

    /// <inheritdoc />
    public Result UnregisterTuiBackend(string backendId)
    {
        return _tuiBackends.TryRemove(backendId, out _)
            ? Result.Success()
            : Result.Failure($"TUI backend '{backendId}' is not registered.");
    }
}
