using System.Text.Json;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Providers;
using Harbor.Application.Sessions;
using Harbor.TestKit;
namespace Harbor.Core.Tests;
/// <summary>
///     Tests for <see cref="MessageConverter.ToLlmMessages" /> — verifies that each
///     domain <see cref="AgentMessage" /> subtype is mapped to the correct
///     <see cref="LlmMessage" /> shape, with content blocks translated losslessly.
/// </summary>
public class MessageConverterTests
{
    private static readonly DateTimeOffset Ts = DateTimeOffset.UtcNow;

    private static readonly string SessionId = "session-1";

    private static JsonElement ParseJson(string json) =>
        JsonDocument.Parse(json).RootElement.Clone();

    [Test]
    public async Task ToLlmMessages_EmptyList_ReturnsEmptyList()
    {
        var converter = new MessageConverter();
        var result = converter.ToLlmMessages(Array.Empty<AgentMessage>());

        await Assert.That(result.Count).IsEqualTo(0);
    }

    [Test]
    public async Task ToLlmMessages_UserMessage_ConvertsToLlmUserMessage()
    {
        var converter = new MessageConverter();
        var user = TestMessages.User("Hello, agent!", id: "m1", sessionId: SessionId, createdAt: Ts);

        var result = converter.ToLlmMessages(new AgentMessage[] { user });

        await Assert.That(result.Count).IsEqualTo(1);
        await Assert.That(result[0]).IsTypeOf<LlmUserMessage>();
        var userMsg = (LlmUserMessage)result[0];
        await Assert.That(userMsg.Role).IsEqualTo("user");
        await Assert.That(userMsg.Content.Count).IsEqualTo(1);
        var textBlock = (LlmTextBlock)userMsg.Content[0];
        await Assert.That(textBlock.Text).IsEqualTo("Hello, agent!");
    }

    [Test]
    public async Task ToLlmMessages_AssistantMessage_ConvertsToLlmAssistantMessage()
    {
        var converter = new MessageConverter();
        var assistant = TestMessages.AssistantParts(new ContentPart[] {new TextPart("Hello back!"), new ThinkingPart("Reasoning about the response"), new ToolCallPart("call-1", "read", ParseJson("""{"path":"/tmp/x"}"""))}, id: "m2", sessionId: SessionId, createdAt: Ts, stopReason: StopReason.ToolUse, usage: new Usage(10, 5));

        var result = converter.ToLlmMessages(new AgentMessage[] { assistant });

        // #1751: the tool call has no result in this history, so the conversion
        // closes it with a synthesized one — a tool_use without a tool_result is
        // a provider 400. The assistant message itself is still the first
        // message, and the closure follows it.
        await Assert.That(result.Count).IsEqualTo(2);
        await Assert.That(result[0]).IsTypeOf<LlmAssistantMessage>();
        var llm = (LlmAssistantMessage)result[0];
        await Assert.That(llm.Role).IsEqualTo("assistant");
        await Assert.That(llm.Content.Count).IsEqualTo(3);

        await Assert.That(llm.Content[0]).IsTypeOf<LlmTextBlock>();
        await Assert.That(((LlmTextBlock)llm.Content[0]).Text).IsEqualTo("Hello back!");

        await Assert.That(llm.Content[1]).IsTypeOf<LlmThinkingBlock>();
        await Assert.That(((LlmThinkingBlock)llm.Content[1]).Text).IsEqualTo("Reasoning about the response");

        await Assert.That(llm.Content[2]).IsTypeOf<LlmToolCallBlock>();
        var callBlock = (LlmToolCallBlock)llm.Content[2];
        await Assert.That(callBlock.Id).IsEqualTo("call-1");
        await Assert.That(callBlock.Name).IsEqualTo("read");
        await Assert.That(callBlock.Arguments.GetRawText()).IsEqualTo("""{"path":"/tmp/x"}""");

        // StopReason is serialized as the wire-format lowercase string (snake_case).
        await Assert.That(llm.StopReason).IsEqualTo("tool_use");

        await Assert.That(result[1]).IsTypeOf<LlmToolResultMessage>();
        var closure = (LlmToolResultMessage)result[1];
        await Assert.That(closure.ToolCallId).IsEqualTo("call-1");
        await Assert.That(closure.IsError).IsTrue();
        await Assert.That(closure.Output).Contains(UnresolvedToolCall.OutcomeUnknownCode);
    }

    [Test]
    public async Task ToLlmMessages_ToolResultMessage_ConvertsToLlmToolResultMessage()
    {
        var converter = new MessageConverter();
        var assistant = TestMessages.AssistantParts(
            new ContentPart[]
            {
                new ToolCallPart("call-1", "read", ParseJson("{}")),
                new ToolCallPart("call-2", "bash", ParseJson("{}"))
            },
            id: "a1", sessionId: SessionId, createdAt: Ts,
            stopReason: StopReason.ToolUse, usage: new Usage(0, 0));
        var toolResult = TestMessages.ToolResult(new[] {new ToolResultEntry("call-1", "read", "file contents here", false), new ToolResultEntry("call-2", "bash", "command failed", true)}, id: "m3", sessionId: SessionId, createdAt: Ts);

        var result = converter.ToLlmMessages(new AgentMessage[] { assistant, toolResult });

        await Assert.That(result.Count).IsEqualTo(3);
        await Assert.That(result[0]).IsTypeOf<LlmAssistantMessage>();
        await Assert.That(result[1]).IsTypeOf<LlmToolResultMessage>();
        await Assert.That(result[2]).IsTypeOf<LlmToolResultMessage>();

        var first = (LlmToolResultMessage)result[1];
        await Assert.That(first.ToolCallId).IsEqualTo("call-1");
        await Assert.That(first.ToolName).IsEqualTo("read");
        await Assert.That(first.Output).IsEqualTo("file contents here");
        await Assert.That(first.IsError).IsFalse();

        var second = (LlmToolResultMessage)result[2];
        await Assert.That(second.ToolCallId).IsEqualTo("call-2");
        await Assert.That(second.ToolName).IsEqualTo("bash");
        await Assert.That(second.Output).IsEqualTo("command failed");
        await Assert.That(second.IsError).IsTrue();
    }

    [Test]
    public async Task ToLlmMessages_MixedMessages_PreservesOrder()
    {
        var converter = new MessageConverter();
        var messages = new AgentMessage[]
        {
            TestMessages.User("first", id: "u1", sessionId: SessionId, createdAt: Ts),
            TestMessages.Assistant("second", id: "a1", sessionId: SessionId, createdAt: Ts),
            TestMessages.User("third", id: "u2", sessionId: SessionId, createdAt: Ts)
        };

        var result = converter.ToLlmMessages(messages);

        await Assert.That(result.Count).IsEqualTo(3);
        await Assert.That(result[0]).IsTypeOf<LlmUserMessage>();
        await Assert.That(result[1]).IsTypeOf<LlmAssistantMessage>();
        await Assert.That(result[2]).IsTypeOf<LlmUserMessage>();

        var first = (LlmUserMessage)result[0];
        await Assert.That(((LlmTextBlock)first.Content[0]).Text).IsEqualTo("first");
        var second = (LlmAssistantMessage)result[1];
        await Assert.That(((LlmTextBlock)second.Content[0]).Text).IsEqualTo("second");
        var third = (LlmUserMessage)result[2];
        await Assert.That(((LlmTextBlock)third.Content[0]).Text).IsEqualTo("third");
    }

    [Test]
    public async Task ToLlmMessages_AssistantMessage_EmptyParts_ConvertsToEmptyContent()
    {
        var converter = new MessageConverter();
        var assistant = TestMessages.AssistantParts(Array.Empty<ContentPart>(), id: "a2", sessionId: SessionId, createdAt: Ts);

        var result = converter.ToLlmMessages(new AgentMessage[] { assistant });

        await Assert.That(result.Count).IsEqualTo(1);
        var llm = (LlmAssistantMessage)result[0];
        await Assert.That(llm.Content.Count).IsEqualTo(0);
    }

    [Test]
    public async Task ToLlmMessages_ToolResultMessage_EmptyResults_ProducesNoMessages()
    {
        // An empty ToolResultMessage contributes zero LlmToolResultMessages — the
        // foreach over an empty Results array simply doesn't add anything.
        var converter = new MessageConverter();
        var empty = TestMessages.ToolResult(Array.Empty<ToolResultEntry>(), id: "m4", sessionId: SessionId, createdAt: Ts);

        var result = converter.ToLlmMessages(new AgentMessage[] { empty });

        await Assert.That(result.Count).IsEqualTo(0);
    }

    [Test]
    public async Task ToLlmMessages_OrphanToolResult_IsDropped()
    {
        var converter = new MessageConverter();
        var user = TestMessages.User("hi", id: "u1", sessionId: SessionId, createdAt: Ts);
        var orphan = TestMessages.ToolResult(
            [new ToolResultEntry("call-missing", "read", "orphan output", false)],
            id: "r1", sessionId: SessionId, createdAt: Ts);

        var result = converter.ToLlmMessages(new AgentMessage[] { user, orphan });

        await Assert.That(result.Count).IsEqualTo(1);
        await Assert.That(result[0]).IsTypeOf<LlmUserMessage>();
    }

    [Test]
    public async Task ToLlmMessages_OrphanResultBeforeCall_DoesNotSuppressSynthesis()
    {
        var converter = new MessageConverter();
        var orphan = TestMessages.ToolResult(
            [new ToolResultEntry("call-1", "read", "early result", false)],
            id: "r1", sessionId: SessionId, createdAt: Ts);
        var assistant = TestMessages.AssistantParts(
            [new ToolCallPart("call-1", "read", ParseJson("{}"))],
            id: "a1", sessionId: SessionId, createdAt: Ts,
            stopReason: StopReason.ToolUse, usage: new Usage(0, 0));

        var result = converter.ToLlmMessages(new AgentMessage[] { orphan, assistant });

        await Assert.That(result.Count).IsEqualTo(2);
        await Assert.That(result[0]).IsTypeOf<LlmAssistantMessage>();
        await Assert.That(result[1]).IsTypeOf<LlmToolResultMessage>();
        var closure = (LlmToolResultMessage)result[1];
        await Assert.That(closure.ToolCallId).IsEqualTo("call-1");
        await Assert.That(closure.IsError).IsTrue();
        await Assert.That(closure.Output).Contains(UnresolvedToolCall.OutcomeUnknownCode);
    }

    [Test]
    public async Task ToLlmMessages_SummaryAnchor_ConvertsToUserHandoff()
    {
        var converter = new MessageConverter();
        var summary = MessageFixtures.Summary("folded head", firstKeptId: null);
        var user = MessageFixtures.User("next request");

        var result = converter.ToLlmMessages(new AgentMessage[] { summary, user });

        await Assert.That(result.Count).IsEqualTo(2);
        await Assert.That(result[0]).IsTypeOf<LlmUserMessage>()
            .Because("Anthropic requires the conversation to start with a user role");
        var handoff = (LlmUserMessage)result[0];
        await Assert.That(handoff.Role).IsEqualTo("user");
        var text = (LlmTextBlock)handoff.Content[0];
        await Assert.That(text.Text).Contains("Compaction summary");
        await Assert.That(text.Text).Contains("folded head");
    }

    [Test]
    public async Task ToLlmMessagesCached_Append_ReusesPrefixAndConvertsNewMessages()
    {
        var converter = new MessageConverter();
        var history = new List<AgentMessage>
        {
            TestMessages.User("first", id: "u1", sessionId: SessionId, createdAt: Ts),
            TestMessages.Assistant("answer", id: "a1", sessionId: SessionId, createdAt: Ts)
        };

        IReadOnlyList<LlmMessage> first = converter.ToLlmMessagesCached(history);
        history.Add(TestMessages.User("second", id: "u2", sessionId: SessionId, createdAt: Ts));
        IReadOnlyList<LlmMessage> second = converter.ToLlmMessagesCached(history);

        await Assert.That(second.Count).IsEqualTo(3);
        await Assert.That(ReferenceEquals(second[0], first[0])).IsTrue();
        await Assert.That(ReferenceEquals(second[1], first[1])).IsTrue();
        await Assert.That(((LlmTextBlock)((LlmUserMessage)second[2]).Content[0]).Text).IsEqualTo("second");
    }

    [Test]
    public async Task ToLlmMessagesCached_NewResultForPreviouslyUnansweredCall_Rebuilds()
    {
        var converter = new MessageConverter();
        var history = new List<AgentMessage>
        {
            TestMessages.AssistantParts(
                [new ToolCallPart("call-1", "read", ParseJson("{}"))],
                id: "a1", sessionId: SessionId, createdAt: Ts,
                stopReason: StopReason.ToolUse, usage: new Usage(0, 0))
        };

        IReadOnlyList<LlmMessage> first = converter.ToLlmMessagesCached(history);
        await Assert.That(first.Count).IsEqualTo(2);
        await Assert.That(((LlmToolResultMessage)first[1]).IsError).IsTrue();

        history.Add(TestMessages.ToolResult(
            [new ToolResultEntry("call-1", "read", "real output", false)],
            id: "r1", sessionId: SessionId, createdAt: Ts));
        IReadOnlyList<LlmMessage> second = converter.ToLlmMessagesCached(history);

        await Assert.That(second.Count).IsEqualTo(2);
        var result = (LlmToolResultMessage)second[1];
        await Assert.That(result.Output).IsEqualTo("real output");
        await Assert.That(result.IsError).IsFalse();
    }

    [Test]
    public async Task ToLlmMessagesCached_CompactedView_StartsWithUserHandoff()
    {
        var converter = new MessageConverter();
        var u0 = MessageFixtures.User("old");
        var u1 = MessageFixtures.User("kept");
        var summary = MessageFixtures.Summary("folded head", u1.Id);
        var raw = new List<AgentMessage> { u0, u1, summary };

        IReadOnlyList<AgentMessage> view = CompactionPolicy.MaterializeCompactedView(raw);
        IReadOnlyList<LlmMessage> converted = converter.ToLlmMessagesCached(view);

        await Assert.That(converted.Count).IsEqualTo(2);
        await Assert.That(converted[0]).IsTypeOf<LlmUserMessage>();
        await Assert.That(converted[0].Role).IsEqualTo("user");
        await Assert.That(((LlmTextBlock)((LlmUserMessage)converted[0]).Content[0]).Text)
            .Contains("folded head");

        raw.Add(MessageFixtures.User("appended"));
        IReadOnlyList<AgentMessage> nextView = CompactionPolicy.MaterializeCompactedView(raw);
        IReadOnlyList<LlmMessage> nextConverted = converter.ToLlmMessagesCached(nextView);

        await Assert.That(nextConverted.Count).IsEqualTo(3);
        await Assert.That(ReferenceEquals(nextConverted[0], converted[0])).IsTrue();
        await Assert.That(ReferenceEquals(nextConverted[1], converted[1])).IsTrue();
    }

    // ---------------------------------------------------------------------
    // #623 — the provider-bound payload must not grow super-linearly.
    //
    // The reported symptom was a "growing prompt": ctx climbing 30k → 150k over
    // five turns. The history is *not* the culprit — ToLlmMessages emits only the
    // three kinds AgentMessage can hold (user / assistant / tool result) and no
    // system message exists in the union, so the system prompt cannot leak in
    // here. These two tests pin that: no system role ever appears, and the
    // provider-bound payload grows by a constant per turn.
    // ---------------------------------------------------------------------

    private const int Turns = 8;

    /// <summary>A tool-using session of <paramref name="turns" /> turns: user →
    /// assistant(tool call) → tool result, the shape that actually grows a
    /// transcript. Every turn carries the same payload, so a constant per-turn
    /// delta is the correct expectation.</summary>
    private static List<AgentMessage> BuildSession(int turns)
    {
        var messages = new List<AgentMessage>(turns * 3);
        for (int t = 0; t < turns; t++)
        {
            string callId = $"call-{t}";
            messages.Add(TestMessages.User($"question number {t}", id: $"u{t}", sessionId: SessionId, createdAt: Ts));
            messages.Add(TestMessages.AssistantParts([new TextPart($"answer number {t}"), new ToolCallPart(callId, "read", ParseJson($$"""{"path":"/tmp/file-{{t}}.cs"}"""))], id: $"a{t}", sessionId: SessionId, createdAt: Ts, stopReason: StopReason.ToolUse, usage: new Usage(10, 5)));
            messages.Add(TestMessages.ToolResult([new ToolResultEntry(callId, "read", $"contents of file {t}", false)], id: $"r{t}", sessionId: SessionId, createdAt: Ts));
        }

        return messages;
    }

    /// <summary>Characters carried by a message's content blocks.</summary>
    private static int ContentChars(IReadOnlyList<LlmContentBlock> blocks)
    {
        int total = 0;
        for (int i = 0; i < blocks.Count; i++)
        {
            total += blocks[i] switch
            {
                LlmTextBlock t => t.Text.Length,
                LlmToolCallBlock c => c.Id.Length + c.Name.Length + c.Arguments.GetRawText().Length,
                _ => 0
            };
        }

        return total;
    }

    /// <summary>
    ///     Size of the provider-bound payload in characters: every role string,
    ///     every text block, tool-call argument JSON, tool-result output, and a
    ///     fixed per-message envelope standing in for JSON syntax. Counted
    ///     explicitly because the declared block type (<see cref="LlmContentBlock" />)
    ///     is abstract, so a plain JsonSerializer.Serialize would flatten the
    ///     graph to its base shape and measure nothing.
    /// </summary>
    private static int WireChars(IReadOnlyList<LlmMessage> messages)
    {
        const int EnvelopePerMessage = 16;
        int total = 0;
        for (int i = 0; i < messages.Count; i++)
        {
            var m = messages[i];
            total += m.Role.Length + EnvelopePerMessage;

            switch (m)
            {
                case LlmUserMessage u:
                    total += ContentChars(u.Content);
                    break;

                case LlmAssistantMessage a:
                    total += ContentChars(a.Content);
                    break;

                case LlmToolResultMessage r:
                    total += r.ToolCallId.Length + r.ToolName.Length + r.Output.Length;
                    break;
            }
        }

        return total;
    }

    [Test]
    public async Task ToLlmMessages_AcrossManyTurns_EmitsNoSystemRole()
    {
        // A system message cannot be constructed (AgentMessage is a closed union
        // of User/Assistant/ToolResult), so a "system" role here would mean the
        // converter invented one — the leak this guards against.
        var converter = new MessageConverter();
        for (int turn = 1; turn <= Turns; turn++)
        {
            var result = converter.ToLlmMessages(BuildSession(turn));

            for (int i = 0; i < result.Count; i++)
            {
                await Assert.That(result[i].Role).IsNotEqualTo("system");
            }

            // Only the two roles the union can produce survive conversion
            // (tool results are wire-role "user").
            for (int i = 0; i < result.Count; i++)
            {
                var role = result[i].Role;
                await Assert.That(role == "user" || role == "assistant").IsTrue();
            }
        }
    }

    [Test]
    public async Task ToLlmMessages_AcrossManyTurns_SerializedLengthGrowsByConstantPerTurn()
    {
        // Linear growth, pinned exactly: identical turn payloads must each add
        // the same number of characters, and N turns must total exactly N times
        // one turn. A re-sent system prompt or any per-turn re-wrapping would
        // make the deltas grow and blow past this bound.
        var converter = new MessageConverter();

        int previous = 0;
        int firstTurnDelta = 0;

        for (int turn = 1; turn <= Turns; turn++)
        {
            int length = WireChars(converter.ToLlmMessages(BuildSession(turn)));
            int delta = length - previous;

            if (turn == 1)
            {
                firstTurnDelta = delta;
            }
            else
            {
                await Assert.That(delta).IsEqualTo(firstTurnDelta);
            }

            previous = length;
        }

        await Assert.That(firstTurnDelta).IsGreaterThan(0);
        await Assert.That(previous).IsEqualTo(firstTurnDelta * Turns);
    }
}
