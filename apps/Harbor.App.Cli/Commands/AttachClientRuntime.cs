#if HARBOR_WITH_DAEMON
using System.Runtime.CompilerServices;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Tools;
using Harbor.Application.Configuration;
using Harbor.Ipc;
using Microsoft.Extensions.Logging;

namespace Harbor.App.Cli.Commands;

/// <summary>
///     Client-side lifetime for an attach process: the raw IPC client, the
///     reconnecting decorator, and the event bus that starts only after the
///     first frame and the daemon handshake have both happened.
/// </summary>
internal sealed class AttachClientRuntime : IDisposable, IAsyncDisposable
{
    private static IHarborClient? s_catalogClient;
    private int _disposed;

    internal AttachClientRuntime(IHarborClient client, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        Reconnecting = new ReconnectingHarborClient(
            client, loggerFactory.CreateLogger<ReconnectingHarborClient>());
        EventBus = new DeferredEventBus(
            Reconnecting, loggerFactory.CreateLogger<IpcEventBus>());
        Volatile.Write(ref s_catalogClient, Reconnecting);
    }

    internal ReconnectingHarborClient Reconnecting { get; }

    internal DeferredEventBus EventBus { get; }

    /// <summary>
    ///     The reconnecting client the attach runtime drives. Client registries
    ///     constructed through the one-argument attach wiring use it to query the
    ///     daemon catalog over IPC.
    /// </summary>
    internal static IHarborClient? CatalogClient => Volatile.Read(ref s_catalogClient);

    public void Dispose()
    {
        EventBus.Dispose();
        ClearCatalogClient();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        EventBus.Dispose();
        ClearCatalogClient();
        try
        {
            await Reconnecting.DisposeAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void ClearCatalogClient()
    {
        IHarborClient? current = Volatile.Read(ref s_catalogClient);
        if (ReferenceEquals(current, Reconnecting))
        {
            Volatile.Write(ref s_catalogClient, null);
        }
    }
}

/// <summary>
///     Synchronous catalog reads for the attach UI's sync registry interfaces.
///     The daemon owns the catalog; the attach process only asks over IPC.
/// </summary>
internal static class ClientCatalogRpc
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    internal static bool TryRead<T>(
        IHarborClient? client,
        Func<IHarborClient, CancellationToken, Task<Result<T>>> operation,
        out T value)
    {
        value = default!;
        if (client is null || !client.IsConnected)
            return false;

        try
        {
            using var cts = new CancellationTokenSource(Timeout);
            Result<T> result = operation(client, cts.Token)
                .ConfigureAwait(false).GetAwaiter().GetResult();
            if (result.IsFailure)
                return false;

            value = result.Value;
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception)
        {
            // The UI falls back to the session's local view; a catalog RPC
            // failure must never crash the command palette.
            return false;
        }

        return false;
    }
}

/// <summary>
///     Marks the agent that drives a thin attach REPL. The wrapper keeps the
///     client-specific startup rules (no setup discovery, no initial lost /
///     restored notices) separate from the direct <see cref="RemoteAgent" />
///     test and embedding paths.
/// </summary>
internal sealed class ThinAttachAgent(RemoteAgent inner) : IAgent
{
    private readonly RemoteAgent _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    public Maybe<AgentState> State => _inner.State;
    public CancellationToken AbortToken => _inner.AbortToken;
    public void RequestAbort() => _inner.RequestAbort();
    public Task<Result> PromptAsync(string text, CancellationToken ct = default) => _inner.PromptAsync(text, ct);
    public Task<Result> PromptAsync(UserMessage message, CancellationToken ct = default) => _inner.PromptAsync(message, ct);
    public Task WaitForIdleAsync(CancellationToken ct = default) => _inner.WaitForIdleAsync(ct);
    public void ResetAbortSource() => _inner.ResetAbortSource();
    public IDisposable Subscribe(Func<AgentEvent, CancellationToken, ValueTask> listener) => _inner.Subscribe(listener);
    public void Initialize(Session session, AgentDefinition agent) => _inner.Initialize(session, agent);
    public void Steer(AgentMessage message) => _inner.Steer(message);
    public void Dispose() => _inner.Dispose();
}

/// <summary>
///     Event bus that buffers subscribers until the session handshake attaches
///     the real <see cref="IpcEventBus" />. Keeping the pump off until then is
///     what lets the first frame paint before any connection attempt.
/// </summary>
internal sealed class DeferredEventBus(IHarborClient client, ILogger logger) : IEventBus, IDisposable
{
    private readonly Lock _gate = new();
    private readonly List<PendingSubscription> _pending = [];
    private IpcEventBus? _inner;
    private bool _disposed;

    public Task PublishAsync(AgentEvent @event, CancellationToken ct = default) => Task.CompletedTask;

    public IDisposable Subscribe(Func<AgentEvent, CancellationToken, ValueTask> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (_gate)
        {
            if (_disposed)
            {
                return NopDisposable.Instance;
            }

            if (_inner is not null)
            {
                return _inner.Subscribe(handler);
            }

            var pending = new PendingSubscription(handler);
            _pending.Add(pending);
            return new Subscription(this, pending);
        }
    }

    public IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, ValueTask> handler)
        where TEvent : AgentEvent
    {
        ArgumentNullException.ThrowIfNull(handler);
        return Subscribe((evt, ct) => evt is TEvent typed ? handler(typed, ct) : ValueTask.CompletedTask);
    }

    public IReadOnlyList<AgentEvent> GetScrollback(int maxEvents) => Array.Empty<AgentEvent>();

    internal void Attach(string sessionId)
    {
        ArgumentException.ThrowIfNullOrEmpty(sessionId);
        lock (_gate)
        {
            if (_disposed || _inner is not null)
            {
                return;
            }

            _inner = new IpcEventBus(client, sessionId, logger);
            foreach (PendingSubscription pending in _pending)
            {
                if (!pending.Disposed)
                {
                    pending.Inner = _inner.Subscribe(pending.Handler);
                }
            }

            _pending.Clear();
        }
    }

    public void Dispose()
    {
        IpcEventBus? inner;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            inner = _inner;
            _inner = null;
            _pending.Clear();
        }

        inner?.Dispose();
    }

    private void Unsubscribe(PendingSubscription pending)
    {
        lock (_gate)
        {
            pending.Disposed = true;
            pending.Inner?.Dispose();
            pending.Inner = null;
            _pending.Remove(pending);
        }
    }

    private sealed class PendingSubscription(Func<AgentEvent, CancellationToken, ValueTask> handler)
    {
        public Func<AgentEvent, CancellationToken, ValueTask> Handler { get; } = handler;
        public IDisposable? Inner { get; set; }
        public bool Disposed { get; set; }
    }

    private sealed class Subscription(DeferredEventBus owner, PendingSubscription pending) : IDisposable
    {
        public void Dispose() => owner.Unsubscribe(pending);
    }

    private sealed class NopDisposable : IDisposable
    {
        public static NopDisposable Instance { get; } = new();
        public void Dispose()
        {
        }
    }
}

/// <summary>
///     Client-side view of the daemon's provider catalog. No provider clients
///     or JSON discovery exist in the attach process; the model list crosses
///     IPC only when a user action asks for it.
/// </summary>
internal sealed class ClientProviderRegistry(IHarborClient client) : IProviderRegistry
{
    public IReadOnlyList<ProviderId> GetRegisteredProviderIds() =>
        ClientCatalogRpc.TryRead<IReadOnlyList<ProviderId>>(
            client,
            static (c, ct) => c.ListProvidersAsync(ct),
            out IReadOnlyList<ProviderId> ids)
            ? ids
            : Array.Empty<ProviderId>();

    public Result<ILlmClient> GetClient(ProviderId providerId)
    {
        if (!client.IsConnected)
        {
            return Result.Failure<ILlmClient>("Not connected to the Harbor daemon.");
        }

        IReadOnlyList<ProviderId> registered = GetRegisteredProviderIds();
        for (int i = 0; i < registered.Count; i++)
        {
            if (registered[i] == providerId)
            {
                return Result.Success<ILlmClient>(new RemoteProviderModelClient(client, providerId));
            }
        }

        return Result.Failure<ILlmClient>($"Provider '{providerId}' is not registered.");
    }

    public async Task<Result<IReadOnlyList<ModelInfo>>> GetAllModelsAsync(
        CancellationToken cancellationToken = default)
    {
        if (!client.IsConnected)
        {
            return Result.Failure<IReadOnlyList<ModelInfo>>("Not connected to the Harbor daemon.");
        }

        try
        {
            return await client.ListModelsAsync(null, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result.Failure<IReadOnlyList<ModelInfo>>(ex.Message);
        }
    }

    public async Task<Result<IReadOnlyList<ModelInfo>>> GetModelsCachedAsync(
        ProviderId providerId, CancellationToken cancellationToken = default)
    {
        if (!client.IsConnected)
        {
            return Result.Failure<IReadOnlyList<ModelInfo>>("Not connected to the Harbor daemon.");
        }

        try
        {
            return await client.ListModelsAsync(providerId.Value, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Result.Failure<IReadOnlyList<ModelInfo>>(ex.Message);
        }
    }

    public void Register(ProviderId providerId, Func<ILlmClient> factory)
    {
    }

    public Result Unregister(ProviderId providerId) =>
        Result.Failure($"Provider '{providerId}' is not registered in the attach client.");
}

/// <summary>
///     Provider-client facade whose model listing crosses IPC to the daemon.
///     The attach process has no HTTP provider clients; streaming stays on the
///     daemon's agent loop.
/// </summary>
internal sealed class RemoteProviderModelClient : ILlmClient
{
    private readonly IHarborClient _client;

    internal RemoteProviderModelClient(IHarborClient client, ProviderId providerId)
    {
        _client = client;
        ProviderId = providerId;
    }

    public ProviderId ProviderId { get; }

    public async Task<Result<IReadOnlyList<ModelInfo>>> GetModelsAsync(
        CancellationToken cancellationToken = default) =>
        await _client.ListModelsAsync(ProviderId.Value, cancellationToken).ConfigureAwait(false);

    public async IAsyncEnumerable<LlmEvent> StreamAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        yield return new ErrorEvent("LLM streaming runs in the Harbor daemon, not in the attach client.");
    }
}

/// <summary>
///     Client-side agent lookup. The daemon owns the agent registry; the
///     attach process only needs a synthetic definition for the active
///     session so session switches and prompt headers can describe it.
/// </summary>
internal sealed class ClientAgentRegistry : IAgentRegistry
{
    private readonly IHarborClient? _client;
    private readonly Lock _gate = new();
    private string _agent = IdentityConfig.FallbackAgent;
    private string _model = IdentityConfig.FallbackModelRef.ModelId;
    private string _provider = IdentityConfig.FallbackProvider;

    internal ClientAgentRegistry(Session session)
        : this(session, client: null)
    {
    }

    internal ClientAgentRegistry(Session session, IHarborClient? client)
    {
        ArgumentNullException.ThrowIfNull(session);
        _client = client ?? AttachClientRuntime.CatalogClient;
        SetSession(session);
    }

    internal void SetSession(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (_gate)
        {
            _agent = session.Agent;
            _model = session.Model;
            _provider = session.ProviderId;
        }
    }

    public IReadOnlyList<AgentDefinition> GetAllAgents()
    {
        if (TryGetDaemonAgents(out IReadOnlyList<AgentDefinition> remote) && remote.Count > 0)
        {
            return remote;
        }

        lock (_gate)
        {
            return [Create(_model, _provider, _agent)];
        }
    }

    public Result<AgentDefinition> GetAgent(AgentName name)
    {
        if (TryGetDaemonAgents(out IReadOnlyList<AgentDefinition> remote) && remote.Count > 0)
        {
            for (int i = 0; i < remote.Count; i++)
            {
                if (string.Equals(remote[i].Name.Value, name.Value, StringComparison.OrdinalIgnoreCase))
                {
                    return Result.Success(remote[i]);
                }
            }

            return Result.Failure<AgentDefinition>($"Agent '{name.Value}' is not registered.");
        }

        lock (_gate)
        {
            return Result.Success(Create(_model, _provider, name.Value));
        }
    }

    public Result Register(AgentDefinition agent) => Result.Success();

    public Result Unregister(AgentName name) =>
        Result.Failure($"Agent '{name.Value}' is owned by the Harbor daemon.");

    private bool TryGetDaemonAgents(out IReadOnlyList<AgentDefinition> agents) =>
        ClientCatalogRpc.TryRead<IReadOnlyList<AgentDefinition>>(
            _client,
            static (c, ct) => c.ListAgentsAsync(ct),
            out agents);

    private static AgentDefinition Create(string model, string provider, string agentName)
    {
        Result<AgentName> parsed = AgentName.TryCreate(agentName);
        AgentName name = parsed.IsSuccess ? parsed.Value : AgentName.Create(AgentName.Fallback);
        return new AgentDefinition(
            name,
            agentName,
            "Attached session agent",
            model,
            provider,
            PermissionRuleset.Default);
    }
}

/// <summary>
///     Empty tool registry for the attach client: tools execute on the daemon
///     and this process has no tool implementations or safety declarations.
/// </summary>
internal sealed class ClientToolRegistry : IToolRegistry
{
    public IReadOnlyList<ToolDescriptor> GetAllTools() => Array.Empty<ToolDescriptor>();

    public IReadOnlyList<ToolDescriptor> ResolveTools(
        string agentName, PermissionRuleset? sessionPermission = null) => Array.Empty<ToolDescriptor>();

    public Result<ITool> GetTool(ToolName name) =>
        Result.Failure<ITool>($"Tool '{name.Value}' runs in the Harbor daemon, not in the attach client.");

    public IReadOnlyList<IArgSafetyPolicy> SafetyPolicies => Array.Empty<IArgSafetyPolicy>();

    public Result Register(ITool tool) =>
        Result.Failure("Tools are not registered in the attach client.");

    public Result Unregister(ToolName name) =>
        Result.Failure($"Tool '{name.Value}' is not registered in the attach client.");
}
#endif
