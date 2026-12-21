using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using Harbor.Storage.Jsonl;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Storage.Jsonl.Tests;

/// <summary>
///     Tail-anchored JSONL paging: the newest page is built by scanning from the
///     end of the file, rewinds are folded over the scanned suffix, and a cut
///     trailing record is skipped instead of failing the read.
/// </summary>
public class SessionTailPagingTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static JsonlSessionStore CreateStore(out string root)
    {
        root = Path.Combine(Path.GetTempPath(), $"harbor-test-paging-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return new JsonlSessionStore(root, NullLogger<JsonlSessionStore>.Instance);
    }

    private static async Task<string> SeedAsync(JsonlSessionStore store, int count, int bodyPadding = 0)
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
    public async Task TailPage_RoundTripsTheWholeSurfaceThroughCursors()
    {
        var store = CreateStore(out string root);
        try
        {
            string sessionId = await SeedAsync(store, 23);
            var full = await store.GetMessagesAsync(sessionId);
            await Assert.That(full).IsSuccessful();

            var tail = await store.GetMessagesPageAsync(sessionId, 10);
            await Assert.That(tail).IsSuccessful();
            await Assert.That(tail.Value.Messages.Select(m => m.Id))
                .IsEquivalentTo(Enumerable.Range(13, 10).Select(i => $"m{i}"));
            await Assert.That(tail.Value.HasEarlier).IsTrue();
            await Assert.That(tail.Value.NextCursor).IsEqualTo("m13");

            var middle = await store.GetMessagesPageAsync(sessionId, 10, tail.Value.NextCursor);
            await Assert.That(middle).IsSuccessful();
            await Assert.That(middle.Value.Messages.Select(m => m.Id))
                .IsEquivalentTo(Enumerable.Range(3, 10).Select(i => $"m{i}"));
            await Assert.That(middle.Value.HasEarlier).IsTrue();
            await Assert.That(middle.Value.NextCursor).IsEqualTo("m3");

            var head = await store.GetMessagesPageAsync(sessionId, 10, middle.Value.NextCursor);
            await Assert.That(head).IsSuccessful();
            await Assert.That(head.Value.Messages.Select(m => m.Id))
                .IsEquivalentTo(new[] { "m0", "m1", "m2" });
            await Assert.That(head.Value.HasEarlier).IsFalse();
            await Assert.That(head.Value.NextCursor).IsEqualTo("m0");

            var empty = await store.GetMessagesPageAsync(sessionId, 10, head.Value.NextCursor);
            await Assert.That(empty).IsSuccessful();
            await Assert.That(empty.Value.Messages).IsEmpty();
            await Assert.That(empty.Value.HasEarlier).IsFalse();
            await Assert.That(empty.Value.NextCursor).IsNull();

            string[] paged = tail.Value.Messages
                .Concat(middle.Value.Messages)
                .Concat(head.Value.Messages)
                .Select(m => m.Id)
                .ToArray();
            await Assert.That(paged).IsEquivalentTo(full.Value.Select(m => m.Id));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task TailPage_FoldsRewind_AndPullsBackPastTheAnchor()
    {
        var store = CreateStore(out string root);
        try
        {
            string sessionId = await SeedAsync(store, 20);

            var rewind = await store.RewindMessagesAfterAsync(sessionId, "m1");
            await Assert.That(rewind).IsSuccessful();

            var appended = await store.AppendMessageAsync(
                sessionId,
                TestMessages.User(
                    "after rewind",
                    id: "m20",
                    sessionId: sessionId,
                    createdAt: Epoch.AddSeconds(20),
                    model: "claude-opus-4"));
            await Assert.That(appended).IsSuccessful();

            var full = await store.GetMessagesAsync(sessionId);
            await Assert.That(full).IsSuccessful();
            await Assert.That(full.Value.Select(m => m.Id)).IsEquivalentTo(new[] { "m0", "m1", "m20" });

            // The tail scan sees the rewind before the anchor, so it must keep
            // scanning back to m1/m0 before deciding the page.
            var tail = await store.GetMessagesPageAsync(sessionId, 2);
            await Assert.That(tail).IsSuccessful();
            await Assert.That(tail.Value.Messages.Select(m => m.Id)).IsEquivalentTo(new[] { "m1", "m20" });
            await Assert.That(tail.Value.HasEarlier).IsTrue();
            await Assert.That(tail.Value.NextCursor).IsEqualTo("m1");

            var earlier = await store.GetMessagesPageAsync(sessionId, 2, tail.Value.NextCursor);
            await Assert.That(earlier).IsSuccessful();
            await Assert.That(earlier.Value.Messages.Select(m => m.Id)).IsEquivalentTo(new[] { "m0" });
            await Assert.That(earlier.Value.HasEarlier).IsFalse();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task TailPage_SkipsTruncatedTrailingRecord_AndReportsIt()
    {
        var store = CreateStore(out string root);
        try
        {
            string sessionId = await SeedAsync(store, 5);
            string path = Path.Combine(store.GetRootDirectory(), $"{sessionId}.jsonl");
            await File.AppendAllTextAsync(path, "{\"type\":\"message\",\"id\":\"m-cut");

            var page = await store.GetMessagesPageAsync(sessionId, 3);
            await Assert.That(page).IsSuccessful();
            await Assert.That(page.Value.Messages.Select(m => m.Id)).IsEquivalentTo(new[] { "m2", "m3", "m4" });
            await Assert.That(page.Value.HasEarlier).IsTrue();

            var tail = await SessionFileTailReader.ReadTailAsync(
                path, sessionId, 3, beforeMessageId: null, CancellationToken.None);
            await Assert.That(tail).IsSuccessful();
            await Assert.That(tail.Value.Messages.Select(m => m.Id)).IsEquivalentTo(new[] { "m2", "m3", "m4" });
            await Assert.That(tail.Value.IsTailTruncated).IsTrue();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task TailPage_ReadsFarLessThanTheWholeFile_ForALargeSession()
    {
        var store = CreateStore(out string root);
        try
        {
            string sessionId = await SeedAsync(store, 200, bodyPadding: 2048);
            string path = Path.Combine(store.GetRootDirectory(), $"{sessionId}.jsonl");
            long fileLength = new FileInfo(path).Length;

            var tail = await SessionFileTailReader.ReadTailAsync(
                path, sessionId, 5, beforeMessageId: null, CancellationToken.None);
            await Assert.That(tail).IsSuccessful();
            await Assert.That(tail.Value.Messages.Count).IsEqualTo(5);
            await Assert.That(tail.Value.Messages[^1].Id).IsEqualTo("m199");
            await Assert.That(tail.Value.BytesScanned).IsLessThan(fileLength / 2);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task TailPage_RejectsZeroLimit_AndUnknownCursor()
    {
        var store = CreateStore(out string root);
        try
        {
            string sessionId = await SeedAsync(store, 2);
            var zero = await store.GetMessagesPageAsync(sessionId, 0);
            await Assert.That(zero).IsFailed();

            var missingCursor = await store.GetMessagesPageAsync(sessionId, 2, "no-such-message");
            await Assert.That(missingCursor).IsFailed();
            await Assert.That(missingCursor.Error).Contains("no-such-message");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }
}
