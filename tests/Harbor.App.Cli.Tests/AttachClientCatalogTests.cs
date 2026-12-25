using System.Runtime.CompilerServices;
using System.Threading.Channels;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.App.Cli.Commands;
using Harbor.Ipc;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     Attach client catalog path: provider, model and agent queries must cross
///     IPC to the daemon instead of returning an empty local registry.
/// </summary>
public class AttachClientCatalogTests
{
    private static readonly ModelInfo KilocodeModel = new(
        "tencent/hy3:free", "kilocode", "Hy3 Free", 128_000, 8_000,
        false, false, true, new Pricing(0m, 0m), "openai");

    [Test]
    public async Task ClientProviderRegistry_QueriesProvidersModelsAndClientOverIpc()
    {
        ProviderId kilocode = ProviderId.Create("kilocode");
        var client = new CatalogClient
        {
            Providers = [kilocode],
            Models = [KilocodeModel],
        };
        var registry = new ClientProviderRegistry(client);

        IReadOnlyList<ProviderId> ids = registry.GetRegisteredProviderIds();
        await Assert.That(ids.Select(id => id.Value)).IsEquivalentTo(new[] { "kilocode" });

        Result<ILlmClient> selected = registry.GetClient(kilocode);
        await Assert.That(selected.IsSuccess).IsTrue();
        Result<IReadOnlyList<ModelInfo>> perProvider = await selected.Value.GetModelsAsync();
        await Assert.That(perProvider.IsSuccess).IsTrue();
        await Assert.That(perProvider.Value.Single().Id).IsEqualTo("tencent/hy3:free");

        Result<IReadOnlyList<ModelInfo>> all = await registry.GetAllModelsAsync();
        await Assert.That(all.IsSuccess).IsTrue();
        await Assert.That(all.Value.Single().Id).IsEqualTo("tencent/hy3:free");

        await Assert.That(client.ModelRequests).IsEquivalentTo(new string?[] { "kilocode", null });
    }

    [Test]
    public async Task ClientProviderRegistry_GetClient_UnknownProviderFails()
    {
        var client = new CatalogClient { Providers = [ProviderId.Create("kilocode")] };
        var registry = new ClientProviderRegistry(client);

        Result<ILlmClient> result = registry.GetClient(ProviderId.Create("missing"));

        await Assert.That(result.IsFailure).IsTrue();
    }

    [Test]
    public async Task ClientAgentRegistry_QueriesDaemonAgentsOverIpc()
    {
        Session session = Session.Create("/tmp/attach-catalog", "code", "kilocode", "tencent/hy3:free");
        AgentDefinition code = AgentDefinition.CodeDefault("tencent/hy3:free", "kilocode");
        AgentDefinition plan = AgentDefinition.PlanDefault("tencent/hy3:free", "kilocode");
        var client = new CatalogClient { Agents = [code, plan] };
        var registry = new ClientAgentRegistry(session, client);

        IReadOnlyList<AgentDefinition> all = registry.GetAllAgents();
        await Assert.That(all.Select(a => a.Name.Value).Order(StringComparer.Ordinal))
            .IsEquivalentTo(new[] { "code", "plan" });

        Result<AgentDefinition> resolved = registry.GetAgent(AgentName.Create("plan"));
        await Assert.That(resolved.IsSuccess).IsTrue();
        await Assert.That(resolved.Value.Description).Contains("planning");

        Result<AgentDefinition> missing = registry.GetAgent(AgentName.Create("missing"));
        await Assert.That(missing.IsFailure).IsTrue();
    }

    [Test]
    public async Task ClientAgentRegistry_FallsBackToSessionAgentWhenDaemonUnavailable()
    {
        Session session = Session.Create("/tmp/attach-catalog", "code", "kilocode", "tencent/hy3:free");
        var client = new CatalogClient { Connected = false };
        var registry = new ClientAgentRegistry(session, client);

        IReadOnlyList<AgentDefinition> all = registry.GetAllAgents();

        await Assert.That(all.Count).IsEqualTo(1);
        await Assert.That(all[0].Name.Value).IsEqualTo("code");
        await Assert.That(all[0].Model).IsEqualTo("tencent/hy3:free");
        await Assert.That(all[0].ProviderId).IsEqualTo("kilocode");
    }

    [Test]
    public async Task ReconnectingClient_ListAgents_DelegatesToInnerClient()
    {
        AgentDefinition code = AgentDefinition.CodeDefault("tencent/hy3:free", "kilocode");
        var inner = new CatalogClient { Agents = [code] };
        await using var reconnecting = new ReconnectingHarborClient(
            inner, NullLogger<ReconnectingHarborClient>.Instance, TimeSpan.FromMilliseconds(10));

        Result<IReadOnlyList<AgentDefinition>> result = await reconnecting.ListAgentsAsync();

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value.Single().Name.Value).IsEqualTo("code");
    }

    private sealed class CatalogClient : IHarborClient
    {
        private readonly Channel<HarborEvent> _events = Channel.CreateUnbounded<HarborEvent>();

        public bool Connected { get; set; } = true;
        public bool IsConnected => Connected;
        public IReadOnlyList<ProviderId> Providers { get; init; } = [];
        public IReadOnlyList<ModelInfo> Models { get; init; } = [];
        public IReadOnlyList<AgentDefinition> Agents { get; init; } = [];
        public List<string?> ModelRequests { get; } = [];

        public Task ConnectAsync(CancellationToken ct = default)
        {
            Connected = true;
            return Task.CompletedTask;
        }

        public Task DisconnectAsync(CancellationToken ct = default)
        {
            Connected = false;
            return Task.CompletedTask;
        }

        public Task<Result> StartAgentAsync(string sessionId, string agentName, CancellationToken ct = default) =>
            Task.FromResult(Result.Success());

        public Task<Result> AbortAgentAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success());

        public Task<Result> SendPromptAsync(string prompt, CancellationToken ct = default) =>
            Task.FromResult(Result.Success());

        public Task<Result<Session>> CreateSessionAsync(
            string dir, string agent, string provider, string model, CancellationToken ct = default) =>
            Task.FromResult(Result.Success(Session.Create(dir, agent, provider, model)));

        public Task<Result<IReadOnlyList<Session>>> ListSessionsAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<Session>>([]));

        public Task<Result<Session>> GetSessionAsync(string sessionId, CancellationToken ct = default) =>
            Task.FromResult(Result.Failure<Session>("not used"));

        public Task<Result> DeleteSessionAsync(string sessionId, CancellationToken ct = default) =>
            Task.FromResult(Result.Success());

        public Task<Result> UpdateSessionAsync(Session session, CancellationToken ct = default) =>
            Task.FromResult(Result.Success());

        public Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(
            string sessionId, CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<AgentMessage>>([]));

        public Task<Result<IReadOnlyList<AgentDefinition>>> ListAgentsAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success(Agents));

        public Task<Result<IReadOnlyList<ProviderId>>> ListProvidersAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success(Providers));

        public Task<Result<IReadOnlyList<ModelInfo>>> ListModelsAsync(
            string? providerId = null, CancellationToken ct = default)
        {
            ModelRequests.Add(providerId);
            IReadOnlyList<ModelInfo> models = providerId is null
                ? Models
                : Models.Where(m => string.Equals(m.ProviderId, providerId, StringComparison.OrdinalIgnoreCase)).ToArray();
            return Task.FromResult(Result.Success(models));
        }

        public Task<Result<IReadOnlyList<ToolDescriptor>>> ListToolsAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<ToolDescriptor>>([]));

        public async IAsyncEnumerable<HarborEvent> SubscribeToEventsAsync(
            [EnumeratorCancellation] CancellationToken ct = default,
            ulong? sinceSequence = null)
        {
            await foreach (HarborEvent evt in _events.Reader.ReadAllAsync(ct))
            {
                yield return evt;
            }
        }

        public ValueTask DisposeAsync()
        {
            Connected = false;
            return ValueTask.CompletedTask;
        }
    }
}
