using Harbor.Storage.Jsonl;

namespace Harbor.Storage.Jsonl.Tests;

/// <summary>
///     #3108 rewind journal: append-only records fold to one entry per path with
///     the first pre-image and the latest baseline, and malformed lines fail
///     with a diagnostic instead of silently dropping restore points.
/// </summary>
public class RewindJournalTests
{
    private static string NewRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), $"harbor-rewind-journal-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    [Test]
    public async Task Read_MissingJournal_IsEmpty()
    {
        string root = NewRoot();
        try
        {
            var read = new RewindJournal(Path.Combine(root, "missing")).Read();

            await Assert.That(read.IsSuccess).IsTrue();
            if (read.IsFailure) return;
            await Assert.That(read.Value).IsEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Read_FoldsFirstPreImage_AndLatestBaseline()
    {
        string root = NewRoot();
        try
        {
            string rewindDir = Path.Combine(root, ".rewind", "s1");
            var journal = new RewindJournal(rewindDir);
            journal.Record(new FileRewindEntry(
                "note.txt", "FIRST", new FileOriginSnapshot(1, 100, 10, "BASELINE-1")));
            journal.Record(new FileRewindEntry(
                "note.txt", "SECOND", new FileOriginSnapshot(2, 100, 20, "BASELINE-2")));
            journal.Record(new FileRewindEntry(
                "other.txt", "OTHER", new FileOriginSnapshot(3, 100, 30, "BASELINE-3")));

            var read = journal.Read();

            await Assert.That(read.IsSuccess).IsTrue();
            if (read.IsFailure) return;
            await Assert.That(read.Value.Count).IsEqualTo(2);
            FileRewindEntry note = read.Value.Single(static entry => entry.Path == "note.txt");
            await Assert.That(note.PreImageBlobHash).IsEqualTo("FIRST");
            await Assert.That(note.Baseline.ContentHash).IsEqualTo("BASELINE-2");
            await Assert.That(note.Baseline.Size).IsEqualTo(2);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Read_MalformedLine_FailsWithDiagnostic()
    {
        string root = NewRoot();
        try
        {
            string rewindDir = Path.Combine(root, ".rewind", "s1");
            Directory.CreateDirectory(rewindDir);
            await File.WriteAllTextAsync(Path.Combine(rewindDir, "journal.jsonl"), "not-json\n");

            var read = new RewindJournal(rewindDir).Read();

            await Assert.That(read.IsFailure).IsTrue();
            await Assert.That(read.Error).Contains("unreadable");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
