using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Ipc.Protocol;
using Harbor.Ipc.Server;
using Harbor.Ipc.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Harbor.TestKit;

namespace Harbor.Ipc.Tests;

/// <summary>
///     Live-wire parity guards: events the attached TUI consumes for tokens,
///     cache, cost, context occupancy, thinking, tool progress, compaction and
///     turn timing must survive the real server projector → explicit event
///     codec → pipe → client decoder path.
/// </summary>
[NotInParallel("ipc")]
public class WireParityIntegrationTests
{
    private static readonly DateTimeOffset TurnStartedAt =
        new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    private static readonly ModelInfo RunModel = new(
        "deepseek-chat", "deepseek", "DeepSeek Chat", 128_000, 8_000,
        false, false, true, new Pricing(0.27m, 1.10m, 0.07m, null), "openai");

    [Test]
    [Timeout(60_000)]
    public async Task LiveAgentEvents_ReachClientWithStatsUsageThinkingAndTurnTiming(CancellationToken cancellationToken)
    {
        var sp = TestHost.Build();
        var bus = sp.GetRequiredService<IEventBus>();
        string pipe = TestHost.UniquePipeName("harbor-ipc-parity");
        var server = new HarborIpcServer(sp, pipe, sp.GetService<ILoggerFactory>());
        await server.StartAsync();
        try
        {
            var lf = sp.GetRequiredService<ILoggerFactory>();
            var transport = new ClientPipeTransport(pipe, lf.CreateLogger<ClientPipeTransport>());
            var client = new MessagePackRpcClient(transport, lf.CreateLogger<MessagePackRpcClient>());
            await client.ConnectAsync();

            Task subscriptionReady = server.SubscriptionReady;
            _ = Task.Run(async () => await client.SendAsync(new SubscribeToEventsRequest(), cancellationToken));
            await subscriptionReady;

            var assistant = new AssistantMessage(
                "a-turn", "s1", TurnStartedAt.AddSeconds(2),
                [new TextPart("done")], StopReason.Stop,
                new Usage(30_000, 500), "deepseek-chat", null, false, null);
            var toolMessage = new ToolResultMessage(
                "t-turn", "s1", TurnStartedAt.AddSeconds(1),
                [new ToolResultEntry("tc-1", "read", "file body", false)]);
            var usage = new Usage(30_000, 500, 0, 5_000, 5_000);
            var stats = new SessionMetadata(
                0.0123m, 10_000, 500, 0, 5_000, 5_000, 4,
                TimeSpan.FromMilliseconds(120), IsCostKnown: true);

            await bus.PublishAsync(TestEvents.AgentStart("s1", model: RunModel, kind: SessionKind.User));
            await bus.PublishAsync(TestEvents.TurnStart(1, "s1") with { Timestamp = TurnStartedAt });
            await bus.PublishAsync(TestEvents.ThinkingDeltaUpdate(
                "h1", "weighing options", AssistantMessage.Empty("s1", "deepseek-chat")));
            await bus.PublishAsync(TestEvents.StepFinishUpdate(
                usage: usage, partial: assistant));
            await bus.PublishAsync(TestEvents.ToolExecutionUpdate(
                "tc-1", "retry 1/3 in 2s", retryAttempt: 1, retryMaxAttempts: 3, retryBackoffSeconds: 2.5));
            await bus.PublishAsync(TestEvents.CompactionFailed("s1", "tokenizer blew up"));
            await bus.PublishAsync(
                TestEvents.TurnEnd(assistant, [toolMessage], "s1") with { Timestamp = TurnStartedAt.AddSeconds(3) });
            await bus.PublishAsync(new SessionStatsEvent("s1", stats));
            await bus.PublishAsync(TestEvents.AgentError("provider failed", "stack trace"));
            await bus.PublishAsync(TestEvents.AgentEnd(cancelled: true, limit: RunLimitKind.Timeout));

            List<EventFrame> frames = await FrameCollector.CollectFramesAsync(client, 10, cancellationToken);

            var started = (HarborEvent.AgentStarted)frames[0].Event;
            await Assert.That(started.SessionId).IsEqualTo("s1");
            await Assert.That(started.Model).IsEqualTo(RunModel);
            await Assert.That(started.KindValue).IsEqualTo(SessionKind.User);

            await Assert.That(((HarborEvent.TurnStart)frames[1].Event).Turn).IsEqualTo(1);

            var thinking = (HarborEvent.MessageUpdate)frames[2].Event;
            await Assert.That(thinking.Delta).IsEqualTo("weighing options");
            await Assert.That(thinking.LlmEvent).IsTypeOf<ThinkingDeltaEvent>();
            await Assert.That(((ThinkingDeltaEvent)thinking.LlmEvent!).Delta).IsEqualTo("weighing options");

            var step = (HarborEvent.MessageUpdate)frames[3].Event;
            await Assert.That(step.LlmEvent).IsTypeOf<StepFinishEvent>();
            await Assert.That(((StepFinishEvent)step.LlmEvent!).Usage).IsEqualTo(usage);

            var toolUpdate = (HarborEvent.ToolUpdate)frames[4].Event;
            await Assert.That(toolUpdate.ToolCallId).IsEqualTo("tc-1");
            await Assert.That(toolUpdate.PartialResult).IsEqualTo("retry 1/3 in 2s");
            await Assert.That(toolUpdate.RetryAttempt).IsEqualTo(1);
            await Assert.That(toolUpdate.RetryMaxAttempts).IsEqualTo(3);
            await Assert.That(toolUpdate.RetryBackoffSeconds).IsEqualTo(2.5);

            var compactionFailed = (HarborEvent.CompactionFailed)frames[5].Event;
            await Assert.That(compactionFailed.SessionId).IsEqualTo("s1");
            await Assert.That(compactionFailed.Error).IsEqualTo("tokenizer blew up");

            var turnEnd = (HarborEvent.TurnEnd)frames[6].Event;
            await Assert.That(turnEnd.Turn).IsEqualTo(1);
            await Assert.That(turnEnd.Assistant).IsNotNull();
            await Assert.That(turnEnd.Assistant!.Parts[0]).IsEqualTo(new TextPart("done"));
            await Assert.That(turnEnd.ToolResults).IsNotNull();
            await Assert.That(turnEnd.ToolResults!.Count).IsEqualTo(1);
            await Assert.That(turnEnd.ToolResults[0].Results[0].Output).IsEqualTo("file body");
            await Assert.That(turnEnd.SessionId).IsEqualTo("s1");
            await Assert.That(turnEnd.Duration).IsEqualTo(TimeSpan.FromSeconds(3));

            var sessionStats = (HarborEvent.SessionStats)frames[7].Event;
            await Assert.That(sessionStats.SessionId).IsEqualTo("s1");
            await Assert.That(sessionStats.Metadata).IsEqualTo(stats);

            var agentError = (HarborEvent.AgentError)frames[8].Event;
            await Assert.That(agentError.Message).IsEqualTo("provider failed");
            await Assert.That(agentError.Exception).IsEqualTo("stack trace");

            var ended = (HarborEvent.AgentEnded)frames[9].Event;
            await Assert.That(ended.SessionId).IsEqualTo("s1");
            await Assert.That(ended.Cancelled).IsTrue();
            await Assert.That(ended.Limit).IsEqualTo(RunLimitKind.Timeout);

            await transport.DisposeAsync();
            await client.DisposeAsync();
        }
        finally
        {
            await server.StopAsync();
        }
    }
}
