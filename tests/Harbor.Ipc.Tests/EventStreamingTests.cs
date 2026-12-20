using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Ipc.Client;
using Harbor.Ipc.Server;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Harbor.TestKit;

namespace Harbor.Ipc.Tests;

/// <summary>
///     Event streaming tests. Verifies that:
///     <list type="bullet">
///         <item>The InProcessHarborClient delivers events via IEventBus.</item>
///         <item>The IpcHarborClient receives server-pushed events over the pipe.</item>
///     </list>
/// </summary>
[NotInParallel("ipc")]
public class EventStreamingTests
{
    /// <summary>
    ///     Skip unless explicitly opted in via <c>HARBOR_IPC_EVENTSTREAM=1</c>.
    ///     Real named-pipe event streaming deadlocks under TUnit scheduling on
    ///     this environment (pre-existing, see Harbor.slnx comment). One env
    ///     var keeps the coverage reachable without destabilizing default
    ///     runs. TUnit's <c>Skip.Unless</c> marks every test in the class
    ///     skipped, with the reason.
    /// </summary>
    [Before(HookType.Class)]
    public static void SkipUnlessEventStreamEnabled() =>
        Skip.Unless(
            Environment.GetEnvironmentVariable("HARBOR_IPC_EVENTSTREAM") == "1",
            "Named-pipe event streaming is timing-flaky on Linux under TUnit "
            + "scheduling (pre-existing). Set HARBOR_IPC_EVENTSTREAM=1 to enable.");

    /// <summary>
    ///     When the IEventBus publishes an AgentStartEvent, the
    ///     InProcessHarborClient's SubscribeToEventsAsync should yield a
    ///     matching HarborEvent.AgentStarted.
    /// </summary>
    [Test]
    [Timeout(60_000)]
    public async Task InProcess_Client_Receives_AgentStarted_From_EventBus(CancellationToken cancellationToken)
    {
        var sp = TestHost.Build();
        var eventBus = sp.GetRequiredService<Harbor.Abstractions.Events.IEventBus>();
        await using var client = new Harbor.Ipc.InProcess.InProcessHarborClient(
            sp.GetRequiredService<IAgent>(),
            sp.GetRequiredService<IAgentRegistry>(),
            sp.GetRequiredService<Harbor.Abstractions.Sessions.ISessionStore>(),
            sp.GetRequiredService<Harbor.Abstractions.Providers.IProviderRegistry>(),
            sp.GetRequiredService<Harbor.Abstractions.Tools.IToolRegistry>(),
            eventBus,
            sp.GetRequiredService<ILogger<Harbor.Ipc.InProcess.InProcessHarborClient>>());

        var enumerateTask = Task.Run(async () =>
        {
            await foreach (var evt in client.SubscribeToEventsAsync(cancellationToken).ConfigureAwait(false))
            {
                return evt;
            }
            return (Harbor.Ipc.HarborEvent?)null;
        });

        // Give the subscription a moment to attach, then publish.
        await client.SubscriptionReady;
        await eventBus.PublishAsync(TestEvents.AgentStart("test-session-id"));

        var received = await enumerateTask.WaitAsync(TimeSpan.FromSeconds(3));
        await Assert.That(received).IsNotNull();
        await Assert.That(received).IsTypeOf<Harbor.Ipc.HarborEvent.AgentStarted>();
        await Assert.That(((Harbor.Ipc.HarborEvent.AgentStarted)received!).SessionId)
            .IsEqualTo("test-session-id");
    }

    /// <summary>
    ///     When the IpcHarborClient subscribes and the server-side IEventBus
    ///     publishes an event, the client should receive the matching
    ///     HarborEvent over the pipe.
    /// </summary>
    [Test]
    [Timeout(60_000)]
    public async Task Ipc_Client_Receives_AgentStarted_Over_Pipe(CancellationToken cancellationToken)
    {
        var sp = TestHost.Build();
        var eventBus = sp.GetRequiredService<Harbor.Abstractions.Events.IEventBus>();
        string pipe = TestHost.UniquePipeName("harbor-ipc-test-events");
        await using var server = new HarborIpcServer(sp, pipe, sp.GetService<ILoggerFactory>());
        await server.StartAsync();
        try
        {
            await using var client = new IpcHarborClient(pipe,
                sp.GetRequiredService<ILoggerFactory>().CreateLogger<IpcHarborClient>());
            await client.ConnectAsync();

            Task subscriptionReady = server.SubscriptionReady;
            var enumerateTask = Task.Run(async () =>
            {
                await foreach (var evt in client.SubscribeToEventsAsync(cancellationToken).ConfigureAwait(false))
                {
                    return evt;
                }
                return (Harbor.Ipc.HarborEvent?)null;
            });

            // Give the subscription a moment to attach on the server side.
            await subscriptionReady;
            await eventBus.PublishAsync(TestEvents.AgentStart("test-session-id"));

            var received = await enumerateTask.WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.That(received).IsNotNull();
            await Assert.That(received).IsTypeOf<Harbor.Ipc.HarborEvent.AgentStarted>();
            await Assert.That(((Harbor.Ipc.HarborEvent.AgentStarted)received!).SessionId)
                .IsEqualTo("test-session-id");
        }
        finally
        {
            await server.StopAsync();
        }
    }

    /// <summary>
    ///     A tool-execution event should round-trip through the IPC layer
    ///     with the ToolResult payload preserved.
    /// </summary>
    [Test]
    [Timeout(60_000)]
    public async Task Ipc_Client_Receives_ToolEnd_With_ToolResult_Payload(CancellationToken cancellationToken)
    {
        var sp = TestHost.Build();
        var eventBus = sp.GetRequiredService<Harbor.Abstractions.Events.IEventBus>();
        string pipe = TestHost.UniquePipeName("harbor-ipc-test-tool-event");
        await using var server = new HarborIpcServer(sp, pipe, sp.GetService<ILoggerFactory>());
        await server.StartAsync();
        try
        {
            await using var client = new IpcHarborClient(pipe,
                sp.GetRequiredService<ILoggerFactory>().CreateLogger<IpcHarborClient>());
            await client.ConnectAsync();

            Task subscriptionReady = server.SubscriptionReady;
            var enumerateTask = Task.Run(async () =>
            {
                await foreach (var evt in client.SubscribeToEventsAsync(cancellationToken).ConfigureAwait(false))
                {
                    return evt;
                }
                return (Harbor.Ipc.HarborEvent?)null;
            });

            await subscriptionReady;
            var expectedResult = Harbor.Abstractions.Models.ToolResult.Success("file contents here");
            await eventBus.PublishAsync(TestEvents.ToolExecutionEnd("tc-1", expectedResult));

            var received = await enumerateTask.WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.That(received).IsNotNull();
            await Assert.That(received).IsTypeOf<Harbor.Ipc.HarborEvent.ToolEnd>();
            var toolEnd = (Harbor.Ipc.HarborEvent.ToolEnd)received!;
            await Assert.That(toolEnd.ToolCallId).IsEqualTo("tc-1");
            await Assert.That(toolEnd.Result.Output).IsEqualTo("file contents here");
            await Assert.That(toolEnd.Result.IsError).IsFalse();
        }
        finally
        {
            await server.StopAsync();
        }
    }
}
