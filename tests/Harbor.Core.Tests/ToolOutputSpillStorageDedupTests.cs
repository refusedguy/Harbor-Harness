using Harbor.Abstractions.Models;
using Harbor.Abstractions.Tools;
using Harbor.Application.Filesystem;
using Harbor.Storage.Jsonl;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Core.Tests;

/// <summary>
///     End-to-end storage dedup: a large tool result is written once to the
///     spill area, referenced from the JSONL line, hydrated on reload, and the
///     referenced spill directory is retained while its session exists.
/// </summary>
public class ToolOutputSpillStorageDedupTests
{
    private static string TempDirectory(string prefix)
    {
        string path = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    [Test]
    public async Task JsonlStore_WithFileSpillStore_WritesFullOutputOnce_AndHydratesReplay()
    {
        string root = TempDirectory("harbor-spill-dedup");
        string sessions = Path.Combine(root, "sessions");
        string spillRoot = Path.Combine(root, "spill");
        Directory.CreateDirectory(sessions);
        try
        {
            var spill = new FileToolOutputSpillStore(
                NullLogger<FileToolOutputSpillStore>.Instance,
                spillRoot,
                ttl: TimeSpan.FromHours(24),
                sessionsDirectory: sessions);
            var store = new JsonlSessionStore(
                sessions,
                NullLogger<JsonlSessionStore>.Instance,
                SessionLogTier.Local,
                null,
                spill,
                spillMaxChars: 200);
            var session = (await store.CreateAsync("/test", "code", "p", "m")).Value;
            string payload = new string('z', 4_096);
            var message = TestMessages.ToolResult(
                [new ToolResultEntry("call-1", "read", payload, false)],
                id: "m-result",
                sessionId: session.Id,
                createdAt: DateTimeOffset.UtcNow);

            var appended = await store.AppendMessageAsync(session.Id, message);
            await Assert.That(appended.IsSuccess).IsTrue();

            string sessionFile = Path.Combine(sessions, $"{session.Id}.jsonl");
            string raw = await File.ReadAllTextAsync(sessionFile);
            await Assert.That(raw.Contains(payload, StringComparison.Ordinal)).IsFalse()
                .Because("the full bytes live once in the spill file, not again in the session log");

            var pointerResult = spill.Spill(session.Id, "call-1", payload);
            await Assert.That(pointerResult.IsSuccess).IsTrue();
            ToolOutputSpill pointer = pointerResult.Value;
            await Assert.That(File.Exists(pointer.Path)).IsTrue();
            await Assert.That(await File.ReadAllTextAsync(pointer.Path)).IsEqualTo(payload);

            var fresh = new JsonlSessionStore(
                sessions,
                NullLogger<JsonlSessionStore>.Instance,
                SessionLogTier.Local,
                null,
                spill,
                spillMaxChars: 200);
            var reread = await fresh.GetMessagesAsync(session.Id);
            await Assert.That(reread.IsSuccess).IsTrue();
            var entry = ((ToolResultMessage)reread.Value.Single()).Results.Single();
            await Assert.That(entry.Output).IsEqualTo(payload);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task SpillSweep_KeepsDirectoriesOfLiveSessions_AndRemovesOrphans()
    {
        string root = TempDirectory("harbor-spill-sweep");
        string sessions = Path.Combine(root, "sessions");
        string spillRoot = Path.Combine(root, "spill");
        Directory.CreateDirectory(sessions);
        try
        {
            var seeder = new FileToolOutputSpillStore(
                NullLogger<FileToolOutputSpillStore>.Instance,
                spillRoot,
                ttl: TimeSpan.FromDays(3650),
                sessionsDirectory: sessions);
            var live = seeder.Spill("live-session", "call-live", "live content");
            var orphan = seeder.Spill("orphan-session", "call-orphan", "orphan content");
            await Assert.That(live.IsSuccess).IsTrue();
            await Assert.That(orphan.IsSuccess).IsTrue();

            await File.WriteAllTextAsync(Path.Combine(sessions, "live-session.jsonl"), "{}\n");
            DateTime old = DateTime.UtcNow.AddDays(-2);
            foreach (string directory in Directory.EnumerateDirectories(spillRoot))
            {
                Directory.SetLastWriteTimeUtc(directory, old);
            }

            var spill = new FileToolOutputSpillStore(
                NullLogger<FileToolOutputSpillStore>.Instance,
                spillRoot,
                ttl: TimeSpan.FromHours(1),
                sessionsDirectory: sessions);
            var swept = spill.Sweep();

            await Assert.That(swept.IsSuccess).IsTrue();
            await Assert.That(swept.Value).IsEqualTo(1);
            await Assert.That(File.Exists(live.Value.Path)).IsTrue()
                .Because("a spill referenced by a live session log is still needed for replay");
            await Assert.That(File.Exists(orphan.Value.Path)).IsFalse();
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
