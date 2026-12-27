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

namespace Harbor.App.Cli.Commands;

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

    internal ClientAgentRegistry(Session session, IHarborClient? client)
    {
        ArgumentNullException.ThrowIfNull(session);
        _client = client;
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
