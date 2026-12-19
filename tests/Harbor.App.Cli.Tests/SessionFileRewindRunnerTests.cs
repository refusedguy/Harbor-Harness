using Harbor.App.Cli.Commands;
using Harbor.Storage.Jsonl;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     #3108: <c>harbor sessions rewind --files</c> restores the journaled
///     pre-images through FileRewinder, reports conflicts and rejects escaping
///     paths without overwriting anything.
/// </summary>
public class SessionFileRewindRunnerTests
{
    private static string NewWorkspace()
    {
        string root = Path.Combine(Path.GetTempPath(), $"harbor-cli-rewind-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    private static async Task<(int Exit, string Out, string Err)> RunAsync(
        string root, string sessionId, string? pathFilter = null)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        int exit = await SessionFileRewindRunner.RunAsync(output, error, root, sessionId, pathFilter);
        return (exit, output.ToString(), error.ToString());
    }

    [Test]
    public async Task Files_RestoresModifiedFile_AndPrintsResult()
    {
        string root = NewWorkspace();
        try
        {
            string file = Path.Combine(root, "note.txt");
            await File.WriteAllTextAsync(file, "original");
            string sessionRewind = Path.Combine(root, ".rewind", "s1");
            var blobs = new RewindBlobStore(sessionRewind);
            string hash = blobs.Store("original"u8.ToArray())!;
            await File.WriteAllTextAsync(file, "agent edit");
            new RewindJournal(sessionRewind).Record(
                new FileRewindEntry("note.txt", hash, RewindOriginGuard.Capture(file)));

            var result = await RunAsync(root, "s1");

            await Assert.That(result.Exit).IsEqualTo(0);
            await Assert.That(result.Out).Contains("Restored note.txt");
            await Assert.That(await File.ReadAllTextAsync(file)).IsEqualTo("original");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Files_ConflictReports_AndLeavesUserEditUntouched()
    {
        string root = NewWorkspace();
        try
        {
            string file = Path.Combine(root, "note.txt");
            await File.WriteAllTextAsync(file, "original");
            string sessionRewind = Path.Combine(root, ".rewind", "s1");
            var blobs = new RewindBlobStore(sessionRewind);
            string hash = blobs.Store("original"u8.ToArray())!;
            await File.WriteAllTextAsync(file, "agent edit");
            new RewindJournal(sessionRewind).Record(
                new FileRewindEntry("note.txt", hash, RewindOriginGuard.Capture(file)));
            await File.WriteAllTextAsync(file, "user edit");

            var result = await RunAsync(root, "s1");

            await Assert.That(result.Exit).IsEqualTo(1);
            await Assert.That(result.Err).Contains("Conflict");
            await Assert.That(await File.ReadAllTextAsync(file)).IsEqualTo("user edit");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Files_EscapingJournalPath_IsRejectedBeforeWrite()
    {
        string root = NewWorkspace();
        string outside = Path.Combine(Path.GetDirectoryName(root)!, $"outside-{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllTextAsync(outside, "outside");
            string sessionRewind = Path.Combine(root, ".rewind", "s1");
            new RewindJournal(sessionRewind).Record(
                new FileRewindEntry("../" + Path.GetFileName(outside), null,
                    new FileOriginSnapshot(0, 0, 0, "unused")));

            var result = await RunAsync(root, "s1");

            await Assert.That(result.Exit).IsEqualTo(1);
            await Assert.That(result.Err).Contains("Rejected");
            await Assert.That(await File.ReadAllTextAsync(outside)).IsEqualTo("outside");
            await Assert.That(File.Exists(outside)).IsTrue();
        }
        finally
        {
            if (File.Exists(outside)) File.Delete(outside);
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Files_PathFilter_RestoresOnlyMatchingPath()
    {
        string root = NewWorkspace();
        try
        {
            string sessionRewind = Path.Combine(root, ".rewind", "s1");
            var blobs = new RewindBlobStore(sessionRewind);
            string hash = blobs.Store("original"u8.ToArray())!;
            string a = Path.Combine(root, "a.txt");
            string b = Path.Combine(root, "b.txt");
            await File.WriteAllTextAsync(a, "agent-a");
            await File.WriteAllTextAsync(b, "agent-b");
            var journal = new RewindJournal(sessionRewind);
            journal.Record(new FileRewindEntry("a.txt", hash, RewindOriginGuard.Capture(a)));
            journal.Record(new FileRewindEntry("b.txt", hash, RewindOriginGuard.Capture(b)));

            var result = await RunAsync(root, "s1", "a.txt");

            await Assert.That(result.Exit).IsEqualTo(0);
            await Assert.That(result.Out).Contains("Restored a.txt");
            await Assert.That(result.Out).DoesNotContain("b.txt");
            await Assert.That(await File.ReadAllTextAsync(a)).IsEqualTo("original");
            await Assert.That(await File.ReadAllTextAsync(b)).IsEqualTo("agent-b");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
