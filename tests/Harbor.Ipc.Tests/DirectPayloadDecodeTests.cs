using System.Buffers;
using System.IO.Pipelines;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using Harbor.Ipc.Client;
using Harbor.Ipc.Protocol;
using Harbor.Ipc.Server;
using Harbor.TestKit;
using MessagePack;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Harbor.Ipc.Tests;

/// <summary>
///     Client-side payload decode: frames, domain payloads and event payloads
///     are decoded directly from pooled slices while the wire bytes stay
///     standard MessagePack.
/// </summary>
[NotInParallel("ipc")]
public class DirectPayloadDecodeTests
{
    [Test]
    public async Task ReadResponseFrameAsync_ExposesPayloadSlice_ThatDecodesDirectly()
    {
        var messages = new List<AgentMessage>
        {
            TestMessages.User("hello", id: "m1", sessionId: "s1"),
            TestMessages.Assistant("world", id: "m2", sessionId: "s1", usage: new Usage(4, 2)),
        };
        var page = new SessionMessagePage(messages, HasEarlier: true, NextCursor: "m1");
        byte[] payload = SessionMessagePageCodec.Serialize(page);
        Guid id = Guid.NewGuid();
        HarborResponse response = new OkResponse { RequestId = id, Payload = payload };
        byte[] expectedFrame = await WriteFrameAsync(response);

        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(expectedFrame);
        await pipe.Writer.CompleteAsync();

        WireResponseFrame? frame = await WireCodec.ReadResponseFrameAsync(pipe.Reader);
        await Assert.That(frame).IsNotNull();
        WireResponseFrame value = frame!.Value;
        await Assert.That(value.Kind).IsEqualTo(WireResponseKind.Ok);
        await Assert.That(value.RequestId).IsEqualTo(id);
        await Assert.That(value.HasPayload).IsTrue();
        await Assert.That(value.Payload.Length).IsEqualTo(payload.Length);

        var decoded = SessionMessagePageCodec.Deserialize(value.Payload);
        await Assert.That(decoded).IsNotNull();
        await Assert.That(decoded!.Messages.Select(m => m.Id)).IsEquivalentTo(new[] { "m1", "m2" });
        await Assert.That(decoded.HasEarlier).IsTrue();
        await Assert.That(decoded.NextCursor).IsEqualTo("m1");

        pipe.Reader.AdvanceTo(value.Frame.End);
        await pipe.Reader.CompleteAsync();
    }

    [Test]
    public async Task DeserializeEvent_AllDomainEventKinds_RoundTripFromMultiSegmentSequence()
    {
        HarborEvent[] samples =
        [
            new HarborEvent.AgentStarted("s1", new ModelInfo("m", "p", "Model", 100, 20, false, false, true, Pricing.Unknown, "p"), SessionKind.User),
            new HarborEvent.MessageUpdate(TestMessages.Assistant("part", id: "a1", sessionId: "s1"), "delta", new TextDeltaEvent("t1", "delta")),
            new HarborEvent.MessageEnd(TestMessages.Assistant("final", id: "a2", sessionId: "s1")),
            new HarborEvent.ToolStart("tc1", "read"),
            new HarborEvent.ToolEnd("tc1", new ToolResult("ok", false)),
            new HarborEvent.TurnStart(1),
            new HarborEvent.TurnEnd(
                1,
                TestMessages.Assistant("done", id: "a3", sessionId: "s1"),
                [TestMessages.ToolResult([new ToolResultEntry("tc1", "read", "ok", false)], id: "t1", sessionId: "s1")],
                TimeSpan.FromMilliseconds(5),
                "s1"),
            new HarborEvent.AgentEnded("s1", true),
            new HarborEvent.AgentError("boom", "ex"),
            new HarborEvent.CompactionStarted("s1"),
            new HarborEvent.CompactionCompleted("s1", 2, 30, "summary", TimeSpan.FromSeconds(1)),
            new HarborEvent.SessionStats("s1", new SessionMetadata(0m, 1, 2, 3, 4, 5, 6, null, IsCostKnown: false)),
            new HarborEvent.ToolUpdate("tc1", "partial", 1, 3, 0.5),
            new HarborEvent.CompactionFailed("s1", "bad"),
            new HarborEvent.InteractionRequested(
                InteractionRequest.ForQuestion(
                    "s1",
                    "q-1",
                    [
                        new InteractionQuestion(
                            "approach",
                            "Which approach?",
                            "Plan",
                            [
                                new InteractionQuestionOption("A", "first"),
                                new InteractionQuestionOption("B", "second"),
                            ],
                            MultiSelect: false),
                    ],
                    TimeSpan.FromSeconds(30))),
        ];

        foreach (HarborEvent sample in samples)
        {
            HarborEventData data = HarborEventMapping.ToData(sample);
            byte[] bytes = WireCodec.SerializeEventData(data);
            ReadOnlySequence<byte> sequence = Split(bytes);

            HarborEvent? decoded = WireCodec.DeserializeEvent(sequence);
            await Assert.That(decoded).IsNotNull();
            await Assert.That(decoded!.GetType()).IsEqualTo(sample.GetType());
            byte[] reencoded = WireCodec.SerializeEventData(HarborEventMapping.ToData(decoded));
            await Assert.That(reencoded.AsSpan().SequenceEqual(bytes)).IsTrue()
                .Because($"{sample.GetType().Name} must keep the exact wire shape");
        }
    }

    [Test]
    public async Task DeserializeDomain_FromMultiSegmentSequence_MatchesByteArrayPath()
    {
        IReadOnlyList<AgentMessage> messages =
        [
            TestMessages.User("hello sequence", id: "u1", sessionId: "s1"),
            TestMessages.Assistant("reply", id: "a1", sessionId: "s1", usage: new Usage(9, 4)),
        ];
        byte[] bytes = WireCodec.SerializeDomain(messages);
        ReadOnlySequence<byte> sequence = Split(bytes);

        IReadOnlyList<AgentMessage>? fromSequence = WireCodec.DeserializeDomain<IReadOnlyList<AgentMessage>>(sequence);
        IReadOnlyList<AgentMessage>? fromArray = WireCodec.DeserializeDomain<IReadOnlyList<AgentMessage>>(bytes);

        await Assert.That(fromSequence).IsNotNull();
        await Assert.That(fromArray).IsNotNull();
        await Assert.That(fromSequence!.Select(m => m.Id)).IsEquivalentTo(fromArray!.Select(m => m.Id));
        await Assert.That(((UserMessage)fromSequence[0]).Content).IsEqualTo("hello sequence");
    }

    [Test]
    public async Task IpcClient_GetMessagesPage_DecodesTypedPayload_AndMapsErrors()
    {
        IServiceProvider sp = TestHost.Build();
        string pipe = TestHost.UniquePipeName("harbor-ipc-direct-page");
        await using var server = new HarborIpcServer(sp, pipe, sp.GetService<ILoggerFactory>());
        await server.StartAsync();
        try
        {
            ISessionStore sessions = sp.GetRequiredService<ISessionStore>();
            var session = (await sessions.CreateAsync("/tmp", "code", "ollama", "m")).Value;
            for (int i = 0; i < 3; i++)
            {
                await sessions.AppendMessageAsync(
                    session.Id,
                    TestMessages.User($"body {i}", id: $"m{i}", sessionId: session.Id));
            }

            await using var client = new IpcHarborClient(
                pipe, sp.GetRequiredService<ILoggerFactory>().CreateLogger<IpcHarborClient>());
            await client.ConnectAsync();

            var page = await client.GetMessagesPageAsync(session.Id, 2);
            await Assert.That(page).IsSuccessful();
            await Assert.That(page.Value.Messages.Select(m => m.Id)).IsEquivalentTo(new[] { "m1", "m2" });
            await Assert.That(page.Value.HasEarlier).IsTrue();
            await Assert.That(page.Value.NextCursor).IsEqualTo("m1");

            var rejected = await client.GetMessagesPageAsync(session.Id, 0);
            await Assert.That(rejected).IsFailed();
            await Assert.That(rejected.Error).Contains("greater than zero");
        }
        finally
        {
            await server.StopAsync();
        }
    }

    private static ReadOnlySequence<byte> Split(byte[] bytes)
    {
        int middle = Math.Max(1, bytes.Length / 2);
        var first = new Segment(bytes.AsMemory(0, middle), 0);
        Segment second = first.Append(bytes.AsMemory(middle));
        return new ReadOnlySequence<byte>(first, 0, second, second.Memory.Length);
    }

    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(ReadOnlyMemory<byte> memory, long index)
        {
            Memory = memory;
            RunningIndex = index;
        }

        public Segment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new Segment(memory, RunningIndex + Memory.Length);
            Next = next;
            return next;
        }
    }

    private static async Task<byte[]> WriteFrameAsync(HarborResponse response)
    {
        using var stream = new MemoryStream();
        await WireCodec.WriteResponseAsync(stream, response);
        return stream.ToArray();
    }
}
