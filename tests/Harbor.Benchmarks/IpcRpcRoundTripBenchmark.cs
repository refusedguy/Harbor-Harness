#nullable enable
using BenchmarkDotNet.Attributes;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.Ipc;
using Harbor.Registries.Agents;
using Harbor.Registries.Events;
using Harbor.Registries.Providers;
using Harbor.Registries.Tools;
using Harbor.Storage.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Benchmarks;

/// <summary>
///     Real IPC request/response round-trips over a Unix-domain-socket /
///     named-pipe transport: a real <see cref="HarborIpcServer" /> hosting a
///     <see cref="MemorySessionStore" /> and a connected real
///     <see cref="IpcHarborClient" />. Existing <see cref="IpcFramingBenchmark" />
///     and <see cref="IpcSerializationBenchmark" /> price codecs over an in-memory
///     pipe; this class adds the round-trip through the real transport, request
///     dispatcher, session store and response serialization boundary without a
///     Harbor CLI process or live model.
/// </summary>
/// <para><b>Measurement contract (#408)</b> — what these numbers include:</para>
/// <list type="bullet">
///          <item><c>Operation:</c> one awaited <c>IpcHarborClient.ListSessionsAsync</c>
///          or <c>GetMessagesAsync</c> request/response round-trip against a live
///          server connection.</item>
///          <item><c>Payload:</c> one persisted session for the list row and 50
///          alternating 256-byte user / 512-byte assistant messages for the
///          get-messages row, seeded once in <c>GlobalSetup</c>.</item>
///          <item><c>StateReset:</c> none per iteration — the session and messages
///          are read-only fixtures; the connection, server and memory store persist
///          across iterations. Setup excludes dial/connect time by connecting and
///          warming one request before measurement starts.</item>
///          <item><c>Drain:</c> each benchmark operation awaits its own response, so
///          no request is left in flight. Server-pushed event envelopes are not used
///          by these rows.</item>
///          <item><c>RetainedState:</c> the bound server transport/socket, the
///          connected client, the seeded memory store and the request dispatcher
///          live for the benchmark case and are disposed in <c>GlobalCleanup</c>.</item>
///          <item><c>AwaitSemantics:</c> every row awaits the full RPC round-trip:
///          client frame write, socket transfer, server read/dispatch/store/serialize,
///          socket response, client decode. Loopback/filesystem I/O and scheduling
///          are therefore included; model calls are not.</item>
///          <item><c>AllocAttribution:</c> request/response MessagePack graphs and
///          byte arrays, framing buffers, task/TCS bookkeeping and the per-request
///          timespans/strings from the wire path. No new server or client is built
///          per operation.</item>
/// </list>
[MemoryDiagnoser]
[SimpleJob(warmupCount: 3, iterationCount: 5)]
public class IpcRpcRoundTripBenchmark
{
    private const string ModelId = "stub-1";
    private const string ProviderName = "stub";
    private const int SeededMessageCount = 50;

    private static readonly DateTimeOffset Start = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    private HarborIpcServer? _server;
    private IpcHarborClient? _client;
    private string _sessionId = string.Empty;

    [GlobalSetup]
    public void Setup()
    {
        string pipeName = "hb-rpc-" + Guid.NewGuid().ToString("N")[..8];
        var store = new MemorySessionStore();
        Result<Session> created = store
            .CreateAsync("/tmp/harbor-bench-ipc", "code", ProviderName, ModelId)
            .GetAwaiter().GetResult();
        if (created.IsFailure)
        {
            throw new InvalidOperationException("IpcRpcRoundTripBenchmark: session create failed: " + created.Error);
        }

        Session session = created.Value;
        _sessionId = session.Id;
        for (int i = 0; i < SeededMessageCount; i++)
        {
            AgentMessage message = i % 2 == 0
                ? new UserMessage(
                    $"u-{i}",
                    session.Id,
                    Start.AddSeconds(i),
                    new string('u', 256),
                    "code",
                    ModelId)
                : new AssistantMessage(
                    $"a-{i}",
                    session.Id,
                    Start.AddSeconds(i),
                    [new TextPart(new string('a', 512))],
                    StopReason.Stop,
                    new Usage(12, 4),
                    ModelId);
            Result appended = store.AppendMessageAsync(session.Id, message).GetAwaiter().GetResult();
            if (appended.IsFailure)
            {
                throw new InvalidOperationException("IpcRpcRoundTripBenchmark: message seed failed: " + appended.Error);
            }
        }

        var agents = new AgentRegistry();
        Result registered = agents.Register(AgentDefinition.CodeDefault(ModelId, ProviderName));
        if (registered.IsFailure)
        {
            throw new InvalidOperationException("IpcRpcRoundTripBenchmark: agent register failed: " + registered.Error);
        }

        var provider = new RuntimeServiceProvider(new Dictionary<Type, object>
        {
            [typeof(IAgent)] = new StubIpcAgent(),
            [typeof(IAgentRegistry)] = agents,
            [typeof(ISessionStore)] = store,
            [typeof(IProviderRegistry)] = new ProviderRegistry(),
            [typeof(IToolRegistry)] = new ToolRegistry(),
            [typeof(IEventBus)] = new InMemoryEventBus(maxScrollback: 0),
        });

        _server = new HarborIpcServer(provider, pipeName, NullLoggerFactory.Instance);
        _server.StartAsync().GetAwaiter().GetResult();
        _client = new IpcHarborClient(pipeName, NullLogger<IpcHarborClient>.Instance);
        _client.ConnectAsync().GetAwaiter().GetResult();

        Result<IReadOnlyList<Session>> warmList = _client.ListSessionsAsync().GetAwaiter().GetResult();
        Result<IReadOnlyList<AgentMessage>> warmMessages = _client.GetMessagesAsync(_sessionId).GetAwaiter().GetResult();
        if (warmList.IsFailure || warmList.Value.Count != 1)
        {
            throw new InvalidOperationException(
                "IpcRpcRoundTripBenchmark: warm list expected one session, got "
                + (warmList.IsFailure ? warmList.Error : warmList.Value.Count.ToString()));
        }

        if (warmMessages.IsFailure || warmMessages.Value.Count != SeededMessageCount)
        {
            throw new InvalidOperationException(
                $"IpcRpcRoundTripBenchmark: warm get-messages expected {SeededMessageCount}, got "
                + (warmMessages.IsFailure ? warmMessages.Error : warmMessages.Value.Count.ToString()));
        }
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        if (_client is not null)
        {
            _client.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        if (_server is not null)
        {
            _server.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    [Benchmark(Description = "IPC ListSessions RPC round-trip (real UDS/named pipe)", Baseline = true)]
    public async Task<int> ListSessions_RoundTrip()
    {
        Result<IReadOnlyList<Session>> result = await _client!.ListSessionsAsync().ConfigureAwait(false);
        if (result.IsFailure)
        {
            throw new InvalidOperationException("IPC ListSessions failed: " + result.Error);
        }

        return result.Value.Count;
    }

    [Benchmark(Description = "IPC GetMessages(50) RPC round-trip (real UDS/named pipe)")]
    public async Task<int> GetMessages50_RoundTrip()
    {
        Result<IReadOnlyList<AgentMessage>> result = await _client!.GetMessagesAsync(_sessionId).ConfigureAwait(false);
        if (result.IsFailure)
        {
            throw new InvalidOperationException("IPC GetMessages failed: " + result.Error);
        }

        return result.Value.Count;
    }

    private sealed class RuntimeServiceProvider(IReadOnlyDictionary<Type, object> services) : IServiceProvider
    {
        public object? GetService(Type serviceType)
            => services.TryGetValue(serviceType, out object? service) ? service : null;
    }

    private sealed class StubIpcAgent : IAgent
    {
        private CancellationTokenSource _abortSource = new();

        public CancellationToken AbortToken => _abortSource.Token;

        public Maybe<AgentState> State { get; private set; } = Maybe<AgentState>.None;

        public void RequestAbort() => _abortSource.Cancel();

        public Task<Result> PromptAsync(string text, CancellationToken ct = default)
            => Task.FromResult(Result.Success());

        public Task<Result> PromptAsync(UserMessage message, CancellationToken ct = default)
            => Task.FromResult(Result.Success());

        public Task WaitForIdleAsync(CancellationToken ct = default) => Task.CompletedTask;

        public void ResetAbortSource()
        {
            if (!_abortSource.IsCancellationRequested)
            {
                return;
            }

            _abortSource.Dispose();
            _abortSource = new CancellationTokenSource();
        }

        public IDisposable Subscribe(Func<AgentEvent, CancellationToken, ValueTask> listener)
            => new NoopDisposable();

        public void Initialize(Session session, AgentDefinition agent)
            => State = Maybe.From(AgentState.Idle(session.Id, agent));

        public void Steer(AgentMessage message)
        {
        }

        public void Dispose() => _abortSource.Dispose();

        private sealed class NoopDisposable : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
