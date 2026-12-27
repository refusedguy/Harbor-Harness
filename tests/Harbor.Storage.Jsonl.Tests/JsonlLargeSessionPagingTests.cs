using Harbor.Abstractions.Models;
using Harbor.Storage.Jsonl;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Storage.Jsonl.Tests;

/// <summary>
///     Smoke coverage for the 5,000-message session shape the JSONL paging
///     benchmarks measure: seeded through the store's own line encoder, then
///     read through tail paging, a cursor page, the full cache, stats, and an
///     append that must refresh the warm cache without reparsing the file.
/// </summary>
public class JsonlLargeSessionPagingTests
{
    private const int SeedMessages = 5_000;
    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task FiveThousandMessageSession_PagesAndRefreshesWarmCacheAfterAppend()
    {
        string root = Path.Combine(Path.GetTempPath(), $"harbor-test-large-jsonl-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var store = new JsonlSessionStore(root, NullLogger<JsonlSessionStore>.Instance);
            var created = await store.CreateAsync("/test", "code", "anthropic", "claude-opus-4");
            await Assert.That(created).IsSuccessful();
            string sessionId = created.Value.Id;
            string file = Path.Combine(root, $"{sessionId}.jsonl");
            SeedMessagesFile(file, sessionId);

            var tail = await store.GetMessagesPageAsync(sessionId, 50);
            await Assert.That(tail).IsSuccessful();
            await Assert.That(tail.Value.Messages.Count).IsEqualTo(50);
            await Assert.That(tail.Value.Messages[0].Id).IsEqualTo("m4950");
            await Assert.That(tail.Value.Messages[^1].Id).IsEqualTo("m4999");
            await Assert.That(tail.Value.HasEarlier).IsTrue();
            await Assert.That(tail.Value.NextCursor).IsEqualTo("m4950");
            await Assert.That(store.Cache.CachedTailSessionCount).IsEqualTo(1);
            await Assert.That(store.Cache.CachedSessionCount).IsEqualTo(0)
                .Because("tail paging must not populate the full-message cache");

            var earlier = await store.GetMessagesPageAsync(sessionId, 50, tail.Value.NextCursor);
            await Assert.That(earlier).IsSuccessful();
            await Assert.That(earlier.Value.Messages.Count).IsEqualTo(50);
            await Assert.That(earlier.Value.Messages[0].Id).IsEqualTo("m4900");
            await Assert.That(earlier.Value.Messages[^1].Id).IsEqualTo("m4949");
            await Assert.That(store.Cache.CachedTailSessionCount).IsEqualTo(1);

            var full = await store.GetMessagesAsync(sessionId);
            await Assert.That(full).IsSuccessful();
            await Assert.That(full.Value.Count).IsEqualTo(SeedMessages);
            await Assert.That(store.Cache.CachedSessionCount).IsEqualTo(1);

            var stats = await store.GetStatsAsync(sessionId);
            await Assert.That(stats).IsSuccessful();
            await Assert.That(stats.Value.MessageCount).IsEqualTo(SeedMessages / 2);

            var appended = await store.AppendMessageAsync(
                sessionId,
                TestMessages.User(
                    "after 5k",
                    id: "m5000",
                    sessionId: sessionId,
                    createdAt: Epoch.AddSeconds(SeedMessages),
                    agent: "code",
                    model: "claude-opus-4"));
            await Assert.That(appended).IsSuccessful();
            await Assert.That(store.Cache.CachedSessionCount).IsEqualTo(1)
                .Because("appending to a warm cache must refresh it incrementally instead of dropping it");

            var afterAppend = await store.GetMessagesAsync(sessionId);
            await Assert.That(afterAppend).IsSuccessful();
            await Assert.That(afterAppend.Value.Count).IsEqualTo(SeedMessages + 1);
            await Assert.That(afterAppend.Value[^1].Id).IsEqualTo("m5000");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static void SeedMessagesFile(string file, string sessionId)
    {
        using var stream = new FileStream(
            file, FileMode.Append, FileAccess.Write, FileShare.Read, bufferSize: 64 * 1024);
        for (int i = 0; i < SeedMessages; i++)
        {
            DateTimeOffset createdAt = Epoch.AddSeconds(i);
            AgentMessage message = (i & 1) == 0
                ? TestMessages.User(
                    $"User turn {i}: inspect the JSONL paging cache and explain the hot path.",
                    id: $"m{i}",
                    sessionId: sessionId,
                    createdAt: createdAt,
                    agent: "code",
                    model: "claude-opus-4")
                : TestMessages.Assistant(
                    $"Assistant reply {i}: " + new string('y', 256),
                    id: $"m{i}",
                    sessionId: sessionId,
                    createdAt: createdAt,
                    usage: new Usage(120, 40),
                    model: "claude-opus-4");
            var entry = new MessageEntry(
                "message",
                message.Id,
                message.ParentId,
                message.Role,
                message.CreatedAt,
                JsonlMessageCodec.SerializeMessagePayload(message));
            byte[] line = SessionFileIO.EncodeLine(entry, JsonlCodecContext.Default.MessageEntry);
            stream.Write(line);
        }
    }
}
