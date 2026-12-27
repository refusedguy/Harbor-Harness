using Harbor.Abstractions.Models;
using Harbor.Storage.Jsonl;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Storage.Jsonl.Tests;

/// <summary>
///     The attach/paging path must not retain the whole parsed message log:
///     stats stream without the full cache, and paged reads keep at most a
///     bounded tail window.
/// </summary>
public class JsonlPagedCacheTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static JsonlSessionStore CreateStore(out string root)
    {
        root = Path.Combine(Path.GetTempPath(), $"harbor-test-paged-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return new JsonlSessionStore(root, NullLogger<JsonlSessionStore>.Instance);
    }

    private static async Task<string> SeedMessagesAsync(
        JsonlSessionStore store, int count, int bodyPadding = 0)
    {
        var session = (await store.CreateAsync("/test", "code", "anthropic", "claude-opus-4")).Value;
        for (int i = 0; i < count; i++)
        {
            string body = bodyPadding > 0
                ? $"body {i} " + new string('x', bodyPadding)
                : $"body {i}";
            var appended = await store.AppendMessageAsync(
                session.Id,
                TestMessages.User(
                    body,
                    id: $"m{i}",
                    sessionId: session.Id,
                    createdAt: Epoch.AddSeconds(i),
                    model: "claude-opus-4"));
            await Assert.That(appended).IsSuccessful();
        }

        return session.Id;
    }

    [Test]
    public async Task GetStatsAndGetSession_StreamStats_WithoutPopulatingFullMessageCache()
    {
        var store = CreateStore(out string root);
        try
        {
            var session = (await store.CreateAsync("/test", "code", "anthropic", "claude-opus-4")).Value;
            await store.AppendMessageAsync(
                session.Id,
                TestMessages.Assistant("a1", id: "a1", sessionId: session.Id, createdAt: Epoch.AddSeconds(1), usage: new Usage(10, 5), model: "claude-opus-4"));
            await store.AppendMessageAsync(
                session.Id,
                TestMessages.User("u2", id: "u2", sessionId: session.Id, createdAt: Epoch.AddSeconds(2), model: "claude-opus-4"));
            await store.AppendMessageAsync(
                session.Id,
                TestMessages.Assistant("a3", id: "a3", sessionId: session.Id, createdAt: Epoch.AddSeconds(3), usage: new Usage(3, 7), model: "claude-opus-4"));

            var stats = await store.GetStatsAsync(session.Id);
            await Assert.That(stats).IsSuccessful();
            await Assert.That(stats.Value.TokensInput).IsEqualTo(13);
            await Assert.That(stats.Value.TokensOutput).IsEqualTo(12);
            await Assert.That(stats.Value.MessageCount).IsEqualTo(2);
            await Assert.That(store.Cache.CachedSessionCount).IsEqualTo(0)
                .Because("stats derivation must not materialize and cache the full log");
            await Assert.That(store.Cache.CachedByteCount).IsEqualTo(0L);

            var got = await store.GetAsync(session.Id);
            await Assert.That(got).IsSuccessful();
            await Assert.That(got.Value.Metadata.TokensInput).IsEqualTo(13);
            await Assert.That(got.Value.Metadata.MessageCount).IsEqualTo(2);
            await Assert.That(store.Cache.CachedSessionCount).IsEqualTo(0)
                .Because("opening a session must not populate the full message cache");

            var full = await store.GetMessagesAsync(session.Id);
            await Assert.That(full).IsSuccessful();
            await Assert.That(store.Cache.CachedSessionCount).IsEqualTo(1)
                .Because("explicit full reads still cache");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task GetStatsAsync_FollowsRewindAndLatestVersionSemantics()
    {
        var store = CreateStore(out string root);
        try
        {
            var session = (await store.CreateAsync("/test", "code", "anthropic", "claude-opus-4")).Value;
            string id = session.Id;
            await store.AppendMessageAsync(id, TestMessages.Assistant("a1", id: "a1", sessionId: id, createdAt: Epoch.AddSeconds(1), usage: new Usage(10, 1), model: "claude-opus-4"));
            await store.AppendMessageAsync(id, TestMessages.Assistant("a2", id: "a2", sessionId: id, createdAt: Epoch.AddSeconds(2), usage: new Usage(20, 2), model: "claude-opus-4"));
            await store.AppendMessageAsync(id, TestMessages.User("u3", id: "u3", sessionId: id, createdAt: Epoch.AddSeconds(3), model: "claude-opus-4"));

            var rewound = await store.RewindMessagesAfterAsync(id, "a1");
            await Assert.That(rewound).IsSuccessful();
            await Assert.That(store.Cache.CachedSessionCount).IsEqualTo(0);

            var stats = await store.GetStatsAsync(id);
            await Assert.That(stats).IsSuccessful();
            await Assert.That(stats.Value.TokensInput).IsEqualTo(10)
                .Because("a rewind hides newer assistant usage from the surface");
            await Assert.That(stats.Value.TokensOutput).IsEqualTo(1);
            await Assert.That(stats.Value.MessageCount).IsEqualTo(1);
            await Assert.That(store.Cache.CachedSessionCount).IsEqualTo(0);

            var edited = await store.UpdateMessageAsync(
                id,
                TestMessages.Assistant("a1v2", id: "a1", sessionId: id, createdAt: Epoch.AddSeconds(1), usage: new Usage(100, 50), model: "claude-opus-4"));
            await Assert.That(edited).IsSuccessful();
            await Assert.That(store.Cache.CachedSessionCount).IsEqualTo(0);

            var afterEdit = await store.GetStatsAsync(id);
            await Assert.That(afterEdit).IsSuccessful();
            await Assert.That(afterEdit.Value.TokensInput).IsEqualTo(100)
                .Because("the latest version of a message replaces its usage in the stats");
            await Assert.That(afterEdit.Value.TokensOutput).IsEqualTo(50);
            await Assert.That(afterEdit.Value.MessageCount).IsEqualTo(1);
            await Assert.That(store.Cache.CachedSessionCount).IsEqualTo(0);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task PagedRead_CachesOnlyBoundedTailWindow_AndLeavesFullCacheEmpty()
    {
        var store = CreateStore(out string root);
        try
        {
            string sessionId = await SeedMessagesAsync(store, 200, bodyPadding: 256);
            string path = Path.Combine(root, $"{sessionId}.jsonl");
            long fileLength = new FileInfo(path).Length;

            var tail = await store.GetMessagesPageAsync(sessionId, 5);
            await Assert.That(tail).IsSuccessful();
            await Assert.That(tail.Value.Messages.Select(m => m.Id))
                .IsEquivalentTo(Enumerable.Range(195, 5).Select(i => $"m{i}"));
            await Assert.That(store.Cache.CachedSessionCount).IsEqualTo(0)
                .Because("paged reads must not populate the full-log cache");
            await Assert.That(store.Cache.CachedByteCount).IsEqualTo(0L);
            await Assert.That(store.Cache.CachedTailSessionCount).IsEqualTo(1);
            await Assert.That(store.Cache.CachedTailByteCount).IsGreaterThan(0L);
            await Assert.That(store.Cache.CachedTailByteCount).IsLessThan(fileLength)
                .Because("only the scanned tail window is retained, not the whole 200-message file");

            var again = await store.GetMessagesPageAsync(sessionId, 5);
            await Assert.That(again).IsSuccessful();
            await Assert.That(again.Value.Messages.Select(m => m.Id))
                .IsEquivalentTo(tail.Value.Messages.Select(m => m.Id));
            await Assert.That(store.Cache.CachedTailSessionCount).IsEqualTo(1);

            var earlier = await store.GetMessagesPageAsync(sessionId, 5, tail.Value.NextCursor);
            await Assert.That(earlier).IsSuccessful();
            await Assert.That(earlier.Value.Messages.Select(m => m.Id))
                .IsEquivalentTo(Enumerable.Range(190, 5).Select(i => $"m{i}"));
            await Assert.That(store.Cache.CachedSessionCount).IsEqualTo(0);

            await store.AppendMessageAsync(
                sessionId,
                TestMessages.User("fresh", id: "fresh", sessionId: sessionId, createdAt: Epoch.AddSeconds(201), model: "claude-opus-4"));
            await Assert.That(store.Cache.CachedTailSessionCount).IsEqualTo(0)
                .Because("an append invalidates the cached tail window");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task TailCache_HonorsByteLimit_AndStillReturnsThePage()
    {
        var store = CreateStore(out string root);
        try
        {
            string sessionId = await SeedMessagesAsync(store, 40, bodyPadding: 512);
            store.Cache.TailCacheByteLimit = 256;

            var page = await store.GetMessagesPageAsync(sessionId, 5);
            await Assert.That(page).IsSuccessful();
            await Assert.That(page.Value.Messages.Count).IsEqualTo(5);
            await Assert.That(store.Cache.CachedTailSessionCount).IsEqualTo(0)
                .Because("a window over the byte cap is returned but not retained");
            await Assert.That(store.Cache.CachedTailByteCount).IsEqualTo(0L);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task TailCache_StaysBoundedAcrossSessions()
    {
        var store = CreateStore(out string root);
        try
        {
            var ids = new List<string>();
            int total = JsonlSessionCache.TailCacheCapacity + 3;
            for (int i = 0; i < total; i++)
            {
                var session = (await store.CreateAsync("/test", "code", "anthropic", "claude-opus-4")).Value;
                ids.Add(session.Id);
                for (int m = 0; m < 3; m++)
                {
                    await store.AppendMessageAsync(
                        session.Id,
                        TestMessages.User($"body {m}", id: $"m{m}", sessionId: session.Id, createdAt: Epoch.AddSeconds(m), model: "claude-opus-4"));
                }

                var page = await store.GetMessagesPageAsync(session.Id, 2);
                await Assert.That(page).IsSuccessful();
                await Assert.That(store.Cache.CachedTailSessionCount)
                    .IsLessThanOrEqualTo(JsonlSessionCache.TailCacheCapacity);
            }

            await Assert.That(store.Cache.CachedSessionCount).IsEqualTo(0);
            await Assert.That(store.Cache.CachedTailByteCount)
                .IsLessThanOrEqualTo(JsonlSessionCache.TailCacheByteBudget);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
