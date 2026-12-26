using CSharpFunctionalExtensions;
using Harbor.Abstractions.Filesystem;
using Harbor.Application.Filesystem;
using Harbor.TestKit;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;

namespace Harbor.Application.Tests;

/// <summary>
///     Issue #667 — the Infrastructure half of the file-tree seam. The panel used
///     to do this walk itself; these tests pin the three properties the port's
///     contract actually promises, because each of them is a way a directory
///     listing can be worse than useless on a render thread: it can block, it can
///     be unbounded, and it can throw.
/// </summary>
public sealed class SystemDirectoryListerTests
{
    private static SystemDirectoryLister Lister(int maxEntries = SystemDirectoryLister.DefaultMaxEntries) =>
        new(maxEntries, NullLogger<SystemDirectoryLister>.Instance);

    private static string Sandbox()
    {
        string dir = Path.Combine(Path.GetTempPath(), "harbor-667-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Test]
    public async Task ListAsync_ListsDirectoriesAndFiles()
    {
        string dir = Sandbox();
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "sub"));
            await File.WriteAllTextAsync(Path.Combine(dir, "a.txt"), "a");

            Result<DirectoryListing> result = await Lister().ListAsync(dir);

            await Assert.That(result).IsSuccessful();
            var names = result.Value.Entries.Select(static e => e.Name).ToList();
            await Assert.That(names).Contains("sub");
            await Assert.That(names).Contains("a.txt");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task ListAsync_PutsDirectoriesFirst()
    {
        string dir = Sandbox();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, "aaa.txt"), "a");
            Directory.CreateDirectory(Path.Combine(dir, "zzz"));

            Result<DirectoryListing> result = await Lister().ListAsync(dir);

            await Assert.That(result.Value.Entries[0].IsDirectory).IsTrue()
                .Because("the view renders directories first, and the contract says the "
                       + "order is decided here rather than on every frame");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task ListAsync_SortsVisibleNamesBeforeDotEntries()
    {
        string dir = Sandbox();
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, ".git"));
            Directory.CreateDirectory(Path.Combine(dir, "src"));
            await File.WriteAllTextAsync(Path.Combine(dir, ".env"), "x");
            await File.WriteAllTextAsync(Path.Combine(dir, "README.md"), "x");

            Result<DirectoryListing> result = await Lister().ListAsync(dir);

            var names = result.Value.Entries.Select(static e => e.Name).ToList();
            await Assert.That(names.IndexOf("src")).IsLessThan(names.IndexOf(".git"));
            await Assert.That(names.IndexOf("README.md")).IsLessThan(names.IndexOf(".env"));
            await Assert.That(names.IndexOf(".git")).IsLessThan(names.IndexOf("README.md"))
                .Because("directories still sort before files");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task ListAsync_MarksDirectoriesAndFiles()
    {
        string dir = Sandbox();
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "sub"));
            await File.WriteAllTextAsync(Path.Combine(dir, "a.txt"), "a");

            Result<DirectoryListing> result = await Lister().ListAsync(dir);

            DirectoryEntry sub = result.Value.Entries.First(static e => e.Name == "sub");
            DirectoryEntry file = result.Value.Entries.First(static e => e.Name == "a.txt");
            await Assert.That(sub.IsDirectory).IsTrue();
            await Assert.That(sub.FullPath).EndsWith("sub");
            await Assert.That(file.IsDirectory).IsFalse();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task ListAsync_EmptyDirectory_SucceedsWithNoEntries()
    {
        string dir = Sandbox();
        try
        {
            Result<DirectoryListing> result = await Lister().ListAsync(dir);

            await Assert.That(result).IsSuccessful();
            await Assert.That(result.Value.Entries.Count).IsEqualTo(0);
            await Assert.That(result.Value.Truncated).IsFalse();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task ListAsync_MissingDirectory_IsAFailureNotAnException()
    {
        // The panel follows the user around the filesystem; a directory that
        // vanished is an expected outcome, and the only caller has to render
        // something either way.
        string missing = Path.Combine(Path.GetTempPath(), "harbor-667-missing-" + Guid.NewGuid().ToString("N"));

        Result<DirectoryListing> result = await Lister().ListAsync(missing);

        await Assert.That(result).IsFailed();
        await Assert.That(string.IsNullOrWhiteSpace(result.Error)).IsFalse()
            .Because("a failure the panel cannot render is the one thing worse than a throw");
    }

    [Test]
    public async Task ListAsync_TruncatesAtTheCap_AndSaysSo()
    {
        string dir = Sandbox();
        try
        {
            for (int i = 0; i < 12; i++)
            {
                await File.WriteAllTextAsync(Path.Combine(dir, $"f{i:00}.txt"), "x");
            }

            Result<DirectoryListing> result = await Lister(maxEntries: 5).ListAsync(dir);

            await Assert.That(result.Value.Entries.Count).IsEqualTo(5);
            await Assert.That(result.Value.Truncated).IsTrue()
                .Because("a silently shortened tree is indistinguishable from a complete "
                       + "one, and that is a lie the user cannot detect");
            await Assert.That(result.Value.TotalCount).IsEqualTo(-1)
                .Because("a capped walk never finished counting; -1 says so instead of "
                       + "fabricating a total");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task ListAsync_UnderTheCap_ReportsAnExactTotal()
    {
        string dir = Sandbox();
        try
        {
            for (int i = 0; i < 3; i++)
            {
                await File.WriteAllTextAsync(Path.Combine(dir, $"f{i}.txt"), "x");
            }

            Result<DirectoryListing> result = await Lister().ListAsync(dir);

            await Assert.That(result.Value.Truncated).IsFalse();
            await Assert.That(result.Value.TotalCount).IsEqualTo(3);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task ListAsync_DoesNotCompleteSynchronously()
    {
        // The contract's reason for being async, asserted through a gate that
        // holds the off-thread walk open. A "fast path" that ran the walk inline
        // and returned Task.FromResult would put the stall straight back on the
        // render thread and would pass every other test in this file.
        string missing = Path.Combine(Path.GetTempPath(), "harbor-667-missing-" + Guid.NewGuid().ToString("N"));
        var walkStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseWalk = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var logger = new GatedLogger(walkStarted, releaseWalk);
        var lister = new SystemDirectoryLister(SystemDirectoryLister.DefaultMaxEntries, logger);
        int callerThreadId = Environment.CurrentManagedThreadId;

        Task<Result<DirectoryListing>> task = lister.ListAsync(missing);
        try
        {
            // Block rather than await: the caller thread must stay occupied until
            // the walk starts, or the pool can reuse it and the ids collide.
            await Assert.That(walkStarted.Task.Wait(TimeSpan.FromSeconds(10))).IsTrue()
                .Because("the walk must start within the timeout");

            await Assert.That(task.IsCompleted).IsFalse()
                .Because("ListAsync returned while the walk is still gated; completing the walk inline would have blocked the caller");
            await Assert.That(logger.WalkThreadId).IsNotEqualTo(callerThreadId)
                .Because("the walk must run on a thread-pool thread, not the caller's render thread");
        }
        finally
        {
            releaseWalk.TrySetResult();
        }

        Result<DirectoryListing> result = await task;
        await Assert.That(result).IsFailed();
    }

    [Test]
    public async Task ListAsync_AlreadyCancelled_Throws()
    {
        // Cancellation is allowed to propagate, and it must propagate rather than
        // being folded into a failure the panel would paint as "cannot read".
        string dir = Sandbox();
        try
        {
            using var cts = TestCancellation.Cancelled();

            await Assert.That(async () => await Lister().ListAsync(dir, cts.Token))
                .Throws<OperationCanceledException>();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task ListAsync_ReportsTheFilesystemsOwnHiddenAttribute()
    {
        // The lister must ECHO what the filesystem says, never decide for itself.
        //
        // The first version of this test asserted a per-OS truth table
        // ("hidden iff Windows"), and CI proved the table wrong in two
        // directions at once: Windows does not set Hidden for a dot-prefixed
        // directory, and macOS DOES set it for one, so the same `.git` rendered
        // three different ways. What is true everywhere is only the echo, and
        // that is the contract worth pinning — the expectation is read from the
        // OS rather than written here, so this test has no per-platform arm to
        // keep in step with reality.
        string dir = Sandbox();
        try
        {
            string dot = Path.Combine(dir, ".git");
            Directory.CreateDirectory(dot);
            string plain = Path.Combine(dir, "src");
            Directory.CreateDirectory(plain);

            bool expected = (File.GetAttributes(dot) & FileAttributes.Hidden) != 0;

            Result<DirectoryListing> result = await Lister().ListAsync(dir);

            DirectoryEntry git = result.Value.Entries.First(static e => e.Name == ".git");
            DirectoryEntry src = result.Value.Entries.First(static e => e.Name == "src");
            await Assert.That(git.IsHidden).IsEqualTo(expected)
                .Because("hidden means FileAttributes.Hidden and nothing else; a dot-prefix "
                       + "is a naming convention the filesystem may or may not have adopted");
            await Assert.That(src.IsHidden).IsEqualTo((File.GetAttributes(plain) & FileAttributes.Hidden) != 0)
                .Because("the same rule applies to a name with no dot in it — this is not a "
                       + "dot-prefix special case that happens to be right");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    ///     Holds the failing walk open inside its log call and records the thread
    ///     that ran it, so the caller observes an incomplete Task without timing
    ///     races.
    /// </summary>
    private sealed class GatedLogger(
        TaskCompletionSource walkStarted,
        TaskCompletionSource releaseWalk) : ILogger<SystemDirectoryLister>
    {
        private int _walkThreadId;

        public int WalkThreadId => Volatile.Read(ref _walkThreadId);

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Volatile.Write(ref _walkThreadId, Environment.CurrentManagedThreadId);
            walkStarted.TrySetResult();
            // Bounded wait only so an inline regression fails the assertion instead of hanging.
            releaseWalk.Task.Wait(TimeSpan.FromSeconds(5));
        }
    }
}
