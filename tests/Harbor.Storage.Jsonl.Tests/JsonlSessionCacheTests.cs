using System.Collections.Immutable;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using Harbor.TestKit;

namespace Harbor.Storage.Jsonl.Tests;

/// <summary>
///     The JSONL cache owner bounds both dictionaries by entries and bytes,
///     drops stale tail windows, and extends warm entries after appends.
/// </summary>
public class JsonlSessionCacheTests
{
    private const string OpaqueSecret = "provider-secret-value-4242";
    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static JsonlSessionCache CreateCache(bool keyless = false)
    {
        var writes = new JsonlSessionWritePolicy(
            keyless ? SessionLogTier.Keyless : SessionLogTier.Local,
            keyless ? [OpaqueSecret] : null,
            null,
            100);
        return new JsonlSessionCache(writes);
    }

    private static SessionCacheEntry Entry(SessionFileStat stat, params AgentMessage[] messages)
    {
        ImmutableList<AgentMessage> surface = ImmutableList.CreateRange(messages);
        var integrity = new TranscriptIntegrity(0, false, Array.Empty<ToolCallPart>());
        var transcript = new SessionTranscript(surface, integrity);
        var log = ImmutableList.CreateRange(
            messages.Select((message, index) => new SessionLogEntry
            {
                Kind = SessionLogEntryKind.Message,
                Id = message.Id,
                Position = index,
                Message = message,
            }));
        return new SessionCacheEntry(stat.LastWriteUtc, stat.Length, surface, transcript, log);
    }

    [Test]
    public async Task StoreMessageEntry_EnforcesEntryCapacity_AndChargesFileLength()
    {
        var cache = CreateCache();
        var stat = new SessionFileStat(Epoch, 10);
        int total = JsonlSessionCache.MessageCacheCapacity + 3;

        for (int i = 0; i < total; i++)
        {
            cache.StoreMessageEntry($"session-{i}", Entry(stat));
        }

        string latest = $"session-{total - 1}";
        await Assert.That(cache.CachedSessionCount).IsEqualTo(JsonlSessionCache.MessageCacheCapacity);
        await Assert.That(cache.CachedByteCount).IsEqualTo(JsonlSessionCache.MessageCacheCapacity * 10L);
        await Assert.That(cache.TryGetMessage(latest, out SessionCacheEntry? entry)).IsTrue();
        await Assert.That(entry!.FileLength).IsEqualTo(10);
    }

    [Test]
    public async Task StoreMessageEntry_RespectsByteBudget_AndNeverRetainsAnOversizedEntry()
    {
        var cache = CreateCache();
        cache.MessageCacheByteLimit = 100;
        cache.StoreMessageEntry("first", Entry(new SessionFileStat(Epoch, 60)));
        cache.StoreMessageEntry("second", Entry(new SessionFileStat(Epoch, 60)));

        await Assert.That(cache.CachedSessionCount).IsEqualTo(1);
        await Assert.That(cache.CachedByteCount).IsLessThanOrEqualTo(100L);
        await Assert.That(cache.TryGetMessage("second", out _)).IsTrue();

        cache.StoreMessageEntry("oversized", Entry(new SessionFileStat(Epoch, 101)));

        await Assert.That(cache.TryGetMessage("oversized", out _)).IsFalse()
            .Because("an entry over the whole budget is returned by the caller but never stored");
        await Assert.That(cache.CachedSessionCount).IsEqualTo(1);
        await Assert.That(cache.CachedByteCount).IsLessThanOrEqualTo(100L);
    }

    [Test]
    public async Task GetFreshTailWindow_ReturnsMatchingWindow_AndDropsAStaleEntry()
    {
        var cache = CreateCache();
        var window = new SessionTailScanWindow(
            Array.Empty<TailScannedRecord>(), WindowStartOffset: 3, ReachedStart: false,
            UnreadableRecordCount: 0, IsTailTruncated: false, EstimatedBytes: 42);
        var stat = new SessionFileStat(Epoch, 100);
        cache.StoreTailEntry("session-a", new SessionTailCacheEntry(stat.LastWriteUtc, stat.Length, window));

        SessionTailScanWindow? fresh = cache.GetFreshTailWindow("session-a", stat);
        await Assert.That(ReferenceEquals(fresh, window)).IsTrue();
        await Assert.That(cache.CachedTailSessionCount).IsEqualTo(1);
        await Assert.That(cache.CachedTailByteCount).IsEqualTo(42L);

        var moved = new SessionFileStat(stat.LastWriteUtc, stat.Length + 1);
        SessionTailScanWindow? stale = cache.GetFreshTailWindow("session-a", moved);
        await Assert.That(stale).IsNull()
            .Because("a file whose length changed must not serve its old tail window");
        await Assert.That(cache.CachedTailSessionCount).IsEqualTo(0);
        await Assert.That(cache.CachedTailByteCount).IsEqualTo(0L);
    }

    [Test]
    public async Task TryRefreshAfterNonMessageAppend_AdvancesTheStat_WhenTheFileGrewExactly()
    {
        string root = Path.Combine(Path.GetTempPath(), $"harbor-cache-refresh-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            string file = Path.Combine(root, "session.jsonl");
            await File.WriteAllBytesAsync(file, new byte[10]);
            SessionFileStat preStat = SessionFileStat.Read(file);
            var cache = CreateCache();
            var entry = Entry(preStat);
            cache.StoreMessageEntry("session-a", entry);

            await using (var stream = new FileStream(file, FileMode.Append, FileAccess.Write))
            {
                await stream.WriteAsync(new byte[4]);
            }

            bool refreshed = cache.TryRefreshAfterNonMessageAppend("session-a", file, entry, preStat, 4);

            await Assert.That(refreshed).IsTrue();
            await Assert.That(cache.TryGetMessage("session-a", out SessionCacheEntry? updated)).IsTrue();
            await Assert.That(updated!.FileLength).IsEqualTo(14);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task TryUpdateAfterAppend_ExtendsSurfaceAndLog_AndCachesTheScrubbedMessage()
    {
        string root = Path.Combine(Path.GetTempPath(), $"harbor-cache-append-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            string file = Path.Combine(root, "session.jsonl");
            await File.WriteAllBytesAsync(file, new byte[10]);
            SessionFileStat preStat = SessionFileStat.Read(file);
            var cache = CreateCache(keyless: true);
            var entry = Entry(preStat);
            cache.StoreMessageEntry("session-a", entry);

            await using (var stream = new FileStream(file, FileMode.Append, FileAccess.Write))
            {
                await stream.WriteAsync(new byte[12]);
            }

            var message = TestMessages.User(
                $"key {OpaqueSecret}", id: "m1", sessionId: "session-a", createdAt: Epoch);

            bool updated = cache.TryUpdateAfterAppend("session-a", file, entry, preStat, message, 12);

            await Assert.That(updated).IsTrue();
            await Assert.That(cache.TryGetMessage("session-a", out SessionCacheEntry? next)).IsTrue();
            await Assert.That(next!.FileLength).IsEqualTo(22);
            await Assert.That(next.Surface.Count).IsEqualTo(1);
            await Assert.That(((UserMessage)next.Surface[0]).Content).IsEqualTo("key [redacted:secret]");
            await Assert.That(next.Log.Count).IsEqualTo(1);
            await Assert.That(next.Log[0].Id).IsEqualTo("m1");
            await Assert.That(((UserMessage)message).Content).Contains(OpaqueSecret)
                .Because("the source message keeps its real text");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
