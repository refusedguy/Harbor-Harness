using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Tools;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Storage.Jsonl.Tests;

/// <summary>
///     Large tool outputs are persisted once: the spill file holds the full
///     text and the session line holds a preview plus the spill locator, while
///     reads hydrate the full output again.
/// </summary>
public class JsonlToolOutputSpillStorageTests
{
    private static readonly DateTimeOffset CreatedAt = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static string TempDirectory(string prefix)
    {
        string path = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static ToolResultMessage ToolResult(string sessionId, string callId, string toolName, string output) =>
        TestMessages.ToolResult(
            [new ToolResultEntry(callId, toolName, output, IsError: false)],
            id: "m-result",
            sessionId: sessionId,
            createdAt: CreatedAt);

    [Test]
    public async Task LargeToolResult_IsStoredOnceInTheSpillAndHydratedOnRead()
    {
        string root = TempDirectory("harbor-spill-jsonl");
        var spill = new InMemorySpillStore();
        try
        {
            var store = new JsonlSessionStore(
                root,
                NullLogger<JsonlSessionStore>.Instance,
                SessionLogTier.Local,
                null,
                spill,
                spillMaxChars: 100);
            var session = (await store.CreateAsync("/test", "code", "p", "m")).Value;
            string payload = new string('x', 5_000);

            Result appended = await store.AppendMessageAsync(
                session.Id, ToolResult(session.Id, "call-1", "read", payload));

            await Assert.That(appended.IsSuccess).IsTrue();
            await Assert.That(spill.Count).IsEqualTo(1)
                .Because("the full output is stored in the spill file exactly once");
            await Assert.That(spill.ContentFor(session.Id, "call-1")).IsEqualTo(payload);

            string sessionFile = Path.Combine(root, $"{session.Id}.jsonl");
            string raw = await File.ReadAllTextAsync(sessionFile);
            await Assert.That(raw.Contains(payload, StringComparison.Ordinal)).IsFalse()
                .Because("the session line must not duplicate the full spill bytes");
            await Assert.That(raw.Contains("\"spillPath\"", StringComparison.Ordinal)).IsTrue();
            await Assert.That(raw.Length).IsLessThan(payload.Length);

            var live = await store.GetMessagesAsync(session.Id);
            await Assert.That(live.IsSuccess).IsTrue();
            var liveEntry = ((ToolResultMessage)live.Value.Single()).Results.Single();
            await Assert.That(liveEntry.Output).IsEqualTo(payload);
            await Assert.That(liveEntry.SpillPath).IsNull();

            var fresh = new JsonlSessionStore(
                root,
                NullLogger<JsonlSessionStore>.Instance,
                SessionLogTier.Local,
                null,
                spill,
                spillMaxChars: 100);
            var reread = await fresh.GetMessagesAsync(session.Id);
            await Assert.That(reread.IsSuccess).IsTrue();
            var rereadEntry = ((ToolResultMessage)reread.Value.Single()).Results.Single();
            await Assert.That(rereadEntry.Output).IsEqualTo(payload)
                .Because("reopening the session restores the full tool result from its spill reference");
            await Assert.That(rereadEntry.SpillPath).IsNull();
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task MissingSpillFile_FallsBackToTheStoredPreview_AndLogsTheLoss()
    {
        string root = TempDirectory("harbor-spill-missing");
        var spill = new InMemorySpillStore();
        try
        {
            var store = new JsonlSessionStore(
                root,
                NullLogger<JsonlSessionStore>.Instance,
                SessionLogTier.Local,
                null,
                spill,
                spillMaxChars: 100);
            var session = (await store.CreateAsync("/test", "code", "p", "m")).Value;
            await store.AppendMessageAsync(
                session.Id, ToolResult(session.Id, "call-1", "read", new string('y', 1_000)));
            spill.Remove(session.Id, "call-1");

            var logger = new CapturingLogger<JsonlSessionStore>();
            var fresh = new JsonlSessionStore(
                root,
                logger,
                SessionLogTier.Local,
                null,
                spill,
                spillMaxChars: 100);
            var read = await fresh.GetMessagesAsync(session.Id);

            await Assert.That(read.IsSuccess).IsTrue();
            string output = ((ToolResultMessage)read.Value.Single()).Results.Single().Output;
            await Assert.That(output).Contains("[spilled:");
            await Assert.That(logger.Contains("references spill output")).IsTrue();
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task WithinBudgetAndSpillReadOutputs_AreNotSpilled()
    {
        string root = TempDirectory("harbor-spill-small");
        var spill = new InMemorySpillStore();
        try
        {
            var store = new JsonlSessionStore(
                root,
                NullLogger<JsonlSessionStore>.Instance,
                SessionLogTier.Local,
                null,
                spill,
                spillMaxChars: 100);
            var session = (await store.CreateAsync("/test", "code", "p", "m")).Value;
            string small = new string('s', 50);
            string spillRead = new string('r', 500);
            var message = TestMessages.ToolResult(
                [
                    new ToolResultEntry("call-small", "read", small, false),
                    new ToolResultEntry("call-spill-read", "spill_read", spillRead, false),
                ],
                id: "m-result",
                sessionId: session.Id,
                createdAt: CreatedAt);

            await store.AppendMessageAsync(session.Id, message);

            await Assert.That(spill.Count).IsEqualTo(0);
            var read = await store.GetMessagesAsync(session.Id);
            await Assert.That(read.IsSuccess).IsTrue();
            var entries = ((ToolResultMessage)read.Value.Single()).Results;
            await Assert.That(entries[0].Output).IsEqualTo(small);
            await Assert.That(entries[1].Output).IsEqualTo(spillRead);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task SpillPath_RoundTripsThroughCodecAndLineParser_AndIsOmittedWhenNull()
    {
        var message = TestMessages.ToolResult(
            [new ToolResultEntry("tc_1", "read", "preview", false) { SpillPath = "/spill/session/call.txt" }],
            id: "m1",
            sessionId: "sess-1",
            createdAt: CreatedAt);
        var entry = new MessageEntry(
            "message",
            message.Id,
            message.ParentId,
            message.Role,
            message.CreatedAt,
            JsonlMessageCodec.SerializeMessagePayload(message));
        byte[] line = JsonSerializer.SerializeToUtf8Bytes(entry, JsonlCodecContext.Default.MessageEntry);
        string json = Encoding.UTF8.GetString(line);

        await Assert.That(json.Contains("\"spillPath\":\"/spill/session/call.txt\"", StringComparison.Ordinal)).IsTrue();

        var viaParser = JsonlLineParser.Parse(line, "sess-1");
        await Assert.That(viaParser.IsSuccess).IsTrue();
        await Assert.That(((ToolResultMessage)viaParser.Value).Results.Single().SpillPath)
            .IsEqualTo("/spill/session/call.txt");

        using var doc = JsonDocument.Parse(json);
        var viaCodec = JsonlMessageCodec.DeserializeMessage("sess-1", doc.RootElement.Clone());
        await Assert.That(viaCodec.IsSuccess).IsTrue();
        await Assert.That(((ToolResultMessage)viaCodec.Value).Results.Single().SpillPath)
            .IsEqualTo("/spill/session/call.txt");

        var plain = TestMessages.ToolResult(
            [new ToolResultEntry("tc_1", "read", "just output", false)],
            id: "m2",
            sessionId: "sess-1",
            createdAt: CreatedAt);
        var plainEntry = new MessageEntry(
            "message",
            plain.Id,
            plain.ParentId,
            plain.Role,
            plain.CreatedAt,
            JsonlMessageCodec.SerializeMessagePayload(plain));
        string plainJson = JsonSerializer.Serialize(
            plainEntry, JsonlCodecContext.Default.MessageEntry);
        await Assert.That(plainJson.Contains("\"spillPath\"", StringComparison.Ordinal)).IsFalse();
    }

    private sealed class InMemorySpillStore : IToolOutputSpillStore
    {
        private readonly Dictionary<string, string> _content = new(StringComparer.Ordinal);

        public string Root => "/spill";

        public int Count => _content.Count;

        public Result<ToolOutputSpill> Spill(string sessionId, string toolCallId, string content)
        {
            string path = $"/spill/{sessionId}/{toolCallId}.txt";
            _content[path] = content;
            return Result.Success(new ToolOutputSpill(path, content.Length, content.Length));
        }

        public Task<Result<string>> ReadAsync(
            string sessionId,
            string path,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(_content.TryGetValue(path, out string? text)
                ? Result.Success(text)
                : Result.Failure<string>($"Spill file not found: {path}"));

        public Result<int> Sweep() => Result.Success(0);

        public string? ContentFor(string sessionId, string toolCallId) =>
            _content.TryGetValue($"/spill/{sessionId}/{toolCallId}.txt", out string? text)
                ? text
                : null;

        public void Remove(string sessionId, string toolCallId) =>
            _content.Remove($"/spill/{sessionId}/{toolCallId}.txt");
    }
}
