using Harbor.Abstractions.Events;
using Harbor.Ipc.Protocol;
using Harbor.Ipc.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Harbor.TestKit;

namespace Harbor.Ipc.Tests;

/// <summary>
///     Reconnect replay semantics (sprint 6 A1): the server retains a ring of
///     the last 1000 envelopes; a reconnecting client that presents its last
///     processed sequence receives exactly the missed envelopes in order; a
///     gap larger than the ring yields ResyncRequired instead.
/// </summary>
[NotInParallel("ipc")]
public class ReconnectReplayTests
{
    private static async Task<(HarborIpcServer Server, IEventBus Bus, IServiceProvider Sp, string Pipe)> StartServer()
    {
        var sp = TestHost.Build();
        var bus = sp.GetRequiredService<IEventBus>();
        string pipe = TestHost.UniquePipeName("harbor-ipc-replay");
        var server = new HarborIpcServer(sp, pipe, sp.GetService<ILoggerFactory>());
        await server.StartAsync();
        return (server, bus, sp, pipe);
    }

    [Test]
    [Timeout(60_000)]
    public async Task Reconnect_LastSequence_ReplaysExactMissedRange(CancellationToken cancellationToken)
    {
        (var server, var bus, var sp, string pipe) = await StartServer();
        try
        {
            // Generation 1: subscribe, consume one event, remember its sequence,
            // then drop the connection without unsubscribing (network cut).
            (ulong lastSeen, _) = await SubscribeConsumeAndCutAsync(server, bus, sp, pipe, cancellationToken);

            // While "offline": more events fire on the bus.
            for (int turn = 2; turn <= 6; turn++)
            {
                await bus.PublishAsync(TestEvents.TurnStart(turn));
            }

            // Generation 2: fresh connection presenting its last position.
            await ReconnectAndVerifyReplayAsync(sp, pipe, lastSeen, cancellationToken);
        }
        finally
        {
            await server.StopAsync();
        }
    }

    [Test]
    [Timeout(60_000)]
    public async Task Reconnect_GapLargerThanRing_RequestsResync(CancellationToken cancellationToken)
    {
        (var server, var bus, var sp, string pipe) = await StartServer();
        try
        {
            // Fill the entire replay ring while nobody is subscribed: the
            // oldest retained envelope is far ahead of any stale client.
            for (int i = 0; i < EventBroadcaster.MaxReplayEnvelopes + 50; i++)
            {
                await bus.PublishAsync(TestEvents.TurnStart(i));
            }

            var lf = sp.GetRequiredService<ILoggerFactory>();
            var transport = new ClientPipeTransport(pipe, lf.CreateLogger<ClientPipeTransport>());
            var client = new MessagePackRpcClient(transport, lf.CreateLogger<MessagePackRpcClient>());
            await client.ConnectAsync();

            var ackTcs = new TaskCompletionSource<HarborResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = Task.Run(async () =>
                ackTcs.TrySetResult(await client.SendAsync(new SubscribeToEventsRequest(lastSequence: 3), cancellationToken)));

            var ack = (OkResponse)await ackTcs.Task;
            var ackData = WireCodec.DeserializeDomain<SubscriptionAck>(ack.Payload)!;

            await Assert.That(ackData.ResyncRequired).IsTrue();

            // No replay storm follows: nothing is delivered within the window.
            bool anyFrame = await TryReadAnyFrameAsync(client, TimeSpan.FromMilliseconds(500));
            await Assert.That(anyFrame).IsFalse();
        }
        finally
        {
            await server.StopAsync();
        }
    }

    [Test]
    [Timeout(60_000)]
    public async Task Restart_StaleCursor_RequestsResyncAndDeliversNewFrames(CancellationToken cancellationToken)
    {
        var sp = TestHost.Build();
        var bus = sp.GetRequiredService<IEventBus>();
        var lf = sp.GetRequiredService<ILoggerFactory>();
        string pipe = TestHost.UniquePipeName("harbor-ipc-replay-restart");

        var server1 = new HarborIpcServer(sp, pipe, lf);
        await server1.StartAsync(cancellationToken);
        try
        {
            for (int i = 1; i <= 3; i++)
                await bus.PublishAsync(TestEvents.TurnStart(i), cancellationToken);
        }
        finally
        {
            await server1.StopAsync();
        }

        // New incarnation on the same endpoint: its sequence starts at zero
        // while the client still presents the old cursor (3).
        var server2 = new HarborIpcServer(sp, pipe, lf);
        await server2.StartAsync(cancellationToken);
        try
        {
            var transport = new ClientPipeTransport(pipe, lf.CreateLogger<ClientPipeTransport>());
            var client = new MessagePackRpcClient(transport, lf.CreateLogger<MessagePackRpcClient>());
            try
            {
                await client.ConnectAsync(cancellationToken);
                HarborResponse response = await client.SendAsync(
                    new SubscribeToEventsRequest(lastSequence: 3), cancellationToken);
                var ok = response as OkResponse;
                await Assert.That(ok).IsNotNull();
                SubscriptionAck ack = WireCodec.DeserializeDomain<SubscriptionAck>(ok!.Payload)!;
                await Assert.That(ack.ResyncRequired).IsTrue();
                await Assert.That(ack.ServerSequence).IsEqualTo(0UL);

                await bus.PublishAsync(TestEvents.TurnStart(42), cancellationToken);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                List<EventFrame> frames = await FrameCollector.CollectFramesAsync(client, 1, timeout.Token);
                await Assert.That(frames[0].Sequence).IsEqualTo(1UL);
                var turn = frames[0].Event as HarborEvent.TurnStart;
                await Assert.That(turn).IsNotNull();
                await Assert.That(turn!.Turn).IsEqualTo(42);
            }
            finally
            {
                await client.DisposeAsync();
                await transport.DisposeAsync();
            }
        }
        finally
        {
            await server2.StopAsync();
        }
    }

    private static async Task<bool> TryReadAnyFrameAsync(MessagePackRpcClient client, TimeSpan window)
    {
        using var timeout = new CancellationTokenSource(window);
        try
        {
            await foreach (var _ in client.EventFrames.ReadAllAsync(timeout.Token))
            {
                return true;
            }

            return false;
        }
        catch (OperationCanceledException)
        {
            return false; // window elapsed with zero frames — the expected shape
        }
    }

    /// <summary>Generation 1: subscribe, consume one event, cut the wire.</summary>
    private static async Task<(ulong LastSeen, MessagePackRpcClient Client)> SubscribeConsumeAndCutAsync(
        HarborIpcServer server, IEventBus bus, IServiceProvider sp, string pipe, CancellationToken cancellationToken)
    {
        var lf = sp.GetRequiredService<ILoggerFactory>();
        var transport = new ClientPipeTransport(pipe, lf.CreateLogger<ClientPipeTransport>());
        var client = new MessagePackRpcClient(transport, lf.CreateLogger<MessagePackRpcClient>());
        await client.ConnectAsync();

        Task subscriptionReady = server.SubscriptionReady;
        _ = Task.Run(async () => await client.SendAsync(new SubscribeToEventsRequest(), cancellationToken));
        await subscriptionReady;

        await bus.PublishAsync(TestEvents.TurnStart());
        List<EventFrame> frames = await FrameCollector.CollectFramesAsync(client, 1, cancellationToken);

        // Abrupt disconnect: dispose the transport underneath the RPC
        // client, exactly like an OS-level connection reset.
        await transport.DisposeAsync();
        return (frames[0].Sequence, client);
    }

    /// <summary>Generation 2: reconnect with LastSequence and verify ordered replay.</summary>
    private static async Task ReconnectAndVerifyReplayAsync(IServiceProvider sp, string pipe, ulong lastSeen, CancellationToken cancellationToken)
    {
        var lf = sp.GetRequiredService<ILoggerFactory>();
        var transport = new ClientPipeTransport(pipe, lf.CreateLogger<ClientPipeTransport>());
        var client = new MessagePackRpcClient(transport, lf.CreateLogger<MessagePackRpcClient>());
        await client.ConnectAsync();

        var ackTcs = new TaskCompletionSource<HarborResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(async () =>
            ackTcs.TrySetResult(await client.SendAsync(
                new SubscribeToEventsRequest(lastSeen), cancellationToken)));

        var ack = (OkResponse)await ackTcs.Task;
        var ackData = WireCodec.DeserializeDomain<SubscriptionAck>(ack.Payload)!;
        await Assert.That(ackData.ResyncRequired).IsFalse();

        // Exactly the five missed turns arrive, in order.
        List<EventFrame> replayed = await FrameCollector.CollectFramesAsync(client, 5, cancellationToken);
        for (int i = 0; i < 5; i++)
        {
            await Assert.That(replayed[i].Sequence).IsEqualTo(lastSeen + (ulong)(i + 1));
            var turnStart = replayed[i].Event as HarborEvent.TurnStart;
            await Assert.That(turnStart).IsNotNull();
            await Assert.That(turnStart!.Turn).IsEqualTo(i + 2);
        }
    }
}
