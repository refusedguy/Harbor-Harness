using System.Text.Json;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using Harbor.TestKit;

namespace Harbor.Benchmarks;

/// <summary>
///     Deterministic typed IPC payloads shared by the IPC benchmark classes.
///     No random generator, clock, or live session participates in fixture
///     construction, so serialize rows produce byte-identical payloads across
///     runs and machines (modulo the serializer itself).
/// </summary>
internal static class IpcBenchmarkFixtures
{
    public static readonly DateTimeOffset Start =
        new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    public static readonly Guid FixedRequestId =
        Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");

    public static JsonElement ToolArguments =>
        JsonElement.Parse("""{"path":"src/Program.cs","limit":200}""");

    public static List<AgentMessage> BuildMessages(int messageCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(messageCount);

        JsonElement args = ToolArguments;
        var messages = new List<AgentMessage>(messageCount);
        for (int i = 0; i < messageCount; i++)
        {
            if ((i & 1) == 0)
            {
                messages.Add(TestMessages.User(
                    $"User message {i}: " + new string('u', 192),
                    id: $"u-{i}",
                    sessionId: "s1",
                    createdAt: Start.AddSeconds(i),
                    agent: "code",
                    model: "deepseek-chat"));
            }
            else
            {
                messages.Add(TestMessages.AssistantParts(
                    [
                        new TextPart($"Assistant reply {i}: " + new string('a', 384)),
                        new ToolCallPart($"tc-{i}", "read", args),
                    ],
                    id: $"a-{i}",
                    sessionId: "s1",
                    createdAt: Start.AddSeconds(i),
                    stopReason: StopReason.ToolUse,
                    usage: new Usage(120, 40, 10, 20, 5),
                    model: "deepseek-chat"));
            }
        }

        return messages;
    }

    public static SessionMessagePage BuildPage(int messageCount)
    {
        IReadOnlyList<AgentMessage> messages = BuildMessages(messageCount);
        return new SessionMessagePage(messages, HasEarlier: true, NextCursor: messages[0].Id);
    }
}
