using System.Text.Json;
using Harbor.Abstractions.Models;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Storage.Jsonl.Tests;

/// <summary>
///     Bounded parsed-message cache and incremental append refresh.
/// </summary>
public class JsonlMessageCacheTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static JsonlSessionStore CreateStore()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"harbor-test-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        return new JsonlSessionStore(tempDir, NullLogger<JsonlSessionStore>.Instance);
    }

    private static void Drop(JsonlSessionStore store)
    {
        if (Directory.Exists(store.GetRootDirectory()))
            Directory.Delete(store.GetRootDirectory(), true);
    }

    private static byte[] UserLine(string sessionId, string id, int second, string content)
    {
        var message = TestMessages.User(content, id: id, sessionId: sessionId, createdAt: Epoch.AddSeconds(second));
        var entry = new MessageEntry(
            "message",
            message.Id,
            message.ParentId,
            message.Role,
            message.CreatedAt,
            JsonlMessageCodec.SerializeMessagePayload(message));
        return SessionFileIO.EncodeLine(entry, JsonlCodecContext.Default.MessageEntry);
    }

    [Test]
    public async Task MessageCache_StaysBounded_AndEvictedSessionsStillReadCorrectly()
    {
        var store = CreateStore();
        try
        {
            var sessionIds = new List<string>();
            int total = JsonlSessionCache.MessageCacheCapacity + 5;
            for (int i = 0; i < total; i++)
            {
                var session = (await store.CreateAsync("/test", "code", "p", "m")).Value;
                sessionIds.Add(session.Id);
                var appended = await store.AppendMessageAsync(
                    session.Id,
                    TestMessages.User($"message {i}", id: $"m{i}", sessionId: session.Id, createdAt: Epoch.AddSeconds(i + 1)));
                await Assert.That(appended).IsSuccessful();

                var read = await store.GetMessagesAsync(session.Id);
                await Assert.That(read).IsSuccessful();
                await Assert.That(read.Value.Count).IsEqualTo(1);
                await Assert.That(store.Cache.CachedSessionCount).IsLessThanOrEqualTo(JsonlSessionCache.MessageCacheCapacity);
            }

            // A warm hit returns the same cached surface without a reparse.
            string last = sessionIds[^1];
            var firstRead = await store.GetMessagesAsync(last);
            var secondRead = await store.GetMessagesAsync(last);
            await Assert.That(firstRead).IsSuccessful();
            await Assert.That(secondRead).IsSuccessful();
            await Assert.That(ReferenceEquals(firstRead.Value, secondRead.Value)).IsTrue();

            // Every session still reads its own message after evictions.
            for (int i = 0; i < sessionIds.Count; i++)
            {
                var read = await store.GetMessagesAsync(sessionIds[i]);
                await Assert.That(read).IsSuccessful();
                await Assert.That(read.Value.Count).IsEqualTo(1);
                await Assert.That(((UserMessage)read.Value[0]).Content).IsEqualTo($"message {i}");
                await Assert.That(store.Cache.CachedSessionCount).IsLessThanOrEqualTo(JsonlSessionCache.MessageCacheCapacity);
            }
        }
        finally
        {
            Drop(store);
        }
    }

    [Test]
    public async Task AppendMessageAsync_RefreshesWarmCache_PreservingSurfaceOrderAndTranscript()
    {
        var store = CreateStore();
        try
        {
            var session = (await store.CreateAsync("/test", "code", "p", "m")).Value;
            await store.AppendMessageAsync(
                session.Id,
                TestMessages.User("first", id: "m1", sessionId: session.Id, createdAt: Epoch.AddSeconds(1)));
            var warm = await store.GetMessagesAsync(session.Id);
            await Assert.That(warm).IsSuccessful();
            await Assert.That(warm.Value.Count).IsEqualTo(1);

            await store.AppendMessageAsync(
                session.Id,
                TestMessages.User("second", id: "m2", sessionId: session.Id, createdAt: Epoch.AddSeconds(2)));
            var afterSecond = await store.GetMessagesAsync(session.Id);
            await Assert.That(afterSecond).IsSuccessful();
            await Assert.That(afterSecond.Value.Select(m => m.Id)).IsEquivalentTo(new[] { "m1", "m2" });

            // A repeated id is a new version at the same first-occurrence place.
            await store.AppendMessageAsync(
                session.Id,
                TestMessages.User("edited", id: "m1", sessionId: session.Id, createdAt: Epoch.AddSeconds(1)));
            var afterEdit = await store.GetMessagesAsync(session.Id);
            await Assert.That(afterEdit).IsSuccessful();
            await Assert.That(afterEdit.Value.Count).IsEqualTo(2);
            await Assert.That(((UserMessage)afterEdit.Value[0]).Content).IsEqualTo("edited");
            await Assert.That(((UserMessage)afterEdit.Value[1]).Content).IsEqualTo("second");

            // Tool call and its result still update the cached transcript integrity.
            using var args = JsonDocument.Parse("{}");
            var toolCall = TestMessages.AssistantParts(
                [new ToolCallPart("call-1", "read", args.RootElement.Clone())],
                id: "m3",
                sessionId: session.Id,
                createdAt: Epoch.AddSeconds(3),
                stopReason: StopReason.ToolUse);
            await store.AppendMessageAsync(session.Id, toolCall);
            var openTranscript = await store.GetTranscriptAsync(session.Id);
            await Assert.That(openTranscript).IsSuccessful();
            await Assert.That(openTranscript.Value.Integrity.UnclosedToolCalls.Count).IsEqualTo(1);

            var toolResult = TestMessages.ToolResult(
                [new ToolResultEntry("call-1", "read", "ok", false)],
                id: "m4",
                sessionId: session.Id,
                createdAt: Epoch.AddSeconds(4));
            await store.AppendMessageAsync(session.Id, toolResult);
            var closedTranscript = await store.GetTranscriptAsync(session.Id);
            await Assert.That(closedTranscript).IsSuccessful();
            await Assert.That(closedTranscript.Value.Integrity.UnclosedToolCalls).IsEmpty();
            await Assert.That(closedTranscript.Value.Integrity.IsComplete).IsTrue();

            var finalMessages = await store.GetMessagesAsync(session.Id);
            await Assert.That(finalMessages).IsSuccessful();
            await Assert.That(finalMessages.Value.Select(m => m.Id)).IsEquivalentTo(new[] { "m1", "m2", "m3", "m4" });
        }
        finally
        {
            Drop(store);
        }
    }

    [Test]
    public async Task MessageCache_EvictsByByteBudget_AndNeverStoresAnEntryOverBudget()
    {
        var store = CreateStore();
        store.Cache.MessageCacheByteLimit = 8_000;
        try
        {
            string firstId = (await store.CreateAsync("/test", "code", "p", "m")).Value.Id;
            await store.AppendMessageAsync(
                firstId,
                TestMessages.User(new string('a', 5_000), id: "first", sessionId: firstId, createdAt: Epoch.AddSeconds(1)));
            var firstRead = await store.GetMessagesAsync(firstId);
            await Assert.That(firstRead).IsSuccessful();
            await Assert.That(store.Cache.CachedByteCount).IsGreaterThan(0L);
            await Assert.That(store.Cache.CachedByteCount).IsLessThanOrEqualTo(8_000L);

            string secondId = (await store.CreateAsync("/test", "code", "p", "m")).Value.Id;
            await store.AppendMessageAsync(
                secondId,
                TestMessages.User(new string('b', 5_000), id: "second", sessionId: secondId, createdAt: Epoch.AddSeconds(2)));
            var secondRead = await store.GetMessagesAsync(secondId);
            await Assert.That(secondRead).IsSuccessful();
            await Assert.That(store.Cache.CachedSessionCount).IsLessThanOrEqualTo(1)
                .Because("two ~5 KiB entries exceed the 8 KiB budget");
            await Assert.That(store.Cache.CachedByteCount).IsLessThanOrEqualTo(8_000L);

            // Both sessions still read correctly after the budget eviction.
            var rereadFirst = await store.GetMessagesAsync(firstId);
            await Assert.That(rereadFirst).IsSuccessful();
            await Assert.That(((UserMessage)rereadFirst.Value.Single()).Content.Length).IsEqualTo(5_000);

            // An entry larger than the whole budget is returned but not cached.
            string oversizedId = (await store.CreateAsync("/test", "code", "p", "m")).Value.Id;
            await store.AppendMessageAsync(
                oversizedId,
                TestMessages.User(new string('c', 20_000), id: "oversized", sessionId: oversizedId, createdAt: Epoch.AddSeconds(3)));
            var oversizedRead = await store.GetMessagesAsync(oversizedId);
            await Assert.That(oversizedRead).IsSuccessful();
            await Assert.That(store.Cache.CachedByteCount).IsLessThanOrEqualTo(8_000L);
            var oversizedReadAgain = await store.GetMessagesAsync(oversizedId);
            await Assert.That(oversizedReadAgain).IsSuccessful();
            await Assert.That(ReferenceEquals(oversizedRead.Value, oversizedReadAgain.Value)).IsFalse()
                .Because("an entry over the byte budget is not stored, so the next read parses again");
        }
        finally
        {
            Drop(store);
        }
    }

    [Test]
    public async Task AppendMessageAsync_AfterExternalFileWrite_DoesNotPublishStaleCacheEntry()
    {
        var store = CreateStore();
        try
        {
            var session = (await store.CreateAsync("/test", "code", "p", "m")).Value;
            await store.AppendMessageAsync(
                session.Id,
                TestMessages.User("first", id: "m1", sessionId: session.Id, createdAt: Epoch.AddSeconds(1)));
            var warm = await store.GetMessagesAsync(session.Id);
            await Assert.That(warm).IsSuccessful();
            await Assert.That(warm.Value.Count).IsEqualTo(1);

            string path = Path.Combine(store.GetRootDirectory(), $"{session.Id}.jsonl");
            await File.AppendAllBytesAsync(path, UserLine(session.Id, "external", 2, "external"));

            await store.AppendMessageAsync(
                session.Id,
                TestMessages.User("stored", id: "m3", sessionId: session.Id, createdAt: Epoch.AddSeconds(3)));

            var read = await store.GetMessagesAsync(session.Id);
            await Assert.That(read).IsSuccessful();
            await Assert.That(read.Value.Select(m => m.Id)).IsEquivalentTo(new[] { "m1", "external", "m3" });
        }
        finally
        {
            Drop(store);
        }
    }
}
