using System.Text.Json;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Tools;
using Harbor.Ipc.Protocol;
using Harbor.TestKit;
using MessagePack;

namespace Harbor.Ipc.Tests;

/// <summary>
///     Wire compatibility across the MessagePack v3.1.12 → v4.1.1 migration:
///     payloads produced by v3 wire rules decode under v4, and v4 re-encodes
///     them byte-identically so a v3-style reader sees the same framing,
///     union tags and field arrays.
/// </summary>
[NotInParallel("ipc")]
public class V3WireCompatibilityTests
{
    private static readonly Guid FixedId =
        Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");

    private static readonly DateTimeOffset FixedWhen =
        new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

    [Test]
    public async Task V3MessageFixture_DecodesAndReencodesIdentically()
    {
        using JsonDocument document = await LoadFixtureAsync("harbor-protocol-wire-v3.json");
        int count = 0;
        foreach (JsonElement entry in document.RootElement.GetProperty("messages").EnumerateArray())
        {
            string name = entry.GetProperty("name").GetString()!;
            string kind = entry.GetProperty("kind").GetString()!;
            byte[] bytes = Convert.FromHexString(entry.GetProperty("hex").GetString()!);

            if (kind == "request")
            {
                HarborRequest expected = name switch
                {
                    "request_start_agent" => new StartAgentRequest("s1", "code") { RequestId = FixedId },
                    "request_get_messages_page" => new GetMessagesPageRequest("s1", 25, "cursor-9") { RequestId = FixedId },
                    "request_subscribe_events" => new SubscribeToEventsRequest(7UL) { RequestId = FixedId },
                    _ => throw new InvalidOperationException($"Unknown fixture request {name}")
                };

                HarborRequest? decoded = WireCodec.DeserializeRequest(bytes);
                await Assert.That(decoded).IsNotNull().Because($"{name} must decode from v3 bytes");
                await Assert.That(decoded!.GetType()).IsEqualTo(expected.GetType());
                await Assert.That(decoded.RequestId).IsEqualTo(FixedId);

                await Assert.That(MessagePackSerializer.Serialize((HarborRequest)decoded).AsSpan().SequenceEqual(bytes))
                    .IsTrue().Because($"{name} must round-trip through the v4 default chain with the v3 bytes");

                byte[] framedPayload = await FramePayloadAsync(stream => WireCodec.WriteRequestAsync(stream, expected));
                await Assert.That(framedPayload.AsSpan().SequenceEqual(bytes))
                    .IsTrue().Because($"{name} must be framed with the exact v3 payload bytes");
            }
            else
            {
                HarborResponse expected = name switch
                {
                    "response_ok_null" => new OkResponse { RequestId = FixedId },
                    "response_ok_payload" => new OkResponse { RequestId = FixedId, Payload = [1, 2, 3] },
                    "response_error" => new ErrorResponse { RequestId = FixedId, Message = "boom" },
                    "response_event_envelope" => new EventEnvelope
                    {
                        RequestId = Guid.Empty,
                        EventBytes = [1, 2, 3],
                        Sequence = 7,
                        TargetClientId = "client-1",
                    },
                    _ => throw new InvalidOperationException($"Unknown fixture response {name}")
                };

                HarborResponse? decoded = MessagePackSerializer.Deserialize<HarborResponse>(bytes);
                await Assert.That(decoded).IsNotNull().Because($"{name} must decode from v3 bytes");
                await Assert.That(decoded!.GetType()).IsEqualTo(expected.GetType());
                await Assert.That(decoded.RequestId).IsEqualTo(expected.RequestId);
                if (decoded is OkResponse { Payload: { } payload } && expected is OkResponse { Payload: { } expectedPayload })
                    await Assert.That(payload).IsEquivalentTo(expectedPayload);
                if (decoded is ErrorResponse error && expected is ErrorResponse expectedError)
                    await Assert.That(error.Message).IsEqualTo(expectedError.Message);
                if (decoded is EventEnvelope envelope && expected is EventEnvelope expectedEnvelope)
                {
                    await Assert.That(envelope.EventBytes).IsEquivalentTo(expectedEnvelope.EventBytes);
                    await Assert.That(envelope.Sequence).IsEqualTo(expectedEnvelope.Sequence);
                    await Assert.That(envelope.TargetClientId).IsEqualTo(expectedEnvelope.TargetClientId);
                }

                await Assert.That(MessagePackSerializer.Serialize((HarborResponse)expected).AsSpan().SequenceEqual(bytes))
                    .IsTrue().Because($"{name} must serialize to the exact v3 bytes");

                byte[] framedPayload = await FramePayloadAsync(stream => WireCodec.WriteResponseAsync(stream, expected));
                await Assert.That(framedPayload.AsSpan().SequenceEqual(bytes))
                    .IsTrue().Because($"{name} must be framed with the exact v3 payload bytes");
            }

            count++;
        }

        await Assert.That(count).IsEqualTo(7);
    }

    [Test]
    public async Task V3DomainFixture_DecodesAndReencodesIdentically()
    {
        using JsonDocument document = await LoadFixtureAsync("harbor-protocol-wire-v3.json");
        int count = 0;
        foreach (JsonElement entry in document.RootElement.GetProperty("domain").EnumerateArray())
        {
            string name = entry.GetProperty("name").GetString()!;
            string type = entry.GetProperty("type").GetString()!;
            byte[] bytes = Convert.FromHexString(entry.GetProperty("hex").GetString()!);

            switch (type)
            {
                case "ProviderId":
                {
                    ProviderId? value = WireCodec.DeserializeDomain<ProviderId>(bytes);
                    await Assert.That(value).IsNotNull().Because($"{name} must decode");
                    await Assert.That(value!.Value).IsEqualTo("deepseek");
                    await Assert.That(WireCodec.SerializeDomain(value).AsSpan().SequenceEqual(bytes)).IsTrue();
                    break;
                }
                case "AgentMessage":
                {
                    AgentMessage? value = WireCodec.DeserializeDomain<AgentMessage>(bytes);
                    await Assert.That(value).IsTypeOf<UserMessage>();
                    var user = (UserMessage)value!;
                    await Assert.That(user.Id).IsEqualTo("u1");
                    await Assert.That(user.Content).IsEqualTo("hi");
                    await Assert.That(user.CreatedAt).IsEqualTo(FixedWhen);
                    await Assert.That(user.Attachments).IsNull();
                    await Assert.That(WireCodec.SerializeDomain(value).AsSpan().SequenceEqual(bytes)).IsTrue();
                    break;
                }
                case "ModelInfo":
                {
                    ModelInfo? value = WireCodec.DeserializeDomain<ModelInfo>(bytes);
                    await Assert.That(value).IsNotNull();
                    await Assert.That(value!.Id).IsEqualTo("m1");
                    await Assert.That(value.ContextWindow).IsEqualTo(64);
                    await Assert.That(value.Pricing).IsEqualTo(new Pricing(1m, 2m));
                    await Assert.That(WireCodec.SerializeDomain(value).AsSpan().SequenceEqual(bytes)).IsTrue();
                    break;
                }
                case "Session":
                {
                    Session? value = WireCodec.DeserializeDomain<Session>(bytes);
                    await Assert.That(value).IsNotNull();
                    await Assert.That(value!.Id).IsEqualTo("s1");
                    await Assert.That(value.CreatedAt).IsEqualTo(FixedWhen);
                    await Assert.That(value.Metadata.Cost).IsEqualTo(1.25m);
                    await Assert.That(value.Metadata.TokensCacheWrite).IsEqualTo(50);
                    await Assert.That(value.Metadata.IsCostKnown).IsFalse();
                    await Assert.That(value.Metadata.TimeCompacting).IsNull();
                    await Assert.That(value.ParentSessionId).IsEqualTo("parent");
                    await Assert.That(value.Status).IsEqualTo(SessionStatus.Working);
                    await Assert.That(value.GitBranch).IsEqualTo("main");
                    await Assert.That(value.GitIsDirty).IsTrue();
                    await Assert.That(value.Kind).IsEqualTo(SessionKind.User);
                    await Assert.That(WireCodec.SerializeDomain(value).AsSpan().SequenceEqual(bytes)).IsTrue();
                    break;
                }
                case "ToolDescriptor":
                {
                    ToolDescriptor? value = WireCodec.DeserializeDomain<ToolDescriptor>(bytes);
                    await Assert.That(value).IsNotNull();
                    await Assert.That(value!.Name.Value).IsEqualTo("read");
                    await Assert.That(value.ExecutionMode).IsEqualTo(ExecutionMode.Parallel);
                    await Assert.That(value.PromptSnippet).IsEqualTo("read snippet");
                    await Assert.That(value.PromptGuidelines[0]).IsEqualTo("guideline one");
                    await Assert.That(value.Schema.RootElement.GetRawText()).IsEqualTo("{\"type\":\"object\"}");
                    await Assert.That(WireCodec.SerializeDomain(value).AsSpan().SequenceEqual(bytes)).IsTrue();
                    break;
                }
                default:
                    throw new InvalidOperationException($"Unknown fixture domain type {type}");
            }

            count++;
        }

        await Assert.That(count).IsEqualTo(5);
    }

    [Test]
    public async Task UnionTagTables_CoverTheWireCastsInTagOrder()
    {
        Type[] roots = [typeof(HarborRequest), typeof(HarborResponse), typeof(HarborEventData)];
        foreach (Type root in roots)
        {
            var tags = root.GetCustomAttributes(typeof(UnionTagAttribute), inherit: false)
                .Cast<UnionTagAttribute>()
                .OrderBy(static a => a.Tag)
                .ToArray();

            await Assert.That(tags).IsNotEmpty()
                .Because($"{root.Name} must declare MessagePack UnionTag cases");
            await Assert.That(tags.Select(static a => a.Tag).ToArray())
                .IsEquivalentTo(Enumerable.Range(0, tags.Length).ToArray())
                .Because($"{root.Name}'s union tags must be contiguous from 0");
            await Assert.That(tags.All(static a => a.CaseType is not null && root.IsAssignableFrom(a.CaseType))).IsTrue()
                .Because($"{root.Name}'s UnionTag cases must all be subtypes of the root");
        }
    }

    private static async Task<JsonDocument> LoadFixtureAsync(string fileName)
    {
        string path = Path.Combine(Golden.FixtureDir("ipc"), fileName);
        return JsonDocument.Parse(await File.ReadAllTextAsync(path));
    }

    private static async Task<byte[]> FramePayloadAsync(Func<Stream, Task> write)
    {
        using var stream = new MemoryStream();
        await write(stream);
        byte[] frame = stream.ToArray();
        return frame[4..];
    }
}
