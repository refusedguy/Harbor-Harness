// JsonlOperationMarkerTests.cs — the #2226 batch primitive and fork/turn
// crash markers in the JSONL session file.

using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;

namespace Harbor.Storage.Jsonl.Tests;

public class JsonlOperationMarkerTests
{
    private static JsonlSessionStore CreateStore(out string tempDir)
    {
        tempDir = Path.Combine(Path.GetTempPath(), $"harbor-ops-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        return new JsonlSessionStore(tempDir, NullLogger<JsonlSessionStore>.Instance);
    }

    [Test]
    public async Task AppendMessagesBatchAsync_WritesWholeBatch_AsOneAtomicRewrite()
    {
        var store = CreateStore(out string tempDir);
        try
        {
            var session = (await store.CreateAsync("/proj", "code", "test", "test/m")).Value;
            var batch = new AgentMessage[4];
            for (int i = 0; i < batch.Length; i++)
            {
                batch[i] = TestMessages.User($"batch-{i}", id: $"m{i}", sessionId: session.Id, model: "test/m");
            }

            Result written = await store.AppendMessagesBatchAsync(session.Id, batch);

            await Assert.That(written.IsSuccess).IsTrue();
            IReadOnlyList<AgentMessage> read = (await store.GetMessagesAsync(session.Id)).Value;
            await Assert.That(read.Count).IsEqualTo(4);
            for (int i = 0; i < batch.Length; i++)
            {
                await Assert.That(read[i].Id).IsEqualTo($"m{i}");
            }

            // The atomic rewrite cleans its temp sibling up.
            string path = Path.Combine(tempDir, $"{session.Id}.jsonl");
            await Assert.That(Directory.GetFiles(tempDir, "*.tmp")).IsEmpty();
            string raw = await File.ReadAllTextAsync(path);
            await Assert.That(raw.Split("\"type\":\"message\"").Length - 1).IsEqualTo(4);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task OperationMarker_KeepsMessageCacheFresh_AcrossFollowingMessageAppend()
    {
        var store = CreateStore(out string tempDir);
        try
        {
            var session = (await store.CreateAsync("/proj", "code", "test", "test/m")).Value;
            var epoch = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            await store.AppendMessageAsync(
                session.Id,
                TestMessages.Assistant("first", id: "m1", sessionId: session.Id, createdAt: epoch.AddSeconds(1), usage: new Usage(10, 5), model: "test/m"));

            var warm = await store.GetMessagesAsync(session.Id);
            await Assert.That(warm).IsSuccessful();
            await Assert.That(store.Cache.CachedSessionCount).IsEqualTo(1);

            await store.AppendOperationEventAsync(session.Id, new SessionOperationEvent
            {
                Kind = SessionOperationKind.TurnStart,
                Turn = 1,
                OccurredAt = epoch.AddSeconds(2),
            });

            await store.AppendMessageAsync(
                session.Id,
                TestMessages.Assistant("second", id: "m2", sessionId: session.Id, createdAt: epoch.AddSeconds(3), usage: new Usage(7, 3), model: "test/m"));

            await Assert.That(store.Cache.CachedSessionCount).IsEqualTo(1)
                .Because("an operation marker must refresh the cached file identity, so the next message append does not drop the cache and force a full stats re-read");

            var stats = await store.GetStatsAsync(session.Id);
            await Assert.That(stats).IsSuccessful();
            await Assert.That(stats.Value.MessageCount).IsEqualTo(2);
            await Assert.That(stats.Value.TokensInput).IsEqualTo(17);
            await Assert.That(stats.Value.TokensOutput).IsEqualTo(8);

            var freshStore = new JsonlSessionStore(tempDir, NullLogger<JsonlSessionStore>.Instance);
            var reread = await freshStore.GetMessagesAsync(session.Id);
            await Assert.That(reread).IsSuccessful();
            await Assert.That(reread.Value.Count).IsEqualTo(2);
            await Assert.That(reread.Value[1].Id).IsEqualTo("m2");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task UpdateMessage_KeepsMessageCacheFresh_AndStatsReflectTheNewVersion()
    {
        var store = CreateStore(out string tempDir);
        try
        {
            var session = (await store.CreateAsync("/proj", "code", "test", "test/m")).Value;
            var epoch = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            await store.AppendMessageAsync(
                session.Id,
                TestMessages.Assistant("first", id: "m1", sessionId: session.Id, createdAt: epoch.AddSeconds(1), usage: new Usage(10, 5), model: "test/m"));
            await Assert.That((await store.GetMessagesAsync(session.Id)).IsSuccess).IsTrue();
            await Assert.That(store.Cache.CachedSessionCount).IsEqualTo(1);

            var updated = await store.UpdateMessageAsync(
                session.Id,
                TestMessages.Assistant("first v2", id: "m1", sessionId: session.Id, createdAt: epoch.AddSeconds(1), usage: new Usage(100, 50), model: "test/m"));
            await Assert.That(updated.IsSuccess).IsTrue();
            await Assert.That(store.Cache.CachedSessionCount).IsEqualTo(1)
                .Because("updating a message must keep the cache usable instead of forcing the next stats/message read to reparse the whole file");

            var live = await store.GetMessagesAsync(session.Id);
            await Assert.That(live.IsSuccess).IsTrue();
            await Assert.That(live.Value.Count).IsEqualTo(1);
            await Assert.That(((AssistantMessage)live.Value[0]).Parts.Count).IsEqualTo(1);
            await Assert.That(((TextPart)((AssistantMessage)live.Value[0]).Parts[0]).Text).IsEqualTo("first v2");

            var stats = await store.GetStatsAsync(session.Id);
            await Assert.That(stats.IsSuccess).IsTrue();
            await Assert.That(stats.Value.MessageCount).IsEqualTo(1);
            await Assert.That(stats.Value.TokensInput).IsEqualTo(100);
            await Assert.That(stats.Value.TokensOutput).IsEqualTo(50);

            var freshStore = new JsonlSessionStore(tempDir, NullLogger<JsonlSessionStore>.Instance);
            var reread = await freshStore.GetMessagesAsync(session.Id);
            await Assert.That(reread.IsSuccess).IsTrue();
            await Assert.That(((TextPart)((AssistantMessage)reread.Value[0]).Parts[0]).Text).IsEqualTo("first v2");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task OperationMarkers_RoundTrip_AndNeverEnterTheMessageHistory()
    {
        var store = CreateStore(out string tempDir);
        try
        {
            var session = (await store.CreateAsync("/proj", "code", "test", "test/m")).Value;
            await store.AppendMessagesBatchAsync(session.Id,
                [TestMessages.User("hi", id: "m1", sessionId: session.Id, model: "test/m")]);

            await store.AppendOperationEventAsync(session.Id, new SessionOperationEvent
            {
                Kind = SessionOperationKind.ForkStart,
                Owner = "fork-1",
                BoundaryMessageId = "m1",
                Copied = 1,
                OccurredAt = DateTimeOffset.UtcNow,
            });

            IReadOnlyList<AgentMessage> messages = (await store.GetMessagesAsync(session.Id)).Value;
            await Assert.That(messages.Count).IsEqualTo(1);
            await Assert.That(messages[0].Id).IsEqualTo("m1");

            IReadOnlyList<SessionOperationEvent> markers = (await store.GetOperationEventsAsync(session.Id)).Value;
            await Assert.That(markers.Count).IsEqualTo(1);
            await Assert.That(markers[0].Kind).IsEqualTo(SessionOperationKind.ForkStart);
            await Assert.That(markers[0].BoundaryMessageId).IsEqualTo("m1");
            await Assert.That(markers[0].Copied).IsEqualTo(1);
            await Assert.That(SessionOperationMarkers.HasIncompleteFork(markers)).IsTrue();

            await store.AppendOperationEventAsync(session.Id, new SessionOperationEvent
            {
                Kind = SessionOperationKind.ForkEnd,
                Owner = "fork-1",
                Copied = 1,
                OccurredAt = DateTimeOffset.UtcNow,
            });

            IReadOnlyList<SessionOperationEvent> closed = (await store.GetOperationEventsAsync(session.Id)).Value;
            await Assert.That(SessionOperationMarkers.HasIncompleteFork(closed)).IsFalse();
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }
}
