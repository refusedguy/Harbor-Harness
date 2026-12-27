using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Tools;
using Harbor.TestKit;

namespace Harbor.Storage.Jsonl.Tests;

/// <summary>
///     The JSONL write policy owns the tier marker, keyless-tier scrubbing and
///     oversized tool-result spill before a message reaches the file.
/// </summary>
public class JsonlSessionWritePolicyTests
{
    private const string OpaqueSecret = "provider-secret-value-4242";
    private const string ShapedKey = "sk-testkey-0123456789abcdef";
    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task LocalTier_LeavesTextAndMessageUntouched_AndHasNoTierMarker()
    {
        var policy = new JsonlSessionWritePolicy(SessionLogTier.Local, [OpaqueSecret], null, 100);
        var message = TestMessages.User(
            $"keep {OpaqueSecret}", id: "m1", sessionId: "s1", createdAt: Epoch);

        AgentMessage written = policy.ForWrite(message);

        await Assert.That(policy.TierMarker()).IsNull()
            .Because("the local tier header keeps the bytes it always had");
        await Assert.That(ReferenceEquals(message, written)).IsTrue()
            .Because("the local tier does not replace the message instance");
        await Assert.That(policy.ScrubTextForWrite(OpaqueSecret)).IsEqualTo(OpaqueSecret);
        await Assert.That(policy.ScrubOptionalTextForWrite("plain")).IsEqualTo("plain");
        await Assert.That(policy.ScrubOptionalTextForWrite(null)).IsNull();
    }

    [Test]
    public async Task KeylessTier_ScrubsMessageAndText_AndReturnsTheTierMarker()
    {
        var policy = new JsonlSessionWritePolicy(SessionLogTier.Keyless, [OpaqueSecret], null, 100);
        var message = TestMessages.User(
            $"key {OpaqueSecret}", id: "m1", sessionId: "s1", createdAt: Epoch);

        var written = (UserMessage)policy.ForWrite(message);

        await Assert.That(written.Content).IsEqualTo("key [redacted:secret]");
        await Assert.That(((UserMessage)message).Content).Contains(OpaqueSecret)
            .Because("the in-memory message keeps the real text; only the written copy is scrubbed");
        await Assert.That(policy.TierMarker()).IsEqualTo(SessionLogTierMarkers.Keyless);
        await Assert.That(policy.ScrubTextForWrite($"loaded {ShapedKey}"))
            .Contains(SecretRedactor.ApiKeyPlaceholder);
        await Assert.That(policy.ScrubOptionalTextForWrite($"literal {OpaqueSecret}"))
            .IsEqualTo("literal [redacted:secret]");
        await Assert.That(policy.ScrubOptionalTextForWrite(null)).IsNull();
    }

    [Test]
    public async Task PrepareForStorage_WithoutSpillStore_InBudgetOrSpillRead_ReturnsSameInstance()
    {
        var noStore = new JsonlSessionWritePolicy(SessionLogTier.Local, null, null, 10);
        var message = TestMessages.ToolResult(
            [
                new ToolResultEntry("call-big", "read", new string('x', 50), false),
                new ToolResultEntry("call-spill-read", "spill_read", new string('y', 50), false),
            ],
            id: "m-result",
            sessionId: "s1",
            createdAt: Epoch);

        await Assert.That(noStore.SpillStore).IsNull();
        await Assert.That(ReferenceEquals(message, noStore.PrepareForStorage("s1", message))).IsTrue();

        var spill = new RecordingSpillStore();
        var budgeted = new JsonlSessionWritePolicy(SessionLogTier.Local, null, spill, 100);
        var small = TestMessages.ToolResult(
            [new ToolResultEntry("call-small", "read", new string('s', 50), false)],
            id: "m-small",
            sessionId: "s1",
            createdAt: Epoch);

        await Assert.That(budgeted.SpillStore).IsNotNull();
        await Assert.That(ReferenceEquals(small, budgeted.PrepareForStorage("s1", small))).IsTrue();
        await Assert.That(spill.SpillCount).IsEqualTo(0)
            .Because("outputs within the inline budget are not spilled");

        var spillReadOnly = new JsonlSessionWritePolicy(SessionLogTier.Local, null, spill, 10);
        var spillRead = TestMessages.ToolResult(
            [new ToolResultEntry("call-spill-read", WellKnownTools.SpillRead.Value, new string('z', 50), false)],
            id: "m-spill-read",
            sessionId: "s1",
            createdAt: Epoch);
        await Assert.That(ReferenceEquals(spillRead, spillReadOnly.PrepareForStorage("s1", spillRead))).IsTrue();
        await Assert.That(spill.SpillCount).IsEqualTo(0);
    }

    [Test]
    public async Task PrepareForStorage_OversizedToolResult_SpillsOnlyEligibleEntry_AndKeepsOriginal()
    {
        var spill = new RecordingSpillStore();
        var policy = new JsonlSessionWritePolicy(SessionLogTier.Local, null, spill, 20);
        string big = new string('z', 64);
        var message = TestMessages.ToolResult(
            [
                new ToolResultEntry("call-big", "read", big, false),
                new ToolResultEntry("call-small", "read", "short", false),
                new ToolResultEntry("call-already-spilled", "read", big, false) { SpillPath = "/existing.txt" },
            ],
            id: "m-result",
            sessionId: "s1",
            createdAt: Epoch);

        var prepared = (ToolResultMessage)policy.PrepareForStorage("s1", message);

        await Assert.That(spill.SpillCount).IsEqualTo(1)
            .Because("only the eligible oversized entry is spilled once");
        await Assert.That(prepared.Results[0].SpillPath).IsEqualTo("/spill/s1/call-big.txt");
        await Assert.That(prepared.Results[0].Output).Contains("[spilled:");
        await Assert.That(prepared.Results[1].SpillPath).IsNull();
        await Assert.That(prepared.Results[2].SpillPath).IsEqualTo("/existing.txt");
        await Assert.That(message.Results[0].SpillPath).IsNull()
            .Because("the original message is not mutated");
    }

    private sealed class RecordingSpillStore : IToolOutputSpillStore
    {
        private int _spillCount;

        public string Root => "/spill";

        public int SpillCount => _spillCount;

        public Result<ToolOutputSpill> Spill(string sessionId, string toolCallId, string content)
        {
            _spillCount++;
            string path = $"/spill/{sessionId}/{toolCallId}.txt";
            return Result.Success(new ToolOutputSpill(path, content.Length, content.Length));
        }

        public Task<Result<string>> ReadAsync(
            string sessionId,
            string path,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Failure<string>("not used"));

        public Result<int> Sweep() => Result.Success(0);
    }
}
