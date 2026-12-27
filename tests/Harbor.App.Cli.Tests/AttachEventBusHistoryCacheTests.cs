using System.Runtime.CompilerServices;
using System.Threading.Channels;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Tools;
using Harbor.Ipc;
using Harbor.TestKit;
using Harbor.Ui.App.Client;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     F6: AgentStarted reuses cached history instead of re-fetching the full
///     transcript on every run, while reconnect and session switch refresh the
///     cache.
/// </summary>
public class AttachEventBusHistoryCacheTests
{
    [Test]
    public async Task AgentStarted_RepeatedRuns_FetchesHistoryOnlyOnce()
    {
        var client = new HistoryClient();
        client.Histories["s1"] = [TestMessages.User("hello", id: "u1", sessionId: "s1")];
        using var host = new HarborClientHost(client);
        host.Sessions.SetActiveSession("s1");
        var accepted = Channel.CreateUnbounded<AgentEvent>();
        using var subscription = host.Subscribe((evt, _) =>
        {
            accepted.Writer.TryWrite(evt);
            return ValueTask.CompletedTask;
        });

        client.Publish(new HarborEvent.AgentStarted("s1"));
        AgentStartEvent first = await NextStartAsync(accepted.Reader);
        client.Publish(new HarborEvent.AgentStarted("s1"));
        AgentStartEvent second = await NextStartAsync(accepted.Reader);

        await Assert.That(first.Messages.Count).IsEqualTo(1);
        await Assert.That(second.Messages.Count).IsEqualTo(1);
        await Assert.That(client.GetMessagesCallCount).IsEqualTo(1)
            .Because("the second AgentStarted must reuse the cached history for the session");
    }

    [Test]
    public async Task AgentStarted_UsesHandshakeHistoryCachedByTheReconnectingClient()
    {
        var client = new HistoryClient();
        client.Histories["s1"] = [TestMessages.User("handshake", id: "u1", sessionId: "s1")];
        var reconnecting = new ReconnectingHarborClient(client, NullLogger.Instance);

        Result<IReadOnlyList<AgentMessage>> handshake = await reconnecting.GetMessagesAsync("s1");
        await Assert.That(handshake).IsSuccessful();
        await Assert.That(client.GetMessagesCallCount).IsEqualTo(1);

        using var host = new HarborClientHost(
            reconnecting,
            cachedHistory: reconnecting.GetCachedHistory,
            historyGeneration: () => reconnecting.HistoryGeneration);
        host.Sessions.SetActiveSession("s1");
        var accepted = Channel.CreateUnbounded<AgentEvent>();
        using var subscription = host.Subscribe((evt, _) =>
        {
            accepted.Writer.TryWrite(evt);
            return ValueTask.CompletedTask;
        });

        client.Publish(new HarborEvent.AgentStarted("s1"));
        AgentStartEvent first = await NextStartAsync(accepted.Reader);
        client.Publish(new HarborEvent.AgentStarted("s1"));
        AgentStartEvent second = await NextStartAsync(accepted.Reader);

        await Assert.That(first.Messages.Count).IsEqualTo(1);
        await Assert.That(second.Messages.Count).IsEqualTo(1);
        await Assert.That(client.GetMessagesCallCount).IsEqualTo(1)
            .Because("the handshake history is already in memory; AgentStarted must not refetch it");
    }

    [Test]
    public async Task AgentStarted_AfterReconnect_RefetchesFreshHistory()
    {
        var client = new HistoryClient();
        client.Histories["s1"] = [TestMessages.User("before", id: "u1", sessionId: "s1")];
        var reconnecting = new ReconnectingHarborClient(
            client, NullLogger.Instance, reconnectDelay: TimeSpan.FromSeconds(30));

        Result<IReadOnlyList<AgentMessage>> handshake = await reconnecting.GetMessagesAsync("s1");
        await Assert.That(handshake).IsSuccessful();

        using var host = new HarborClientHost(
            reconnecting,
            cachedHistory: reconnecting.GetCachedHistory,
            historyGeneration: () => reconnecting.HistoryGeneration);
        host.Sessions.SetActiveSession("s1");
        var accepted = Channel.CreateUnbounded<AgentEvent>();
        using var subscription = host.Subscribe((evt, _) =>
        {
            accepted.Writer.TryWrite(evt);
            return ValueTask.CompletedTask;
        });

        client.Publish(new HarborEvent.AgentStarted("s1"));
        AgentStartEvent cached = await NextStartAsync(accepted.Reader);
        await Assert.That(cached.Messages.Count).IsEqualTo(1);
        await Assert.That(client.GetMessagesCallCount).IsEqualTo(1);

        await reconnecting.DisconnectAsync();
        client.Histories["s1"] =
        [
            TestMessages.User("before", id: "u1", sessionId: "s1"),
            TestMessages.User("after reconnect", id: "u2", sessionId: "s1"),
        ];

        client.Publish(new HarborEvent.AgentStarted("s1"));
        AgentStartEvent refreshed = await NextStartAsync(accepted.Reader);
        client.Publish(new HarborEvent.AgentStarted("s1"));
        AgentStartEvent reused = await NextStartAsync(accepted.Reader);

        await Assert.That(refreshed.Messages.Count).IsEqualTo(2)
            .Because("the reconnect must not serve the pre-drop history");
        await Assert.That(reused.Messages.Count).IsEqualTo(2);
        await Assert.That(client.GetMessagesCallCount).IsEqualTo(2);
    }

    [Test]
    public async Task AgentStarted_AfterSessionSwitch_UsesTheNewSessionsHistory()
    {
        var client = new HistoryClient();
        client.Histories["s1"] = [TestMessages.User("one", id: "u1", sessionId: "s1")];
        client.Histories["s2"] = [TestMessages.User("two", id: "u2", sessionId: "s2")];
        var reconnecting = new ReconnectingHarborClient(client, NullLogger.Instance);
        await reconnecting.GetMessagesAsync("s1");

        using var host = new HarborClientHost(
            reconnecting,
            cachedHistory: reconnecting.GetCachedHistory,
            historyGeneration: () => reconnecting.HistoryGeneration);
        host.Sessions.SetActiveSession("s1");
        var accepted = Channel.CreateUnbounded<AgentEvent>();
        using var subscription = host.Subscribe((evt, _) =>
        {
            accepted.Writer.TryWrite(evt);
            return ValueTask.CompletedTask;
        });

        client.Publish(new HarborEvent.AgentStarted("s1"));
        AgentStartEvent first = await NextStartAsync(accepted.Reader);
        await Assert.That(((UserMessage)first.Messages.Single()).Content).IsEqualTo("one");
        await Assert.That(client.GetMessagesCallCount).IsEqualTo(1);

        await reconnecting.GetMessagesAsync("s2");
        host.Sessions.SetActiveSession("s2");
        client.Publish(new HarborEvent.AgentStarted("s2"));
        AgentStartEvent second = await NextStartAsync(accepted.Reader);
        await Assert.That(((UserMessage)second.Messages.Single()).Content).IsEqualTo("two");
        await Assert.That(client.GetMessagesCallCount).IsEqualTo(2);

        host.Sessions.SetActiveSession("s1");
        client.Publish(new HarborEvent.AgentStarted("s1"));
        AgentStartEvent switchedBack = await NextStartAsync(accepted.Reader);
        await Assert.That(((UserMessage)switchedBack.Messages.Single()).Content).IsEqualTo("one")
            .Because("a session switch must never reuse the other session's cached history");
        await Assert.That(client.GetMessagesCallCount).IsEqualTo(3);
    }

    private static async Task<AgentStartEvent> NextStartAsync(ChannelReader<AgentEvent> reader)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            AgentEvent evt = await reader.ReadAsync(cts.Token).ConfigureAwait(false);
            if (evt is AgentStartEvent start)
                return start;
        }
    }

    private sealed class HistoryClient : IHarborClient
    {
        private readonly Channel<HarborEvent> _events = Channel.CreateUnbounded<HarborEvent>();
        private int _getMessagesCalls;
        private bool _connected = true;

        public Dictionary<string, IReadOnlyList<AgentMessage>> Histories { get; } = new(StringComparer.Ordinal);

        public int GetMessagesCallCount => Volatile.Read(ref _getMessagesCalls);

        public bool IsConnected => _connected;

        public void Publish(HarborEvent evt) => _events.Writer.TryWrite(evt);

        public Task ConnectAsync(CancellationToken ct = default)
        {
            _connected = true;
            return Task.CompletedTask;
        }

        public Task DisconnectAsync(CancellationToken ct = default)
        {
            _connected = false;
            return Task.CompletedTask;
        }

        public Task<Result> StartAgentAsync(string sessionId, string agentName, CancellationToken ct = default) =>
            Task.FromResult(Result.Success());

        public Task<Result> AbortAgentAsync(CancellationToken ct = default) => Task.FromResult(Result.Success());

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
            string sessionId, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _getMessagesCalls);
            IReadOnlyList<AgentMessage> history = Histories.TryGetValue(sessionId, out var found)
                ? found
                : Array.Empty<AgentMessage>();
            return Task.FromResult(Result.Success(history));
        }

        public Task<Result<IReadOnlyList<Harbor.Abstractions.Agents.AgentDefinition>>> ListAgentsAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<Harbor.Abstractions.Agents.AgentDefinition>>([]));

        public Task<Result<IReadOnlyList<ProviderId>>> ListProvidersAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<ProviderId>>([]));

        public Task<Result<IReadOnlyList<ModelInfo>>> ListModelsAsync(
            string? providerId = null, CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<ModelInfo>>([]));

        public Task<Result<IReadOnlyList<ToolDescriptor>>> ListToolsAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<ToolDescriptor>>([]));

        public async IAsyncEnumerable<HarborEvent> SubscribeToEventsAsync(
            [EnumeratorCancellation] CancellationToken ct = default,
            ulong? sinceSequence = null)
        {
            await foreach (HarborEvent evt in _events.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                yield return evt;
            }
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
